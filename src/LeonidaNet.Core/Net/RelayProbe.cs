using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace LeonidaNet.Core.Net;

/// <summary>
/// Результат read-only UDP-пробы релея: онлайн-флаг, round-trip в мс и (опционально)
/// число игроков из нового PONG («&lt;online&gt;/&lt;max&gt;»); null — релей число не отдал.
/// </summary>
public readonly record struct RelayProbeResult(
    bool Online,
    long RoundtripMs,
    int? Players = null,
    int? MaxPlayers = null);

/// <summary>
/// Read-only UDP-проба доступности релея (AGENTS.md §Relay Protocol): статус-пакет
/// MYRL v1 PING (kind=14; payload: nonce u32 + client_ms u64, LE). Ответ в пределах
/// таймаута = онлайн, время round-trip = пинг. Пиры НЕ регистрируются.
/// ВАЖНО: реальный menyoo-relay (MYRL v1) игнорирует не-протокольные пакеты
/// (например старый LNPING), поэтому проба обязана быть валидным MYRL-пакетом.
/// </summary>
public static class RelayProbe
{
    /// <summary>MYRL v1 заголовок PING: magic "MYRL" + ver=1 + kind=14 (PING) + payload_len=12 (u16 LE).</summary>
    public static readonly byte[] PingHeader = { (byte)'M', (byte)'Y', (byte)'R', (byte)'L', 1, 14, 12, 0 };

    /// <summary>
    /// Отправить статус-пакет на relay и дождаться любого ответа в пределах таймаута.
    /// Асинхронный (Task.Run в UI-коде больше не нужен); таймауты — SendTimeout/ReceiveTimeout UdpClient.
    /// </summary>
    public static async Task<RelayProbeResult> ProbeAsync(string host, int port, long requestId, int timeoutMs = 700)
    {
        if (string.IsNullOrWhiteSpace(host))
            return new RelayProbeResult(false, -1);
        if (port is < 1 or > 65535)
            return new RelayProbeResult(false, -1);

        var payload = new byte[PingHeader.Length + 12];
        PingHeader.CopyTo(payload, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(PingHeader.Length), (uint)(requestId & 0xFFFFFFFFL));
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(PingHeader.Length + 4), (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        try
        {
            using var udp = new UdpClient();
            udp.Client.SendTimeout = timeoutMs;
            udp.Client.ReceiveTimeout = timeoutMs;

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(payload, payload.Length, host, port).ConfigureAwait(false);
            var resp = await udp.ReceiveAsync().ConfigureAwait(false); // любой валидный ответ = релеи живы
            sw.Stop();
            var (players, max) = ParsePlayerCount(resp.Buffer); // новый PONG несёт «<online>/<max>»; старый — нет.
            return new RelayProbeResult(true, Math.Max(0, sw.ElapsedMilliseconds), players, max);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or ArgumentException)
        {
            // Таймаут/недоступность/невалидный host — офлайн (без исключений в UI).
            return new RelayProbeResult(false, -1);
        }
    }

    /// <summary>Длина legacy PONG: MYRL-заголовок (8) + эхо nonce u32 + client_ms u64 (12).</summary>
    public const int LegacyPongSize = 20;

    /// <summary>
    /// Вынуть «&lt;online&gt;/&lt;max&gt;» из ответа релея: новый PONG дописывает ASCII-хвост
    /// после legacy-плейлоада (20 байт), старый PONG числа не несёт → (null, null).
    /// Скан строго ПОСЛЕ первых 20 байт — случайные цифры в эхо-timestamp не ловим.
    /// </summary>
    public static (int? Online, int? Max) ParsePlayerCount(ReadOnlySpan<byte> resp)
    {
        int start = LegacyPongSize;
        if (resp.Length <= start)
            return (null, null);

        for (int i = start; i < resp.Length; i++)
        {
            if (resp[i] is < (byte)'0' or >(byte)'9')
                continue;
            int digitsStart = i;
            while (i < resp.Length && resp[i] is >= (byte)'0' and <= (byte)'9') i++;
            if (i >= resp.Length || resp[i] != (byte)'/' || i == digitsStart)
                continue;
            int slash = i++;
            int maxStart = i;
            while (i < resp.Length && resp[i] is >= (byte)'0' and <= (byte)'9') i++;
            if (i == maxStart)
                continue; // после «/» нет цифр — не паттерн «online/max»
            if (int.TryParse(resp.Slice(digitsStart, slash - digitsStart).ToArray(), out int online)
                && int.TryParse(resp.Slice(maxStart, i - maxStart).ToArray(), out int max))
                return (online, max);
        }
        return (null, null);
    }
}

/// <summary>Ответ VPS HTTP /status (deploy_vps/relay_monitor.py): живой счётчик игроков.</summary>
public sealed class RelayStatusResponse
{
    [JsonPropertyName("online")]
    public int Online { get; set; }

    [JsonPropertyName("max_players")]
    public int MaxPlayers { get; set; } = 25;

    [JsonPropertyName("ts")]
    public long Timestamp { get; set; }
}

/// <summary>Запрос POST /profile (аддон/лаунчер → VPS): внешний вид игрока по каноническому HWID.</summary>
public sealed class ProfileUploadRequest
{
    [JsonPropertyName("hwid")]
    public required string Hwid { get; set; }

    [JsonPropertyName("nickname")]
    public required string Nickname { get; set; }

    [JsonPropertyName("skin_id")]
    public int SkinId { get; set; }

    [JsonPropertyName("weight")]
    public int Weight { get; set; }

    [JsonPropertyName("style")]
    public int Style { get; set; }
}

/// <summary>
/// HTTP-клиент VPS relay_monitor (порт 27026): read-only GET /status для бейджа
/// «Игроки X/25» и POST /profile для синхронизации внешности. Все методы тихие —
/// ошибка сети не роняет UI (null / false), UI оставляет предыдущее состояние.
/// </summary>
public sealed class VpsApiClient
{
    private readonly HttpClient _http;

    public VpsApiClient(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>GET http://host:port/status → {online,max_players,ts}; null при недоступности.</summary>
    public async Task<RelayStatusResponse?> FetchStatusAsync(string host, int port, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync($"http://{host}:{port}/status", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;
            var payload = await resp.Content.ReadFromJsonAsync<RelayStatusResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (payload is null || payload.Online < 0)
                return null;
            return payload;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null; // VPS спит/перегружен — бейдж оставит предыдущие значения.
        }
    }

    /// <summary>POST http://host:port/profile {hwid,nickname,skin_id,weight,style} → true при 2xx.</summary>
    public async Task<bool> UploadProfileAsync(string host, int port, ProfileUploadRequest profile, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"http://{host}:{port}/profile", profile, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false; // best-effort: аддон перезапросит при следующем входе в мир.
        }
    }
}