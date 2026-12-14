namespace LeonidaNet.Core.Skins;

/// <summary>
/// Роли игроков (ROADMAP §3.5, §4.1): player/vip/moder/admin/creator.
/// Селектор скинов в лаунчере — вкладки по группам ролей; «Эксклюзив» неактивна без роли creator.
/// </summary>
public static class SkinRoles
{
    public const string Player = "player";
    public const string Vip = "vip";
    public const string Moder = "moder";
    public const string Admin = "admin";
    public const string Creator = "creator";

    /// <summary>Порядок вкладок UI (§3.5): Гражданские, Мафиозные, Полиция, Спецназ, Эксклюзив.</summary>
    public static readonly string[] TabOrder = { Player, Vip, Moder, Admin, Creator };

    public static string TabTitle(string role) => role switch
    {
        Player => "Гражданские",
        Vip => "Мафиозные",
        Moder => "Полиция",
        Admin => "Спецназ",
        Creator => "Эксклюзив",
        _ => role,
    };

    /// <summary>Группа скинов, разрешённая роли (валидируется сервером при /skin, §4.1).</summary>
    public static SkinGroup AllowedGroup(string role) => role switch
    {
        Player => SkinGroup.Civilian,
        Vip => SkinGroup.Vip,
        Moder => SkinGroup.Police,
        Admin => SkinGroup.Swat,
        Creator => SkinGroup.Exclusive,
        _ => SkinGroup.Civilian,
    };
}

/// <summary>Группа скинов (§3.5).</summary>
public enum SkinGroup
{
    Civilian,
    Vip,
    Police,
    Swat,
    Exclusive,
}

/// <summary>Выбор скина игрока: id скина + роль, с которой он был выбран.</summary>
public sealed record SkinSelection(string SkinId, string Role);

/// <summary>
/// Выбор скина (§3.5): вкладка активна только если разрешена роли; «Эксклюзив» неактивна без creator.
/// Сохранение выбора — prefs-файл лаунчера (имя/путь задаёт UI-слой).
/// </summary>
public static class SkinSelector
{
    /// <summary>True, если вкладка-группа доступна выбранной роли (§3.5).</summary>
    public static bool IsGroupAvailable(string role, SkinGroup group) =>
        SkinRoles.AllowedGroup(role) == group;

    /// <summary>Проверить и применить выбор скина; чужая группа → false (сервер валидирует так же, §4.1).</summary>
    public static SkinSelection? TrySelect(string role, string skinId, SkinGroup group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentException.ThrowIfNullOrWhiteSpace(skinId);
        if (!IsGroupAvailable(role, group))
            return null;
        return new SkinSelection(skinId, role);
    }
}