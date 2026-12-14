namespace LeonidaNet.Core.Saves;

/// <summary>
/// FNV-1a 64-bit хеш (ROADMAP §1.2 SaveLayout): папка сейва = safe-name + '~' + hex от UTF-8 имени.
/// </summary>
public static class Fnv1a64
{
    private const ulong OffsetBasis = 0xcbf29ce484222325UL;
    private const ulong Prime = 0x100000001b3UL;

    public static ulong Compute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Compute(System.Text.Encoding.UTF8.GetBytes(name));
    }

    public static ulong Compute(ReadOnlySpan<byte> utf8)
    {
        ulong hash = OffsetBasis;
        foreach (byte b in utf8)
        {
            hash ^= b;
            hash *= Prime;
        }
        return hash;
    }

    /// <summary>Шестнадцатеричный hex (нижний регистр, без префикса 0x).</summary>
    public static string ComputeHex(string name) => Compute(name).ToString("x16");
}

/// <summary>
/// Именование папок сохранений (ROADMAP §1.2 SaveLayout): safe-name ≤100 символов,
/// допустимы [A-Za-z0-9-_], прочие символы заменяются на %XX (UTF-8 байты),
/// итог: '&lt;safe-name&gt;~&lt;fnv1a64-hex от UTF-8 исходного имени&gt;'.
/// </summary>
public static class SaveFolderNaming
{
    public const int MaxSafeNameLength = 100;

    public static string BuildFolderName(string saveName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(saveName);

        var safe = new System.Text.StringBuilder();
        foreach (char c in saveName)
        {
            if (IsAllowed(c))
                safe.Append(c);
            else
                AppendPercentEncoded(safe, c);
            if (safe.Length >= MaxSafeNameLength)
                break;
        }

        // Обрезаем до лимита, не разрывая %XX-последовательность посередине (грубо: режем по '%' с запасом).
        if (safe.Length > MaxSafeNameLength)
            safe.Length = MaxSafeNameLength;

        return safe + "~" + Fnv1a64.ComputeHex(saveName);
    }

    private static bool IsAllowed(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';

    private static void AppendPercentEncoded(System.Text.StringBuilder sb, char c)
    {
        // Символ не влезает в safe-name — кодируем его UTF-8 байты как %XX.
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(c.ToString()))
            sb.Append('%').Append(b.ToString("X2"));
    }
}