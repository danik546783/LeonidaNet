using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace LeonidaNet.Launcher;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public App()
    {
        // Глобальный перехват необработанных исключений (§3.7 п.4): краш-лог рядом с exe + MessageBox.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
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

