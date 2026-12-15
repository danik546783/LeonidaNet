namespace LeonidaNet.Core.Skins;

/// <summary>
/// Карточка скина персонажа: стабильный id (для prefs/сервера), имя, группа (§3.5)
/// и необязательный путь к фото-превью (assets/skins_img/&lt;id&gt;.png).
/// </summary>
public sealed record SkinItem(int Id, string Name, SkinGroup Group, string? Preview = null)
{
    /// <summary>
    /// Путь к фото-превью относительно папки лаунчера; файла может не быть
    /// (фотки ещё не отсняты) — UI покажет стилизованный силуэт.
    /// </summary>
    public string PreviewPath =>
        string.IsNullOrWhiteSpace(Preview) ? $"assets/skins_img/{Id}.png" : Preview.Trim();
}

/// <summary>
/// Каталог скинов лаунчера (§3.5): вкладки по группам ролей SkinRoles;
/// сервер при handshake перепроверяет группу (§4.1) — клиенту не доверяем.
/// </summary>
public static class SkinList
{
    public static readonly IReadOnlyList<SkinItem> All = new List<SkinItem>
    {
        new(1,  "Гражданка-1",  SkinGroup.Civilian),
        new(2,  "Гражданка-2",  SkinGroup.Civilian),
        new(3,  "Гражданин-1",  SkinGroup.Civilian),
        new(4,  "Гражданин-2",  SkinGroup.Civilian),
        new(10, "Мафиозо-1",    SkinGroup.Vip),
        new(11, "Мафиозо-2",    SkinGroup.Vip),
        new(20, "Полиция",      SkinGroup.Police),
        new(21, "ФБР",          SkinGroup.Police),
        new(30, "SWAT",         SkinGroup.Swat),
        new(31, "Спецназ",      SkinGroup.Swat),
        new(40, "Эксклюзив «Ночной Майами»", SkinGroup.Exclusive),
        new(41, "Эксклюзив «Закат»",         SkinGroup.Exclusive),
    };

    /// <summary>Скины конкретной группы (вкладка UI).</summary>
    public static IReadOnlyList<SkinItem> ForGroup(SkinGroup group) =>
        All.Where(s => s.Group == group).ToList();
}