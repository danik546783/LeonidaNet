using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

    /// <summary>История версий сборок (versions_history.json) + фоновое автообновление из GitHub API.</summary>
    private readonly VersionsHistoryStore _versions = VersionsHistoryStore.CreateDefault();
    private readonly Dictionary<string, List<VersionEntry>> _versionCatalog = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressVersionBoxSave;

    /// <summary>UDP-пробы релея: опрос раз в 2с (§2: живой статус + пинг в шапке).</summary>
    private DispatcherTimer? _relayTimer;
    private long _relayRequestId;
    private bool _relayProbeRunning;

    /// <summary>Таймер автоскрытия toast-плашки (3.5с).</summary>
    private DispatcherTimer? _toastTimer;

    /// <summary>Текущий язык интерфейса (RU по умолчанию; сохраняется в prefs.json).</summary>
    private UiLanguage _lang = UiLanguage.Ru;

    /// <summary>Каталог скинов (assets/skins.json; битый/отсутствующий файл → встроенный дефолт).</summary>
    private IReadOnlyList<SkinCatalogEntry> _skins = SkinCatalog.DefaultCatalog;

    /// <summary>Активный чип-фильтр каталога скинов ('all'/'male'/'female'/'gang'/'gov'/'vip') (§4 п.2).</summary>
    private string _skinFilter = "all";

    /// <summary>Создатель (creator.key рядом с .exe → бейдж [CREATOR] + вкладка «Эксклюзив»).</summary>
    private bool _isCreator;

    /// <summary>Лента новостей из manifest.json «news» (§4 п.3) + индекс текущей.</summary>
    private IReadOnlyList<NewsItem> _news = Array.Empty<NewsItem>();
    private int _newsIndex;

    /// <summary>Onboarding-оверлей: текущий шаг 1..3 (§4 п.4).</summary>
    private int _onboardingStep = 1;

    /// <summary>VRAM игрока в байтах (для nv-profile и авто-профиля консоли); 0 — неизвестно.</summary>
    private ulong _vramBytes;

    // Ссылки из manifest.json (§5 п.2: VIP/Telegram).
    private const string TelegramUrl = "https://t.me/nok01101";
    private const string DonateUrl = "https://www.donationalerts.com/r/djkidxd";

    public MainWindow()
    {
        // _prefs ДО InitializeComponent: Checked/Unchecked у GlowToggle срабатывают уже при загрузке XAML.
        _prefs = PrefsStore.CreateDefault();
        InitializeComponent();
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

        // Ambient Cursor Glow (§4 п.1): тумблер в настройках ⚙, состояние в prefs.json.
        GlowToggle.IsChecked = prefs.CursorGlowEnabled;
        ApplyCursorGlow();
        PreviewMouseMove += OnPreviewMouseMove; // плавно ведём неоновое пятно за курсором

        // [CREATOR] (§4 п.2): creator.key рядом с .exe → бейдж + вкладка «Эксклюзив».
        _isCreator = File.Exists(Path.Combine(AppContext.BaseDirectory, "creator.key"));
        CreatorBadge.Visibility = _isCreator ? Visibility.Visible : Visibility.Collapsed;

        // Каталог скинов (§4 п.2): assets/skins.json рядом с exe, fallback — встроенный дефолт.
        _skins = SkinCatalog.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "assets", "skins.json"));
        BuildSkinFilterChips();
        PopulateSkinBox(prefs.SkinId);

        // Лента новостей из manifest.json (§4 п.3).
        try { _news = LoadManifest()?.News ?? (IReadOnlyList<NewsItem>)Array.Empty<NewsItem>(); }
        catch (Exception) { _news = Array.Empty<NewsItem>(); }
        RenderNewsItem();

        // §3.1 п.4: показать определённую карту (DXGI → реестр → WMI Win32_VideoController — 100% фоллбэк).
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

        // VRAM-профиль и авто-профиль консоли по объёму видеопамяти (§1, §2).
        _vramBytes = _gpu?.DedicatedVideoMemory ?? 0UL;
        ApplyVramProfileButton();
        ApplyConsoleProfileUi(prefs);

        // Мягкая янтарная подсказка: ОЗУ ≤ 16 ГБ → Series S + файл подкачки (§1).
        LowRamHint.Text = T("hint.low_ram");
        LowRamHint.Visibility = SystemMemoryInfo.IsLowRam() ? Visibility.Visible : Visibility.Collapsed;

        // LarpCity и Vodka работают на ВСЕХ картах (AMD и NVIDIA): рекомендация
        // и активная карточка ставятся всегда, даже если GPU не определён.
        ApplyRunnerRecommendation(prefs);

        // Список версий сборок (Vodka/LarpCity): локальная история → комбобоксы сразу (даже офлайн),
        // затем фоновый опрос GitHub API (releases?per_page=15) + слияние с versions_history.json.
        // Menyoo Co-Op версий не имеет — только releases/latest (сетевой протокол сервера).
        LoadVersionCatalogOffline();
        _ = RefreshVersionCatalogAsync();

        // Папка игры — после рекомендации GPU: авто-детект готовой сборки LarpCity/Vodka
        // имеет приоритет над сохранённой веткой раннера (§ «уже установленная сборка»).
        if (!string.IsNullOrWhiteSpace(prefs.GameFolder))
            SetGameFolder(prefs.GameFolder!);

        ApplyLanguage();
        UpdateStatusPills();

        // Onboarding-оверлей при самом первом запуске (§4 п.4): first_run в prefs.json.
        if (prefs.FirstRun)
            ShowOnboardingStep();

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
        return new[] { ("82.24.145.109", 27019), ("82.24.145.109", 27020), ("82.24.145.109", 27021) };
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

    /// <summary>Актуальный адрес релеёв в карточке «Сервер и поддержка» — динамически из manifest.json.</summary>
    private void UpdateServerInfoText()
    {
        var endpoints = GetRelayEndpoints();
        if (endpoints.Count == 0)
        {
            ServerInfoText.Text = T("server.mode");
            return;
        }

        var hosts = endpoints.Select(e => e.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int minPort = endpoints.Min(e => e.Port);
        int maxPort = endpoints.Max(e => e.Port);
        string ports = minPort == maxPort ? minPort.ToString() : $"{minPort}–{maxPort}";
        ServerInfoText.Text = F("server.relays", $"{string.Join(", ", hosts)}:{ports}");
    }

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
        CreatorBadgeText.Text = T("badge.creator");

        // Карточка 4.
        ServerCardTitle.Text = T("card.server");
        ServerModeText.Text = T("server.mode");
        VipButton.Content = T("btn.vip");
        TelegramButton.Content = T("btn.telegram");
        TrainerLabel.Text = T("toggle.trainer");
        CrashLogButton.Content = T("btn.crash_log");
        NewsCard.ToolTip = T("card.news");

        // VRAM-профиль + профиль консоли + ОЗУ-подсказка + настройки ⚙.
        ConsoleProfileLabel.Text = T("label.console_profile");
        LowRamHint.Text = T("hint.low_ram");
        SettingsButton.ToolTip = T("settings.glow");
        GlowToggle.Content = T("settings.glow");
        ApplyVramProfileButton();

        UpdateGpuText();
        UpdateServerInfoText();
        BuildSkinFilterChips();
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

    /// <summary>
    /// Список версий сборки: локальная история (versions_history.json) → комбобоксы сразу,
    /// без сети. Выбор игрока (prefs.SelectedVersions) восстанавливается; иначе — самая свежая.
    /// </summary>
    private void LoadVersionCatalogOffline()
    {
        try
        {
            foreach (var (runnerId, entries) in _versions.Load())
                _versionCatalog[runnerId] = entries;
        }
        catch (Exception)
        {
            // Битая история — комбобоксы обновит фоновый опрос GitHub API.
        }
        PopulateVersionBox("larpcity");
        PopulateVersionBox("vodka");
    }

    /// <summary>
    /// Фоновый опрос GitHub API (releases?per_page=15) для каждого раннера: слияние со
    /// свежей локальной историей (старые ссылки не теряются), сохранение и обновление комбобоксов.
    /// </summary>
    private async Task RefreshVersionCatalogAsync()
    {
        try
        {
            LauncherManifest? manifest = LoadManifest();
            if (manifest is null)
                return;

            var history = _versionCatalog.ToDictionary(
                kv => kv.Key, kv => new List<VersionEntry>(kv.Value), StringComparer.OrdinalIgnoreCase);
            var resolver = new ReleaseResolver(_http);
            bool changed = false;

            foreach (var runner in manifest.Runners)
            {
                if (runner.Id is not ("larpcity" or "vodka") || string.IsNullOrWhiteSpace(runner.Repo))
                    continue;
                try
                {
                    var fetched = await resolver.FetchReleaseListAsync(runner.Repo, 15);
                    history.TryGetValue(runner.Id, out List<VersionEntry>? stored);
                    history[runner.Id] = VersionsHistoryStore.Merge(fetched, stored);
                    _versionCatalog[runner.Id] = history[runner.Id];
                    changed = true;
                }
                catch (DownloadException)
                {
                    // Офлайн / rate-limit — работаем по локальной истории, лаунчер не роняем.
                }
            }

            if (changed)
                _versions.Save(history);

            // Продолжение после await — не в UI-потоке: комбобоксы обновляем через Dispatcher.
            _ = Dispatcher.BeginInvoke(() =>
            {
                PopulateVersionBox("larpcity");
                PopulateVersionBox("vodka");
            });
        }
        catch (Exception)
        {
            // Список версий не должен влиять на работоспособность лаунчера.
        }
    }

    /// <summary>Комбобокс раннера ('larpcity'/'vodka') или null.</summary>
    private ComboBox? GetVersionBox(string runnerId) => runnerId switch
    {
        "larpcity" => LarpVersionBox,
        "vodka" => VodkaVersionBox,
        _ => null,
    };

    /// <summary>Заполнить комбобокс версий: свежая — с пометкой «(Latest)», выбор игрока — из prefs.</summary>
    private void PopulateVersionBox(string runnerId)
    {
        ComboBox? box = GetVersionBox(runnerId);
        if (box is null)
            return;

        _suppressVersionBoxSave = true;
        try
        {
            box.Items.Clear();
            if (!_versionCatalog.TryGetValue(runnerId, out List<VersionEntry>? entries) || entries.Count == 0)
                return;

            string? latest = VersionsHistoryStore.LatestStableTag(entries);
            foreach (VersionEntry entry in entries)
            {
                string content = string.Equals(entry.TagName, latest, StringComparison.OrdinalIgnoreCase)
                    ? $"{entry.TagName} {T("version.latest_suffix")}"
                    : entry.TagName;
                box.Items.Add(new ComboBoxItem { Content = content, Tag = entry.TagName });
            }

            var prefs = _prefs.Load();
            string? saved = prefs.SelectedVersions is not null
                            && prefs.SelectedVersions.TryGetValue(runnerId, out string? tag) ? tag : null;
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == saved)
                            ?? box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == latest)
                            ?? (box.Items.Count > 0 ? box.Items[0] : null);
        }
        finally
        {
            _suppressVersionBoxSave = false;
        }
    }

    /// <summary>Выбранная игроком версия сборки (тег или null — авто: самая свежая).</summary>
    private string? GetSelectedVersionTag(string runnerId) =>
        GetVersionBox(runnerId)?.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : null;

    private void LarpVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => OnVersionBoxSelectionChanged("larpcity");

    private void VodkaVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => OnVersionBoxSelectionChanged("vodka");

    /// <summary>
    /// Запоминание выбора версии в prefs.json: старая версия фиксируется (скачается именно она);
    /// выбор «самой свежей» сбрасывает фиксацию — автообновление продолжит ставить latest.
    /// </summary>
    private void OnVersionBoxSelectionChanged(string runnerId)
    {
        if (_suppressVersionBoxSave || _downloading)
            return;
        if (GetVersionBox(runnerId)?.SelectedItem is not ComboBoxItem { Tag: string tag })
            return;

        string? latest = _versionCatalog.TryGetValue(runnerId, out List<VersionEntry>? entries)
            ? VersionsHistoryStore.LatestStableTag(entries)
            : null;

        var prefs = _prefs.Load();
        prefs.SelectedVersions ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(tag, latest, StringComparison.OrdinalIgnoreCase))
            prefs.SelectedVersions.Remove(runnerId);   // авто — всегда самая свежая
        else
            prefs.SelectedVersions[runnerId] = tag;    // зафиксировали старую версию
        _prefs.Save(prefs);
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

    // ---------- Каталог скинов: чипы-фильтры + бейдж роли (§4 п.2) ----------

    /// <summary>Построить чипы-фильтры: Все / Мужчины / Женщины / Бандиты / Гос. служащие / VIP.</summary>
    private void BuildSkinFilterChips()
    {
        var chips = new (string Key, string KeyRu)[]
        {
            ("all", "skin.filter.all"),
            ("male", "skin.filter.male"),
            ("female", "skin.filter.female"),
            ("gang", "skin.filter.gang"),
            ("gov", "skin.filter.gov"),
            ("vip", "skin.filter.vip"),
        };

        SkinFilterPanel.Children.Clear();
        var activeFill = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0xF0, 0xFF));
        var innerFill = (Brush)FindResource("GlassInner");
        foreach (var (key, labelKey) in chips)
        {
            bool active = key == _skinFilter;
            var chip = new System.Windows.Controls.Button
            {
                Content = T(labelKey),
                Tag = key,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Foreground = (Brush)FindResource(active ? "NeonCyan" : "TextMuted"),
                Background = active ? activeFill : innerFill,
                BorderBrush = (Brush)FindResource(active ? "NeonCyan" : "GlassEdge"),
                BorderThickness = new Thickness(1),
            };
            chip.Click += SkinFilterChip_Click;
            SkinFilterPanel.Children.Add(chip);
        }
    }

    private void SkinFilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string key } || key == _skinFilter)
            return;
        _skinFilter = key;
        BuildSkinFilterChips(); // перерисовать подсветку активного чипа
        PopulateSkinBox(null);
    }

    /// <summary>Список скинов с учётом активного фильтра и роли создателя (creator.key).</summary>
    private void PopulateSkinBox(string? savedSkinId)
    {
        SkinBox.Items.Clear();

        // Фильтр «VIP» — минимальная роль vip; остальные категории бандитов тоже скрыты, если фильтр = all.
        var categoryOrder = new (SkinCategory Cat, string FilterKey)[]
        {
            (SkinCategory.Male, "male"),
            (SkinCategory.Female, "female"),
            (SkinCategory.Gang, "gang"),
            (SkinCategory.Gov, "gov"),
            (SkinCategory.Exclusive, "vip"), // эксклюзив показываем под VIP-чипом/всем — если создатель.
        };

        foreach (var (cat, filterKey) in categoryOrder)
        {
            if (_skinFilter != "all" && _skinFilter != filterKey)
                continue;

            IEnumerable<SkinCatalogEntry> skins = _skins.Where(s => s.Category == cat);
            if (_skinFilter == "all" && cat == SkinCategory.Exclusive && !_isCreator)
                continue; // «Эксклюзив» без creator.key скрыт.

            var visible = skins.Where(s => SkinCatalog.IsAvailableForRole(s, _isCreator ? SkinRoles.Creator : SkinRoles.Player)).ToList();
            if (visible.Count == 0)
                continue;

            var header = new ComboBoxItem
            {
                Content = CategoryHeader(cat),
                IsEnabled = false,
                Foreground = (Brush)FindResource("NeonCyan"),
            };
            SkinBox.Items.Add(header);
            foreach (SkinCatalogEntry skin in visible)
            {
                var item = new ComboBoxItem { Content = $"   {skin.NameFor(_lang)}", Tag = skin.Id };
                SkinBox.Items.Add(item);
            }
        }

        // Восстановить сохранённый выбор (§3.5, prefs.json); дефолт — первый доступный скин.
        foreach (var obj in SkinBox.Items)
            if (obj is ComboBoxItem { Tag: string tag } && tag == savedSkinId)
            {
                SkinBox.SelectedItem = obj;
                return;
            }
        foreach (var obj in SkinBox.Items)
            if (obj is ComboBoxItem { Tag: not null }) { SkinBox.SelectedItem = obj; break; }

        UpdateSkinPreview();
    }

    private string CategoryHeader(SkinCategory cat) => cat switch
    {
        SkinCategory.Male => T("skin.filter.male"),
        SkinCategory.Female => T("skin.filter.female"),
        SkinCategory.Gang => T("skin.filter.gang"),
        SkinCategory.Gov => T("skin.filter.gov"),
        SkinCategory.Exclusive => T("skin.tab.exclusive"),
        _ => cat.ToString(),
    };

    /// <summary>Превью выбранного скина + бейдж минимальной роли.</summary>
    private void UpdateSkinPreview()
    {
        if (SkinBox.SelectedItem is not ComboBoxItem { Tag: string skinId })
        {
            SkinPreviewText.Text = string.Empty;
            SkinRoleBadgeText.Text = string.Empty;
            return;
        }

        SkinCatalogEntry? skin = _skins.FirstOrDefault(s => s.Id == skinId);
        SkinPreviewText.Text = skin?.NameFor(_lang) ?? skinId;
        SkinRoleBadgeText.Text = skin?.MinRole ?? string.Empty;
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
        UpdateSkinPreview();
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
            // Папка игры не выбрана — скачивание само запросит папку назначения (prefs.json → BuildFolder).
            _ = StartRunnerDownloadAsync();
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
        // Папка назначения: активная папка игры, если выбрана; иначе — диалог выбора
        // (последний выбор запоминается в prefs.json → BuildFolder).
        string? folder = ResolveDownloadFolder();
        if (folder is null)
            return;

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

        // Защита от дурака (§3 п.3): перед скачиванием — свободное место на диске.
        // Меньше 10 ГБ свободных → отмена до старта + понятный Toast с нехваткой места.
        var disk = DiskSpaceChecker.Check(folder);
        if (!disk.IsEnough)
        {
            ShowToast(F("toast.disk_low",
                Path.GetPathRoot(folder) ?? folder,
                Math.Round((double)disk.MissingBytes / 1024 / 1024 / 1024, 1)), isError: true);
            return;
        }

        _downloading = true;
        _downloadCts = new CancellationTokenSource();
        SetDownloadingUi(true);
        _downloadPercent = 0;
        DownloadProgressFill.Width = 0;
        DownloadPanel.Visibility = Visibility.Visible;

        // Версия из комбобокса игрока (null — самая свежая): «Скачивание Vodka v0.7.1: 45%».
        string? selectedTag = GetSelectedVersionTag(runnerId);
        DownloadStatusText.Text = string.IsNullOrWhiteSpace(selectedTag)
            ? F("download.resolving", runnerName)
            : F("download.resolving_version", runnerName, selectedTag);

        // Паттерн asset: точное имя → glob → дефолт *.zip.
        string pattern = !string.IsNullOrWhiteSpace(runner.Asset) ? runner.Asset
            : !string.IsNullOrWhiteSpace(runner.AssetPattern) ? runner.AssetPattern
            : "*.zip";

        try
        {
            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(
                runner.Repo, pattern, _downloadCts.Token, selectedTag);

            string destination = Path.Combine(folder, asset.Name);
            var progress = new Progress<long>(bytes =>
                UpdateDownloadProgress(bytes, asset.Size, runnerName, release.TagName));
            var downloader = new BuildDownloader(_http);
            await downloader.DownloadAsync(asset, destination, null, progress, _downloadCts.Token);

            // Авто-распаковка сразу после загрузки .zip: «Распаковка архива…» →
            // ExtractToDirectory(с перезаписью) в папку назначения → zip удаляется.
            DownloadStatusText.Text = T("download.extracting");
            DownloadProgressFill.Width = DownloadProgressBar.ActualWidth; // полоса на 100%
            await Task.Run(() =>
            {
                _downloadCts!.Token.ThrowIfCancellationRequested();
                ZipFile.ExtractToDirectory(destination, folder, overwriteFiles: true);
            }, _downloadCts.Token);
            File.Delete(destination);

            // Привязка распакованной папки как активной сборки + открытие в Проводнике + зелёный Toast.
            SetGameFolder(folder);
            DownloadPanel.Visibility = Visibility.Collapsed;
            UpdateStatusPills();
            StatusText.Text = F("download.done", runnerName, release.TagName);
            OpenFolderInExplorer(folder);
            ShowToast(F("toast.install_ok", runnerName, release.TagName), isError: false);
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
        // Папка может быть не выбрана — StartRunnerDownloadAsync откроет диалог выбора папки назначения.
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
        OpenFolderInExplorer(folder);
    }

    /// <summary>Открыть папку в Проводнике Windows (после установки сборки / кнопка «📂»).</summary>
    private static void OpenFolderInExplorer(string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Проводник недоступен — не роняем лаунчер.
        }
    }

    /// <summary>
    /// Папка назначения сборки: активная папка игры, если выбрана; иначе — диалог выбора папки.
    /// Последний выбранный путь запоминается в prefs.json → BuildFolder и становится
    /// стартовым каталогом следующего диалога. Отмена диалога → null (скачивание не стартует).
    /// </summary>
    private string? ResolveDownloadFolder()
    {
        string current = GameFolderBox.Text;
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            return current;

        var prefs = _prefs.Load();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = T("dialog.pick_download_folder"),
            InitialDirectory = Directory.Exists(prefs.BuildFolder) ? prefs.BuildFolder : null,
        };
        if (dialog.ShowDialog(this) != true)
        {
            StatusText.Text = T("status.need_folder");
            return null;
        }

        prefs.BuildFolder = dialog.FolderName; // запоминаем папку назначения между запусками
        _prefs.Save(prefs);
        return dialog.FolderName;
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
        // Прямой запуск без чужих лаунчеров (§2): паттерн bin\launch.ps1 / larp.rs —
        //   larp.exe|vodka.exe run "<папка>\game_scarlett_master.exe" --execute --console series-s|x -- -skipToIIS
        // Профиль Series S/X берётся из prefs (переключатель в карточке) или авто по VRAM.
        bool vodka = RunnerVodkaCard.IsChecked == true;
        string runnerName = vodka ? "Vodka" : "LarpCity";

        // Runner-exe (larp.exe / vodka.exe) в папке игры или в родительской папке сборки.
        string? runnerExe = DirectLaunchSpec.FindRunnerExe(folder)
            is string rp && rp.EndsWith(vodka ? DirectLaunchSpec.VodkaExeName : DirectLaunchSpec.LarpExeName, StringComparison.OrdinalIgnoreCase)
                ? DirectLaunchSpec.FindRunnerExe(folder)
                : DirectLaunchSpec.FindRunnerExe(Directory.GetParent(folder.TrimEnd('\\'))?.FullName ?? string.Empty);

        var prefs = _prefs.Load();
        var profile = DirectLaunchSpec.ResolveProfile(prefs.ConsoleProfile, _vramBytes);
        var spec = new DirectLaunchSpec(profile);

        // 1) Прямой запуск через runner-exe с аргументами --console.
        if (runnerExe is not null && File.Exists(Path.Combine(folder, DirectLaunchSpec.GameExeName)))
        {
            var psi = new ProcessStartInfo(runnerExe)
            {
                WorkingDirectory = Path.GetDirectoryName(runnerExe) ?? folder,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in spec.BuildArguments(runnerExe, folder))
                psi.ArgumentList.Add(arg);
            Process.Start(psi);
            StatusText.Text = F("status.launched", runnerName, runnerExe);
            return;
        }

        // 2) Fallback — базовый exe игры (game_scarlett_master.exe) с теми же аргументами
        //    (без 'run <exe>' — это синтаксис larp.exe; игре передаются --execute --console ...).
        string gameExe = Path.Combine(folder, DirectLaunchSpec.GameExeName);
        if (File.Exists(gameExe))
        {
            var psi = new ProcessStartInfo(gameExe) { WorkingDirectory = folder, UseShellExecute = true };
            foreach (string arg in spec.BuildArguments(gameExe, folder).Skip(2))
                psi.ArgumentList.Add(arg);
            Process.Start(psi);
            StatusText.Text = F("status.launched", runnerName, gameExe);
            return;
        }

        StatusText.Text = T("status.game_not_found");
    }

    // ---------- VRAM-профиль NVIDIA: одна кнопка «nv-profile --mb <N>» (§1) ----------

    /// <summary>Текст кнопки VRAM-профиля: рассчитанное число МБ для карты игрока.</summary>
    private void ApplyVramProfileButton()
    {
        int poolMb = NvProfileAdvisor.RecommendedPoolMb(_vramBytes);
        VramProfileButtonText.Text = F("btn.vram_profile", poolMb);
        VramProfileButton.ToolTip = F("tooltip.vram_profile", poolMb);
    }

    /// <summary>
    /// Кнопка «Применить VRAM-профиль»: тихий запуск 'larp.exe nv-profile --mb N'
    /// с запросом прав администратора (UAC) + Toast об успехе.
    /// </summary>
    private void VramProfileButton_Click(object sender, RoutedEventArgs e)
    {
        int poolMb = NvProfileAdvisor.RecommendedPoolMb(_vramBytes);

        string? larpExe = FindLarpExe();
        if (larpExe is null)
        {
            ShowToast(T("toast.nvprofile_no_larp"), isError: true);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(larpExe, $"nv-profile --mb {poolMb}")
            {
                WorkingDirectory = Path.GetDirectoryName(larpExe),
                UseShellExecute = true,      // Verb=runas → запрос UAC.
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(20_000);
            ShowToast(F("toast.nvprofile_ok", poolMb), isError: false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Пользователь отклонил UAC-запрос.
            ShowToast(T("toast.nvprofile_cancelled"), isError: true);
        }
        catch (Exception ex)
        {
            ShowToast(F("toast.nvprofile_failed", ex.Message), isError: true);
        }
    }

    /// <summary>larp.exe в папке игры/родительской папке сборки (только LarpExeName).</summary>
    private string? FindLarpExe()
    {
        string? folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return null;

        foreach (string baseDir in new[]
        {
            folder,
            Directory.GetParent(folder.TrimEnd('\\'))?.FullName ?? string.Empty,
        })
        {
            foreach (string candidate in new[]
            {
                Path.Combine(baseDir, @"bin", DirectLaunchSpec.LarpExeName),
                Path.Combine(baseDir, DirectLaunchSpec.LarpExeName),
            })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    // ---------- Профиль консоли Series S | Series X (§2) ----------

    private void ConsoleProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag })
            return;
        var prefs = _prefs.Load();
        if (string.Equals(prefs.ConsoleProfile, tag, StringComparison.OrdinalIgnoreCase))
            return;
        prefs.ConsoleProfile = tag;
        _prefs.Save(prefs);
        ApplyConsoleProfileUi(prefs);
        StatusText.Text = F("status.console_selected", tag == "series-x" ? "Series X" : "Series S");
    }

    /// <summary>Подсветить активный сегмент переключателя Series S/X (prefs или авто по VRAM).</summary>
    private void ApplyConsoleProfileUi(LauncherPrefs prefs)
    {
        bool isS = DirectLaunchSpec.ResolveProfile(prefs.ConsoleProfile, _vramBytes) == ConsoleProfile.SeriesS;
        ConsoleSButton.Foreground = (Brush)FindResource(isS ? "NeonCyan" : "TextMuted");
        ConsoleXButton.Foreground = (Brush)FindResource(isS ? "TextMuted" : "NeonCyan");
    }

    // ---------- Ambient Cursor Glow (§4 п.1) + настройки ⚙ ----------

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        // Toggle попапа настроек ⚙ (тумблер Ambient Cursor Glow).
        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
    }

    private void GlowToggle_Changed(object sender, RoutedEventArgs e)
    {
        // XAML-инициализация: Checked/Unchecked срабатывают до инициализации _prefs в OnLoaded —
        // guard: во время загрузки окна только применяем видимость, prefs не трогаем.
        bool enabled = GlowToggle.IsChecked == true;
        if (_prefs is null)
        {
            ApplyCursorGlow();
            return;
        }
        var prefs = _prefs.Load();
        prefs.CursorGlowEnabled = enabled;
        _prefs.Save(prefs);
        ApplyCursorGlow();
    }

    private void ApplyCursorGlow()
    {
        CursorGlow.Visibility = GlowToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Неоновое пятно следует за курсором мгновенно: TranslateTransform обновляется напрямую
    /// (аппаратный рендер на видеокарте — без CPU BlurEffect и без анимационных задержек).
    /// </summary>
    private void OnPreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (CursorGlow.Visibility != Visibility.Visible)
            return;
        var pos = e.GetPosition(GlowLayer);
        CursorGlowTransform.X = pos.X - 250; // эллипс 500×500 — центрируем по курсору
        CursorGlowTransform.Y = pos.Y - 250;
    }

    // ---------- Мини-лента новостей (§4 п.3) ----------

    private void RenderNewsItem()
    {
        if (_news.Count == 0)
        {
            NewsCard.Visibility = Visibility.Collapsed;
            return;
        }
        NewsCard.Visibility = Visibility.Visible;
        NewsItem item = _news[Math.Min(_newsIndex, _news.Count - 1)];
        NewsTitleText.Text = _lang == UiLanguage.En && !string.IsNullOrWhiteSpace(item.TitleEn) ? item.TitleEn : item.TitleRu;
        NewsDateText.Text = item.Date;
    }

    private void NewsPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_news.Count == 0) return;
        _newsIndex = (_newsIndex - 1 + _news.Count) % _news.Count;
        RenderNewsItem();
    }

    private void NewsNext_Click(object sender, RoutedEventArgs e)
    {
        if (_news.Count == 0) return;
        _newsIndex = (_newsIndex + 1) % _news.Count;
        RenderNewsItem();
    }

    private void NewsClose_Click(object sender, RoutedEventArgs e) => NewsCard.Visibility = Visibility.Collapsed;

    private void NewsItem_Click(object sender, RoutedEventArgs e)
    {
        if (_news.Count == 0) return;
        NewsItem item = _news[Math.Min(_newsIndex, _news.Count - 1)];
        if (!string.IsNullOrWhiteSpace(item.Url))
            OpenUrl(item.Url);
    }

    // ---------- Onboarding Overlay (§4 п.4): 3 шага при самом первом запуске ----------

    private void ShowOnboardingStep()
    {
        OnboardingStepText.Text = F("onboarding.step", _onboardingStep);
        OnboardingTitleText.Text = T($"onboarding.{_onboardingStep}.title");
        OnboardingBodyText.Text = T($"onboarding.{_onboardingStep}.body");
        OnboardingNextButton.Content = _onboardingStep >= 3 ? T("onboarding.start") : T("onboarding.next");
        OnboardingSkipButton.Content = T("onboarding.skip");
        OnboardingOverlay.Visibility = Visibility.Visible;
    }

    private void OnboardingNext_Click(object sender, RoutedEventArgs e)
    {
        if (_onboardingStep >= 3)
        {
            FinishOnboarding();
            return;
        }
        _onboardingStep++;
        ShowOnboardingStep();
    }

    private void OnboardingSkip_Click(object sender, RoutedEventArgs e) => FinishOnboarding();

    /// <summary>Закрыть обучение и больше никогда не показывать (first_run=false в prefs.json).</summary>
    private void FinishOnboarding()
    {
        var prefs = _prefs.Load();
        prefs.FirstRun = false;
        _prefs.Save(prefs);
        OnboardingOverlay.Visibility = Visibility.Collapsed;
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