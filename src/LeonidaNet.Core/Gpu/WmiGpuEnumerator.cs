namespace LeonidaNet.Core.Gpu;

/// <summary>Одна строка вывода Win32_VideoController (для разбора).</summary>
/// <param name="Name">Имя адаптера (Name).</param>
/// <param name="AdapterRam">AdapterRAM из WMI (байты; для &gt;4 ГБ часто uint-overflow).</param>
/// <param name="PnpDeviceId">PnPDeviceId вида PCI\VEN_10DE&amp;DEV_2D04.</param>
/// <param name="QwMemorySize">HardwareInformation.qwMemorySize из реестра (полный VRAM, байты).</param>
public sealed record WmiVideoControllerRow(
    string Name,
    ulong AdapterRam,
    string? PnpDeviceId,
    ulong? QwMemorySize);

/// <summary>
/// Третий (100% надёжный) уровень детекта GPU: Win32_VideoController через PowerShell
/// (CIM-провайдер WMI работает всегда, в отличие от DXGI на удалённых сессиях).
/// AdapterRAM у Win32_VideoController ограничен uint (4 ГБ), поэтому полный объём VRAM
/// дочитывается из реестра 'HardwareInformation.qwMemorySize' по PnPDeviceId.
/// </summary>
public sealed class WmiGpuEnumerator : IGpuEnumerator
{
    private readonly IRegistryStore? _registry;

    public WmiGpuEnumerator(IRegistryStore? registry = null)
    {
        _registry = registry;
    }

    /// <summary>Запуск PowerShell без окна; строки вывода разделены \n (инжектируется в тестах).</summary>
    public Func<string, string> ProcessRunner { get; set; } = RunPowerShell;

    public IReadOnlyList<GpuAdapter> Enumerate()
    {
        // Пайплайн: Name; PNPDeviceID; AdapterRAM — разделитель '|' внутри одной строки на адаптер.
        const string script =
            "Get-CimInstance Win32_VideoController | " +
            "ForEach-Object { \"$($_.Name)|$($_.PNPDeviceID)|$($_.AdapterRAM)\" }";

        string output;
        try
        {
            output = ProcessRunner(script);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new GpuDetectionException("WMI-детект GPU недоступен (PowerShell)", ex);
        }

        var result = new List<GpuAdapter>();
        foreach (WmiVideoControllerRow row in ParseOutput(output))
        {
            uint vendorId = 0, deviceId = 0;
            if (!TryParsePnpIds(row.PnpDeviceId, out vendorId, out deviceId))
                continue; // строка без PCI\VEN_XXXX&DEV_XXXX — пропускаем (виртуальные адаптеры).

            // Полный VRAM: qwMemorySize из реестра > AdapterRAM (uint, часто overflow при >4 ГБ).
            // Источник 1: Enum\PCI\<pnp>\0000; источник 2: Control\Class\{4d36e968-...}\000N по DriverDesc.
            ulong vram = row.AdapterRam;
            if (_registry is not null)
            {
                ulong? qw = (row.PnpDeviceId is not null ? ReadQwMemorySize(row.PnpDeviceId) : null)
                    ?? ReadClassQwMemorySize(row.Name.Trim());
                if (qw is > 0)
                    vram = qw.Value;
            }

            result.Add(new GpuAdapter(vendorId, deviceId, row.Name.Trim(), vram,
                (uint)result.Count, GpuAdapterSource.Wmi));
        }

        return result;
    }

    /// <summary>
    /// HardwareInformation.qwMemorySize по ключу PnPDeviceId:
    /// HKLM\SYSTEM\CurrentControlSet\Enum\PCI\&lt;key с '&amp;'&gt;\0000.
    /// </summary>
    private ulong? ReadQwMemorySize(string pnpDeviceId)
    {
        try
        {
            string escaped = pnpDeviceId.Replace("&", "&amp;");
            string path = @"HKLM\SYSTEM\CurrentControlSet\Enum\" + escaped + @"\0000";
            string? raw = _registry!.ReadValue(path, "HardwareInformation.qwMemorySize");
            if (raw is not null && ulong.TryParse(raw.Trim(), out ulong bytes) && bytes > 0)
                return bytes;
            return null;
        }
        catch (Exception)
        {
            return null; // ключа нет / доступ закрыт — остаёмся на AdapterRAM.
        }
    }

    /// <summary>
    /// Полный VRAM из Control\Class\{4d36e968-...}\000N по совпадению DriverDesc с именем адаптера.
    /// На свежих драйверах (проверено на RTX 5060) ключа Enum\PCI\...\0000 может не существовать вовсе,
    /// а HardwareInformation.qwMemorySize лежит именно в Class-ключе (тот же путь, что в
    /// _ref_repos/launcher-do-rafa/ldr-cli/ldr/sistema.py).
    /// </summary>
    private ulong? ReadClassQwMemorySize(string adapterName)
    {
        try
        {
            foreach (string subKey in _registry!.GetSubKeyNames(RegistryGpuEnumerator.DisplayClassKey))
            {
                // 'Properties' и ключи с особым ACL могут дать ACCESS_DENIED — пропускаем их,
                // не обрывая поиск по остальным ключам.
                try
                {
                    string path = RegistryGpuEnumerator.DisplayClassKey + "\\" + subKey;
                    string? desc = _registry.ReadValue(path, "DriverDesc");
                    if (desc is null || !string.Equals(desc.Trim(), adapterName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string? raw = _registry.ReadValue(path, "HardwareInformation.qwMemorySize");
                    if (raw is not null && ulong.TryParse(raw.Trim(), out ulong bytes) && bytes > 0)
                        return bytes;
                    return null; // класс-ключ найден, но qwMemorySize нет — остаёмся на AdapterRAM.
                }
                catch (RegistryAccessException)
                {
                    continue;
                }
            }
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Разбор вывода PowerShell (чистая функция — тестируется без запуска процессов).</summary>
    public static IReadOnlyList<WmiVideoControllerRow> ParseOutput(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var rows = new List<WmiVideoControllerRow>();
        foreach (string line in output.Split('\n'))
        {
            string trimmed = line.Trim().TrimEnd('\r');
            if (trimmed.Length == 0)
                continue;

            string[] parts = trimmed.Split('|');
            if (parts.Length < 3)
                continue;

            string name = parts[0].Trim();
            if (name.Length == 0)
                continue;

            string pnp = parts[1].Trim();
            ulong adapterRam = ulong.TryParse(parts[2].Trim(), out ulong ram) ? ram : 0UL;

            // qwMemorySize (полный VRAM) дочитывает Enumerate через реестр по PnPDeviceId.
            rows.Add(new WmiVideoControllerRow(name, adapterRam,
                pnp.Length > 0 ? pnp : null, null));
        }
        return rows;
    }

    /// <summary>Достать PCI VEN/DEV из PNPDeviceID 'PCI\VEN_10DE&amp;DEV_2D04\...'.</summary>
    public static bool TryParsePnpIds(string? pnpDeviceId, out uint vendorId, out uint deviceId)
    {
        vendorId = 0;
        deviceId = 0;
        if (string.IsNullOrWhiteSpace(pnpDeviceId))
            return false;

        int ven = pnpDeviceId.IndexOf("VEN_", StringComparison.OrdinalIgnoreCase);
        int dev = pnpDeviceId.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
        if (ven < 0 || dev < 0)
            return false;

        string? venHex = pnpDeviceId.Substring(ven + 4, 4);
        string? devHex = dev + 4 + 4 <= pnpDeviceId.Length
            ? pnpDeviceId.Substring(dev + 4, 4)
            : null;

        return uint.TryParse(venHex, System.Globalization.NumberStyles.HexNumber, null, out vendorId)
            && uint.TryParse(devHex, System.Globalization.NumberStyles.HexNumber, null, out deviceId);
    }

    /// <summary>Запустить PowerShell и вернуть stdout (CreateNoWindow, без профильного профиля).</summary>
    /// <remarks>
    /// Скрипт передаётся через -EncodedCommand (Base64 UTF-16LE): PowerShell получает его дословно,
    /// без разбора кавычек командным интерпретатором. Прямая передача -Command "..." ломалась:
    /// внутренние кавычки выедались, и '$($_.Name)|$($_.PNPDeviceID)' давал ParserError
    /// (ExpressionsMustBeFirstInPipeline) → пустой stdout → «GPU: не определена».
    /// </remarks>
    private static string RunPowerShell(string script)
    {
        string encoded = System.Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -NonInteractive -OutputFormat Text -EncodedCommand {encoded}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить powershell.exe.");
        string stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit(15_000);
        return stdout;
    }
}