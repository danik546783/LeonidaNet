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
        // Гражданские скины (1–16): доступны всем игрокам
        new(1,  "Гражданка-1", SkinGroup.Civilian),
        new(2,  "Гражданка-2", SkinGroup.Civilian),
        new(3,  "Гражданин-1", SkinGroup.Civilian),
        new(4,  "Гражданин-2", SkinGroup.Civilian),
        new(5,  "Уличный бизнесмен", SkinGroup.Civilian),
        new(6,  "Офисный клерк", SkinGroup.Civilian),
        new(7,  "Повар", SkinGroup.Civilian),
        new(8,  "Автомастер", SkinGroup.Civilian),
        new(9,  "Промоутер", SkinGroup.Civilian),
        new(10, "Деловая леди", SkinGroup.Civilian),
        new(11, "Туристка", SkinGroup.Civilian),
        new(12, "Студент-скейтер", SkinGroup.Civilian),
        new(13, "Спортсмен", SkinGroup.Civilian),
        new(14, "Продавец", SkinGroup.Civilian),
        new(15, "Бомж", SkinGroup.Civilian),
        new(16, "Охранник", SkinGroup.Civilian),
        // VIP-скины (101–112): роль ≥ vip
        new(101, "Дон «Круговорота»", SkinGroup.Vip),
        new(102, "Консольере", SkinGroup.Vip),
        new(103, "Телохранитель", SkinGroup.Vip),
        new(104, "Водитель картеля", SkinGroup.Vip),
        new(105, "Барон портовый", SkinGroup.Vip),
        new(106, "Криптомагнат", SkinGroup.Vip),
        new(107, "Переговорщик", SkinGroup.Vip),
        new(108, "Ночной клерк", SkinGroup.Vip),
        new(109, "Старый клан", SkinGroup.Vip),
        new(110, "Мессир", SkinGroup.Vip),
        new(111, "Тень порта", SkinGroup.Vip),
        new(112, "Легенда квартала", SkinGroup.Vip),
        // Полицейские/гос (201–206): роль ≥ moder
        new(201, "Полицейский", SkinGroup.Police),
        new(202, "Частный охранник", SkinGroup.Police),
        new(203, "Инспектор", SkinGroup.Police),
        new(204, "Агент федеральной службы", SkinGroup.Police),
        new(205, "Кинолог", SkinGroup.Police),
        new(206, "Полномочный агент", SkinGroup.Police),
        // SWAT/спецназ (301–306): роль ≥ admin
        new(301, "Штурмовик SWAT", SkinGroup.Swat),
        new(302, "Спецназовец", SkinGroup.Swat),
        new(303, "Снайпер", SkinGroup.Swat),
        new(304, "Диверсант", SkinGroup.Swat),
        new(305, "Командир SWAT", SkinGroup.Swat),
        new(306, "Агент IAA", SkinGroup.Swat),
        // Эксклюзив (401–408): только creator
        new(401, "Эксклюзив «Ночной Майами»", SkinGroup.Exclusive),
        new(402, "Эксклюзив «Рубин»", SkinGroup.Exclusive),
        new(403, "Эксклюзив «Закат»", SkinGroup.Exclusive),
        new(404, "Эксклюзив «Неон»", SkinGroup.Exclusive),
        new(405, "Эксклюзив «Волна»", SkinGroup.Exclusive),
        new(406, "Эксклюзив «Пальмы»", SkinGroup.Exclusive),
        new(407, "Эксклюзив «Легенда»", SkinGroup.Exclusive),
        new(408, "Эксклюзив «Тень города»", SkinGroup.Exclusive),
    };

    /// <summary>Скины конкретной группы (вкладка UI).</summary>
    public static IReadOnlyList<SkinItem> ForGroup(SkinGroup group) =>
        All.Where(s => s.Group == group).ToList();
}