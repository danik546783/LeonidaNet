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