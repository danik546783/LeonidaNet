using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LeonidaNet.Core.DevMode;
using LeonidaNet.Core.Downloading;
using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Gpu;
using LeonidaNet.Core.Identity;
using LeonidaNet.Core.Localization;
using LeonidaNet.Core.Manifest;
using LeonidaNet.Core.Net;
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
    private readonly HttpClient _http = new();
    private GpuAdapter? _gpu;
    private bool _suppressRunnerSave;

    /// <summary>Активное скачивание сборки: отмена + защита от повторного запуска.</summary>
    private CancellationTokenSource? _downloadCts;
    private bool _downloading;
    private double _downloadPercent;

    /// <summary>Актуальные версии сборок из GitHub-релизов (тег, например v1.3.0).</summary>
    private string? _larpVersion;
    private string? _vodkaVersion;

    /// <summary>UDP-пробы релея: опрос раз в 2с (§2: живой статус + пинг в шапке).</summary>
    private DispatcherTimer? _relayTimer;
    private long _relayRequestId;
    private bool _relayProbeRunning;

    /// <summary>Таймер автоскрытия toast-плашки (3.5с).</summary>
    private DispatcherTimer? _toastTimer;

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
        // Плавное появление окна: Opacity 0 → 1 за 0.25s (§ DESIGN: дорогое ощущение старта).
        Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        BeginAnimation(OpacityProperty, fade);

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

        // §3.1 п.4: показать определённую карту (DXGI → fallback реестр).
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

        // LarpCity и Vodka работают на ВСЕХ картах (AMD и NVIDIA): рекомендация
        // и активная карточка ставятся всегда, даже если GPU не определён.
        ApplyRunnerRecommendation(prefs);

        // Папка игры — после рекомендации GPU: авто-детект готовой сборки LarpCity/Vodka
        // имеет приоритет над сохранённой веткой раннера (§ «уже установленная сборка»).
        if (!string.IsNullOrWhiteSpace(prefs.GameFolder))
            SetGameFolder(prefs.GameFolder!);

        ApplyLanguage();
        UpdateStatusPills();

        // Живой статус сервера: UDP-пробы релея раз в 2с (§2, AGENTS.md §Relay Protocol —
        // read-only статус-пакеты; dev.txt → 127.0.0.1, иначе релеи из manifest.json).
        StartRelayPolling();
        Closed += (_, _) => _relayTimer?.Stop();
    }

    // ---------- Живой UDP-статус сервера / пинг (§2) ----------

    /// <summary>Эндпоинты для проб: dev.txt → локальный relay; иначе релеи manifest.json.</summary>
    private IReadOnlyList<(string Host, int Port)> GetRelayEndpoints()
    {
        if (_dev.Enabled)
            return new[] { (_dev.Host, _dev.RelayPort) };

        LauncherManifest? manifest = LoadManifest();
        if (manifest is { Relays.Count: > 0 })
            return manifest.Relays.Select(r => (r.Host, r.Port)).ToList();

        // Fallback — дефолтные релеи (§ AGENTS.md).
        return new[] { ("169.40.37.158", 27019), ("169.40.37.158", 27020), ("169.40.37.158", 27021) };
    }

    private void StartRelayPolling()
    {
        var endpoints = GetRelayEndpoints();
        _relayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _relayTimer.Tick += async (_, _) => await ProbeRelaysAsync(endpoints);
        _relayTimer.Start();
        _ = ProbeRelaysAsync(endpoints); // первый проб — сразу, без ожидания 2с.
    }

    /// <summary>Фоновый проб всех релеев параллельно; лучший пинг → UI (без блокировки потока).</summary>
    private async Task ProbeRelaysAsync(IReadOnlyList<(string Host, int Port)> endpoints)
    {
        if (_relayProbeRunning || endpoints.Count == 0)
            return;
        _relayProbeRunning = true;
        try
        {
            long id = Interlocked.Increment(ref _relayRequestId); // монотонный request_id (AGENTS.md)
            var results = await Task.WhenAll(endpoints.Select(ep =>
                Task.Run(() => RelayProbe.Probe(ep.Host, ep.Port, id))));

            var online = results.Where(r => r.Online).ToList();
            if (online.Count > 0)
            {
                long bestMs = online.Min(r => r.RoundtripMs);
                ServerStatusDot.Fill = (Brush)FindResource("NeonMint");
                ServerStatusText.Text = T("status.online");
                PingText.Text = F("ping.value", bestMs);
            }
            else
            {
                ServerStatusDot.Fill = (Brush)FindResource("CrimsonRed");
                ServerStatusText.Text = T("status.offline");
                PingText.Text = T("ping");
            }
        }
        catch (Exception)
        {
            // Проба не должна ронять UI — молча оставляем предыдущее состояние.
        }
        finally
        {
            _relayProbeRunning = false;
        }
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
        CancelDownloadButton.Content = T("btn.cancel_download");

        // Тултипы кликабельных пилюль и кнопки папки.
        OpenFolderButton.ToolTip = T("tooltip.open_folder");
        PillBuildBorder.ToolTip = T("tooltip.pill_build");
        PillCoopBorder.ToolTip = T("tooltip.pill_coop");
        PillSaveBorder.ToolTip = T("tooltip.pill_save");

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
        UpdateVersionLabels();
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

    /// <summary>Актуальная версия сборки (тег GitHub-релиза) под названием карточки.</summary>
    private void UpdateVersionLabels()
    {
        LarpVersionText.Text = _larpVersion is null ? string.Empty : F("label.version", _larpVersion);
        LarpVersionText.Visibility = _larpVersion is null ? Visibility.Collapsed : Visibility.Visible;
        VodkaVersionText.Text = _vodkaVersion is null ? string.Empty : F("label.version", _vodkaVersion);
        VodkaVersionText.Visibility = _vodkaVersion is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyRunnerRecommendation(LauncherPrefs prefs)
    {
        // По решению владельца: Vodka — рекомендуемая сборка (обе раннера работают
        // на всех картах — AMD и NVIDIA); выбор карточки — личный preference.
        VodkaRecBadge.Visibility = Visibility.Visible;
        LarpRecBadge.Visibility = Visibility.Collapsed;

        _suppressRunnerSave = true;
        string? branch = prefs.RunnerBranch;
        if (branch == "larp" || branch == "nvidia") // 'nvidia' — legacy-значение prefs.json
            RunnerLarpCard.IsChecked = true;
        else
            RunnerVodkaCard.IsChecked = true; // Vodka — выбор по умолчанию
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
        prefs.RunnerBranch = ReferenceEquals(sender, RunnerVodkaCard) ? "vodka" : "larp";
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
        // Проверка файлов папки игры + обновление статус-пилюль; при нехватке — скачивание сборки.
        if (_downloading)
            return;
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder");
            return;
        }
        UpdateStatusPills();
        var missing = new List<string>();
        if (!File.Exists(Path.Combine(folder, "game_scarlett_master.exe"))
            && !File.Exists(Path.Combine(folder, "bin", "larp.exe"))
            && !File.Exists(Path.Combine(folder, "vodka.exe")))
            missing.Add("exe");
        if (!File.Exists(Path.Combine(folder, "dxgi.dll"))) missing.Add("dxgi.dll");
        if (!File.Exists(Path.Combine(folder, "version.dll"))) missing.Add("version.dll");
        if (missing.Count == 0)
        {
            StatusText.Text = T("status.files_ok");
            return;
        }
        StatusText.Text = F("status.files_missing", string.Join(", ", missing));
        _ = StartRunnerDownloadAsync();
    }

    // ---------- Скачивание сборки: прогресс + версия + отмена ----------

    /// <summary>manifest.json рядом с exe (или выше по дереву); null если не найден/не разобран.</summary>
    private static LauncherManifest? LoadManifest()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        for (int i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "manifest.json");
            if (!File.Exists(path))
                continue;
            try { return ManifestParser.ParseFile(path); }
            catch (Exception) { return null; }
        }
        return null;
    }

    /// <summary>
    /// Скачивание выбранной сборки (LarpCity/Vodka) из GitHub-релиза: резолв тега версии,
    /// прогресс в неоновую панель, отмена через CancellationTokenSource (BuildDownloader
    /// удаляет .part-файл при любой ошибке, включая отмену).
    /// </summary>
    private async Task StartRunnerDownloadAsync()
    {
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder");
            return;
        }

        bool vodka = RunnerVodkaCard.IsChecked == true;
        string runnerName = vodka ? "Vodka" : "LarpCity";
        string runnerId = vodka ? "vodka" : "larpcity";

        LauncherManifest? manifest = LoadManifest();
        RunnerRef? runner = manifest?.Runners.FirstOrDefault(r =>
            string.Equals(r.Id, runnerId, StringComparison.OrdinalIgnoreCase));
        if (runner is null || string.IsNullOrWhiteSpace(runner.Repo))
        {
            StatusText.Text = T("download.no_manifest");
            return;
        }

        _downloading = true;
        _downloadCts = new CancellationTokenSource();
        SetDownloadingUi(true);
        _downloadPercent = 0;
        DownloadProgressFill.Width = 0;
        DownloadPanel.Visibility = Visibility.Visible;
        DownloadStatusText.Text = F("download.resolving", runnerName);

        // Паттерн asset: точное имя → glob → дефолт *.zip.
        string pattern = !string.IsNullOrWhiteSpace(runner.Asset) ? runner.Asset
            : !string.IsNullOrWhiteSpace(runner.AssetPattern) ? runner.AssetPattern
            : "*.zip";

        try
        {
            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(runner.Repo, pattern, _downloadCts.Token);

            // Версия релиза — на карточку сборки.
            if (vodka) _vodkaVersion = release.TagName; else _larpVersion = release.TagName;
            UpdateVersionLabels();

            string destination = Path.Combine(folder, asset.Name);
            var progress = new Progress<long>(bytes =>
                UpdateDownloadProgress(bytes, asset.Size, runnerName, release.TagName));
            var downloader = new BuildDownloader(_http);
            await downloader.DownloadAsync(asset, destination, null, progress, _downloadCts.Token);

            DownloadPanel.Visibility = Visibility.Collapsed;
            UpdateStatusPills();
            StatusText.Text = F("download.done", runnerName, release.TagName);
        }
        catch (OperationCanceledException)
        {
            // Отмена: BuildDownloader уже удалил .part-файл.
            DownloadPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = T("download.cancelled");
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException or IOException)
        {
            DownloadPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = F("download.failed", ex.Message);
        }
        finally
        {
            _downloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            SetDownloadingUi(false);
        }
    }

    /// <summary>Прогресс: ширина неоновой заливки + строка «Скачивание LarpCity v1.3.0: 45% (120 / 260 МБ)».</summary>
    private void UpdateDownloadProgress(long receivedBytes, long totalBytes, string runnerName, string version)
    {
        _downloadPercent = totalBytes > 0 ? Math.Min(100.0, receivedBytes * 100.0 / totalBytes) : 0;
        DownloadProgressFill.Width = DownloadProgressBar.ActualWidth * _downloadPercent / 100.0;
        DownloadStatusText.Text = F("download.status",
            runnerName,
            version,
            _downloadPercent.ToString("0"),
            Math.Round(receivedBytes / 1048576.0).ToString(),
            Math.Round(totalBytes / 1048576.0).ToString());
    }

    private void DownloadProgressBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DownloadProgressFill.Width = DownloadProgressBar.ActualWidth * _downloadPercent / 100.0;

    private void CancelDownloadButton_Click(object sender, RoutedEventArgs e) => _downloadCts?.Cancel();

    /// <summary>Блокировка UI на время скачивания: ИГРАТЬ, карточки сборок, кнопки папки.</summary>
    private void SetDownloadingUi(bool busy)
    {
        PlayButton.IsEnabled = !busy;
        UpdateButton.IsEnabled = !busy;
        RepairButton.IsEnabled = !busy;
        RunnerLarpCard.IsEnabled = !busy;
        RunnerVodkaCard.IsEnabled = !busy;
        PickBuildFolderButton.IsEnabled = !busy;
        PickFolderButton.IsEnabled = !busy;
        OpenFolderButton.IsEnabled = !busy;
    }

    // ---------- Клик по красной пилюле: доустановка недостающего компонента ----------

    private void PillBuild_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading)
            return;
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder");
            return;
        }
        _ = StartRunnerDownloadAsync();
    }

    private void PillCoop_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        try
        {
            IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(folder, AppContext.BaseDirectory);
            bool hasAddon = applied.Any(a =>
                !string.Equals(a, StrictCoOpConfig.InstallModeFileName, StringComparison.OrdinalIgnoreCase));
            StatusText.Text = hasAddon ? T("pill.install_coop") : T("pill.no_local_files");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = F("download.failed", ex.Message);
        }
        UpdateStatusPills();
    }

    private void PillSave_Click(object sender, RoutedEventArgs e)
    {
        string profile = Path.Combine(AppContext.BaseDirectory, "profile");
        if (SaveInstaller.MarkerExists(profile))
        {
            UpdateStatusPills();
            return;
        }
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        string fallback = Path.Combine(AppContext.BaseDirectory, "assets", "saves", "jason_house");
        if (!Directory.Exists(fallback))
        {
            StatusText.Text = T("pill.no_local_files");
            return;
        }
        try
        {
            var result = new SaveInstaller().InstallFromDirectory(fallback, folder, profile);
            StatusText.Text = result.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = F("download.failed", ex.Message);
        }
        UpdateStatusPills();
    }

    // ---------- «📂» — открыть папку игры в Проводнике ----------

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Проводник недоступен — не роняем лаунчер.
        }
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

        // §3.2 п.3: автокоррекция пути — неоновый confirmation-toast вместо серого MessageBox.
        var correction = _corrector.Correct(dialog.FolderName);
        if (correction.Direction != GamePathCorrectionDirection.None && correction.CorrectedPath is not null)
        {
            string correctedPath = correction.CorrectedPath;
            ShowConfirmToast(correction.Suggestion,
                onYes: () => SetGameFolder(correctedPath),
                onNo: null);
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

    // ---------- Toast-уведомления (§2: вместо серых MessageBox) ----------

    /// <summary>
    /// Неоновая плашка-тост: стеклянная подложка + цветная полоса слева
    /// (зелёная = успех, красная = ошибка), кнопка «✕», автоскрытие через 3.5с.
    /// </summary>
    private void ShowToast(string message, bool isError)
    {
        var accent = isError
            ? (Brush)FindResource("CrimsonRed")
            : (Brush)FindResource("NeonMint");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bar = new Border { Background = accent, CornerRadius = new CornerRadius(2, 0, 0, 2) };
        Grid.SetColumn(bar, 0);
        grid.Children.Add(bar);

        var text = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 8, 12, 8),
            MaxWidth = 420,
        };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        // plate объявляется ДО close, чтобы lambda могла на него ссылаться.
        var plate = new Border
        {
            Background = (Brush)FindResource("GlassInner"),
            BorderBrush = accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 6),
            Opacity = 0,
            Child = grid,
        };

        var close = new Button
        {
            Content = "✕",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMuted"),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        close.Click += (_, _) => DismissToast(plate);
        Grid.SetColumn(close, 3);
        grid.Children.Add(close);

        ToastHost.Children.Insert(0, plate);
        plate.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            DismissToast(plate);
        };
        _toastTimer.Start();
    }

    /// <summary>Плавное исчезновение и удаление плашки из ToastHost.</summary>
    private void DismissToast(Border plate)
    {
        if (!ToastHost.Children.Contains(plate))
            return;
        var anim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        anim.Completed += (_, _) => ToastHost.Children.Remove(plate);
        plate.BeginAnimation(OpacityProperty, anim);
    }

    /// <summary>
    /// Toast с подтверждением: сообщение + кнопки «Да»/«Нет» (вместо MessageBox.Show YesNo).
    /// Не автоскрывается — ждём решение пользователя.
    /// </summary>
    private void ShowConfirmToast(string message, Action? onYes, Action? onNo)
    {
        var accent = (Brush)FindResource("NeonCyan");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bar = new Border { Background = accent, CornerRadius = new CornerRadius(2, 0, 0, 2) };
        Grid.SetColumn(bar, 0);
        grid.Children.Add(bar);

        var text = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 8, 12, 8),
            MaxWidth = 380,
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        // plate объявляется ДО кнопок, чтобы lambda могла на него ссылаться.
        var plate = new Border
        {
            Background = (Brush)FindResource("GlassInner"),
            BorderBrush = (Brush)FindResource("GlassEdge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 6),
            Opacity = 0,
            Child = grid,
        };

        var yes = new Button
        {
            Content = T("toast.yes"),
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("NeonMint"),
            Background = (Brush)FindResource("GlassOuter"),
            BorderBrush = (Brush)FindResource("NeonMint"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        yes.Click += (_, _) => { DismissToast(plate); onYes?.Invoke(); };
        Grid.SetColumn(yes, 2);
        grid.Children.Add(yes);

        var no = new Button
        {
            Content = T("toast.no"),
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextMuted"),
            Background = (Brush)FindResource("GlassOuter"),
            BorderBrush = (Brush)FindResource("GlassEdge"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5, 12, 5),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        no.Click += (_, _) => { DismissToast(plate); onNo?.Invoke(); };
        Grid.SetColumn(no, 3);
        grid.Children.Add(no);

        ToastHost.Children.Insert(0, plate);
        plate.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
}