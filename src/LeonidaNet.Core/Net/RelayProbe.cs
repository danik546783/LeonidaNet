using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LeonidaNet.Core.Net;

/// <summary>Результат read-only UDP-пробы релея: онлайн-флаг и время round-trip в мс.</summary>
public readonly record struct RelayProbeResult(bool Online, long RoundtripMs);

/// <summary>
/// Read-only UDP-проба доступности релея (AGENTS.md §Relay Protocol): короткий
/// статус-пакет с монотонным request_id (больший endianness); ответ в пределах
/// таймаута = онлайн, время round-trip = пинг. Пиры НЕ регистрируются.
/// </summary>
public static class RelayProbe
{
    /// <summary>Магическая сигнатура статус-пакта (read-only, без регистрации пиров).</summary>
    public static readonly byte[] StatusMagic = "LNPING"u8.ToArray();

    /// <summary>
    /// Отправить статус-пакет на relay и дождаться любого ответа в пределах таймаута.
    /// Синхронный: вызывать из фонового потока (UI-код оборачивает в Task.Run).
    /// </summary>
    public static RelayProbeResult Probe(string host, int port, long requestId, int timeoutMs = 700)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535)
            return new RelayProbeResult(false, -1);

        var payload = new byte[StatusMagic.Length + 8];
        StatusMagic.CopyTo(payload, 0);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(StatusMagic.Length), requestId);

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