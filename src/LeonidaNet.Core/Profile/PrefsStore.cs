using System.Text.Json;

namespace LeonidaNet.Core.Profile;

/// <summary>
/// Локальные настройки игрока (сохраняются между перезапусками — правило AGENTS.md п.4):
/// prefs.json в каталоге профиля лаунчера (по умолчанию %LOCALAPPDATA%\LeonidaNet).
/// Базовый каталог инжектится — тестируемость через TempDir.
/// </summary>
public sealed class LauncherPrefs
{
    public string? Nickname { get; set; }
    public string? GameFolder { get; set; }

    /// <summary>Выбранный скин персонажа (§3.5).</summary>
    /// <summary>Пресет телосложения 1–5 (карточка профиля §7.2; синхронизируется с сервером командой /weight).</summary>
    public int? BodyWeight { get; set; }

    /// <summary>Пресет стиля одежды 1–5 (карточка профиля §7.2; синхронизируется с сервером командой /style).</summary>
    public int? ClothStyle { get; set; }
    public string? SkinId { get; set; }

    /// <summary>Язык интерфейса: 'ru' (по умолчанию) или 'en' — сохраняется между перезапусками.</summary>
    public string? Language { get; set; }

    /// <summary>
    /// Профиль консоли ('series-s' / 'series-x') для прямого запуска игры.
    /// null — авто: лаунчер ставит Series S при ≤8 ГБ VRAM и Series X при &gt;8 ГБ.
    /// </summary>
    public string? ConsoleProfile { get; set; }

    /// <summary>Режим интерфейса: 'beginner' (по умолчанию) или 'expert' — переключатель «Новичок | Эксперт» (сохраняется между перезапусками).</summary>
    public string? SkillLevel { get; set; }

    /// <summary>Запускать игру сразу после установки сборки (тумблер «Запустить после установки»; по умолчанию ВЫКЛ).</summary>
    public bool RunAfterInstall { get; set; }

    /// <summary>
    /// Тихое автообновление сборки/аддона/мода при запуске лаунчера (тумблер, по умолчанию ВКЛ).
    /// Сам лаунчер (self-update) обновляется ВСЕГДА, независимо от этого флага (решение владельца, 2026-12).
    /// </summary>
    public bool AutoUpdateEnabled { get; set; } = true;

    /// <summary>
    /// VRAM-профиль применён ('vodka.exe nvprofile' вернул 0 или 3 «нечего делать»): запуск
    /// в 1 клик («▶ ИГРАТЬ В 1 КЛИК») не будет снова запрашивать права администратора (UAC).
    /// По умолчанию false — применяется при первом запуске.
    /// </summary>
    public bool VramProfileApplied { get; set; }

    /// <summary>
    /// Зафиксированная игроком версия сборки: runnerId ('vodka') → тег GitHub-релиза.
    /// Отсутствует ключ = авто: лаунчер всегда берёт самую свежую версию.
    /// </summary>
    public Dictionary<string, string>? SelectedVersions { get; set; }

    /// <summary>
    /// Папка назначения для скачивания сборки: открывается диалогом при скачивании, если
    /// папка игры ещё не выбрана. Запоминается между запусками — стартовый каталог диалога.
    /// </summary>
    public string? BuildFolder { get; set; }

    /// <summary>
    /// ADMIN_BUILD-переключатель «HWID: 00000000» (Админ-панель): при true лаунчер
    /// подменяет HWID на нулевой (32 нуля — PlayerIdentity.ZeroHwidValue) в addon.ini,
    /// бейдже и пакете авторизации. На сервере нулевой HWID зарезервирован за creator.
    /// В публичной сборке переключателя нет и флаг всегда false.
    /// </summary>
    public bool ZeroHwid { get; set; }
}

/// <summary>Хранилище prefs: JSON-файл; отсутствующий/битый файл → дефолтные prefs (лаунчер не падает).</summary>
public sealed class PrefsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;

    public PrefsStore(string prefsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefsDirectory);
        Directory.CreateDirectory(prefsDirectory);
        _filePath = Path.Combine(prefsDirectory, "prefs.json");
    }

    /// <summary>Дефолтный каталог: %LOCALAPPDATA%\LeonidaNet.</summary>
    public static PrefsStore CreateDefault()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new PrefsStore(Path.Combine(baseDir, "LeonidaNet"));
    }

    public LauncherPrefs Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return new LauncherPrefs();
            return JsonSerializer.Deserialize<LauncherPrefs>(File.ReadAllText(_filePath)) ?? new LauncherPrefs();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LauncherPrefs(); // битый prefs — начинаем с чистых
        }
    }

    public void Save(LauncherPrefs prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(prefs, JsonOptions));
    }
}