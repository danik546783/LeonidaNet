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
using System.Windows.Media.Imaging;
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
using LeonidaNet.Core.Updating;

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

    /// <summary>Активное скачивание сборки: отмена + защита от повторного запуска.</summary>
    private CancellationTokenSource? _downloadCts;
    private bool _downloading;
    private double _downloadPercent;

    /// <summary>Текущая фаза сессии загрузки (текст слева от «NN% · X / Y МБ» в единой панели).</summary>
    private string? _downloadPhaseText;

    /// <summary>
    /// Пайплайн «▶ ИГРАТЬ В 1 КЛИК» сам управляет последовательностью: во время докачки сборки
    /// внутри клика тумблер «Запустить после установки» не должен запускать игру отдельно.
    /// </summary>
    private bool _oneClickSuppressAutoLaunch;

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

    /// <summary>
    /// Подробный краш-лог («Скопировать краш-лог», §3.7 п.4): точный код возврата последнего
    /// vodka.exe, хвост вывода процесса (stdout/stderr, до 200 строк) и текст последней ошибки Toast.
    /// </summary>
    private int? _lastRunnerExitCode;
    private readonly List<string> _runnerOutputTail = new();
    private readonly object _runnerOutputLock = new();
    private const int RunnerOutputTailLines = 200;
    private string? _lastToastError;

    /// <summary>Текущий язык интерфейса (RU по умолчанию; сохраняется в prefs.json).</summary>
    private UiLanguage _lang = UiLanguage.Ru;

    /// <summary>Режим интерфейса: «Новичок» (по умолчанию) или «Эксперт» — переключатель в шапке,
    /// выбор хранится в prefs.json → SkillLevel ('beginner' / 'expert').</summary>
    private bool _beginnerMode = true;

    /// <summary>Каталог скинов (assets/skins.json; битый/отсутствующий файл → встроенный дефолт).</summary>
    private IReadOnlyList<SkinCatalogEntry> _skins = SkinCatalog.DefaultCatalog;

    /// <summary>Выбранный скин (Id); null → первый доступный роли (§3.5, prefs.json).</summary>
    private string? _selectedSkinId;

    /// <summary>Состояние фильтров галереи скинов (§3): Каста/Пол/Теги + поисковый запрос.</summary>
    private string _galleryCategory = "all";
    private string _galleryGender = "all";
    private string? _galleryTag;
    private string _galleryQuery = string.Empty;

    /// <summary>Создатель (creator.key рядом с .exe → бейдж [CREATOR] + вкладка «Эксклюзив»).</summary>
    private bool _isCreator;

    /// <summary>Лента новостей из manifest.json «news» (§4 п.3) + индекс текущей.</summary>
    private IReadOnlyList<NewsItem> _news = Array.Empty<NewsItem>();
    private int _newsIndex;

    /// <summary>Авто-ротация тикера новостей: один пункт раз в 6с (§1, полоса 28px над Action Dock).</summary>
    private DispatcherTimer? _newsTimer;

    /// <summary>Живое состояние сервера для неоновой плашки «● ОНЛАЙН · Игроки · Пинг» (§1).</summary>
    private bool _serverOnline;
    private long? _lastPingMs;

    /// <summary>HTTP /status VPS (27026): живой счётчик игроков X/25 (обновляется в ProbRelaysAsync).</summary>
    private readonly VpsApiClient _vpsApi;
    private int _onlinePlayers;
    private int _maxPlayers = 25;
    private bool _statusFresh; // false → бейдж показывает «—/25» (VPS спит/нет сети).

    /// <summary>Число игроков из PONG релея («&lt;online&gt;/&lt;max&gt;»); null — старый релей не отдаёт.</summary>
    private int? _relayPlayers;
    private int? _relayMaxPlayers;

    /// <summary>Канонический HWID (32 нижних hex): в буфер по клику на бейдж + в addon.ini + POST /profile.</summary>
    private string _canonicalHwid = string.Empty;

    /// <summary>VRAM игрока в байтах (для vodka.exe nvprofile и авто-профиля консоли); 0 — неизвестно.</summary>
    private ulong _vramBytes;

    // Ссылки из manifest.json (§5 п.2: VIP/Telegram).
    private const string TelegramUrl = "https://t.me/nok01101";
    private const string DonateUrl = "https://www.donationalerts.com/r/djkidxd";

    public MainWindow()
    {
        // _prefs ДО InitializeComponent: Checked/Unchecked у RunAfterInstallToggle срабатывают уже при загрузке XAML.
        _prefs = PrefsStore.CreateDefault();
        InitializeComponent();
        _dev = DevModeConfig.LoadFromFile(AppContext.BaseDirectory);
        _vpsApi = new VpsApiClient(_http);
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

        // §3.7 п.2: HWID-бейдж (MachineGuid через реестр, fallback — machine-hash);
        // клик копирует канонический HWID (32 нижних hex) — ту же форму ждут KV сервера.
        // ADMIN_BUILD: prefs «HWID: 00000000» (ZeroHwid) подменяет HWID на 32 нуля —
        // в бейдж, addon.ini и пакет авторизации; на сервере нулевой HWID зарезервирован
        // строго за creator (leonida-core server.lua ZERO_HWID), иначе кик.
        string hwid = PlayerIdentity.GetHwid(new WinRegistryStore());
#if ADMIN_BUILD
        if (_prefs.Load().ZeroHwid)
            hwid = PlayerIdentity.ZeroHwidValue;
#endif
        HwidBadge.Text = PlayerIdentity.FormatShort(hwid);
        _canonicalHwid = PlayerIdentity.Canonicalize(hwid);

        // prefs: язык, ник (§3.7, AGENTS.md п.4) + папка игры (позже — после GPU-рекомендации).
        var prefs = _prefs.Load();
        _lang = UiText.Parse(prefs.Language);
        // «Новичок | Эксперт»: по умолчанию — «Новичок»; выбор хранится в prefs.json → SkillLevel.
        _beginnerMode = !string.Equals(prefs.SkillLevel, "expert", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(prefs.Nickname))
            NicknameBox.Text = prefs.Nickname;

        // Тумблер «Запустить после установки» (по умолчанию ВЫКЛ): состояние из prefs.json.
        RunAfterInstallToggle.IsChecked = prefs.RunAfterInstall;

        // Тумблер «Автообновление сборки и мода» (по умолчанию ВКЛ): состояние из prefs.json.
        // Сам лаунчер (self-update) обновляется всегда, независимо от этого тумблера.
        AutoUpdateToggle.IsChecked = prefs.AutoUpdateEnabled;

        // [CREATOR] (§4 п.2): creator.key рядом с .exe → бейдж + вкладка «Эксклюзив».
        _isCreator = File.Exists(Path.Combine(AppContext.BaseDirectory, "creator.key"));
        CreatorBadge.Visibility = _isCreator ? Visibility.Visible : Visibility.Collapsed;

        // Каталог скинов (§4 п.2): assets/skins.json из App.AssetRoot (развёрнут из встроенного
        // ресурса exe), fallback — встроенный дефолт SkinCatalog.
        _skins = SkinCatalog.LoadFromFile(Path.Combine(App.AssetRoot, "assets", "skins.json"));
        SelectSkin(prefs.SkinId, persist: false);

        // Лента новостей из manifest.json (§4 п.3) + тикер-полоса 28px над Action Dock (§1).
        try { _news = LoadManifest()?.News ?? (IReadOnlyList<NewsItem>)Array.Empty<NewsItem>(); }
        catch (Exception) { _news = Array.Empty<NewsItem>(); }
        RenderNewsItem();
        if (_news.Count > 1)
        {
            _newsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _newsTimer.Tick += (_, _) => { _newsIndex = (_newsIndex + 1) % _news.Count; RenderNewsItem(); };
            _newsTimer.Start();
        }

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

        // Vodka работает на ВСЕХ картах (AMD и NVIDIA) — GPU-подпись без рекомендаций.
        UpdateGpuText();

        // Список версий сборок (Vodka): локальная история → комбобокс сразу (даже офлайн),
        // затем фоновый опрос GitHub API (releases?per_page=30) + слияние с versions_history.json.
        // Menyoo Co-Op версий не имеет — только releases/latest (сетевой протокол сервера).
        LoadVersionCatalogOffline();
        _ = RefreshVersionCatalogAsync();

        // Папка игры — авто-детект готовой сборки Vodka (§ «уже установленная сборка»).
        if (!string.IsNullOrWhiteSpace(prefs.GameFolder))
            SetGameFolder(prefs.GameFolder!);

        ApplyLanguage();
        UpdateStatusPills();

        // Живой статус сервера: UDP-пробы релея раз в 2с (§2, AGENTS.md §Relay Protocol —
        // read-only статус-пакеты; dev.txt → 127.0.0.1, иначе релеи из manifest.json).
        StartRelayPolling();
#if ADMIN_BUILD
        // Админ-панель: кнопка и оверлей активируются ТОЛЬКО в приватной ADMIN_BUILD-сборке
        // (см. MainWindow.Admin.cs) и только при наличии creator.key (_isCreator).
        InitAdminPanel();
#endif
        Closed += (_, _) => { _relayTimer?.Stop(); _newsTimer?.Stop(); };

        // Тихое автообновление при запуске (self-update лаунчера — всегда; сборка/аддон/мод —
        // при включённом тумблере). Никогда не блокирует запуск игры: все сбои — в строку статуса.
        _ = RunAutoUpdateAsync();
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
                RelayProbe.ProbeAsync(ep.Host, ep.Port, id)));

            // Живой статус сервера (§ UX 2026-12) показывает ТОЛЬКО яркая плашка «● ОНЛАЙН · Игроки · Пинг»
            // в верху карточки «СБОРКА» (UpdateOnlineBadge) — она вынесена в самый видимый центр экрана.
            var online = results.Where(r => r.Online).ToList();
            if (online.Count > 0)
            {
                _serverOnline = true;
                _lastPingMs = online.Min(r => r.RoundtripMs);
                // Новый релей может дописывать в PONG «<online>/<max>» — берём первое число.
                _relayPlayers = online.Select(r => r.Players).FirstOrDefault(p => p is not null);
                _relayMaxPlayers = online.Select(r => r.MaxPlayers).FirstOrDefault(p => p is not null);
            }
            else
            {
                _serverOnline = false;
                _lastPingMs = null;
                _relayPlayers = null;
                _relayMaxPlayers = null;
            }

            // Живой счётчик игроков: HTTP GET /status VPS (relay_monitor на 27026).
            // Хост — из манифеста; порт фиксирован (AGENTS: HTTP_PORT=27026).
            var host = endpoints[0].Host;
            var status = await _vpsApi.FetchStatusAsync(host, 27026);
            if (status is not null)
            {
                _onlinePlayers = Math.Max(0, status.Online);
                if (status.MaxPlayers > 0)
                    _maxPlayers = status.MaxPlayers;
                _statusFresh = true;
            }
            else
            {
                _statusFresh = false; // VPS недоступен — бейдж оставит «—/25».
            }

            UpdateOnlineBadge(); // неоновая плашка «● ОНЛАЙН · Игроки · Пинг» (§1)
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

    /// <summary>Яркая плашка «● ОНЛАЙН · Игроки · Пинг» (§ UX 2026-12, верх карточки «СБОРКА»):
    /// cyan-фон/mint-текст при живом реле, crimson — оффлайн.</summary>
    private void UpdateOnlineBadge()
    {
        bool online = _serverOnline;
        OnlineBadgeText.Text = T(online ? "badge.online" : "badge.offline");
        OnlineBadgeText.Foreground = (Brush)FindResource(online ? "NeonMint" : "CrimsonRed");
        OnlineBadge.BorderBrush = (Brush)FindResource(online ? "NeonCyan" : "CrimsonRed");
        // Фон плашки следует за состоянием: cyan-оттенок при онлайне, crimson-оттенок при оффлайне.
        OnlineBadge.Background = (Brush)FindResource(online ? "OnlineBadgeOnBg" : "OnlineBadgeOffBg");
        // Игроки: приоритет — живой HTTP /status VPS (27026); затем число из PONG релея
        // («<online>/<max>», новый протокол); «—/25» — если ни источник не отдал счётчик.
        OnlinePlayersText.Text = _statusFresh
            ? F("badge.players", $"{_onlinePlayers}/{_maxPlayers}")
            : _relayPlayers is int relayPlayers
                ? F("badge.players", $"{relayPlayers}/{_relayMaxPlayers ?? _maxPlayers}")
                : F("badge.players", $"—/{_maxPlayers}");
        OnlinePingText.Text = _lastPingMs is long ms
            ? F("badge.ping", ms)
            : F("badge.ping", "—");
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

        // «Новичок | Эксперт»: активный сегмент + видимость технических элементов + кнопка-шпаргалка.
        ApplySkillModeUi();
        CantLaunchButton.Content = T("btn.cant_launch");

        SubtitleText.Text = T("app.subtitle");

        // Карточка 1.
        GameFolderTitle.Text = T("card.game_folder");
        PickFolderButton.Content = T("btn.browse");
        GameFolderHint.Text = T("hint.game_folder");
        NoGtaFilesLink.Text = T("link.no_gta_files");
        NoGtaFilesLink.ToolTip = T("tooltip.no_gta_files");
        PillGameText.Text = T("pill.game");
        PillBuildText.Text = T("pill.build");
        PillCoopText.Text = T("pill.coop");
        // «Новичок» — понятная пилюля «Пропуск тюрьмы»; «Эксперт» — привычный «Чистый сейв».
        PillSaveText.Text = T(_beginnerMode ? "pill.save.beginner" : "pill.save");

        // Карточка 2 («Новичок» — простые подписи; «Эксперт» — технические названия).
        RunnerCardTitle.Text = T("card.runner");
        RunnerSubtitleText.Text = T(_beginnerMode ? "card.runner.subtitle.beginner" : "card.runner.subtitle");
        CleanSaveToggle.Content = T(_beginnerMode ? "toggle.clean_save.beginner" : "toggle.clean_save");
        CleanSaveToggle.ToolTip = T("tooltip.clean_save");
        PickBuildFolderText.Text = T("btn.pick_build_folder");

        // Action dock + статус.
        PlayButton.Content = T("btn.play.oneclick");
        PlayButtonCaption.Text = T("caption.play.oneclick");
        UpdateUpdateButton();
        RepairButton.Content = T("btn.repair");
        UninstallButton.Content = T("btn.uninstall");
        UninstallButton.ToolTip = T("tooltip.uninstall");
        CancelDownloadButton.Content = T("btn.cancel_download");
        // Подсказка про VPN под полосой прогресса загрузки (видна во время скачивания).
        DownloadVpnHintText.Text = T("hint.download_vpn");

        // Тултипы кликабельных пилюль и кнопки папки.
        OpenFolderButton.ToolTip = T("tooltip.open_folder");
        PillBuildBorder.ToolTip = T("tooltip.pill_build");
        PillCoopBorder.ToolTip = T("tooltip.pill_coop");
        PillSaveBorder.ToolTip = T("tooltip.pill_save");

        // Карточка 3.
        ProfileCardTitle.Text = T("card.profile");
        NicknameLabel.Text = T("label.nickname");
        CharacterButton.Content = T("btn.character");
        CreatorBadgeText.Text = T("badge.creator");

        // Карточка 4.
        ServerCardTitle.Text = T("card.server");
        ServerModeText.Text = T(_beginnerMode ? "server.mode.beginner" : "server.mode");
        VipButton.Content = T("btn.vip");
        TelegramButton.Content = T("btn.telegram");
        TrainerLabel.Text = T(_beginnerMode ? "toggle.singleplayer" : "toggle.trainer");
        CrashLogButton.Content = T("btn.crash_log");
        NewsCard.ToolTip = T("card.news");

        // Галерея скинов (§3): строки оверлея + перерисовка при открытом окне.
        GalleryTitleText.Text = T("gallery.title");
        GallerySearchHint.Text = T("gallery.search");
        GalleryEmptyText.Text = T("gallery.empty");
        if (SkinGalleryOverlay.Visibility == Visibility.Visible)
        {
            BuildGallerySidebar();
            BuildGalleryCards();
        }

        // Яркая плашка «● ОНЛАЙН · Игроки · Пинг» в верху карточки «СБОРКА» (§ UX 2026-12).
        UpdateOnlineBadge();

        // VRAM-профиль + профиль консоли + ОЗУ-подсказка + тумблер запуска после установки.
        ConsoleProfileLabel.Text = T("label.console_profile");
        LowRamHint.Text = T("hint.low_ram");
        RunAfterInstallToggle.Content = T("toggle.run_after_install");
        RunAfterInstallToggle.ToolTip = T("tooltip.run_after_install");
        AutoUpdateToggle.Content = T("toggle.auto_update");
        AutoUpdateToggle.ToolTip = T("tooltip.auto_update");
        ApplyVramProfileButton();

        UpdateGpuText();
        UpdateServerInfoText();
#if ADMIN_BUILD
        ApplyAdminLanguage();
#endif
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
        PopulateVersionBox("vodka");
    }

    /// <summary>
    /// Фоновый опрос GitHub API (releases?per_page=30) для сборок Vodka: слияние со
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
                if (!string.Equals(runner.Id, "vodka", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(runner.Repo))
                    continue;
                try
                {
                    var fetched = await resolver.FetchReleaseListAsync(runner.Repo, 30);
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
            _ = Dispatcher.BeginInvoke(() => PopulateVersionBox("vodka"));
        }
        catch (Exception)
        {
            // Список версий не должен влиять на работоспособность лаунчера.
        }
    }

    /// <summary>Комбобокс версий сборки Vodka или null для неизвестного раннера.</summary>
    private ComboBox? GetVersionBox(string runnerId) => runnerId switch
    {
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

    // ---------- Каталог скинов: чипы-фильтры + бейдж роли (§4 п.2) ----------

    // ---------- Галерея скинов (§3): сайдбар-фильтры + карточная сетка + поиск ----------

    /// <summary>Выбрать скин по Id (§3.5): не найден/недоступен → первый доступный роли; persist → prefs.json.</summary>
    private void SelectSkin(string? skinId, bool persist)
    {
        string role = _isCreator ? SkinRoles.Creator : SkinRoles.Player;
        SkinCatalogEntry? entry = skinId is not null
            ? _skins.FirstOrDefault(s => s.Id == skinId && SkinCatalog.IsAvailableForRole(s, role))
            : null;
        entry ??= _skins.FirstOrDefault(s => SkinCatalog.IsAvailableForRole(s, role))
                  ?? _skins.FirstOrDefault();

        _selectedSkinId = entry?.Id;
        if (persist && entry is not null)
        {
            var prefs = _prefs.Load();
            prefs.SkinId = entry.Id;
            _prefs.Save(prefs);
        }
        UpdateSkinPreview();
    }

    /// <summary>Кнопка «🎭 Настроить персонажа» — открыть галерею скинов (§3).</summary>
    private void CharacterButton_Click(object sender, RoutedEventArgs e)
    {
        BuildGallerySidebar();
        BuildGalleryCards();
        SkinGalleryOverlay.Visibility = Visibility.Visible;
    }

    private void GalleryCloseButton_Click(object sender, RoutedEventArgs e)
        => SkinGalleryOverlay.Visibility = Visibility.Collapsed;

    private void GallerySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _galleryQuery = GallerySearchBox.Text.Trim();
        GallerySearchHint.Visibility = string.IsNullOrEmpty(_galleryQuery) ? Visibility.Visible : Visibility.Collapsed;
        BuildGalleryCards();
    }

    /// <summary>Чип-фильтр сайдбара галереи: активный — cyan-подсветка.</summary>
    private System.Windows.Controls.Button MakeGalleryChip(string label, string tag, bool active)
    {
        var chip = new System.Windows.Controls.Button
        {
            Content = label,
            Tag = tag,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 6, 6),
            Foreground = (Brush)FindResource(active ? "NeonCyan" : "TextMuted"),
            Background = active
                ? new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0xF0, 0xFF))
                : (Brush)FindResource("GlassInner"),
            BorderBrush = (Brush)FindResource(active ? "NeonCyan" : "GlassEdge"),
            BorderThickness = new Thickness(1),
        };
        chip.Click += GalleryChip_Click;
        return chip;
    }

    private void GalleryChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag })
            return;

        // Секция определяется префиксом тега: cast:/gender:/tag:
        if (tag.StartsWith("cast:", StringComparison.Ordinal)) _galleryCategory = tag[5..];
        else if (tag.StartsWith("gender:", StringComparison.Ordinal)) _galleryGender = tag[7..];
        else if (tag.StartsWith("tag:", StringComparison.Ordinal)) _galleryTag = tag[4..] == "all" ? null : tag[4..];
        BuildGallerySidebar(); // перерисовать подсветку активного чипа
        BuildGalleryCards();
    }

    /// <summary>Сайдбар галереи: секции «Каста», «Пол», «Теги» (теги — топ из каталога).</summary>
    private void BuildGallerySidebar()
    {
        GallerySidebar.Children.Clear();

        void Section(string titleKey) => GallerySidebar.Children.Add(new TextBlock
        {
            Text = T(titleKey),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("NeonCyan"),
            Margin = new Thickness(2, 10, 2, 6),
        });

        // «Каста» — тир минимальной роли скина (player/vip/moder/admin/creator).
        Section("gallery.section.caste");
        var castePanel = new WrapPanel();
        foreach (var (key, labelKey) in new (string, string)[]
        {
            ("all", "skin.filter.all"), ("creator", "skin.caste.creator"), ("admin", "skin.caste.admin"),
            ("moder", "skin.caste.moder"), ("vip", "skin.caste.vip"), ("player", "skin.caste.player"),
        })
            castePanel.Children.Add(MakeGalleryChip(T(labelKey), $"cast:{key}", _galleryCategory == key));
        GallerySidebar.Children.Add(castePanel);

        Section("gallery.section.gender");
        var genderPanel = new WrapPanel();
        foreach (var (key, labelKey) in new (string, string)[]
        {
            ("all", "skin.filter.all"), ("male", "skin.filter.male"), ("female", "skin.filter.female"),
        })
            genderPanel.Children.Add(MakeGalleryChip(T(labelKey), $"gender:{key}", _galleryGender == key));
        GallerySidebar.Children.Add(genderPanel);

        Section("gallery.section.tags");
        var tagPanel = new WrapPanel();
        tagPanel.Children.Add(MakeGalleryChip(T("skin.filter.all"), "tag:all", _galleryTag is null));
        foreach (string tag in TopTags(14))
            tagPanel.Children.Add(MakeGalleryChip(TagText(tag), $"tag:{tag}",
                string.Equals(_galleryTag, tag, StringComparison.OrdinalIgnoreCase)));
        GallerySidebar.Children.Add(tagPanel);
    }

    /// <summary>Самые частые теги каталога (секция «Теги» сайдбара); сервисные/английские теги отфильтрованы (§3).</summary>
    private IEnumerable<string> TopTags(int limit) => _skins
        .SelectMany(s => s.Tags)
        .Where(IsDisplayTag)
        .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count())
        .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.Key)
        .Take(limit);

    /// <summary>Скины, подходящие под текущие фильтры галереи и роль (creator.key → полный каталог).</summary>
    private IEnumerable<SkinCatalogEntry> FilteredSkins()
    {
        string role = _isCreator ? SkinRoles.Creator : SkinRoles.Player;
        return _skins.Where(s =>
        {
            // «Эксклюзив» без creator.key скрыт из общего вида (§3.5, правило старого списка).
            if (_galleryCategory == "all" && s.Category == SkinCategory.Exclusive && !_isCreator)
                return false;

            // «Каста» фильтрует по тиру минимальной роли (player/vip/moder/admin/creator).
            if (_galleryCategory != "all" &&
                !string.Equals(s.MinRole, _galleryCategory, StringComparison.OrdinalIgnoreCase))
                return false;

            if (_galleryGender != "all" &&
                !string.Equals(s.Gender, _galleryGender, StringComparison.OrdinalIgnoreCase))
                return false;

            if (_galleryTag is not null &&
                !s.Tags.Any(t => string.Equals(t, _galleryTag, StringComparison.OrdinalIgnoreCase)))
                return false;

            if (_galleryQuery.Length > 0)
            {
                bool hit = s.NameFor(_lang).Contains(_galleryQuery, StringComparison.OrdinalIgnoreCase)
                    || s.Tags.Any(t => t.Contains(_galleryQuery, StringComparison.OrdinalIgnoreCase))
                    || s.Id == _galleryQuery;
                if (!hit)
                    return false;
            }

            return SkinCatalog.IsAvailableForRole(s, role);
        });
    }

    /// <summary>Карточная сетка галереи (~176×244): портрет + имя + бейдж роли + теги; клик — выбрать скин.</summary>
    private void BuildGalleryCards()
    {
        GalleryCards.Children.Clear();
        var matches = FilteredSkins().ToList();
        GalleryFoundText.Text = F("gallery.found", matches.Count);
        GalleryEmptyText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (SkinCatalogEntry skin in matches)
            GalleryCards.Children.Add(BuildSkinCard(skin));
    }

    private void SkinCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string skinId })
            return;
        SelectSkin(skinId, persist: true);
        SkinGalleryOverlay.Visibility = Visibility.Collapsed;
    }
    /// <summary>Карточка галереи: портрет с неоно-рамкой по цвету касты, имя, бейдж роли и теги.</summary>
    private FrameworkElement BuildSkinCard(SkinCatalogEntry skin)
    {
        var accent = CategoryNeon(skin.Category);

        var card = new Border
        {
            Width = 176,
            Height = 244,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("GlassInner"),
            BorderBrush = (Brush)FindResource("GlassEdge"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = skin.Id,
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Портрет: фото из assets/skins_img или силуэт с иконкой категории.
        BitmapSource? bmp = LoadSkinBitmap(skin.PreviewPath);
        var portraitGrid = new Grid { Margin = new Thickness(6, 6, 6, 0) };
        if (bmp is not null)
        {
            var img = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            img.Clip = new RectangleGeometry(new Rect(0, 0, 164, 150), 8, 8);
            portraitGrid.Children.Add(img);
        }
        portraitGrid.Children.Add(new TextBlock
        {
            Text = CategoryIcon(skin.Category),
            FontSize = 40,
            Foreground = accent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = bmp is null ? Visibility.Visible : Visibility.Collapsed,
        });
        Grid.SetRow(portraitGrid, 0);
        grid.Children.Add(portraitGrid);

        // Имя + бейдж роли.
        var namePanel = new StackPanel { Margin = new Thickness(10, 6, 10, 0) };
        namePanel.Children.Add(new TextBlock
        {
            Text = skin.NameFor(_lang),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        namePanel.Children.Add(new TextBlock
        {
            Text = RoleBadge(skin.MinRole),
            FontSize = 10,
            Foreground = accent,
            Margin = new Thickness(0, 2, 0, 0),
        });
        Grid.SetRow(namePanel, 1);
        grid.Children.Add(namePanel);

        // Теги (до 3 шт.): только локализуемые теги групп, без сервисных (§3).
        var tagsPanel = new WrapPanel { Margin = new Thickness(10, 4, 10, 8) };
        foreach (string tag in skin.Tags.Where(IsDisplayTag).Take(3))
            tagsPanel.Children.Add(new TextBlock
            {
                Text = TagText(tag),
                FontSize = 9.5,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 150,
            });
        Grid.SetRow(tagsPanel, 2);
        grid.Children.Add(tagsPanel);

        card.Child = grid;
        card.MouseLeftButtonUp += SkinCard_Click;
        return card;
    }

    /// <summary>Загрузить фото скина в BitmapSource (Null — файла нет/битый: карточка покажет силуэт).</summary>
    private static BitmapSource? LoadSkinBitmap(string? previewPath)
    {
        if (string.IsNullOrWhiteSpace(previewPath))
            return null;
        try
        {
            string full = Path.IsPathRooted(previewPath)
                ? previewPath
                : Path.Combine(App.AssetRoot, previewPath);
            if (!File.Exists(full))
                return null;

            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 164;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // битый файл — силуэт, UI не роняем.
        }
    }

    /// <summary>Плашка текущего персонажа в карточке профиля: «Выбран: #<id> <имя>» + локализованный бейдж роли.</summary>
    private void UpdateSkinPreview()
    {
        if (_selectedSkinId is not string skinId)
        {
            SkinPreviewText.Text = string.Empty;
            SkinRoleBadgeText.Text = string.Empty;
            return;
        }

        SkinCatalogEntry? skin = _skins.FirstOrDefault(s => s.Id == skinId);
        string skinName = skin?.NameFor(_lang) ?? skinId;
        SkinPreviewText.Text = F("profile.skin_selected", skinId, skinName);
        SkinRoleBadgeText.Text = skin is null ? string.Empty : RoleBadge(skin.MinRole);
    }

    /// <summary>Неоновый цвет рамки портрета по касты (категории скина) — палитра Dark Neon (DESIGN.md).</summary>
    private static Brush CategoryNeon(SkinCategory cat) => cat switch
    {
        SkinCategory.Male => NeonBrush("#00F0FF"),      // cyan
        SkinCategory.Female => NeonBrush("#FF2A85"),    // pink
        SkinCategory.Gang => NeonBrush("#FF3D57"),      // red
        SkinCategory.Gov => NeonBrush("#00E676"),       // mint
        SkinCategory.Exclusive => NeonBrush("#B388FF"), // фиолетовый
        _ => NeonBrush("#00F0FF"),
    };

    /// <summary>Иконка категории для силуэта-фоллбэка (фото скина ещё не отснято).</summary>
    private static string CategoryIcon(SkinCategory cat) => cat switch
    {
        SkinCategory.Male => "👨",
        SkinCategory.Female => "👩",
        SkinCategory.Gang => "🕶",
        SkinCategory.Gov => "👮",
        SkinCategory.Exclusive => "⭐",
        _ => "👤",
    };

    private static readonly Dictionary<string, Brush> NeonBrushCache = new(StringComparer.Ordinal);

    private static Brush NeonBrush(string hex)
    {
        if (!NeonBrushCache.TryGetValue(hex, out Brush? brush))
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            NeonBrushCache[hex] = brush;
        }
        return brush;
    }

    /// <summary>Бейдж минимальной роли: локализованное имя в скобках («[Игрок]», «[Модер]» и т.д.).</summary>
    private string RoleBadge(string? minRole) => minRole switch
    {
        SkinRoles.Player => $"[{T("skin.caste.player")}]",
        SkinRoles.Vip => $"[{T("skin.caste.vip")}]",
        SkinRoles.Moder => $"[{T("skin.caste.moder")}]",
        SkinRoles.Admin => $"[{T("skin.caste.admin")}]",
        SkinRoles.Creator => $"[{T("skin.caste.creator")}]",
        _ => $"[{minRole}]",
    };

    /// <summary>Сервисные теги каталога (пол, роль, английские группы) — не показываются в UI (§3).</summary>
    private static readonly HashSet<string> ServiceTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "player", "vip", "moder", "admin", "creator",
        "male", "female", "civilian", "civilians", "gangs", "government", "swat", "exclusive",
    };

    private static bool IsDisplayTag(string tag) =>
        !string.IsNullOrWhiteSpace(tag) && !ServiceTags.Contains(tag);

    /// <summary>Ключ локализации для русскоязычного тега группы каталога.</summary>
    private static readonly Dictionary<string, string> TagTextKeys = new(StringComparer.Ordinal)
    {
        ["Гражданские"] = "tag.civilian",
        ["Гражданки"] = "tag.civilians",
        ["Банды"] = "tag.gangs",
        ["Гос. структура"] = "tag.gov",
        ["Спецназ"] = "tag.swat",
        ["Эксклюзив"] = "tag.exclusive",
    };

    /// <summary>Локализованная подпись тега (RU — как в каталоге, EN — перевод).</summary>
    private string TagText(string tag) =>
        TagTextKeys.TryGetValue(tag, out string? key) ? T(key) : tag;

    private void UpdateStatusPills()
    {
        string folder = GameFolderBox.Text;
        bool folderOk = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);
        bool gameExe = folderOk && (File.Exists(Path.Combine(folder, "game_scarlett_master.exe"))
            || File.Exists(Path.Combine(folder, "vodka.exe")));
        bool buildExe = gameExe || (folderOk && InstalledBuildDetector.Detect(folder).IsReady);
        bool coopOk = folderOk && File.Exists(Path.Combine(folder, "install_mode.txt"));
        bool saveOk = SaveInstaller.MarkerExists(Path.Combine(AppContext.BaseDirectory, "profile"));

        SetPill(PillGameIcon, folderOk);
        SetPill(PillBuildIcon, buildExe);
        SetPill(PillCoopIcon, coopOk);
        SetPill(PillSaveIcon, saveOk);

        // Пилюля «Сборка готова» — зелёный статус при найденной структуре Vodka.
        PillBuildText.Text = buildExe ? T("pill.build_ready") : T("pill.build");

        // Кнопка «⬇ Скачать» / «✔ Скачано» следует за наличием сборки.
        UpdateUpdateButton();
    }

    private void SetPill(TextBlock icon, bool ok)
    {
        icon.Text = ok ? "✔" : "✖";
        icon.Foreground = (Brush)FindResource(ok ? "NeonMint" : "CrimsonRed");
    }

    // ---------- Топбар ----------

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- Готовая сборка: авто-детект + привязка папки («уже установленная сборка») ----------

    private void PickBuildFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("dialog.pick_build_folder") };
        if (dialog.ShowDialog(this) != true)
            return;
        AttachInstalledBuild(dialog.FolderName);
    }

    /// <summary>
    /// Авто-детект готовой сборки Vodka в папке игры (vodka.exe / bin\vodka.exe) →
    /// зелёный статус «Сборка готова», скачивание не предлагается.
    /// </summary>
    private void DetectInstalledBuild(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return;

        InstalledBuildReport report = InstalledBuildDetector.Detect(folder);
        if (!report.IsReady)
            return;

        StatusText.Text = F("status.build_detected", "Vodka");
    }

    /// <summary>Привязка папки готовой сборки: строгая проверка Vodka + подкладка Co-Op файлов.</summary>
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
            // Чужой порт (Victory/sixmoon), пустая папка или структура вне Vodka.
            StatusText.Text = T("status.build_rejected");
            return;
        }

        string coopSummary;
        try
        {
            // «Подкладка» локальных Co-Op файлов (LeonidaNet_Addon.dll и т.п.) + install_mode.txt.
            // Аддон берём из App.AssetRoot (развёрнут из встроенного ресурса .exe).
            IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(
                folder, BundledAssets.EnsureAddonDirectory(App.AssetRoot));
            coopSummary = applied.Count > 0 ? string.Join(", ", applied) : T("coop.no_files");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = F("status.launch_error", ex.Message);
            return;
        }

        StatusText.Text = F("status.build_attached", folder, coopSummary);

        // Привязали сборку — обновляем пилюли.
        UpdateStatusPills();
    }

    // ---------- Скин (§3.5) ----------
    // Выбор скина и его сохранение в prefs.json инкапсулированы в SelectSkin() (галерея §3).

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
        // «⬇ Скачать»: сборка + runtime-компоненты на месте → просто обновляем пилюли;
        // сборка есть, но компонентов нет → тихая доустановка; иначе — полное скачивание.
        if (_downloading)
            return;
        string folder = GameFolderBox.Text;
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            UpdateStatusPills();
            InstalledBuildReport report = InstalledBuildDetector.Detect(folder);
            if (report.IsReady)
            {
                if (VodkaComponentsInstaller.AllFilesPresent(folder, BuildComponentPlan()))
                {
                    StatusText.Text = F("status.build_detected", "Vodka");
                    return;
                }
                _ = InstallVodkaComponentsAsync(folder);
                return;
            }
        }
        _ = StartRunnerDownloadAsync();
    }

    // ---------- Скачивание сборки: прогресс + версия + отмена ----------

    /// <summary>manifest.json из App.AssetRoot (или выше по дереву); null если не найден/не разобран.</summary>
    private static LauncherManifest? LoadManifest()
    {
        DirectoryInfo? dir = new(App.AssetRoot);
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
    /// Скачивание сборки Vodka из GitHub-релиза: резолв тега версии,
    /// прогресс в неоновую панель, отмена через CancellationTokenSource (BuildDownloader
    /// удаляет .part-файл при любой ошибке, включая отмену).
    /// </summary>
    private async Task StartRunnerDownloadAsync()
    {
        // Тихое автообновление идёт — не конфликтуем за каталог сборки/стейджинг;
        // вместо «мёртвой» кнопки — понятная подсказка в строке статуса.
        if (_autoUpdating)
        {
            StatusText.Text = T("auto.in_progress");
            return;
        }

        // Папка назначения: активная папка игры, если выбрана; иначе — диалог выбора
        // (последний выбор запоминается в prefs.json → BuildFolder).
        string? folder = ResolveDownloadFolder();
        if (folder is null)
            return;

        const string runnerName = "Vodka";
        const string runnerId = "vodka";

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
        SetDownloadingUi(true); // показывает единую панель: прогресс с % + «⏹ Остановить».
        _downloadPercent = 0;
        DownloadProgressFill.Width = 0;

        // Версия из комбобокса игрока (null — самая свежая): «Определение сборки Vodka v0.7.1…».
        string? selectedTag = GetSelectedVersionTag(runnerId);
        SetDownloadPhase(string.IsNullOrWhiteSpace(selectedTag)
            ? F("download.resolving", runnerName)
            : F("download.resolving_version", runnerName, selectedTag));

        // Паттерн asset: точное имя → glob → дефолт *.zip.
        string pattern = !string.IsNullOrWhiteSpace(runner.Asset) ? runner.Asset
            : !string.IsNullOrWhiteSpace(runner.AssetPattern) ? runner.AssetPattern
            : "*.zip";

        // Выбор источника (Часть 2 из 3): VPS-зеркало http://82.24.145.109:8088 — прямое
        // пофайловое скачивание в папку игры (корень + '_LeonidaNet\') без промежуточного .zip
        // и распаковки; GitHub Releases — резерв (VPS недоступен или закреплена старая версия).
        bool mirrorInstalled = false;
        string installedTag = selectedTag ?? string.Empty;

        // Целевой .zip объявлен вне try: при отмене/сбое удаляем его — чистота папки игры.
        string? destination = null;
        try
        {
            if (string.IsNullOrWhiteSpace(selectedTag))
            {
                // Самая свежая версия — сначала пробуем зеркало (пофайлово, с проверкой SHA-256).
                mirrorInstalled = await TryMirrorInstallAsync(folder);
                if (mirrorInstalled)
                    installedTag = _lastMirrorTag ?? installedTag;
            }

            if (!mirrorInstalled)
            {
                var resolver = new ReleaseResolver(_http);
                var (release, asset) = await resolver.ResolveAssetAsync(
                    runner.Repo, pattern, _downloadCts.Token, selectedTag);
                installedTag = release.TagName;

                // Изоляция скачанного: сборка живёт в <папка игры>\_LeonidaNet\Vodka\,
                // а не в корне папки игры (корень — только файлы самой игры и Co-Op-прослойка).
                string buildRoot = DirectLaunchSpec.GetBuildDir(folder);
                Directory.CreateDirectory(buildRoot);

                destination = Path.Combine(buildRoot, asset.Name);
                // Единый прогресс: байты + общий размер (Content-Length) → «фаза: NN% · X / Y МБ».
                var progress = new Progress<DownloadProgress>(p =>
                    UpdateDownloadProgress(p.DoneBytes, p.TotalBytes));
                var downloader = new BuildDownloader(_http);
                await downloader.DownloadAsync(asset, destination, null, progress, _downloadCts.Token);
                _downloadCts.Token.ThrowIfCancellationRequested(); // «⏹ Остановить» — мгновенно, до распаковки.

                // Авто-распаковка сразу после загрузки .zip: «Распаковка архива…» →
                // ExtractToDirectory(с перезаписью) в _LeonidaNet\<сборка> → zip удаляется.
                SetDownloadPhase(T("download.extracting"));
                _downloadPercent = 100;
                DownloadProgressFill.Width = DownloadProgressBar.ActualWidth; // полоса на 100%
                await Task.Run(() =>
                {
                    _downloadCts!.Token.ThrowIfCancellationRequested();
                    SafeArchive.ExtractToDirectory(destination, buildRoot);
                }, _downloadCts.Token);
                File.Delete(destination);

                // Маркер версии для тихого автообновления (тег установленной сборки).
                try { VersionMarkers.Write(Path.Combine(buildRoot, VersionMarkers.BuildMarkerName), release.TagName); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* не критично */ }
            }

            // Co-Op прослойка (install_mode.txt + локальные файлы мода) — в КОРЕНЬ папки игры:
            // vodka.exe хостит игру из папки игры, поэтому dxgi.dll/version.dll/menyooConfig.ini
            // должны лежать рядом с game_scarlett_master.exe, а не в подпапке сборки.
            try { InstalledBuildApplier.ApplyCoop(folder, BundledAssets.EnsureAddonDirectory(App.AssetRoot)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* не критично */ }

            // Обязательные runtime-компоненты Vodka (D3D12 Agility SDK / SDL3 / DLSS) — те же
            // закреплённые версии, URL и SHA-256, что в оригинальном scripts\get-runtimes.ps1.
            // Докачиваются в ТОЙ ЖЕ сессии: единый прогресс-бар с % и «⏹ Остановить».
            await InstallComponentsInSessionAsync(folder, _downloadCts!.Token);

            // Авто-чистка корня после установки (best-effort): в корне GTA 6 остаётся только
            // минимальный набор загрузчика — без мусора архивов сборки/runtime-компонентов.
            TryCleanupGameRoot(folder);

            // Привязка распакованной папки как активной сборки + открытие в Проводнике + зелёный Toast.
            SetGameFolder(folder);
            UpdateStatusPills();
            StatusText.Text = F("download.done", runnerName, installedTag);
            OpenFolderInExplorer(folder);
            ShowToast(F("toast.install_ok", runnerName, installedTag), isError: false);

            // Тумблер «Запустить после установки» (по умолчанию ВЫКЛ): авто-запуск сразу после установки.
            // В пайплайне «▶ ИГРАТЬ В 1 КЛИК» подавлен — запуск будет в конце единой цепочки.
            if (RunAfterInstallToggle.IsChecked == true && !_oneClickSuppressAutoLaunch)
                LaunchGame(folder);
        }
        catch (OperationCanceledException)
        {
            // «⏹ Остановить»: BuildDownloader/установщик уже удалили .part-файлы и temp-каталоги;
            // недопакованный .zip удаляем — папка игры остаётся чистой.
            if (destination is not null)
                TryDeleteFileSilently(destination);
            StatusText.Text = T("download.cancelled");
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException or IOException)
        {
            if (destination is not null)
                TryDeleteFileSilently(destination); // чистота папки игры после сбоя.
            StatusText.Text = F("download.failed", ex.Message);
        }
        finally
        {
            _downloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            SetDownloadingUi(false);
            UpdateUpdateButton(); // После разблокировки UI восстановить «✔ Скачано»/активность кнопки.
        }
    }

    /// <summary>Тег версии сборки из manifest.json VPS-зеркала (заполняет TryMirrorInstallAsync).</summary>
    private string? _lastMirrorTag;

    /// <summary>
    /// Пофайловая установка сборки с VPS-зеркала http://82.24.145.109:8088 (Часть 2 из 3):
    /// manifest.json + files/SHA256SUMS.txt → сверка SHA-256 локальных файлов → докачка
    /// только недостающих/изменённых — сразу в папку игры (корень + '_LeonidaNet\'),
    /// БЕЗ промежуточного .zip и распаковки. Protect-лист: данные игрока вне '_LeonidaNet\'
    /// (ShouldSkipMirrorFile) никогда не перезаписываются.
    /// True — сборка установлена с зеркала; false — VPS недоступен либо сборку не доставили
    /// (вызывающий откатывается на GitHub Releases — резерв). «⏹ Остановить»
    /// (OperationCanceledException) НЕ проглатывается — отмена игрока уважается.
    /// </summary>
    private async Task<bool> TryMirrorInstallAsync(string folder)
    {
        try
        {
            var client = new VpsMirrorClient(_http);
            MirrorManifest mirror = await client.FetchManifestAsync(_downloadCts!.Token);
            _lastMirrorTag = string.IsNullOrWhiteSpace(mirror.EffectiveVersion) ? null : mirror.EffectiveVersion;

            SetDownloadPhase(F("auto.build_updating", _lastMirrorTag ?? "VPS"));
            var progress = new Progress<DownloadProgress>(p =>
                UpdateDownloadProgress(p.DoneBytes, p.TotalBytes));
            await client.SyncAsync(
                folder,
                shouldSkip: ShouldSkipMirrorFile,
                progress: progress,
                ct: _downloadCts!.Token);

            string buildRoot = DirectLaunchSpec.GetBuildDir(folder);
            if (!HasVodkaExe(buildRoot))
                return false; // зеркало не доставило сборку — GitHub Releases (резерв)

            // Маркер версии для тихого автообновления (тег из manifest.json зеркала).
            if (!string.IsNullOrWhiteSpace(_lastMirrorTag))
            {
                try { VersionMarkers.Write(Path.Combine(buildRoot, VersionMarkers.BuildMarkerName), _lastMirrorTag); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* не критично */ }
            }
            return true;
        }
        catch (MirrorUnavailableException)
        {
            return false; // VPS недоступен — откат на GitHub Releases (резерв, Часть 2 из 3)
        }
        catch (OperationCanceledException)
        {
            throw; // «⏹ Остановить» — решение игрока; на GitHub не откатываемся
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException)
        {
            // Зеркало достижимо, но сбой (потерянный файл / несовпавший хеш / диск) —
            // тоже откатываемся на GitHub Releases: сборка должна установиться любым способом.
            return false;
        }
    }

    /// <summary>
    /// Единый прогресс загрузки («⬇ Скачать» и «▶ ИГРАТЬ В 1 КЛИК» — и сборка, и runtime-компоненты):
    /// неоновая полоса + строка «фаза: NN% · X / Y МБ». Итог неизвестен (Content-Length пуст) —
    /// полоса неопределённая, а в строке только накопленные МБ.
    /// </summary>
    private void UpdateDownloadProgress(long downloadedBytes, long? totalBytes)
    {
        if (totalBytes is > 0)
        {
            _downloadPercent = Math.Min(100.0, downloadedBytes * 100.0 / totalBytes.Value);
            DownloadProgressFill.Width = DownloadProgressBar.ActualWidth * _downloadPercent / 100.0;
        }
        else
        {
            _downloadPercent = 0;
            DownloadProgressFill.Width = DownloadProgressBar.ActualWidth; // неопределённый прогресс
        }

        string phase = _downloadPhaseText ?? T("download.extracting");
        string doneMb = Math.Round(downloadedBytes / 1048576.0, 1).ToString("0.#");
        DownloadStatusText.Text = totalBytes is > 0
            ? F("download.progress_with_total", phase,
                _downloadPercent.ToString("0"), doneMb,
                Math.Round(totalBytes.Value / 1048576.0, 1).ToString("0.#"))
            : F("download.progress_bytes_only", phase, doneMb);
    }

    /// <summary>Фаза текущей сессии загрузки (текст слева от «NN% · X / Y МБ» в единой панели).</summary>
    private void SetDownloadPhase(string text)
    {
        _downloadPhaseText = text;
        DownloadStatusText.Text = text;
    }

    private void DownloadProgressBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DownloadProgressFill.Width = DownloadProgressBar.ActualWidth * _downloadPercent / 100.0;

    /// <summary>
    /// «⏹ Остановить»: мгновенно прерывает ЛЮБУЮ сессию загрузки — и скачивание сборки
    /// («⬇ Скачать» / «▶ ИГРАТЬ В 1 КЛИК»), и докачку runtime-компонентов (SDL3/D3D12/DLSS).
    /// Временные файлы (.part-файлы, temp-каталоги, недопакованный .zip) удаляет сам
    /// BuildDownloader/установщик; кнопки «⬇ Скачать» и «▶ ИГРАТЬ» разблокируются в finally.
    /// </summary>
    private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading)
        {
            _downloadCts?.Cancel();
            StatusText.Text = T("download.cancelled");
        }
    }

    /// <summary>Блокировка UI на время скачивания: ИГРАТЬ, карточки сборок, кнопки папки.</summary>
    private void SetDownloadingUi(bool busy)
    {
        // Единая панель прогресса (полоса с % + «⏹ Остановить») видна при ЛЮБОЙ загрузке:
        // и «⬇ Скачать», и автодокачке сборки/runtime-компонентов в «▶ ИГРАТЬ В 1 КЛИК».
        DownloadPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.IsEnabled = !busy;
        UpdateButton.IsEnabled = !busy;
        RepairButton.IsEnabled = !busy;
        UninstallButton.IsEnabled = !busy;
        VodkaVersionBox.IsEnabled = !busy;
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
            IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(
                folder, BundledAssets.EnsureAddonDirectory(App.AssetRoot));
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

    /// <summary>«Нет файлов GTA 6?» — telegram_url из manifest.json (fallback — константа §5 п.2).</summary>
    private void NoGtaFilesLink_Click(object sender, RoutedEventArgs e)
    {
        string? url = LoadManifest()?.TelegramUrl;
        OpenUrl(string.IsNullOrWhiteSpace(url) ? TelegramUrl : url);
    }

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

        // Авто-детект уже установленной сборки Vodka в папке игры.
        DetectInstalledBuild(folder);
    }

    /// <summary>
    /// «▶ ИГРАТЬ В 1 КЛИК» (§3.7): ник → папка → докачка сборки (если её нет) → runtime-компоненты
    /// (SDL3/D3D12/DLSS) → профиль консоли + VRAM (при первом запуске) → Strict Co-Op конфиг →
    /// addon.ini → карантин посторонних бинарников → чистый сейв («Пропуск тюрьмы») → запуск
    /// игры с автоподключением к серверу. Сам скачает, настроит и зайдёт на сервер.
    /// </summary>
    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading)
            return;

        // §3.7 п.1: ник → папка.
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
            // Шаг 1: сборки нет — полное скачивание (Vodka + распаковка + Co-Op-прослойка +
            // runtime-компоненты). Тумблер «Запустить после установки» подавлен: запуск будет
            // в конце единой цепочки, а не посередине установки.
            if (!InstalledBuildDetector.Detect(folder).IsReady)
            {
                _oneClickSuppressAutoLaunch = true;
                try
                {
                    await StartRunnerDownloadAsync();
                }
                finally
                {
                    _oneClickSuppressAutoLaunch = false;
                }

                // Отмена/сбой скачивания — причину уже сообщил StartRunnerDownloadAsync.
                if (!InstalledBuildDetector.Detect(folder).IsReady)
                    return;
            }
            else if (!VodkaComponentsInstaller.AllFilesPresent(folder, BuildComponentPlan()))
            {
                // Шаг 2: сборка на месте, но runtime-компоненты (SDL3/D3D12/DLSS) пропадают.
                // Та же единая панель прогресса с % и «⏹ Остановить», что и у «⬇ Скачать».
                await InstallVodkaComponentsAsync(folder);

                // «⏹ Остановить» во время докачки компонентов — не запускаем игру без них.
                if (!VodkaComponentsInstaller.AllFilesPresent(folder, BuildComponentPlan()))
                    return;
            }

            // Шаг 3: оптимальный профиль консоли — зафиксировать авто-выбор по VRAM, если игрок
            // его явно не выбирал ('--console' и так строится из ResolveProfile при запуске).
            EnsureConsoleProfilePinned();

            // Шаг 4: VRAM-профиль ('vodka.exe nvprofile') — один раз при первом запуске (маркер prefs).
            await EnsureVramProfileAsync(folder);

            // Strict Co-Op (§3.4): online-режим + принудительный конфиг + автоподключение.
            StrictCoOpConfig.WriteInstallMode(folder);
            var (relayHost, relayPort) = _dev.RelayEndpoint;
            StrictCoOpConfig.RewriteCoopSection(folder, nick, $"{relayHost}:{relayPort}");
            var (serverHost, serverPort) = _dev.ServerEndpoint;
            StrictCoOpConfig.WriteAutoJoin(folder, serverHost, serverPort);

            // §3.5/§7.2: синхронизация профиля (ник/роль/скин) в %LOCALAPPDATA%\LeonidaNet\addon.ini
            // И в папку игры (рядом с LeonidaNet_Addon.dll).
            WriteAddonIni(folder);

            // Карантин посторонних бинарников (§3.4 п.4): белый список — файлы самого мода
            // + runtime-компоненты (SDL3.dll, dxgi.dll и др. НИКОГДА не отправляются в карантин —
            // StrictCoOpVerifier.RuntimeQuarantineWhitelist; файлы, ошибочно отправленные в карантин
            // предыдущим запуском, автоматически возвращаются в корень игры).
            var quarantined = _verifier.QuarantineStrayBinaries(folder, StrictCoOpVerifier.RuntimeQuarantineWhitelist);

            // Сейв (§3.3): локальный fallback assets\saves\jason_house, если маркера нет
            // и включён тумблер «Авто-установка чистого сейва» (§5 п.2) — «Пропуск тюрьмы».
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

    /// <summary>
    /// §3.5: записать профиль (ник, hwid, роль+цвет, скин) в
    /// %LOCALAPPDATA%\LeonidaNet\addon.ini И в папку игры рядом с LeonidaNet_Addon.dll.
    /// Файл читает LeonidaNet_Addon.dll при входе в мир и по «Reload addon.ini»
    /// (ключи: nickname/role/color/hwid/skin_id/autostart).
    /// Ошибка записи не прерывает запуск игры — это best-effort синхронизация.
    /// </summary>
    private void WriteAddonIni(string gameFolder)
    {
        try
        {
            var prefs = _prefs.Load();
            string nick = NicknameBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(nick))
            {
                prefs.Nickname = nick;
                _prefs.Save(prefs);
            }

            // Лаунчер знает только две роли из матрицы сервера (§3.5): creator (creator.key) и player.
            string role = _isCreator ? "creator" : "player";
            // Цвет роли (Dark Neon): creator — золото, player — неоновый cyan.
            string roleColor = _isCreator ? "FFD24D" : "00F0FF";
            var lines = new List<string>
            {
                "# LeonidaNet addon.ini — сгенерировано лаунчером при «▶ ИГРАТЬ».",
                $"nickname={prefs.Nickname}",
                $"role={role}",
                $"hwid={_canonicalHwid}",
                $"color={roleColor}",
                $"skin_id={prefs.SkinId}",
                "autostart=1",
            };

            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LeonidaNet");
            Directory.CreateDirectory(dir);
            File.WriteAllLines(Path.Combine(dir, "addon.ini"), lines);

            // Копия в папку игры: аддон может читать addon.ini и из игрового каталога.
            try
            {
                if (Directory.Exists(gameFolder))
                    File.WriteAllLines(Path.Combine(gameFolder, "addon.ini"), lines);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Нет прав на игровой каталог — не роняем запуск; %LOCALAPPDATA% копия уже записана.
            }

            // POST /profile на VPS (best-effort, fire-and-forget): внешний вид по каноническому
            // HWID подтянется автоматически при входе в мир (leonida-core читает KV leonida_hwprofile).
            var endpoints = GetRelayEndpoints();
            if (endpoints.Count > 0 && !string.IsNullOrWhiteSpace(_canonicalHwid))
            {
                var (host, _) = endpoints[0];
                // prefs.SkinId — строковый Id каталога («1»..«350»); VPS ждёт int (1–350).
                int skinNum = int.TryParse(prefs.SkinId, out int sid) ? sid : 0;
                _ = _vpsApi.UploadProfileAsync(host, 27026, new ProfileUploadRequest
                {
                    Hwid = _canonicalHwid,
                    Nickname = prefs.Nickname ?? "PLAYER",
                    SkinId = skinNum,
                    Weight = prefs.BodyWeight ?? 3,
                    Style = prefs.ClothStyle ?? 3,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Нет прав/диска на %LOCALAPPDATA% — не роняем запуск; аддон возьмёт дефолты.
        }
    }

    /// <summary>
    /// Best-effort чистка корневого мусора игры (BuildCleanup.CleanupRootJunk): вызывается после
    /// установки и перед запуском. Сбои диска/занятости не критичны — запуск не прерываем.
    /// Минимальный набор загрузчика и родные файлы GTA 6 чисткой НЕ затрагиваются.
    /// </summary>
    private static void TryCleanupGameRoot(string folder)
    {
        try
        {
            BuildCleanup.CleanupRootJunk(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Корень занят игрой/антивирусом — чистка best-effort.
        }
    }

    private void LaunchGame(string folder)
    {
        // Финальный шаг «▶ ИГРАТЬ / СКАЧАТЬ» (всё в 1 клик): после полного конвейера подготовки
        // открывается родной vodka-launcher.exe — он сразу стартует с уже выбранной папкой GTA 6,
        // путь к игре передаётся переменной окружения LARP_GAME_DIR (без ручного поиска папки).
        // Порядок поиска: <папка игры>\_LeonidaNet\Vodka\vodka-launcher.exe →
        // <папка игры>\_LeonidaNet\vodka-launcher.exe → <папка игры>\vodka-launcher.exe (корень игры);
        // запасной вариант — CLI vodka.exe со старым аргумент-листом
        // «run --execute --console <профиль> [--stream-budget <MB>] game_scarlett_master.exe [-- -skipToIIS]».
        // WorkingDirectory ВСЕГДА = корень папки GTA 6 (gameRoot): раннер/лаунчер резолвит относительно
        // него игровой exe, SDL3.dll, dlss\, fsr\, xess\ и *.rpf.
        // '--stream-budget <MB>' только при выбранном бюджете VRAM > 0; '-- -skipToIIS' — при включённом тумблере «Пропуск тюрьмы».
        // Жёсткое ограничение: голый game_scarlett_master.exe НИКОГДА не запускается без раннера.
        const string runnerName = "Vodka";

        // Раннер: сначала родной vodka-launcher.exe (GUI), запасной вариант — CLI vodka.exe.
        var found = DirectLaunchSpec.FindNativeLauncherIn(folder);

        var prefs = _prefs.Load();
        var profile = DirectLaunchSpec.ResolveProfile(prefs.ConsoleProfile, _vramBytes);
        // Бюджет VRAM ('--stream-budget <MB>'): только если видеопамять известна (> 0) —
        // тогда берём рекомендованный пул NvProfileAdvisor; иначе аргумент не передаём.
        int streamBudgetMb = _vramBytes > 0 ? NvProfileAdvisor.RecommendedPoolMb(_vramBytes) : 0;
        // Тумблер «Пропуск тюрьмы» (CleanSaveToggle): '-- -skipToIIS' только при включённом.
        var spec = new DirectLaunchSpec(profile, skipIntro: CleanSaveToggle.IsChecked == true,
            streamBudgetMb: streamBudgetMb);

        if (found is null || !File.Exists(Path.Combine(folder, DirectLaunchSpec.GameExeName)))
        {
            // Сборка не установлена (или нет exe игры) — подсказка вместо падения запуска.
            string hint = T("toast.need_download");
            StatusText.Text = hint;
            ShowToast(hint, isError: true);
            return;
        }

        // Целостность игровых файлов: ТОЛЬКО оригинальные файлы самой GTA 6
        // (game_scarlett_master.exe + хотя бы один непустой .rpf) — поймать недокопированную
        // игру до старта vodka.exe. SDL3.dll/runtime-компоненты здесь НЕ проверяются:
        // при их отсутствии лаунчер молча доустанавливает их (шаг 2 «▶ ИГРАТЬ»), без красной ошибки.
        var integrity = GameFileIntegrity.ValidateFolder(folder);
        if (integrity.Issue != GameFileIssue.None)
        {
            string msg = integrity.Issue switch
            {
                GameFileIssue.MissingGameExe => T("toast.missing_game_exe"),
                GameFileIssue.NoRpf => T("toast.no_rpf"),
                _ => F("toast.corrupt_rpf", integrity.IssueFile ?? "?"),
            };
            StatusText.Text = msg;
            ShowToast(msg, isError: true);
            return;
        }

        // Перед запуском — авто-чистка корня (best-effort): в корне GTA 6 не остаётся ни одного
        // лишнего файла, кроме минимального набора загрузчика (dxgi.dll, menyooConfig.ini,
        // LeonidaNet_Addon.dll, addon.ini, SDL3.dll, install_mode.txt, D3D12\, dlss\, menyooStuff\).
        TryCleanupGameRoot(folder);

        // Загрузчик мода (dxgi.dll или proxy version.dll) пропал из корня игры — вероятно,
        // его удалил/заблокировал Защитник Windows. Спокойное объяснение (лаунчер НЕ меняет
        // настройки системы сам) и запуск НЕ блокируем: игра стартует без мод-загрузчика.
        if (!File.Exists(Path.Combine(folder, "dxgi.dll"))
            && !File.Exists(Path.Combine(folder, "version.dll")))
            ShowToast(T("hint.dxgi_antivirus"), isError: true);

        (string runnerExe, bool isNativeLauncher) = found.Value;

        var psi = new ProcessStartInfo(runnerExe)
        {
            WorkingDirectory = folder, // корень папки GTA 6 (gameRoot) — раннер/лаунчер резолвит игровые ассеты относительно него
            UseShellExecute = false,
            CreateNoWindow = true,
            // Хвост вывода для подробного краш-лога («Скопировать краш-лог»): читаем асинхронно,
            // в памяти храним только последние RunnerOutputTailLines строк.
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Vodka 0.7.7 пишет лог в UTF-8: без явной кодировки консольные строки
            // декодируются кодовой страницей OEM → «кракозябры» в краш-логе.
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Путь к папке GTA 6 (gameRoot) — vodka-launcher.exe открывается сразу с уже выбранной
        // папкой игры, без ручного поиска (переменная окружения LARP_GAME_DIR).
        psi.Environment[DirectLaunchSpec.GameDirEnvVar] = folder.TrimEnd('\\', '/');
        if (!isNativeLauncher)
        {
            // Запасной вариант — CLI vodka.exe: старый аргумент-лист запуска
            // «run --execute --console <профиль> [--stream-budget <MB>] game_scarlett_master.exe [-- -skipToIIS]».
            // Родному vodka-launcher.exe аргументы НЕ передаются — только LARP_GAME_DIR.
            foreach (string arg in spec.BuildArguments(runnerExe, folder))
                psi.ArgumentList.Add(arg);
        }
        Process? runner = Process.Start(psi);
        if (runner is not null)
        {
            // Новый сеанс игры — обнуляем краш-лог предыдущего запуска.
            lock (_runnerOutputLock)
                _runnerOutputTail.Clear();
            _lastRunnerExitCode = null;
            runner.OutputDataReceived += (_, e) => AppendRunnerOutput(e.Data);
            runner.ErrorDataReceived += (_, e) => AppendRunnerOutput(e.Data);
            runner.BeginOutputReadLine();
            runner.BeginErrorReadLine();
        }
        StatusText.Text = F("status.launched", runnerName, runnerExe);
        WatchRunnerExit(runner);
    }

    /// <summary>ANSI/SGR-коды цветов в выводе vodka.exe ('\x1b[...m') — вырезаем из краш-лога.</summary>
    private static readonly System.Text.RegularExpressions.Regex AnsiSgrRegex = new("\x1b\\[[0-9;]*m");

    /// <summary>Добавить строку вывода vodka.exe в ограниченный хвост краш-лога (поток вывода).</summary>
    private void AppendRunnerOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        // Вырезаем ANSI-коды цветов — иначе в краш-логе остаются «кракозябры» и мусорные escape-последовательности.
        line = AnsiSgrRegex.Replace(line, string.Empty);
        if (string.IsNullOrWhiteSpace(line))
            return;
        lock (_runnerOutputLock)
        {
            _runnerOutputTail.Add(line);
            if (_runnerOutputTail.Count > RunnerOutputTailLines)
                _runnerOutputTail.RemoveAt(0);
        }
    }

    /// <summary>
    /// §6.1 п.9: после запуска следим за vodka.exe — ненулевой exit-code считаем падением
    /// игры и вместо зелёного статуса показываем красный Toast с подсказкой «🛠 Починить»
    /// (кнопка Repair рядом) и копией краш-лога.
    /// </summary>
    private void WatchRunnerExit(Process? runner)
    {
        if (runner is null)
            return;
        void Report()
        {
            int code;
            try
            {
                code = runner.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return; // процесс уже освобождён (лаунчер закрывали) — сообщать нечего
            }
            _lastRunnerExitCode = code; // точный код возврата vodka.exe → подробный краш-лог
            if (code == 0)
            {
                StatusText.Text = T("status.game_closed");
                return;
            }
            string msg = F("toast.game_crashed", code);
            StatusText.Text = msg;
            ShowToast(msg, isError: true);
        }
        runner.EnableRaisingEvents = true;
        runner.Exited += (_, _) => Dispatcher.BeginInvoke(new Action(Report));
        if (runner.HasExited)
            Dispatcher.BeginInvoke(new Action(Report)); // игра вышла до подписки
    }

    // ---------- VRAM-профиль NVIDIA: одна кнопка «vodka.exe nvprofile» (§1) ----------

    /// <summary>Текст кнопки VRAM-профиля: рассчитанное число МБ для карты игрока.
    /// «Новичок» — «Оптимизировать память видеокарты»; «Эксперт» — «Применить VRAM-профиль».</summary>
    private void ApplyVramProfileButton()
    {
        int poolMb = NvProfileAdvisor.RecommendedPoolMb(_vramBytes);
        VramProfileButtonText.Text = F(_beginnerMode ? "btn.vram_profile.beginner" : "btn.vram_profile", poolMb);
        VramProfileButton.ToolTip = _beginnerMode
            ? T("tooltip.vram_profile.beginner")
            : F("tooltip.vram_profile", poolMb);
    }

    /// <summary>
    /// Кнопка «Применить VRAM-профиль»: тихий запуск 'vodka.exe nvprofile' (без аргументов)
    /// с запросом прав администратора (UAC) + Toast по коду возврата.
    /// Коды vodka.exe: 0 — применён, 1 — ошибка, 2 — нужны права администратора, 3 — нечего делать.
    /// </summary>
    private void VramProfileButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        string? vodkaExe = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)
            ? DirectLaunchSpec.FindRunnerExeIn(folder, DirectLaunchSpec.VodkaExeName)
            : null;
        if (vodkaExe is null)
        {
            ShowToast(T("toast.nvprofile_no_build"), isError: true);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(vodkaExe, NvProfileAdvisor.NvProfileCommand)
            {
                WorkingDirectory = folder,        // профиль применяется к игре из папки игры.
                UseShellExecute = true,           // Verb=runas → запрос UAC.
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(20_000);
            int exitCode = process?.HasExited == true ? process.ExitCode : 1;
            ShowToast(exitCode switch
            {
                0 => T("toast.nvprofile_ok"),
                2 => T("toast.nvprofile_need_admin"),
                3 => T("toast.nvprofile_nothing"),
                _ => F("toast.nvprofile_failed", $"exit code {exitCode}"),
            }, isError: exitCode != 0);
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

    // ---------- Пайплайн «▶ ИГРАТЬ В 1 КЛИК»: профиль консоли + VRAM ----------

    /// <summary>
    /// Шаг 1 клик-пайплайна: профиль консоли — если игрок явно не выбирал Series S/X,
    /// зафиксировать в prefs.json авто-профиль, подобранный по объёму VRAM.
    /// </summary>
    private void EnsureConsoleProfilePinned()
    {
        var prefs = _prefs.Load();
        if (!string.IsNullOrWhiteSpace(prefs.ConsoleProfile))
            return; // Выбор игрока не перетираем.
        ConsoleProfile resolved = DirectLaunchSpec.ResolveProfile(prefs.ConsoleProfile, _vramBytes);
        prefs.ConsoleProfile = NvProfileAdvisor.ConsoleArgument(resolved);
        _prefs.Save(prefs);
        ApplyConsoleProfileUi(prefs);
    }

    /// <summary>
    /// Шаг 1 клик-пайплайна: VRAM-профиль — 'vodka.exe nvprofile' (с запросом прав UAC) выполняется
    /// ТОЛЬКО при первом запуске: успех фиксируется маркером VramProfileApplied в prefs.json.
    /// force=true («🛠 Починить») — применять принудительно, даже если маркер уже стоит.
    /// Код 3 «нечего делать» (профиль уже в драйвере) тоже засчитывается как успех.
    /// Отказ UAC/ошибка — молча повторяем попытку при следующем запуске, игру не прерывая.
    /// </summary>
    private async Task EnsureVramProfileAsync(string folder, bool force = false)
    {
        var prefs = _prefs.Load();
        if (!force && prefs.VramProfileApplied)
            return;

        string? vodkaExe = DirectLaunchSpec.FindRunnerExeIn(folder, DirectLaunchSpec.VodkaExeName);
        if (vodkaExe is null)
            return;

        int exitCode = await Task.Run(() => RunNvProfile(vodkaExe, folder));
        if (exitCode is 0 or 3)
        {
            prefs = _prefs.Load();
            prefs.VramProfileApplied = true;
            _prefs.Save(prefs);
            return;
        }
        if (exitCode == 2)
            ShowToast(T("toast.nvprofile_need_admin"), isError: true);
        // 1 (ошибка) / 4 (отказ UAC) — тихий повтор при следующем «▶ ИГРАТЬ В 1 КЛИК».
    }

    /// <summary>Запуск 'vodka.exe nvprofile' с запросом прав администратора; 4 — отказ UAC, 1 — сбой запуска.</summary>
    private static int RunNvProfile(string vodkaExe, string folder)
    {
        try
        {
            var psi = new ProcessStartInfo(vodkaExe, NvProfileAdvisor.NvProfileCommand)
            {
                WorkingDirectory = folder,
                UseShellExecute = true,   // Verb=runas → запрос UAC.
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(20_000);
            return process?.HasExited == true ? process.ExitCode : 1;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return 4; // Пользователь отклонил UAC-запрос.
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return 1;
        }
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

    // ---------- «Запустить после установки» + состояние кнопки «⬇ Скачать» ----------

    private void RunAfterInstallToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Guard: Checked/Unchecked срабатывают ещё при загрузке XAML (до OnLoaded) —
        // во время загрузки prefs не трогаем, состояние уже применено из prefs.json.
        if (!IsLoaded)
            return;
        var prefs = _prefs.Load();
        prefs.RunAfterInstall = RunAfterInstallToggle.IsChecked == true;
        _prefs.Save(prefs);
    }

    private void AutoUpdateToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Тумблер тихого автообновления сборки/аддона/мода (по умолчанию ВКЛ).
        // Guard как у RunAfterInstallToggle_Changed: срабатывание при загрузке XAML игнорируем.
        if (!IsLoaded)
            return;
        var prefs = _prefs.Load();
        prefs.AutoUpdateEnabled = AutoUpdateToggle.IsChecked == true;
        _prefs.Save(prefs);
    }

    /// <summary>
    /// Кнопка скачивания: «⬇ Скачать» (сборка или runtime-компоненты SDL3/D3D12 отсутствуют) /
    /// «✔ Скачано» (сборка + компоненты на месте): кнопка неактивна (IsEnabled=false, Opacity=0.55);
    /// снова активируется после «🗑 Удалить сборку и мод», «🛠 Починить» или пропажи компонентов.
    /// </summary>
    private void UpdateUpdateButton()
    {
        string folder = GameFolderBox.Text;
        bool installed = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)
            && InstalledBuildDetector.Detect(folder).IsReady
            && VodkaComponentsInstaller.AllFilesPresent(folder, BuildComponentPlan());
        UpdateButton.Content = T(installed ? "btn.downloaded" : "btn.download");
        UpdateButton.ToolTip = T(installed ? "tooltip.re_download" : "tooltip.download");
        UpdateButton.IsEnabled = !installed;
        UpdateButton.Opacity = installed ? 0.55 : 1.0;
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

    // ---------- «Новичок | Эксперт» (переключатель в шапке; prefs.json → SkillLevel) ----------

    private void SkillBeginnerButton_Click(object sender, RoutedEventArgs e) => SetSkillMode(beginner: true);

    private void SkillExpertButton_Click(object sender, RoutedEventArgs e) => SetSkillMode(beginner: false);

    /// <summary>Сохранить выбор режима и переприменить UI (видимость + подписи + пилюли).</summary>
    private void SetSkillMode(bool beginner)
    {
        _beginnerMode = beginner;
        var prefs = _prefs.Load();
        prefs.SkillLevel = beginner ? "beginner" : "expert";
        _prefs.Save(prefs);
        ApplyLanguage();
    }

    /// <summary>
    /// «Новичок» скрывает технические элементы: версии Vodka, профиль консоли Series S/X,
    /// кнопку «Указать папку готовой сборки», тумблеры «Запустить после установки» /
    /// «Автообновление сборки и мода», кнопку «⚡ Оптимизировать память видеокарты» и лишние
    /// кнопки Action Dock («⬇ Скачать» / «🛠 Починить») — весь путь делает «▶ ИГРАТЬ / СКАЧАТЬ».
    /// Строка «Режим одиночной игры» (TrainerRow) видна ВСЕГДА — и в «Новичке», и в «Эксперте»
    /// (подпись меняется в ApplyLanguage). При переключении в «Эксперт» все элементы видны снова.
    /// </summary>
    private void ApplySkillModeUi()
    {
        SkillBeginnerButton.Foreground = (Brush)FindResource(_beginnerMode ? "NeonCyan" : "TextMuted");
        SkillExpertButton.Foreground = (Brush)FindResource(_beginnerMode ? "TextMuted" : "NeonCyan");

        Visibility advanced = _beginnerMode ? Visibility.Collapsed : Visibility.Visible;
        VodkaVersionBox.Visibility = advanced;
        ConsoleProfileRow.Visibility = advanced;
        PickBuildFolderButton.Visibility = advanced;
        RunAfterInstallToggle.Visibility = advanced;
        AutoUpdateToggle.Visibility = advanced;
        TrainerRow.Visibility = Visibility.Visible;

        // § UX 2026-12 (интерфейс «Новичка»): рядом с главной кнопкой «▶ ИГРАТЬ / СКАЧАТЬ» остаётся
        // ТОЛЬКО «🗑 Удалить сборку и мод» — «⬇ Скачать» и «🛠 Починить» скрыты, потому что скачивание,
        // настройка графики и вход на сервер уже делает пайплайн главной кнопки (PlayButton_Click).
        UpdateButton.Visibility = advanced;
        RepairButton.Visibility = advanced;
        // Карточка «СБОРКА»: «⚡ Оптимизировать память видеокарты» — тоже только в режиме «Эксперт»
        // (в «Новичке» VRAM-профиль применяется автоматически внутри «▶ ИГРАТЬ / СКАЧАТЬ»).
        VramProfileButton.Visibility = advanced;
    }

    // ---------- «❓ Не могу запустить!» — glass-шпаргалка из 4 шагов + блок «Инструменты «Эксперта»» ----------

    /// <summary>Открыть карточку-инструкцию из 4 шагов и блок «Инструменты «Эксперта»» (§ UX 2026-12, Часть 2;
    /// строки обновляются под текущий язык; блок виден в обоих режимах — «Новичок» и «Эксперт»).</summary>
    private void CantLaunchButton_Click(object sender, RoutedEventArgs e)
    {
        HelpTitleText.Text = T("help.title");
        HelpStep1Text.Text = T("help.step.1");
        HelpStep2Text.Text = T("help.step.2");
        HelpStep3Text.Text = T("help.step.3");
        HelpStep4Text.Text = T("help.step.4");
        HelpAntivirusText.Text = T("hint.dxgi_antivirus");
        // Блок «Инструменты «Эксперта»» (§ UX 2026-12, Часть 2): как переключить режим и зачем кнопки.
        HelpExpertTitleText.Text = T("help.expert.title");
        HelpExpertSwitchText.Text = T("help.expert.switch");
        HelpExpertRepairText.Text = T("help.expert.repair");
        HelpExpertVramText.Text = T("help.expert.vram");
        HelpExpertShadersText.Text = T("help.expert.shaders");
        HelpTelegramButton.Content = T("help.telegram");
        HelpCloseButton.Content = T("help.close");
        CantLaunchOverlay.Visibility = Visibility.Visible;
    }

    private void HelpCloseButton_Click(object sender, RoutedEventArgs e)
        => CantLaunchOverlay.Visibility = Visibility.Collapsed;

    /// <summary>«✈ Помощь в Telegram» — telegram_url из manifest.json (fallback — константа §5 п.2).</summary>
    private void HelpTelegramButton_Click(object sender, RoutedEventArgs e)
    {
        string? url = LoadManifest()?.TelegramUrl;
        OpenUrl(string.IsNullOrWhiteSpace(url) ? TelegramUrl : url);
    }

    /// <summary>
    /// Закрыть зависшие процессы игры/раннера (vodka.exe / game_scarlett_master.exe) — перед
    /// «🛠 Починить» и «🗑 Удалить сборку и мод», чтобы освободить файлы папки игры
    /// (.part, SDL3.dll, D3D12\). Best-effort: процесс уже завершился / нет доступа — пропускаем.
    /// </summary>
    private static void KillGameProcesses()
    {
        foreach (string name in new[] { "vodka", "game_scarlett_master" })
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch (Exception) { continue; }
            foreach (Process process in processes)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* уже завершился — нечего закрывать */ }
                catch (System.ComponentModel.Win32Exception) { /* нет доступа — пропускаем */ }
                finally { process.Dispose(); }
            }
        }
    }

    /// <summary>
    /// Дождаться полного закрытия отменённой сессии загрузки (её finally обнуляет
    /// _downloadCts/_downloading): не более 2 секунд с опросом раз в 100 мс — после этого
    /// конвейер «🛠 Починить» может безопасно занять панель загрузки.
    /// </summary>
    private async Task WaitForDownloadSessionToCloseAsync()
    {
        for (int i = 0; i < 20 && (_downloading || _downloadCts is not null); i++)
            await Task.Delay(100);
    }

    /// <summary>
    /// Удалить устаревшие runtime-компоненты (SDL3.dll, D3D12\, dlss\) — для ПРИНУДИТЕЛЬНОЙ
    /// переустановки при «🛠 Починить»: VodkaComponentsInstaller докачает отсутствующие файлы
    /// заново со сверкой SHA-256. Файл занят — не роняем починку (установщик перезапишет его).
    /// </summary>
    private static void TryDeleteRuntimeComponents(string folder)
    {
        foreach (string relative in new[]
        {
            "SDL3.dll",
            Path.Combine("D3D12", "D3D12Core.dll"),
            Path.Combine("dlss", "nvngx_dlss.dll"),
        })
        {
            try
            {
                string path = Path.Combine(folder, relative);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Файл занят игрой/антивирусом — переустановка всё равно перезапишет его.
            }
        }
    }
    /// <summary>
    /// «🛠 Починить» — ПРИНУДИТЕЛЬНОЕ самолечение (§3.7 п.3), без быстрого выхода «всё в порядке»:
    /// 1) отменить активную загрузку (_downloadCts) и закрыть зависшие vodka/game_scarlett_master;
    /// 2) удалить остаточные .part/.tmp-файлы (до 3 ретраев с задержкой для занятых);
    /// 3) переустановить runtime-компоненты (SDL3.dll + D3D12 + DLSS) заново;
    /// 4) применить профиль консоли + VRAM-профиль;
    /// 5) принудительно поставить чистый сейв («Пропуск тюрьмы» — пилюля ✔).
    /// </summary>
    private async void RepairButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        string profile = Path.Combine(AppContext.BaseDirectory, "profile");
        try
        {
            // 1) Отменить активную сессию загрузки и дождаться её закрытия — освобождаем .part-файлы.
            _downloadCts?.Cancel();
            await Task.Delay(300);
            await WaitForDownloadSessionToCloseAsync();

            // 2) Закрыть зависшие игру/раннер — освобождаем файлы папки игры.
            KillGameProcesses();

            // 3) Удалить остаточные .part/.tmp-файлы (до 3 ретраев с задержкой для занятых).
            BuildCleanup.DeleteTempArtifacts(folder);

            // 4) Самолечение: сброс маркера сейва + строгий онлайн-конфиг + чистка кэша шейдеров.
            SaveInstaller.ResetMarker(profile);
            if (Directory.Exists(folder))
            {
                string shaderCache = Path.Combine(folder, "cache");
                if (Directory.Exists(shaderCache))
                    Directory.Delete(shaderCache, recursive: true);
                string nick = NicknameValidator.IsValid(NicknameBox.Text.Trim()) ? NicknameBox.Text.Trim() : "player";
                var (relayHost, relayPort) = _dev.RelayEndpoint;
                StrictCoOpConfig.RewriteCoopSection(folder, nick, $"{relayHost}:{relayPort}");

                // Возвращаем в корень игры runtime-компоненты, ошибочно отправленные в карантин
                // предыдущим запуском (SDL3.dll, D3D12\, dlss\) — ДО чистки корня, которая
                // удаляет .leonidanet-quarantine вместе с содержимым.
                _verifier.RestoreQuarantinedWhitelisted(folder);

                // Чистка корневого мусора из архивов мода/сборки (examples/docs/linux/relay, *.bat и пр.).
                BuildCleanup.CleanupRootJunk(folder);

                // 5) ПРИНУДИТЕЛЬНАЯ переустановка runtime-компонентов: удаляем устаревшие
                // SDL3.dll/D3D12/dlss и скачиваем заново со сверкой SHA-256 (без выхода «всё на месте»).
                TryDeleteRuntimeComponents(folder);
                await InstallVodkaComponentsAsync(folder, force: true);

                // 6) Профиль консоли + VRAM-профиль ('vodka.exe nvprofile', с запросом прав UAC).
                EnsureConsoleProfilePinned();
                await EnsureVramProfileAsync(folder, force: true);

                // 7) Чистый сейв («Пропуск тюрьмы») — СТРОГО принудительно, независимо от тумблера.
                string fallback = Path.Combine(AppContext.BaseDirectory, "assets", "saves", "jason_house");
                if (Directory.Exists(fallback))
                {
                    var saveResult = new SaveInstaller().InstallFromDirectory(fallback, folder, profile);
                    StatusText.Text = saveResult.Message;
                }
            }
            StatusText.Text = T("status.repaired");
            UpdateStatusPills(); // Пилюля сейва → «✔ Пропуск тюрьмы».
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException or SaveInstallException)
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
        // ── Подробный краш-лог: код возврата vodka.exe, хвост вывода процесса, последняя ошибка ──
        report.AppendLine();
        report.AppendLine("--- Код возврата vodka.exe ---");
        report.AppendLine(_lastRunnerExitCode.HasValue
            ? $"exit code: {_lastRunnerExitCode.Value}"
            : "Игра не запускалась в этом сеансе лаунчера (или код возврата неизвестен).");
        report.AppendLine("--- Последние строки вывода vodka.exe ---");
        string[] outputTail;
        lock (_runnerOutputLock)
            outputTail = _runnerOutputTail.ToArray();
        if (outputTail.Length == 0)
            report.AppendLine("(вывод пуст)");
        else
            foreach (string line in outputTail)
                report.AppendLine(line);
        report.AppendLine("--- Последняя ошибка (Toast) ---");
        report.AppendLine(_lastToastError ?? "(ошибок в этом сеансе не было)");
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
            // Явный UnicodeText: краш-лог с кириллицей/юникод-символами vodka копируется без потерь.
            string crashText = report.ToString();
            Clipboard.SetText(crashText, TextDataFormat.UnicodeText);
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
        if (isError)
            _lastToastError = message; // хвост подробного краш-лога («Скопировать краш-лог»).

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
    /// Безопасный фон glass-кнопок в toast: пробует ресурс «GlassCard»,
    /// а при его отсутствии возвращает тёмный fallback-кисть —
    /// диалог подтверждения никогда не падает с ResourceReferenceKeyNotFoundException.
    /// </summary>
    private Brush GlassButtonBackground()
        => TryFindResource("GlassCard") as Brush
           ?? new SolidColorBrush(Color.FromArgb(240, 18, 20, 34));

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
            Background = GlassButtonBackground(),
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
            Background = GlassButtonBackground(),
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