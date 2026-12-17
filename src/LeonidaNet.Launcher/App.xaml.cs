using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace LeonidaNet.Launcher;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    /// <summary>Single Instance (§3 п.2): именованный Mutex — две копии лаунчера запрещены.</summary>
    private const string MutexName = @"Global\LeonidaNet.Launcher.SingleInstance";

    /// <summary>Именованный канал: вторая копия шлёт «activate», первая разворачивает окно.</summary>
    private const string PipeName = @"Local\LeonidaNet.Activate";

    private static Mutex? _instanceMutex;
    private static bool _ownsInstanceMutex;

    /// <summary>
    /// Каталог, из которого лаунчер читает manifest.json / assets/skins.json / LeonidaNet_Addon.dll.
    /// По умолчанию — папка exe; если она защищена от записи, встроенные ресурсы разворачиваются
    /// в %LOCALAPPDATA%\LeonidaNet и App.AssetRoot указывает туда (см. BundledAssets.Materialize).
    /// </summary>
    public static string AssetRoot { get; private set; } = AppContext.BaseDirectory;

    public App()
    {
        // Глобальный перехват необработанных исключений (§3.7 п.4): краш-лог рядом с exe + MessageBox.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Single Instance: mutex создаётся до окна. Если копия уже запущена —
        // сообщаем ей «развернуться» и тихо выходим без второго окна.
        bool createdNew;
        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);
        _ownsInstanceMutex = createdNew;
        if (!createdNew)
        {
            TrySignalActivate();
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // Встроенные в .exe ресурсы (manifest.json, assets/skins.json, LeonidaNet_Addon.dll)
        // разворачиваем ДО первого чтения: окно и каталог скинов работают уже с App.AssetRoot.
        AssetRoot = BundledAssets.Materialize();

        // Первая копия: слушаем сигналы «activate» от повторных кликов по .exe.
        _ = ListenForActivateAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsInstanceMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch (Exception) { /* процесс завершается */ }
            _ownsInstanceMutex = false;
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Отправить «activate» уже запущенной копии (лучше Effort — не роняем повторный запуск).</summary>
    private static void TrySignalActivate()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine("activate");
        }
        catch (Exception)
        {
            // Канал недоступен — повторная копия просто выйдет (окно первой копии мигнёт в панели задач).
        }
    }

    /// <summary>Фоновый цикл: пока жив процесс, принимаем «activate» и разворачиваем окно на передний план.</summary>
    private async Task ListenForActivateAsync()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.None);
                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server);
                string? line = await reader.ReadLineAsync();
                if (line == "activate")
                    _ = Dispatcher.BeginInvoke(ActivateMainWindow);
            }
            catch (Exception)
            {
                //_pipe обрывается при закрытии приложения — выходим из цикла.
                return;
            }
        }
    }

    /// <summary>Развернуть главное окно: снять минимизацию, на передний план, в фокус.</summary>
    private void ActivateMainWindow()
    {
        if (MainWindow is { } window)
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
            window.Topmost = true;
            window.Topmost = false; // вернуть нормальный Z-порядок после фокуса.
            window.Focus();
        }
    }

    /// <summary>Путь к краш-логу: рядом с exe (не temp-каталогом single-file publish).</summary>
    private static string CrashLogPath =>
        Path.Combine(
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory,
            "crash_launcher.log");

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // UI-поток: пишем лог и показываем ошибку, приложение не роняем (Handled = true).
        ReportAndLog("Dispatcher", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // Фоновый поток / fatal: процесс всё равно завершится, но стектрейс обязан попасть в лог.
        Exception ex = e.ExceptionObject as Exception
            ?? new Exception(e.ExceptionObject?.ToString() ?? "Неизвестная ошибка.");
        ReportAndLog("AppDomain", ex);
    }

    private static void ReportAndLog(string source, Exception ex)
    {
        string logPath = CrashLogPath;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}");
            sb.AppendLine(ex.ToString());
            sb.AppendLine(new string('-', 80));
            File.AppendAllText(logPath, sb.ToString());
        }
        catch (IOException)
        {
            // Лог недоступен (диск/права) — не маскируем первичную ошибку.
        }

        try
        {
            MessageBox.Show(
                $"LeonidaNet: необработанная ошибка ({source}).\n\n{ex.Message}\n\nПолный стектрейс: {logPath}",
                "LeonidaNet — ошибка запуска",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // MessageBox недоступен (windowless-сессия) — краш-лог уже записан.
        }
    }
}

