namespace LeonidaNet.Core.Identity;

using LeonidaNet.Core.Gpu;

/// <summary>
/// Уникальный ID/HWID игрока (§3.7 п.2): MachineGuid из HKLM\SOFTWARE\Microsoft\Cryptography.
/// Копируемый бейдж для привязки/банов. Чтение через IRegistryStore (тестируемость).
/// </summary>
public static class PlayerIdentity
{
    public const string MachineGuidKeyPath = @"HKLM\SOFTWARE\Microsoft\Cryptography";
    public const string MachineGuidValueName = "MachineGuid";

    /// <summary>
    /// Резервный нулевой HWID (32 нуля; короткий вид бейджа «00000000») — только
    /// ADMIN_BUILD-переключатель «HWID: 00000000» (prefs.json → ZeroHwid).
    /// На сервере (leonida-core server.lua, ZERO_HWID) зарезервирован строго за
    /// ролью creator: не-создатель с этим HWID кикается при /auth и при входе.
    /// </summary>
    public const string ZeroHwidValue = "00000000000000000000000000000000";

    /// <summary>HWID из реестра (MachineGuid); при недоступности — стабильный fallback на основе ComputerName.</summary>
    public static string GetHwid(IRegistryStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            string? guid = store.ReadValue(MachineGuidKeyPath, MachineGuidValueName);
            if (!string.IsNullOrWhiteSpace(guid))
                return guid.Trim();
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or RegistryAccessException)
        {
            // Реестр недоступен (нет прав/ключа) — fallback ниже.
        }

        return "machine-" + Environment.MachineName
            .GetHashCode()
            .ToString("x8");
    }

    /// <summary>Короткий отображаемый вид бейджа (первые 8 символов в верхнем регистре).</summary>
    public static string FormatShort(string hwid) =>
        hwid.Length <= 8 ? hwid.ToUpperInvariant() : hwid[..8].ToUpperInvariant();

    /// <summary>
    /// Канонический HWID для серверных KV-ключей (AGENTS §4.0): GUID MachineGuid вида
    /// c3e06ca1-1f02-4db6-ae92-eda6f58cb2c4 нормализуется в 32 нижних hex без дефисов —
    /// та же форма, что ждёт leonida-core server.lua (normalize_hwid) и VPS relay_monitor.
    /// Невалидный ввод возвращается как есть (trim + lower), чтобы бейдж не ломался.
    /// </summary>
    public static string Canonicalize(string? hwid)
    {
        if (string.IsNullOrWhiteSpace(hwid))
            return string.Empty;
        string h = hwid.Trim().Replace("-", string.Empty).ToLowerInvariant();
        if (h.Length == 32 && h.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            return h;
        return hwid.Trim().ToLowerInvariant();
    }
}

/// <summary>
/// Ник игрока (§3.7, AGENTS.md): только латинские буквы/цифры/_/-, длина 3..24;
/// зарезервированные admin/creator-имена блокируются для обычных игроков.
/// </summary>
public static class NicknameValidator
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "creator", "admin", "administrator", "moder", "moderator", "system", "leonidanet",
    };

    public const int MinLength = 3;
    public const int MaxLength = 24;

    /// <summary>Валиден ли ник: [A-Za-z0-9_-]{3,24} и не зарезервирован (§4 AGENTS).</summary>
    public static bool IsValid(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return false;
        if (nickname.Length is < MinLength or > MaxLength)
            return false;
        if (!nickname.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
            return false;
        return !ReservedNames.Contains(nickname);
    }

    /// <summary>Подсказка об ошибке для UI («только латинские буквы» — DESIGN.md §5).</summary>
    public static string ErrorHint(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return "Ник не может быть пустым.";
        if (ReservedNames.Contains(nickname))
            return "Это зарезервированное имя — выбери другое.";
        if (!nickname.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
            return "Только латинские буквы, цифры, _ и -";
        return $"Ник должен быть от {MinLength} до {MaxLength} символов.";
    }
}