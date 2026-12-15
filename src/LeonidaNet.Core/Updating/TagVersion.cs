namespace LeonidaNet.Core.Updating;

/// <summary>
/// Сравнение тегов GitHub-релизов вида 'vMAJOR[.MINOR[.PATCH]]' для тихого автообновления:
/// 'v2.5' == 'v2.5.0', 'v2.10' &gt; 'v2.9'. Суффиксы после нечисловой части ('-beta') игнорируются;
/// нераспознанный тег → TryParse == false (тогда IsNewer не трогает установленное).
/// </summary>
public readonly record struct TagVersion : IComparable<TagVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    private TagVersion(int major, int minor, int patch)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    public static bool TryParse(string? tag, out TagVersion result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        string s = tag.Trim().TrimStart('v', 'V');
        string[] parts = s.Split('.', '-', '+', '_', ' ');
        int[] nums = new int[3];
        int filled = 0;
        foreach (string part in parts)
        {
            if (filled == 3)
                break;
            if (part.Length == 0)
                continue;
            if (!int.TryParse(part, out int n) || n < 0)
                break; // нечисловая часть — дальше идёт суффикс ('v2.5-beta' → 2.5.0)
            nums[filled++] = n;
        }

        if (filled == 0)
            return false;
        result = new TagVersion(nums[0], nums[1], nums[2]);
        return true;
    }

    public int CompareTo(TagVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        return Patch.CompareTo(other.Patch);
    }

    /// <summary>
    /// True, если candidate строго новее installed. Установленная версия не распознана
    /// (нет маркера/мусор) → true (компонент считается устаревшим и ставится заново).
    /// Кандидат не распознан → false (ничего не ломаем).
    /// </summary>
    public static bool IsNewer(string? candidateTag, string? installedTag)
    {
        if (!TryParse(candidateTag, out TagVersion candidate))
            return false;
        if (!TryParse(installedTag, out TagVersion installed))
            return true;
        return candidate.CompareTo(installed) > 0;
    }
}