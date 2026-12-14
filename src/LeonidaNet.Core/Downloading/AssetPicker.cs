using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Выбор asset из релиза по точному имени или glob-паттерну ('Menyoo-DX12-*.zip' из manifest.mod).
/// Сравнение регистронезависимое; неоднозначный glob — ошибка (просим уточнить паттерн).
/// </summary>
public static class AssetPicker
{
    public static GitHubAsset Pick(IEnumerable<GitHubAsset> assets, string nameOrPattern, string context)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(nameOrPattern);

        var list = assets.ToList();
        if (list.Count == 0)
            throw new DownloadException($"[{context}] в релизе нет ни одного asset.");

        // Точное имя (без wildcard-символов) — регистронезависимое равенство.
        if (!nameOrPattern.Contains('*') && !nameOrPattern.Contains('?'))
        {
            var exact = list.FirstOrDefault(a =>
                string.Equals(a.Name, nameOrPattern, StringComparison.OrdinalIgnoreCase));
            if (exact is null)
                throw new DownloadException(
                    $"[{context}] asset '{nameOrPattern}' не найден. Доступны: {Describe(list)}.");
            return exact;
        }

        var regex = GlobToRegex(nameOrPattern);
        var matches = list.Where(a => regex.IsMatch(a.Name)).ToList();
        if (matches.Count == 0)
            throw new DownloadException(
                $"[{context}] ни один asset не подходит под паттерн '{nameOrPattern}'. Доступны: {Describe(list)}.");
        if (matches.Count > 1)
            throw new DownloadException(
                $"[{context}] паттерн '{nameOrPattern}' неоднозначен, найдено {matches.Count}: " +
                $"{Describe(matches)}. Уточните паттерн в manifest.json.");
        return matches[0];
    }

    /// <summary>Glob → regex: экранируем всё, затем '*' → '.*', '?' → '.' (один символ).</summary>
    private static Regex GlobToRegex(string glob)
    {
        var escaped = Regex.Escape(glob).Replace("\\*", ".*").Replace("\\?", ".");
        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    private static string Describe(List<GitHubAsset> assets) =>
        string.Join(", ", assets.Select(a => a.Name));
}