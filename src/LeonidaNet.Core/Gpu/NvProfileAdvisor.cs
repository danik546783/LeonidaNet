namespace LeonidaNet.Core.Gpu;

/// <summary>Профиль консоли Xbox для прямого запуска игры (серия S — экономный, серия X — полный).</summary>
public enum ConsoleProfile
{
    /// <summary>Не задан — лаунчер подберёт по объёму VRAM.</summary>
    Auto,
    SeriesS,
    SeriesX,
}

/// <summary>
/// Умный VRAM-профиль NVIDIA: расчёт аргумента 'nv-profile --mb &lt;N&gt;' по объёму видеопамяти.
/// ≤8 ГБ (включая 6–8) → 1024 МБ; 10–12 ГБ → 2048 МБ; 16+ ГБ → 4096 МБ.
/// Используется кнопкой «Применить VRAM-профиль» и авто-профилем консоли при первом запуске.
/// </summary>
public static class NvProfileAdvisor
{
    /// <summary>Порог «до 8 ГБ включительно» в байтах.</summary>
    public const ulong EightGb = 8UL * 1024 * 1024 * 1024;

    /// <summary>Порог «16 ГБ и больше» в байтах.</summary>
    public const ulong SixteenGb = 16UL * 1024 * 1024 * 1024;

    /// <summary>
    /// Рекомендуемый размер пула VRAM для 'larp.exe nv-profile --mb &lt;N&gt;' по объёму VRAM (байты).
    /// 0/неизвестно → 1024 (консервативный профиль для карт ≤8 ГБ).
    /// </summary>
    public static int RecommendedPoolMb(ulong vramBytes)
    {
        if (vramBytes >= SixteenGb)
            return 4096;
        if (vramBytes > EightGb)
            return 2048; // 10–12 ГБ.
        return 1024;     // ≤8 ГБ (включая 6–8) и неизвестно.
    }

    /// <summary>Профиль консоли по умолчанию: Series S для карт ≤8 ГБ VRAM, Series X — для &gt;8 ГБ.</summary>
    public static ConsoleProfile DefaultConsoleProfile(ulong vramBytes) =>
        vramBytes > EightGb ? ConsoleProfile.SeriesX : ConsoleProfile.SeriesS;

    /// <summary>Аргумент '--console' для larp.exe по профилю консоли ('series-s' / 'series-x').</summary>
    public static string ConsoleArgument(ConsoleProfile profile) => profile switch
    {
        ConsoleProfile.SeriesX => "series-x",
        _ => "series-s",
    };

    /// <summary>Полная команда аргументов 'nv-profile --mb N' (для подсказки в UI и запуска).</summary>
    public static string BuildNvProfileCommand(ulong vramBytes) =>
        $"nv-profile --mb {RecommendedPoolMb(vramBytes)}";
}

/// <summary>
/// Объём системной памяти: GlobalMemoryStatusEx (kernel32) — для мягкого предупреждения
/// «Обнаружено ≤16 ГБ ОЗУ — рекомендуется профиль Series S и файл подкачки от 16 ГБ».
/// </summary>
public static class SystemMemoryInfo
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    /// <summary>Полный объём ОЗУ в байтах (0, если недоступно).</summary>
    public static ulong GetTotalPhysicalBytes()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref status) ? status.TotalPhys : 0UL;
        }
        catch (Exception)
        {
            return 0UL; // вне Windows / песочница — предупреждение просто не показываем.
        }
    }

    /// <summary>ОЗУ ≤ 16 ГБ? (0 = неизвестно → false, подсказку не показываем.)</summary>
    public static bool IsLowRam()
    {
        ulong total = GetTotalPhysicalBytes();
        return total > 0 && total <= 16UL * 1024 * 1024 * 1024;
    }
}