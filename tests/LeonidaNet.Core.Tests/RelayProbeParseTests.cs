using System.Text;
using LeonidaNet.Core.Net;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// RelayProbe.ParsePlayerCount: извлечение «&lt;online&gt;/&lt;max&gt;» из ответа релея.
/// Legacy PONG (20 байт: заголовок MYRL + nonce u32 + client_ms u64) числа не несёт.
/// </summary>
public class RelayProbeParseTests
{
    /// <summary>Собрать legacy PONG (заголовок 8 + эхо 12) с произвольным ASCII-хвостом.</summary>
    private static byte[] BuildPong(string tail = "")
    {
        var buf = new List<byte>();
        buf.AddRange(new byte[] { (byte)'M', (byte)'Y', (byte)'R', (byte)'L', 1, 15, 12, 0 });
        buf.AddRange(new byte[] { 1, 0, 0, 0 }); // nonce u32
        buf.AddRange(Encoding.Latin1.GetBytes("12345678")); // псевдо client_ms (8 байт)
        buf.AddRange(Encoding.ASCII.GetBytes(tail));
        return buf.ToArray();
    }

    [Theory]
    [InlineData("5/25", 5, 25)]
    [InlineData("0/25", 0, 25)]
    [InlineData("17/32", 17, 32)]
    public void TailWithCount_Parsed(string tail, int expectedOnline, int expectedMax)
    {
        var (online, max) = RelayProbe.ParsePlayerCount(BuildPong(tail));

        Assert.Equal(expectedOnline, online);
        Assert.Equal(expectedMax, max);
    }

    [Fact]
    public void LegacyPong_NoCount()
    {
        var (online, max) = RelayProbe.ParsePlayerCount(BuildPong());

        Assert.Null(online);
        Assert.Null(max);
    }

    [Fact]
    public void ShortResponse_NoCount()
    {
        // Менее 20 байт — даже legacy PONG не собран; парсер обязан вернуть null, не бросая.
        Assert.Null(RelayProbe.ParsePlayerCount(new byte[] { 1, 2, 3 }).Online);
    }

    [Fact]
    public void TailWithoutPattern_NoCount()
    {
        var (online, max) = RelayProbe.ParsePlayerCount(BuildPong("no-digits-here/"));

        Assert.Null(online);
        Assert.Null(max);
    }

    [Fact]
    public void DigitsWithoutSlash_NoCount()
    {
        var (online, max) = RelayProbe.ParsePlayerCount(BuildPong("12345"));

        Assert.Null(online);
        Assert.Null(max);
    }

    [Fact]
    public void TimestampDigitsInsideLegacyPayload_NotMisread()
    {
        // Цифровые ASCII-байты внутри первых 20 байт (эхо-timestamp) сканироваться не должны.
        var resp = BuildPong();
        resp[12] = (byte)'7'; // портим эхо-плейлоад «числом»
        resp[13] = (byte)'/';
        resp[14] = (byte)'9';

        Assert.Null(RelayProbe.ParsePlayerCount(resp).Online);
    }
}