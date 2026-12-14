namespace LeonidaNet.Core.DevMode;

/// <summary>
/// Режим локального тестирования dev.txt (ROADMAP §3.6): если файл лежит рядом с exe —
/// все подключения (relay, server, manifest) переключаются на 127.0.0.1, бейдж «DEV».
/// Формат файла (по строке): 'host:port' или только порт.
/// </summary>
public sealed class DevModeConfig
{
    public const string DevFileName = "dev.txt";

    /// <summary>Дефолтные порты из §3.6: relay 27019, server 27025.</summary>
    public const int DefaultRelayPort = 27019;
    public const int DefaultServerPort = 27025;

    public bool Enabled { get; private init; }

    /// <summary>Локальный host для всех подключений ('127.0.0.1').</summary>
    public string Host { get; private init; } = "127.0.0.1";

    public int RelayPort { get; private init; } = DefaultRelayPort;
    public int ServerPort { get; private init; } = DefaultServerPort;

    /// <summary>Признак DEV для бейджа в UI (§3.6).</summary>
    public string Badge => Enabled ? "DEV" : string.Empty;

    /// <summary>Endpoint relay для подключения: (host, port).</summary>
    public (string Host, int Port) RelayEndpoint => (Host, RelayPort);

    /// <summary>Endpoint сервера для подключения: (host, port).</summary>
    public (string Host, int Port) ServerEndpoint => (Host, ServerPort);

    public static DevModeConfig Disabled { get; } = new() { Enabled = false };

    /// <summary>Загрузить dev.txt рядом с exePath (например, AppContext.BaseDirectory). Нет файла → выключен.</summary>
    public static DevModeConfig LoadFromFile(string exeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exeDirectory);
        string path = System.IO.Path.Combine(exeDirectory, DevFileName);
        if (!System.IO.File.Exists(path))
            return Disabled;

        try
        {
            return Parse(System.IO.File.ReadAllText(path));
        }
        catch (IOException)
        {
            return Disabled; // битый/занятый файл — не включаем DEV.
        }
        catch (UnauthorizedAccessException)
        {
            return Disabled;
        }
    }

    /// <summary>Разобрать содержимое dev.txt (пустой/отсутствующий порт → дефолты 27019/27025).</summary>
    public static DevModeConfig Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        int? relayPort = null;
        int? serverPort = null;
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            // Форматы: 'порт', 'host:порт', 'relay=порт', 'server=порт'.
            if (line.StartsWith("relay=", StringComparison.OrdinalIgnoreCase))
                relayPort = ParsePort(line["relay=".Length..]) ?? relayPort;
            else if (line.StartsWith("server=", StringComparison.OrdinalIgnoreCase))
                serverPort = ParsePort(line["server=".Length..]) ?? serverPort;
            else if (int.TryParse(line, out int barePort))
                relayPort ??= barePort;
            else
            {
                int colon = line.LastIndexOf(':');
                if (colon > 0 && int.TryParse(line[(colon + 1)..], out int hostPort))
                    relayPort ??= hostPort;
            }
        }

        return new DevModeConfig
        {
            Enabled = true,
            Host = "127.0.0.1",
            RelayPort = relayPort ?? DefaultRelayPort,
            ServerPort = serverPort ?? DefaultServerPort,
        };
    }

    private static int? ParsePort(string text) =>
        int.TryParse(text.Trim(), out int port) && port is > 0 and <= 65535 ? port : null;
}