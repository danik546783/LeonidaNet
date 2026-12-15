using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LeonidaNet.Core.Net;

/// <summary>Результат read-only UDP-пробы релея: онлайн-флаг и время round-trip в мс.</summary>
public readonly record struct RelayProbeResult(bool Online, long RoundtripMs);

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
    /// Синхронный: вызывать из фонового потока (UI-код оборачивает в Task.Run).
    /// </summary>
    public static RelayProbeResult Probe(string host, int port, long requestId, int timeoutMs = 700)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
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
            udp.Send(payload, payload.Length, host, port);
            IPEndPoint remote = new(System.Net.IPAddress.Any, 0);
            udp.Receive(ref remote); // любой валидный ответ = релеи живы
            sw.Stop();
            return new RelayProbeResult(true, Math.Max(0, sw.ElapsedMilliseconds));
        }
        catch (SocketException)
        {
            // Таймаут/недоступность — офлайн (без исключений в UI).
            return new RelayProbeResult(false, -1);
        }
        catch (ObjectDisposedException)
        {
            return new RelayProbeResult(false, -1);
        }
    }
}