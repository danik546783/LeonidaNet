#if ADMIN_BUILD
// ============================================================================
//  ПРИВАТНАЯ ADMIN_BUILD-сборка LeonidaNet (Шаг Б: админ-панель и статистика).
//  ВНИМАНИЕ: весь код этого файла компилируется ТОЛЬКО при -p:DefineConstants=ADMIN_BUILD
//  (Сборка 2 → LeonidaNet_Admin\). В публичном publish\LeonidaNet.Launcher.exe
//  админ-код физически отсутствует на уровне компилятора: ни AdminApiClient,
//  ни обработчики кнопок, ни токены. XAML-статика (AdminOverlay/AdminPanelButton)
//  всегда Collapsed и здесь активируется только при наличии creator.key (_isCreator).
//  Admin API: http://82.24.145.109:27026 (relay_monitor.py /admin/players + /admin/action).
// ============================================================================
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LeonidaNet.Core.Gpu;
using LeonidaNet.Core.Identity;
using LeonidaNet.Core.Localization;

namespace LeonidaNet.Launcher;

/// <summary>
/// HTTP-клиент Admin API сервера (приватный): Authorization: Bearer &lt;sha256-hex
/// содержимого creator.key&gt;. Все методы тихие — недоступный порт 27026 возвращает
/// null/false и не роняет UI («Ожидание подключения к Admin API сервера...»).
/// </summary>
internal sealed class AdminApiClient
{
    public const string BaseUrl = "http://82.24.145.109:27026";

    private readonly HttpClient _http;
    private readonly string _token;

    public AdminApiClient(HttpClient http, string creatorKeyContent)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(creatorKeyContent.Trim()));
        _token = Convert.ToHexString(hash).ToLowerInvariant();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
    }

    /// <summary>GET /admin/players → {summary, players} или null (API спит/нет сети).</summary>
    public async Task<AdminPlayersPayload?> FetchPlayersAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync($"{BaseUrl}/admin/players", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;
            // Snake_case-ключи сервера (summary/players/last_seen/...) → PascalCase DTO.
            return await resp.Content.ReadFromJsonAsync<AdminPlayersPayload>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null; // порт 27026 ещё не запущен — UI покажет «Ожидание подключения...».
        }
    }

    /// <summary>
    /// POST /admin/action (контракт relay_monitor.py, ACTIONS): kick | ban | unban |
    /// setrole | givecash | vip | event. Таргет: target(uid) | name | hwid;
    /// setrole → role, givecash → amount, vip → days (1…365), event → id (16 хаос-ивентов).
    /// Успех: {"ok": true, "message": "queued"}.
    /// </summary>
    public async Task<(bool Ok, string Message)> SendActionAsync(
        string action, string? uid = null, string? hwid = null,
        string? role = null, int? amount = null, string? reason = null,
        int? days = null, string? eventId = null, CancellationToken ct = default)
    {
        try
        {
            var body = new Dictionary<string, object> { ["action"] = action };
            if (uid is not null)
                body["target"] = uid;
            if (hwid is not null)
                body["hwid"] = hwid;
            if (role is not null)
                body["role"] = role;
            if (amount is not null)
                body["amount"] = amount.Value;
            if (reason is not null)
                body["reason"] = reason;
            if (days is not null)
                body["days"] = days.Value;
            if (eventId is not null)
                body["id"] = eventId;
            using var resp = await _http.PostAsJsonAsync($"{BaseUrl}/admin/action", body, ct).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            // Тело: {"ok": bool, "message": "..."}; ошибки сервера — 4xx с message.
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("message", out var msg))
                    return (resp.IsSuccessStatusCode, msg.GetString() ?? text);
            }
            catch (JsonException) { /* нет JSON — используем код статуса */ }
            return resp.IsSuccessStatusCode
                ? (true, "queued")
                : (false, $"{(int)resp.StatusCode} {resp.ReasonPhrase}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (false, e.Message);
        }
    }

    /// <summary>
    /// GET /admin/backup — горячий слепок SQLite сервера (relay_monitor make_db_backup)
    /// как готовый .db-файл. Стримим в destPath; 401/403 без валидного Bearer-токена.
    /// </summary>
    public async Task<(bool Ok, string FilePath, string Message)> DownloadBackupAsync(
        string destPath, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync($"{BaseUrl}/admin/backup",
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, string.Empty, $"{(int)resp.StatusCode} {resp.ReasonPhrase}");
            string? dir = System.IO.Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                System.IO.Directory.CreateDirectory(dir);
            await using var fs = File.Create(destPath);
            await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
            return (true, destPath, "ok");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException
                                      or IOException or UnauthorizedAccessException)
        {
            return (false, string.Empty, e.Message);
        }
    }
}

/// <summary>Ответ GET /admin/players: {ok, ts, summary{...}, online_players, players[]} — snake_case.</summary>
internal sealed class AdminPlayersPayload
{
    public bool Ok { get; set; }
    public long Ts { get; set; }

    public AdminSummaryDto? Summary { get; set; }
    public List<AdminPlayerDto> Players { get; set; } = new();
}

internal sealed class AdminSummaryDto
{
    public int Total { get; set; }
    public int Online { get; set; }

    [JsonPropertyName("max_players")]
    public int MaxPlayers { get; set; } = 25;

    public Dictionary<string, int> Roles { get; set; } = new();

    [JsonPropertyName("banned_hwids")]
    public int BannedHwids { get; set; }
}

internal sealed class AdminPlayerDto
{
    public string Uid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Hwid { get; set; } = string.Empty;
    public bool Online { get; set; }

    [JsonPropertyName("last_seen")]
    public long LastSeen { get; set; }

    public string Role { get; set; } = "player";
    public int Balance { get; set; }

    [JsonPropertyName("play_sec")]
    public int PlaySec { get; set; }

    public int Warns { get; set; }

    [JsonPropertyName("skin_id")]
    public int SkinId { get; set; }

    public bool Banned { get; set; }
}

/// <summary>
/// Partial MainWindow: админ-панель и статистика игроков. В публичной сборке
/// (без ADMIN_BUILD) файл целиком вырезается компилятором вместе с AdminApiClient.
/// </summary>
public partial class MainWindow
{
    /// <summary>Admin API (порт 27026); null — нет creator.key (кнопка не активна).</summary>
    private AdminApiClient? _adminApi;

    /// <summary>Активный фильтр чипов: all / online / creator / admin / moder / vip / player / banned.</summary>
    private string _adminFilter = "all";

    /// <summary>Последний ответ /admin/players для перерисовки списка при фильтре/поиске.</summary>
    private List<AdminPlayerDto> _adminPlayers = new();

    /// <summary>Автообновление списка при открытом оверлее (раз в 10с, порт мог «проснуться»).</summary>
    private DispatcherTimer? _adminRefreshTimer;

    /// <summary>
    /// Активация админ-панели: кнопка видна только при _isCreator (creator.key рядом
    /// с .exe); Bearer-токен = SHA-256 содержимого creator.key (AdminApiClient).
    /// Вызывается из конструктора под #if ADMIN_BUILD.
    /// </summary>
    private void InitAdminPanel()
    {
        // ADMIN_BUILD: «HWID: 00000000» (prefs.ZeroHwid) виден и без creator.key —
        // подмена HWID в addon.ini/пакете авторизации применяется при следующем запуске.
#if ADMIN_BUILD
        try
        {
            AdminZeroHwidToggle.IsChecked = _prefs.Load().ZeroHwid;
        }
        catch (IOException) { /* prefs ещё не создан — выключено по умолчанию */ }
        AdminZeroHwidToggle.Checked += (_, _) => _ = PersistZeroHwidAsync(true);
        AdminZeroHwidToggle.Unchecked += (_, _) => _ = PersistZeroHwidAsync(false);
#endif
        string keyPath = Path.Combine(AppContext.BaseDirectory, "creator.key");
        if (_isCreator && File.Exists(keyPath))
        {
            _adminApi = new AdminApiClient(_http, File.ReadAllText(keyPath));
            AdminPanelButton.Visibility = Visibility.Visible;
            AdminPanelButton.ToolTip = T("admin.tooltip");
            AdminPanelButton.Content = T("admin.btn");
            AdminPanelButton.Click += (_, _) => OpenAdminOverlay();
            AdminBackButton.Click += (_, _) => CloseAdminOverlay();
            AdminRefreshButton.Click += (_, _) => _ = RefreshAdminAsync();
            AdminSearchBox.TextChanged += (_, _) => RenderAdminList();
#if ADMIN_BUILD
            // ADMIN_BUILD-only: переключатель нулевого HWID (creator).
            AdminZeroHwidToggle.Visibility = Visibility.Visible;
#endif
        }
        else
        {
            AdminPanelButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>_adminApi != null ⇔ кнопка активна (ADMIN_BUILD + creator.key).</summary>
    private bool _adminApiActive() => _adminApi is not null;

    /// <summary>Локализация статичных подписей оверлея (ADMIN_BUILD-only строки UiText admin.*).</summary>
    private void ApplyAdminLanguage()
    {
        if (!_adminApiActive())
            return;
        AdminTitle.Text = T("admin.title");
        AdminBackButton.Content = T("admin.back");
        AdminStatTotalCaption.Text = T("admin.stat.total");
        AdminStatOnlineCaption.Text = T("admin.stat.online");
        AdminStatPrivCaption.Text = T("admin.stat.priv");
        AdminStatBannedCaption.Text = T("admin.stat.banned");
        AdminSearchHint.Text = T("admin.search");
        AdminSearchBox.Tag = T("admin.search");
        AdminRefreshButton.Content = T("admin.refresh");
        AdminEmptyText.Text = T("admin.empty");
        BuildAdminFilterChips();
        RenderAdminList();
    }

    /// <summary>Чипы-фильтры: Все / Онлайн / Создатель / Админ / Модер / VIP / Игрок / В бане.</summary>
    private void BuildAdminFilterChips()
    {
        AdminFilterChips.Children.Clear();
        (string Key, string Label)[] chips =
        {
            ("all", T("skin.filter.all")),
            ("online", T("admin.filter.online")),
            ("creator", T("skin.caste.creator")),
            ("admin", T("skin.caste.admin")),
            ("moder", T("skin.caste.moder")),
            ("vip", T("skin.caste.vip")),
            ("player", T("skin.caste.player")),
            ("banned", T("admin.filter.banned")),
        };
        foreach ((string key, string label) in chips)
        {
            bool active = _adminFilter == key;
            var chip = new Button
            {
                Content = label,
                Tag = key,
                Style = (Style)FindResource("GlassSmallButton"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                BorderBrush = active ? (Brush)FindResource("NeonCyan") : (Brush)FindResource("GlassEdge"),
                Foreground = active ? (Brush)FindResource("NeonCyan") : (Brush)FindResource("TextSecondary"),
                Background = active ? new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0xF0, 0xFF)) : Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            chip.Click += (_, _) =>
            {
                _adminFilter = key;
                BuildAdminFilterChips();
                RenderAdminList();
            };
            AdminFilterChips.Children.Add(chip);
        }
    }

    /// <summary>Открыть оверлей: сброс фильтров, авторефреш, автообновление раз в 10с.</summary>
    private void OpenAdminOverlay()
    {
        _adminFilter = "all";
        BuildAdminFilterChips();
        RenderAdminList();
        AdminOverlay.Visibility = Visibility.Visible;
        _adminRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _adminRefreshTimer.Tick += async (_, _) => await RefreshAdminAsync();
        _adminRefreshTimer.Start();
        _ = RefreshAdminAsync();
    }

    /// <summary>Закрыть оверлей и остановить автообновление.</summary>
    private void CloseAdminOverlay()
    {
        AdminOverlay.Visibility = Visibility.Collapsed;
        _adminRefreshTimer?.Stop();
        _adminRefreshTimer = null;
    }

    /// <summary>Запрос /admin/players → сводные карточки + список (тихо: API спит → «Ожидание подключения»).</summary>
    private async Task RefreshAdminAsync()
    {
        if (_adminApi is null)
            return;
        AdminPlayersPayload? payload = await _adminApi.FetchPlayersAsync();
        if (payload is null)
        {
            AdminApiStatus.Text = T("admin.api_waiting");
            AdminApiStatus.Visibility = Visibility.Visible;
            AdminPlayerList.Children.Clear();
            AdminEmptyText.Visibility = Visibility.Collapsed;
            return;
        }
        AdminApiStatus.Visibility = Visibility.Collapsed;
        RenderAdminStats(payload.Summary);
        _adminPlayers = payload.Players;
        RenderAdminList();
    }

    /// <summary>4 сводные карточки: всего HWID / онлайн X / 25 / привилегированные / забанено.</summary>
    private void RenderAdminStats(AdminSummaryDto? summary)
    {
        AdminStatTotalValue.Text = summary?.Total.ToString() ?? "—";
        int max = Math.Max(summary?.MaxPlayers ?? 25, 1);
        AdminStatOnlineValue.Text = $"{summary?.Online ?? 0} / {max}";
        int priv = summary is null ? 0
            : summary.Roles.GetValueOrDefault("vip") + summary.Roles.GetValueOrDefault("moder")
              + summary.Roles.GetValueOrDefault("admin") + summary.Roles.GetValueOrDefault("creator");
        AdminStatPrivValue.Text = priv.ToString();
        AdminStatBannedValue.Text = summary?.BannedHwids.ToString() ?? "—";
    }

    /// <summary>Игроки под фильтр + поиск (ник/HWID); статус, HWID-клик-копия, кнопки действий.</summary>
    private void RenderAdminList()
    {
        string query = AdminSearchBox.Text.Trim().ToLowerInvariant();
        var filtered = _adminPlayers.Where(p =>
        {
            bool byFilter = _adminFilter switch
            {
                "online" => p.Online,
                "banned" => p.Banned,
                "creator" => p.Role == "creator",
                "admin" => p.Role == "admin",
                "moder" => p.Role == "moder",
                "vip" => p.Role == "vip",
                "player" => p.Role == "player",
                _ => true,
            };
            bool byQuery = query.Length == 0
                || p.Name.ToLowerInvariant().Contains(query)
                || p.Hwid.ToLowerInvariant().Contains(query);
            return byFilter && byQuery;
        }).ToList();

        AdminPlayerList.Children.Clear();
        AdminEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (AdminPlayerDto p in filtered)
            AdminPlayerList.Children.Add(BuildAdminPlayerRow(p));
    }

    /// <summary>Строка игрока: статус · ник · HWID (клик = копия) · детали · кнопки действий.</summary>
    private Border BuildAdminPlayerRow(AdminPlayerDto p)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Статус-пилюля + закреплённые ник и HWID + инфо-строка (роль/$/время/варны/скин).
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = p.Online
                ? (Brush)FindResource("NeonMint")
                : (Brush)FindResource("TextMuted"),
        };
        status.Text = p.Online
            ? T("admin.status.in_game")
            : UiText.Format("admin.status.offline", _lang,
                p.LastSeen > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(p.LastSeen).LocalDateTime.ToString("dd.MM.yyyy HH:mm")
                    : "—");
        info.Children.Add(status);

        info.Children.Add(new TextBlock
        {
            Text = p.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 2, 0, 0),
        });

        var hwidBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)FindResource("GlassInner"),
            BorderBrush = (Brush)FindResource("GlassEdge"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = T("tooltip.hwid"),
            Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(p.Hwid) ? "—" : p.Hwid,
                FontSize = 10.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = (Brush)FindResource("NeonCyan"),
            },
        };
        hwidBadge.MouseLeftButtonUp += (_, _) => CopyAdminHwid(p.Hwid);
        info.Children.Add(hwidBadge);

        string details = string.Join("  ·  ", new[]
        {
            $"{T("admin.col.role")}: {RoleDisplayName(p.Role)}",
            $"{T("admin.col.balance")}: {p.Balance}$",
            $"{T("admin.col.playtime")}: " + UiText.Format("admin.playtime", _lang, p.PlaySec / 3600, p.PlaySec % 3600 / 60),
            $"{T("admin.col.warns")}: {p.Warns}",
            $"{T("admin.col.skin")}: {SkinNameById(p.SkinId)}",
            p.Banned ? $"⛔ {T("admin.filter.banned")}" : string.Empty,
        });
        info.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 11,
            Foreground = (Brush)FindResource("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Text = details,
        });
        Grid.SetColumn(info, 0);
        grid.Children.Add(info);

        var actions = BuildAdminActions(p);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        return new Border
        {
            Background = (Brush)FindResource("GlassInner"),
            BorderBrush = p.Online ? (Brush)FindResource("NeonCyan") : (Brush)FindResource("GlassEdge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = grid,
        };
    }

    /// <summary>
    /// Кнопки действия игрока: ⚡ Кик · + $ (сумма в диалоге) · ⭐ VIP (дни в диалоге) ·
    /// 🎲 Ивент (id из белого списка) · Роль · Бан/Разбан. WrapPanel — 6 кнопок
    /// переносятся на вторую строку в узком окне.
    /// </summary>
    private WrapPanel BuildAdminActions(AdminPlayerDto p)
    {
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 340,
            Margin = new Thickness(10, 0, 0, 0),
        };
        actions.Children.Add(MakeAdminActionButton(T("admin.btn.kick"), (Brush)FindResource("NeonCyan"),
            enabled: p.Online, onClick: () => _ = RunAdminActionAsync(p, "kick")));
        actions.Children.Add(MakeAdminActionButton(T("admin.btn.cash"), (Brush)FindResource("NeonMint"),
            enabled: true, onClick: () => _ = PromptAdminCashAsync(p), tooltip: T("admin.tooltip.cash")));
        actions.Children.Add(MakeAdminActionButton(T("admin.btn.vip"), (Brush)FindResource("AmberGold"),
            enabled: true, onClick: () => _ = PromptAdminVipAsync(p), tooltip: T("admin.tooltip.vip")));
        actions.Children.Add(MakeAdminActionButton(T("admin.btn.event"), (Brush)FindResource("CrimsonRed"),
            enabled: true, onClick: () => _ = PromptAdminEventAsync(p), tooltip: T("admin.tooltip.event")));
        actions.Children.Add(MakeAdminActionButton(T("admin.btn.role"), (Brush)FindResource("AmberGold"),
            enabled: true, onClick: () => _ = PromptAdminRoleAsync(p)));
        actions.Children.Add(MakeAdminActionButton(
            p.Banned ? T("admin.btn.unban") : T("admin.btn.ban"),
            p.Banned ? (Brush)FindResource("NeonMint") : (Brush)FindResource("CrimsonRed"),
            enabled: true, onClick: () => _ = ToggleAdminBanAsync(p)));
        return actions;
    }

    private Button MakeAdminActionButton(string content, Brush accent, bool enabled, Action onClick,
        string? tooltip = null)
    {
        var button = new Button
        {
            Content = content,
            Style = (Style)FindResource("GlassSmallButton"),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(8, 0, 0, 4),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            BorderBrush = accent,
            Foreground = enabled ? accent : (Brush)FindResource("TextMuted"),
            IsEnabled = enabled,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        if (!string.IsNullOrEmpty(tooltip))
            button.ToolTip = tooltip;
        if (enabled)
            button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>Клик по HWID — скопировать в буфер обмена (как бейдж HWID в профиле).</summary>
    private void CopyAdminHwid(string hwid)
    {
        if (string.IsNullOrEmpty(hwid))
            return;
        try
        {
            Clipboard.SetText(hwid);
            StatusText.Text = F("status.hwid_copied", hwid);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = T("status.clipboard_busy");
        }
    }

    /// <summary>Человекочитаемое имя роли (касты UiText skin.caste.*).</summary>
    private string RoleDisplayName(string role) => role switch
    {
        "creator" => T("skin.caste.creator"),
        "admin" => T("skin.caste.admin"),
        "moder" => T("skin.caste.moder"),
        "vip" => T("skin.caste.vip"),
        _ => T("skin.caste.player"),
    };

    /// <summary>Название скина по skin_id из каталога (fallback — «#id»).</summary>
    private string SkinNameById(int skinId)
    {
        var skin = _skins.FirstOrDefault(s => int.TryParse(s.Id, out int id) && id == skinId);
        if (skin is null)
            return $"#{skinId}";
        return _lang == UiLanguage.Ru ? skin.NameRu : skin.NameEn;
    }

    /// <summary>
    /// POST /admin/action: kick / givecash / vip / event / setrole / ban|unban →
    /// статус-тост + рефреш списка.
    /// </summary>
    private async Task RunAdminActionAsync(AdminPlayerDto p, string action, string? role = null,
        int? amount = null, int? days = null, string? eventId = null)
    {
        if (_adminApi is null)
            return;
        (bool ok, string message) = await _adminApi.SendActionAsync(
            action, uid: string.IsNullOrEmpty(p.Uid) ? null : p.Uid, hwid: p.Hwid,
            role: role, amount: amount, reason: $"Admin {action}",
            days: days, eventId: eventId);
        StatusText.Text = ok
            ? UiText.Format("admin.action.ok", _lang, message, p.Name)
            : UiText.Format("admin.action.failed", _lang, message);
        if (ok)
            await RefreshAdminAsync();
    }

    /// <summary>Циклическая смена роли (setrole): player → vip → moder → admin → player.</summary>
    private async Task PromptAdminRoleAsync(AdminPlayerDto p)
    {
        string next = p.Role switch
        {
            "player" => "vip",
            "vip" => "moder",
            "moder" => "admin",
            "admin" => "player",
            _ => p.Role, // creator не понижается.
        };
        if (next == p.Role)
        {
            StatusText.Text = UiText.Format("admin.action.failed", _lang, "creator");
            return;
        }
        await RunAdminActionAsync(p, "setrole", role: next);
    }

    /// <summary>Бан/разбан по HWID: unban — только hwid (контракт relay_monitor.py); ban — target uid/hwid.</summary>
    private async Task ToggleAdminBanAsync(AdminPlayerDto p)
    {
        if (string.IsNullOrEmpty(p.Hwid))
        {
            StatusText.Text = UiText.Format("admin.action.failed", _lang, "HWID —");
            return;
        }
        await RunAdminActionAsync(p, p.Banned ? "unban" : "ban");
    }

    /// <summary>
    /// Белый список хаос-ивентов: совпадает с relay_monitor.py EVENT_IDS и
    /// resources/leonida-events/server.lua (16 сценариев §4.4).
    /// </summary>
    private static readonly string[] AdminEventIds =
    {
        "hill_king", "sprint", "armored_truck", "cop_waves", "rare_car",
        "drift_king", "derby", "infected", "supply_drop", "blackout",
        "meteor_rain", "slippery_roads", "low_gravity", "car_explosions",
        "supercarsforall", "storm",
    };

    /// <summary>«+ $»: сумма из диалога (relay_monitor.py GIVECASH_MIN..GIVECASH_MAX = 1…10 000 000).</summary>
    private async Task PromptAdminCashAsync(AdminPlayerDto p)
    {
        string? raw = await PromptAdminValueAsync(
            UiText.Format("admin.prompt.cash", _lang, p.Name), "500");
        if (raw is null)
            return;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount)
            || amount < 1 || amount > 10_000_000)
        {
            StatusText.Text = T("admin.cash_invalid");
            return;
        }
        await RunAdminActionAsync(p, "givecash", amount: amount);
    }

    /// <summary>«⭐ VIP»: дни из диалога (relay_monitor.py VIP_DAYS_MIN..VIP_DAYS_MAX = 1…365).</summary>
    private async Task PromptAdminVipAsync(AdminPlayerDto p)
    {
        string? raw = await PromptAdminValueAsync(
            UiText.Format("admin.prompt.vip", _lang, p.Name), "30");
        if (raw is null)
            return;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days)
            || days < 1 || days > 365)
        {
            StatusText.Text = T("admin.vip_invalid");
            return;
        }
        await RunAdminActionAsync(p, "vip", days: days);
    }

    /// <summary>«🎲 Ивент»: выбор id из белого списка (adminq event → events:force).</summary>
    private async Task PromptAdminEventAsync(AdminPlayerDto p)
    {
        string? eventId = await PromptAdminValueAsync(
            T("admin.prompt.event"), "storm", AdminEventIds);
        if (string.IsNullOrEmpty(eventId))
            return;
        await RunAdminActionAsync(p, "event", eventId: eventId);
    }


    /// <summary>
    /// Модальный диалог ввода для админ-действий: options != null — выпадающий список
    /// (DarkCombo), иначе текстовое поле (GlassInput). Возвращает null при отмене/Esc/крестике.
    /// </summary>
    private Task<string?> PromptAdminValueAsync(string title, string initial, string[]? options = null)
    {
        string? result = null;
        var window = new Window
        {
            Title = T("admin.btn"),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.ToolWindow,
            ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x14, 0x26)),
        };

        var root = new StackPanel { Width = 340, Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
        });

        TextBox? textBox = null;
        ComboBox? comboBox = null;
        if (options is null)
        {
            textBox = new TextBox
            {
                Text = initial,
                Style = (Style)FindResource("GlassInput"),
                FontSize = 12.5,
                Height = 32,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            root.Children.Add(textBox);
        }
        else
        {
            comboBox = new ComboBox
            {
                ItemsSource = options,
                Style = (Style)FindResource("DarkCombo"),
                ItemContainerStyle = (Style)FindResource("DarkComboItem"),
                SelectedIndex = Math.Max(0, Array.IndexOf(options, initial)),
                FontSize = 12.5,
                Height = 32,
                Margin = new Thickness(0, 10, 0, 0),
            };
            root.Children.Add(comboBox);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var apply = new Button
        {
            Content = T("admin.prompt.apply"),
            Style = (Style)FindResource("GlassSmallButton"),
            Height = 30,
            Padding = new Thickness(16, 0, 16, 0),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            BorderBrush = (Brush)FindResource("NeonCyan"),
            Foreground = (Brush)FindResource("NeonCyan"),
            IsDefault = true,
        };
        var cancel = new Button
        {
            Content = T("admin.prompt.cancel"),
            Style = (Style)FindResource("GlassSmallButton"),
            Height = 30,
            Padding = new Thickness(16, 0, 16, 0),
            Margin = new Thickness(8, 0, 0, 0),
            FontSize = 11.5,
            BorderBrush = (Brush)FindResource("GlassEdge"),
            Foreground = (Brush)FindResource("TextSecondary"),
            IsCancel = true, // Esc / крестик → Close без результата (null).
        };
        apply.Click += (_, _) =>
        {
            result = comboBox is not null ? comboBox.SelectedItem as string : textBox?.Text.Trim();
            window.Close();
        };
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        window.Content = root;

        window.ShowDialog(); // модально: к моменту возврата диалог уже закрыт.
        return Task.FromResult(result);
    }


#if ADMIN_BUILD
    /// <summary>
    /// ADMIN_BUILD: переключатель «HWID: 00000000» — сохраняет prefs.ZeroHwid;
    /// HWID (бейдж, addon.ini, пакет авторизации) подменяется на 32 нуля при
    /// следующем запуске лаунчера. Сервер принимает нулевой HWID только у роли
    /// creator (leonida-core server.lua ZERO_HWID), иначе кик.
    /// </summary>
    private Task PersistZeroHwidAsync(bool enabled)
    {
        try
        {
            var prefs = _prefs.Load();
            prefs.ZeroHwid = enabled;
            _prefs.Save(prefs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"HWID-переключатель: {e.Message}";
            return Task.CompletedTask;
        }
        StatusText.Text = enabled
            ? "HWID: 00000000 — бейдж/addon.ini/авторизация подменены на 32 нуля (применится после перезапуска лаунчера)."
            : "HWID возвращён к аппаратному (MachineGuid).";
        return Task.CompletedTask;
    }
#endif
}
#endif