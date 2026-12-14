namespace LeonidaNet.Core.StrictCoOp;

/// <summary>Результат проверки одного файла (§3.4 п.2).</summary>
public sealed record FileCheckResult(string RelativePath, FileCheckStatus Status, string? ActualSha256);

/// <summary>Статус проверки файла: ок / отсутствует / несовпадение SHA-256 / вне белого списка.</summary>
public enum FileCheckStatus
{
    Ok,
    Missing,
    Mismatch,
    NotWhitelisted,
}

/// <summary>Сводка проверки Strict Co-Op (§3.4).</summary>
public sealed record StrictCoOpReport(
    IReadOnlyList<FileCheckResult> Results,
    IReadOnlyList<string> QuarantinedFiles)
{
    public bool IsClean =>
        Results.All(r => r.Status == FileCheckStatus.Ok) && QuarantinedFiles.Count == 0;

    /// <summary>Файлы, требующие принудительной перекачки из manifest (§3.4 п.2).</summary>
    public IReadOnlyList<string> FilesToRedownload =>
        Results.Where(r => r.Status is FileCheckStatus.Missing or FileCheckStatus.Mismatch)
            .Select(r => r.RelativePath)
            .ToList();
}

/// <summary>
/// Проверка DLL/конфигов по SHA-256 (§3.4 п.2): сверка фиксированных хешей из manifest;
/// несовпадение/отсутствие → перекачка. Плейсхолдер «&lt;фикс&gt;» (не 64 hex) — сверка пропускается
/// (та же семантика, что RepoRef.IsSha256Pinned / BuildDownloader.IsSha256Pinned).
/// </summary>
public sealed class StrictCoOpVerifier
{
    /// <summary>Проверить файлы по списку (relativePath → ожидаемый SHA-256 или null/плейсхолдер).</summary>
    public IReadOnlyList<FileCheckResult> VerifyFiles(
        string gameFolder,
        IReadOnlyDictionary<string, string?> expectedHashes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentNullException.ThrowIfNull(expectedHashes);

        var results = new List<FileCheckResult>();
        foreach (var kv in expectedHashes)
        {
            string fullPath = Path.Combine(gameFolder, kv.Key);
            if (!File.Exists(fullPath))
            {
                results.Add(new FileCheckResult(kv.Key, FileCheckStatus.Missing, null));
                continue;
            }

            if (!LeonidaNet.Core.Downloading.BuildDownloader.IsSha256Pinned(kv.Value))
            {
                // Хеш не зафиксирован — считаем файл приемлемым (сверка пропускается).
                results.Add(new FileCheckResult(kv.Key, FileCheckStatus.Ok, null));
                continue;
            }

            string actual = LeonidaNet.Core.Downloading.BuildDownloader.ComputeSha256(fullPath);
            bool ok = string.Equals(actual, kv.Value, StringComparison.OrdinalIgnoreCase);
            results.Add(new FileCheckResult(kv.Key, ok ? FileCheckStatus.Ok : FileCheckStatus.Mismatch, actual));
        }
        return results;
    }

    /// <summary>
    /// Белый список посторонних .asi/.dll в корне папки игры (§3.4 п.4): все .asi и .dll,
    /// кроме whitelist-имён, перемещаются в карантин &lt;папка&gt;\.leonidanet-quarantine\.
    /// Возвращает имена перемещённых файлов.
    /// </summary>
    public IReadOnlyList<string> QuarantineStrayBinaries(
        string gameFolder,
        IReadOnlySet<string> whitelistedNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentNullException.ThrowIfNull(whitelistedNames);
        if (!Directory.Exists(gameFolder))
            return Array.Empty<string>();

        string quarantineDir = Path.Combine(gameFolder, ".leonidanet-quarantine");
        Directory.CreateDirectory(quarantineDir);

        var quarantined = new List<string>();
        foreach (string file in Directory.GetFiles(gameFolder, "*.asi").Concat(Directory.GetFiles(gameFolder, "*.dll")))
        {
            string name = Path.GetFileName(file);
            if (whitelistedNames.Contains(name))
                continue;

            string target = Path.Combine(quarantineDir, name);
            try
            {
                File.Move(file, target, overwrite: true);
                quarantined.Add(name);
            }
            catch (IOException)
            {
                // Файл занят игрой — пропускаем (не ломаем запуск).
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return quarantined;
    }

    /// <summary>Полная проверка (§3.4): хеши DLL/конфигов + карантин посторонних бинарников.</summary>
    public StrictCoOpReport RunFullCheck(
        string gameFolder,
        IReadOnlyDictionary<string, string?> expectedHashes,
        IReadOnlySet<string> whitelistedNames)
    {
        var results = VerifyFiles(gameFolder, expectedHashes);
        var quarantined = QuarantineStrayBinaries(gameFolder, whitelistedNames);
        return new StrictCoOpReport(results, quarantined);
    }
}

/// <summary>
/// Конфиг strict online-режима (§3.4 п.3, п.5): install_mode.txt=online, принудительная запись
/// [coop] player_name/relay_addr в menyooConfig.ini; open_key остаётся F7.
/// </summary>
public static class StrictCoOpConfig
{
    public const string InstallModeFileName = "install_mode.txt";
    public const string OnlineMode = "online";

    public const string MenyooConfigPath = @"menyooConfig.ini";
    public const string AutoJoinPath = @"menyooStuff\auto_join.json";
    public const string RelaysJsonPath = @"menyooStuff\relays.json";

    /// <summary>Записать install_mode.txt=online (§3.4 п.1).</summary>
    public static void WriteInstallMode(string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        File.WriteAllText(
            Path.Combine(gameFolder, InstallModeFileName),
            OnlineMode + Environment.NewLine);
    }

    /// <summary>
    /// Принудительно переписать [coop] player_name и relay_addr в menyooConfig.ini (§3.4 п.3);
    /// [settings] open_key=F7 не трогаем. Если секции нет — создать в конце файла.
    /// </summary>
    public static void RewriteCoopSection(string gameFolder, string playerName, string relayAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(relayAddress);

        string configPath = Path.Combine(gameFolder, MenyooConfigPath);
        var lines = File.Exists(configPath) ? File.ReadAllLines(configPath).ToList() : new List<string>();

        SetSectionValue(lines, "coop", "player_name", playerName);
        SetSectionValue(lines, "coop", "relay_addr", relayAddress);
        File.WriteAllLines(configPath, lines);
    }

    private static void SetSectionValue(List<string> lines, string section, string key, string value)
    {
        string lineToFind = $"{key}=";
        int sectionStart = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (sectionStart < 0)
        {
            // Секции нет — добавить в конец файла.
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }

        // Ищем ключ внутри секции (до следующей секции).
        int sectionEnd = lines.FindIndex(sectionStart + 1, l => l.TrimStart().StartsWith('['));
        if (sectionEnd < 0)
            sectionEnd = lines.Count;
        for (int i = sectionStart + 1; i < sectionEnd; i++)
        {
            if (lines[i].TrimStart().StartsWith(lineToFind, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return;
            }
        }
        lines.Insert(sectionEnd, $"{key}={value}");
    }

    /// <summary>Сгенерировать auto_join.json (ip:port сервера) и relays.json (адрес VPS) — §3.4 п.5.</summary>
    public static void WriteAutoJoin(string gameFolder, string serverIp, int serverPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        string stuffDir = Path.Combine(gameFolder, "menyooStuff");
        Directory.CreateDirectory(stuffDir);

        string autoJoin = $$"""
        {
          "ip": "{{serverIp}}",
          "port": {{serverPort}}
        }
        """;
        File.WriteAllText(Path.Combine(stuffDir, "auto_join.json"), autoJoin);

        string relays = $$"""
        {
          "relays": [
            { "host": "{{serverIp}}", "port": {{serverPort}} }
          ]
        }
        """;
        File.WriteAllText(Path.Combine(stuffDir, "relays.json"), relays);
    }
}