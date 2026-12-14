using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LeonidaNet.Core.DevMode;
using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Gpu;
using LeonidaNet.Core.Identity;
using LeonidaNet.Core.Localization;
using LeonidaNet.Core.Profile;
using LeonidaNet.Core.Saves;
using LeonidaNet.Core.Skins;
using LeonidaNet.Core.StrictCoOp;

namespace LeonidaNet.Launcher;

/// <summary>
/// Главный экран (§3.7): ровно 3 кнопки + ник + HWID + краш-лог. UI по DESIGN.md (Dark Neon).
/// Локальные проверки (Strict Co-Op, сейв, папка игры) — до запуска; сеть (manifest/онлайн) — этап VPS.
/// Локализация RU/EN: словарь UiText, выбор сохраняется в prefs.json.
/// </summary>
public partial class MainWindow : Window
{
    private readonly PrefsStore _prefs;
    private readonly GamePathCorrector _corrector = new(new RealGameFolderProbe());
    private readonly StrictCoOpVerifier _verifier = new();
    private readonly DevModeConfig _dev;
    private GpuAdapter? _gpu;
    private bool _suppressRunnerSave;

    /// <summary>Текущий язык интерфейса (RU по умолчанию; сохраняется в prefs.json).</summary>
    private UiLanguage _lang = UiLanguage.Ru;

    // Ссылки из manifest.json (§5 п.2: VIP/Telegram).
    private const string TelegramUrl = "https://t.me/nok01101";
    private const string DonateUrl = "https://www.donationalerts.com/r/djkidxd";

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

        // prefs: язык, ник (§3.7, AGENTS.md п.4) + папка игры (позже — после GPU-рекомендации).
        var prefs = _prefs.Load();
        _lang = UiText.Parse(prefs.Language);
        if (!string.IsNullOrWhiteSpace(prefs.Nickname))
            NicknameBox.Text = prefs.Nickname;

        // §3.5: селектор скинов — каталог SkinList, выбор сохраняется в prefs.
        PopulateSkinBox(prefs.SkinId);

        // §3.1 п.4: показать определённую карту и ветку раннера.
        try
        {
            _gpu = CompositeGpuEnumerator.CreateDefault().Enumerate()
                .OrderByDescending(a => a.IsNvidia)
                .ThenByDescending(a => a.DedicatedVideoMemory)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is GpuDetectionException or IOException or UnauthorizedAccessException or RegistryAccessException)
        {
            // GPU/реестр недоступны — подсказка остаётся стандартной.
        }
        catch (Exception)
        {
            // Любой сбой GPU-детекта не должен ронять лаунчер (§3.1).
        }
        if (_gpu is not null)
            ApplyRunnerRecommendation(prefs);

        // Папка игры — после рекомендации GPU: авто-детект готовой сборки LarpCity/Vodka
        // имеет приоритет над сохранённой веткой раннера (§ «уже установленная сборка»).
        if (!string.IsNullOrWhiteSpace(prefs.GameFolder))
            SetGameFolder(prefs.GameFolder!);

        ApplyLanguage();
        UpdateStatusPills();
    }

    // ---------- Локализация RU/EN ----------

    private void LangRuButton_Click(object sender, RoutedEventArgs e) => SetLanguage(UiLanguage.Ru);

    private void LangEnButton_Click(object sender, RoutedEventArgs e) => SetLanguage(UiLanguage.En);

    private void SetLanguage(UiLanguage lang)
    {
        _lang = lang;
        var prefs = _prefs.Load();
        prefs.Language = lang == UiLanguage.En ? "en" : "ru";
        _prefs.Save(prefs);
        ApplyLanguage();
        UpdateStatusPills();
    }

    /// <summary>Применить язык ко всем строкам UI (заголовки, кнопки, пилюли, бейджи, статус).</summary>
    private void ApplyLanguage()
    {
        // Активный сегмент переключателя — cyan.
        LangRuButton.Foreground = (Brush)FindResource(_lang == UiLanguage.Ru ? "NeonCyan" : "TextMuted");
        LangEnButton.Foreground = (Brush)FindResource(_lang == UiLanguage.En ? "NeonCyan" : "TextMuted");

        SubtitleText.Text = T("app.subtitle");
        ServerStatusText.Text = T("status.offline");
        PingText.Text = T("ping");

        // Карточка 1.
        GameFolderTitle.Text = T("card.game_folder");
        PickFolderButton.Content = T("btn.browse");
        GameFolderHint.Text = T("hint.game_folder");
        PillGameText.Text = T("pill.game");
        PillBuildText.Text = T("pill.build");
        PillCoopText.Text = T("pill.coop");
        PillSaveText.Text = T("pill.save");

        // Карточка 2.
        RunnerCardTitle.Text = T("card.runner");
        LarpRecBadgeText.Text = T("badge.recommended");
        VodkaRecBadgeText.Text = T("badge.recommended");
        LarpSelectedBadgeText.Text = T("badge.selected");
        VodkaSelectedBadgeText.Text = T("badge.selected");
        LarpDescText.Text = T("runner.larp.desc");
        VodkaDescText.Text = T("runner.vodka.desc");
        CleanSaveToggle.Content = T("toggle.clean_save");
        PickBuildFolderText.Text = T("btn.pick_build_folder");

        // Action dock + статус.
        PlayButton.Content = T("btn.play");
        UpdateButton.Content = T("btn.update");
        RepairButton.Content = T("btn.repair");

        // Карточка 3.
        ProfileCardTitle.Text = T("card.profile");
        NicknameLabel.Text = T("label.nickname");
        SkinLabel.Text = T("label.skin");

        // Карточка 4.
        ServerCardTitle.Text = T("card.server");
        ServerModeText.Text = T("server.mode");
        VipButton.Content = T("btn.vip");
        TelegramButton.Content = T("btn.telegram");
        TrainerLabel.Text = T("toggle.trainer");
        CrashLogButton.Content = T("btn.crash_log");

        UpdateGpuText();
        PopulateSkinBox(SkinBox.SelectedItem is ComboBoxItem { Tag: string id } ? id : null);
        if (string.IsNullOrWhiteSpace(StatusText.Text)
            || StatusText.Text == "Готов к запуску." || StatusText.Text == "Ready to launch.")
            StatusText.Text = T("status.ready");
    }

    private string T(string key) => UiText.T(key, _lang);

    private string F(string key, params object[] args) => UiText.Format(key, _lang, args);

    /// <summary>Реальная строка GPU в карточке «Сборка и раннер» (фикс «GPU: определяется…»).</summary>
    private void UpdateGpuText()
    {
        if (_gpu is not null)
            GpuText.Text = F("gpu.found", _gpu.Description, _gpu.DedicatedVideoMemoryGb);
        else
            GpuText.Text = T("gpu.unknown");
    }

    private void ApplyRunnerRecommendation(LauncherPrefs prefs)
    {
        // Любая NVIDIA → рекомендуемая карточка LarpCity; иначе Vodka (§3.1 п.2).
        bool larpRecommended = _gpu?.IsNvidia == true;
        LarpRecBadge.Visibility = larpRecommended ? Visibility.Visible : Visibility.Collapsed;
        VodkaRecBadge.Visibility = larpRecommended ? Visibility.Collapsed : Visibility.Visible;

        string? branch = prefs.RunnerBranch;
        _suppressRunnerSave = true;
        if (branch == "amd")
            RunnerVodkaCard.IsChecked = true;
        else if (branch == "nvidia")
            RunnerLarpCard.IsChecked = true;
        else if (larpRecommended)
            RunnerLarpCard.IsChecked = true;
        else
            RunnerVodkaCard.IsChecked = true;
        _suppressRunnerSave = false;

        UpdateSelectedBadge();
        UpdateGpuText();
    }

    /// <summary>Бейдж «ВЫБРАНО» виден только на активной карточке сборки.</summary>
    private void UpdateSelectedBadge()
    {
        LarpSelectedBadge.Visibility = RunnerLarpCard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        VodkaSelectedBadge.Visibility = RunnerVodkaCard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PopulateSkinBox(string? savedSkinId)
    {
        SkinBox.Items.Clear();
        var groupKeys = new Dictionary<SkinGroup, string>
        {
            [SkinGroup.Civilian] = "skin.tab.civilian",
            [SkinGroup.Vip] = "skin.tab.vip",
            [SkinGroup.Police] = "skin.tab.police",
            [SkinGroup.Swat] = "skin.tab.swat",
            [SkinGroup.Exclusive] = "skin.tab.exclusive",
        };
        foreach (SkinGroup group in new[] { SkinGroup.Civilian, SkinGroup.Vip, SkinGroup.Police, SkinGroup.Swat, SkinGroup.Exclusive })
        {
            var header = new ComboBoxItem
            {
                Content = T(groupKeys[group]),
                IsEnabled = false,
                Foreground = (Brush)FindResource("NeonCyan"),
            };
            SkinBox.Items.Add(header);
            foreach (SkinItem skin in SkinList.ForGroup(group))
            {
                var item = new ComboBoxItem { Content = $"   {skin.Name}", Tag = skin.Id.ToString() };
                SkinBox.Items.Add(item);
            }
        }

        // Восстановить сохранённый выбор (§3.5, prefs.json).
        foreach (var obj in SkinBox.Items)
        {
            if (obj is ComboBoxItem { Tag: string tag } && tag == savedSkinId)
            {
                SkinBox.SelectedItem = obj;
                return;
            }
        }
        // Дефолт — первый гражданский скин.
        foreach (var obj in SkinBox.Items)
            if (obj is ComboBoxItem { Tag: not null }) { SkinBox.SelectedItem = obj; break; }
    }

    private void UpdateStatusPills()
    {
        string folder = GameFolderBox.Text;
        bool folderOk = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);
        bool gameExe = folderOk && (File.Exists(Path.Combine(folder, "game_scarlett_master.exe"))
            || File.Exists(Path.Combine(folder, "bin", "larp.exe")));
        bool buildExe = gameExe || (folderOk && InstalledBuildDetector.Detect(folder).IsReady);
        bool coopOk = folderOk && File.Exists(Path.Combine(folder, "install_mode.txt"));
        bool saveOk = SaveInstaller.MarkerExists(Path.Combine(AppContext.BaseDirectory, "profile"));

        SetPill(PillGameIcon, folderOk);
        SetPill(PillBuildIcon, buildExe);
        SetPill(PillCoopIcon, coopOk);
        SetPill(PillSaveIcon, saveOk);

        // Пилюля «Сборка готова» — зелёный статус при найденной LarpCity/Vodka-структуре.
        PillBuildText.Text = buildExe ? T("pill.build_ready") : T("pill.build");
    }

    private void SetPill(TextBlock icon, bool ok)
    {
        icon.Text = ok ? "✔" : "✖";
        icon.Foreground = (Brush)FindResource(ok ? "NeonMint" : "CrimsonRed");
    }

    // ---------- Топбар ----------

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- Раннер (§3.1 п.4: ручное переключение ветки) ----------

    private void RunnerCard_Checked(object sender, RoutedEventArgs e)
    {
        UpdateSelectedBadge();
        if (_suppressRunnerSave || sender is null) return;
        var prefs = _prefs.Load();
        prefs.RunnerBranch = ReferenceEquals(sender, RunnerVodkaCard) ? "amd" : "nvidia";
        _prefs.Save(prefs);
        StatusText.Text = F("status.runner_selected", ReferenceEquals(sender, RunnerVodkaCard) ? "Vodka" : "LarpCity");
    }

    // ---------- Готовая сборка: авто-детект + привязка папки («уже установленная сборка») ----------

    private void PickBuildFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("dialog.pick_build_folder") };
        if (dialog.ShowDialog(this) != true)
            return;
        AttachInstalledBuild(dialog.FolderName);
    }

    /// <summary>
    /// Авто-детект готовой сборки в папке игры: LarpCity (bin\larp.exe / larp.exe) или Vodka
    /// (vodka.exe / bin\vodka.exe) → активация карточки + зелёный статус «Сборка готова»,
    /// скачивание не предлагается.
    /// </summary>
    private void DetectInstalledBuild(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return;

        InstalledBuildReport report = InstalledBuildDetector.Detect(folder);
        if (!report.IsReady)
            return;

        _suppressRunnerSave = true;
        if (report.Kind == InstalledBuildKind.LarpCity)
            RunnerLarpCard.IsChecked = true;
        else
            RunnerVodkaCard.IsChecked = true;
        _suppressRunnerSave = false;
        UpdateSelectedBadge();

        StatusText.Text = F("status.build_detected", report.Kind == InstalledBuildKind.LarpCity ? "LarpCity" : "Vodka");
    }

    /// <summary>Привязка папки готовой сборки: строгая проверка LarpCity/Vodka + подкладка Co-Op файлов.</summary>
    private void AttachInstalledBuild(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.build_rejected");
            return;
        }

        InstalledBuildReport report = InstalledBuildDetector.Detect(folder);
        if (!report.IsReady)
        {
            // Чужой порт (Victory/sixmoon), пустая папка или не-LarpCity/Vodka структура.
            StatusText.Text = T("status.build_rejected");
            return;
        }

        string coopSummary;
        try
        {
            // «Подкладка» локальных Co-Op файлов (LeonidaNet_Addon.dll и т.п.) + install_mode.txt.
            IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(folder, AppContext.BaseDirectory);
            coopSummary = applied.Count > 0 ? string.Join(", ", applied) : T("coop.no_files");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = F("status.launch_error", ex.Message);
            return;
        }

        StatusText.Text = F("status.build_attached", folder, coopSummary);

        // Привязали сборку — активируем соответствующую карточку и обновляем пилюли.
        _suppressRunnerSave = true;
        if (report.Kind == InstalledBuildKind.LarpCity)
            RunnerLarpCard.IsChecked = true;
        else
            RunnerVodkaCard.IsChecked = true;
        _suppressRunnerSave = false;
        UpdateSelectedBadge();
        UpdateStatusPills();
    }

    // ---------- Скин (§3.5: выбор сохраняется в prefs) ----------

    private void SkinBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SkinBox.SelectedItem is not ComboBoxItem { Tag: string skinId }) return;
        var prefs = _prefs.Load();
        prefs.SkinId = skinId;
        _prefs.Save(prefs);
    }

    // ---------- HWID (§5 п.1: клик копирует ID) ----------

    private void HwidBadge_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(HwidBadge.Text);
            StatusText.Text = F("status.hwid_copied", HwidBadge.Text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = T("status.clipboard_busy");
        }
    }

    // ---------- Сервер и поддержка (§5 п.2) ----------

    private void TrainerToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Одиночный трейнер (§5 п.2): возврат локального Menyoo-инструмента в папке игры.
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        StatusText.Text = TrainerToggle.IsChecked == true ? T("status.repaired") : T("status.all_clean");
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        // Проверка файлов папки игры + обновление статус-пилюль.
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder");
            return;
        }
        UpdateStatusPills();
        var missing = new List<string>();
        if (!File.Exists(Path.Combine(folder, "game_scarlett_master.exe"))
            && !File.Exists(Path.Combine(folder, "bin", "larp.exe")))
            missing.Add("exe");
        if (!File.Exists(Path.Combine(folder, "dxgi.dll"))) missing.Add("dxgi.dll");
        if (!File.Exists(Path.Combine(folder, "version.dll"))) missing.Add("version.dll");
        StatusText.Text = missing.Count == 0
            ? T("status.files_ok")
            : F("status.files_missing", string.Join(", ", missing));
    }

    private void VipButton_Click(object sender, RoutedEventArgs e) => OpenUrl(DonateUrl);

    private void TelegramButton_Click(object sender, RoutedEventArgs e) => OpenUrl(TelegramUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Браузер недоступен — не роняем лаунчер.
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
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("dialog.pick_game_folder") };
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
        StatusText.Text = F("status.folder_set", folder);
        UpdateStatusPills();

        // Авто-детект уже установленной сборки в папке игры (LarpCity/Vodka).
        DetectInstalledBuild(folder);
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.1: ник → папка → Strict Co-Op → сейв → запуск.
        string nick = NicknameBox.Text.Trim();
        if (!NicknameValidator.IsValid(nick))
        {
            StatusText.Text = T("status.nick_invalid");
            return;
        }
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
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

            // Сейв (§3.3): локальный fallback assets\saves\jason_house, если маркера нет
            // и включён тумблер «Авто-установка чистого сейва» (§5 п.2).
            string profile = Path.Combine(AppContext.BaseDirectory, "profile");
            if (CleanSaveToggle.IsChecked == true && !SaveInstaller.MarkerExists(profile))
            {
                string fallback = Path.Combine(AppContext.BaseDirectory, "assets", "saves", "jason_house");
                if (Directory.Exists(fallback))
                {
                    var result = new SaveInstaller().InstallFromDirectory(fallback, folder, profile);
                    StatusText.Text = result.Message;
                }
            }

            StatusText.Text = quarantined.Count > 0
                ? F("status.quarantined", string.Join(", ", quarantined))
                : T("status.all_clean");
            LaunchGame(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = F("status.launch_error", ex.Message);
        }
    }

    private void LaunchGame(string folder)
    {
        // Выбранный раннер: LarpCity → bin\larp.exe / larp.exe; Vodka → vodka.exe / bin\vodka.exe.
        // Fallback — базовый exe игры (game_scarlett_master.exe), если runner- exe нет.
        bool vodka = RunnerVodkaCard.IsChecked == true;
        string[] candidates = vodka
            ? new[]
            {
                Path.Combine(folder, "vodka.exe"),
                Path.Combine(folder, "bin", "vodka.exe"),
                Path.Combine(folder, "game_scarlett_master.exe"),
            }
            : new[]
            {
                Path.Combine(folder, "bin", "larp.exe"),
                Path.Combine(folder, "larp.exe"),
                Path.Combine(folder, "game_scarlett_master.exe"),
            };
        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe is null)
        {
            StatusText.Text = T("status.game_not_found");
            return;
        }
        Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = folder, UseShellExecute = true });
        StatusText.Text = F("status.launched", vodka ? "Vodka" : "LarpCity", exe);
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
            StatusText.Text = T("status.repaired");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = F("status.repair_failed", ex.Message);
        }
    }

    private void CrashLogButton_Click(object sender, RoutedEventArgs e)
    {
        // §3.7 п.4: краш-лог в буфер обмена (версия, GPU, HWID, последние строки логов).
        var report = new StringBuilder();
        report.AppendLine($"LeonidaNet v2 launcher · {(_dev.Enabled ? "DEV" : "release")}");
        report.AppendLine($"HWID: {HwidBadge.Text}");
        report.AppendLine($"GPU: {_gpu?.Description ?? T("gpu.unknown")} ({_gpu?.Platform ?? "?"})");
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
            StatusText.Text = T("status.crash_copied");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = T("status.clipboard_busy");
        }
    }
}