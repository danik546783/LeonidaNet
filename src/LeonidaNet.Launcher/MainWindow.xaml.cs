using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LeonidaNet.Core.DevMode;
using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Gpu;
using LeonidaNet.Core.Identity;
using LeonidaNet.Core.Profile;
using LeonidaNet.Core.Saves;
using LeonidaNet.Core.StrictCoOp;

namespace LeonidaNet.Launcher;

/// <summary>
/// Главный экран (§3.7): ровно 3 кнопки + ник + HWID + краш-лог. UI по DESIGN.md (Dark Neon).
/// Локальные проверки (Strict Co-Op, сейв, папка игры) — до запуска; сеть (manifest/онлайн) — этап VPS.
/// </summary>
public partial class MainWindow : Window
{
    private readonly PrefsStore _prefs;
    private readonly GamePathCorrector _corrector = new(new RealGameFolderProbe());
    private readonly StrictCoOpVerifier _verifier = new();
    private readonly DevModeConfig _dev;
    private GpuAdapter? _gpu;

    public MainWindow()
    {
        InitializeComponent();
        _prefs = PrefsStore.CreateDefault();
        _dev = DevModeConfig.LoadFromFile(AppContext.BaseDirectory);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // §3.6: DEV-бейдж, если dev.txt рядом с exe.
        if (_dev.Enabled)
            DevBadge.Visibility = Visibility.Visible;

        // §3.7 п.2: HWID-бейдж (MachineGuid через реестр, fallback — machine-hash).
        HwidBadge.Text = PlayerIdentity.FormatShort(PlayerIdentity.GetHwid(new WinRegistryStore()));

        // prefs: ник (§3.7, AGENTS.md п.4 — сохраняется между перезапусками) + папка игры.
        var prefs = _prefs.Load();
        if (!string.IsNullOrWhiteSpace(prefs.Nickname))
            NicknameBox.Text = prefs.Nickname;
        if (!string.IsNullOrWhiteSpace(prefs.GameFolder))
            SetGameFolder(prefs.GameFolder!);

        // §3.1 п.4: показать определённую карту и ветку.
        try
        {
            _gpu = CompositeGpuEnumerator.CreateDefault().Enumerate().FirstOrDefault();
            if (_gpu is not null)
                GameFolderHint.Text = $"Ваша видеокарта: {_gpu.Description} → сборка {_gpu.Platform ?? "не поддерживается раннерами"}";
        }
        catch (Exception ex) when (ex is GpuDetectionException or IOException or UnauthorizedAccessException or RegistryAccessException)
        {
            // GPU/реестр недоступны — подсказка остаётся стандартной.
        }
    }

    private void NicknameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string nick = NicknameBox.Text.Trim();
        if (nick.Length == 0)
        {
            NicknameHint.Visibility = Visibility.Collapsed;
            return;
        }
        if (NicknameValidator.IsValid(nick))
        {
            NicknameHint.Visibility = Visibility.Collapsed;
            var prefs = _prefs.Load();
            prefs.Nickname = nick; // авто-сохранение ника между перезапусками (AGENTS.md п.4)
            _prefs.Save(prefs);
        }
        else
        {
            NicknameHint.Text = NicknameValidator.ErrorHint(nick);
            NicknameHint.Visibility = Visibility.Visible;
        }
    }
    private void PickFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Укажи папку с игрой" };
        if (dialog.ShowDialog(this) != true)
            return;

        // §3.2 п.3: автокоррекция пути с предложением.
        var correction = _corrector.Correct(dialog.FolderName);
        if (correction.Direction != GamePathCorrectionDirection.None && correction.CorrectedPath is not null)
        {
            var answer = MessageBox.Show(this, correction.Suggestion, "LeonidaNet",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
                SetGameFolder(correction.CorrectedPath);
            return;
        }
        SetGameFolder(dialog.FolderName);
    }

    private void SetGameFolder(string folder)
    {
        GameFolderBox.Text = folder;
        var prefs = _prefs.Load();
        prefs.GameFolder = folder;
        _prefs.Save(prefs);
        StatusText.Text = $"Папка игры: {folder}";
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.1: ник → папка → Strict Co-Op → сейв → запуск.
        string nick = NicknameBox.Text.Trim();
        if (!NicknameValidator.IsValid(nick))
        {
            StatusText.Text = "Укажи корректный ник (латиница, 3–24 символа).";
            return;
        }
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = "Сначала укажи папку с игрой.";
            return;
        }

        try
        {
            // Strict Co-Op (§3.4): online-режим + принудительный конфиг + автоподключение.
            StrictCoOpConfig.WriteInstallMode(folder);
            var (relayHost, relayPort) = _dev.RelayEndpoint;
            StrictCoOpConfig.RewriteCoopSection(folder, nick, $"{relayHost}:{relayPort}");
            var (serverHost, serverPort) = _dev.ServerEndpoint;
            StrictCoOpConfig.WriteAutoJoin(folder, serverHost, serverPort);

            // Карантин посторонних бинарников (§3.4 п.4): белый список — файлы самого мода.
            var whitelisted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "dxgi.dll", "version.dll", "LeonidaNet_Addon.dll",
            };
            var quarantined = _verifier.QuarantineStrayBinaries(folder, whitelisted);

            // Сейв (§3.3): локальный fallback assets\saves\jason_house, если маркера нет.
            string profile = Path.Combine(AppContext.BaseDirectory, "profile");
            if (!SaveInstaller.MarkerExists(profile))
            {
                string fallback = Path.Combine(AppContext.BaseDirectory, "assets", "saves", "jason_house");
                if (Directory.Exists(fallback))
                {
                    var result = new SaveInstaller().InstallFromDirectory(fallback, folder, profile);
                    StatusText.Text = result.Message;
                }
            }

            StatusText.Text = quarantined.Count > 0
                ? $"Запуск… В карантин перемещено: {string.Join(", ", quarantined)}"
                : "Всё чисто. Запуск игры…";
            LaunchGame(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = $"Ошибка подготовки к запуску: {ex.Message}";
        }
    }

    private void LaunchGame(string folder)
    {
        // Раннер: bin\larp.exe (LarpCity) либо game_scarlett_master.exe в корне.
        string[] candidates =
        {
            Path.Combine(folder, "bin", "larp.exe"),
            Path.Combine(folder, "game_scarlett_master.exe"),
        };
        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe is null)
        {
            StatusText.Text = "Игра не найдена в выбранной папке — скачай сборку (нужен manifest/сеть).";
            return;
        }
        Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = folder, UseShellExecute = true });
        StatusText.Text = $"Запущено: {exe}";
    }
    private void ServerButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.2: онлайн по серверам — этап VPS (сервер не запущен, фаза 1 пропущена).
        // Локально: копируем HWID (бейдж для привязки/банов) и показываем статус.
        try { Clipboard.SetText(HwidBadge.Text); } catch { /* буфер занят — не критично */ }
        StatusText.Text = $"HWID скопирован: {HwidBadge.Text}. Онлайн серверов — когда VPS будет запущен (фаза 1).";
    }

    private void RepairButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.3: самолечение — сброс маркера сейва + строгий онлайн-конфиг + чистка кэша шейдеров.
        string folder = GameFolderBox.Text;
        try
        {
            SaveInstaller.ResetMarker(Path.Combine(AppContext.BaseDirectory, "profile"));
            if (Directory.Exists(folder))
            {
                string shaderCache = Path.Combine(folder, "cache");
                if (Directory.Exists(shaderCache))
                    Directory.Delete(shaderCache, recursive: true);
                string nick = NicknameValidator.IsValid(NicknameBox.Text.Trim()) ? NicknameBox.Text.Trim() : "player";
                var (relayHost, relayPort) = _dev.RelayEndpoint;
                StrictCoOpConfig.RewriteCoopSection(folder, nick, $"{relayHost}:{relayPort}");
            }
            StatusText.Text = "Починено: маркер сейва сброшен, конфиг — строгий онлайн, кэш шейдеров очищен. Нажми ИГРАТЬ.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Не удалось починить: {ex.Message}";
        }
    }

    private void CrashLogButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.4: краш-лог в буфер обмена (версия, GPU, HWID, последние строки логов).
        var report = new StringBuilder();
        report.AppendLine($"LeonidaNet v2 launcher · {(_dev.Enabled ? "DEV" : "release")}");
        report.AppendLine($"HWID: {HwidBadge.Text}");
        report.AppendLine($"GPU: {_gpu?.Description ?? "не определена"} ({_gpu?.Platform ?? "?"})");
        report.AppendLine($"Игра: {GameFolderBox.Text}");
        foreach (string logName in new[] { @"logs\play.log", "menyoo_proxy.log" })
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, logName);
            if (!File.Exists(logPath))
                continue;
            report.AppendLine($"--- {logName} (последние 200 строк) ---");
            try
            {
                string[] lines = File.ReadAllLines(logPath);
                foreach (string line in lines.TakeLast(200))
                    report.AppendLine(line);
            }
            catch (IOException) { /* лог занят игрой — пропускаем */ }
        }

        try
        {
            Clipboard.SetText(report.ToString());
            StatusText.Text = "Скопировано: краш-лог в буфере обмена.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = "Буфер обмена занят — не удалось скопировать лог.";
        }
    }
}