using System.Runtime.InteropServices;

namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Реестр через P/Invoke advapi32 (без Microsoft.Win32.Registry NuGet-пакета).
/// Поддерживает REG_SZ/REG_EXPAND_SZ строки и REG_QWORD как инвариантную строку числа
/// (нужно для 'HardwareInformation.qwMemorySize' — полного VRAM на свежих драйверах).
/// </summary>
public sealed class WinRegistryStore : IRegistryStore
{
    private enum RegHive : uint
    {
        Hkcr = 0x80000000,
        Hkcu = 0x80000001,
        Hklm = 0x80000002,
    }

    private const int RegNone = 0;
    // KEY_READ (0x20019): запрос+перебор+read control. ВАЖНО: 0x0002 — это KEY_SET_VALUE (запись),
    // под запрос чтения HKLM без админ-прав даёт ERROR_ACCESS_DENIED (0x5) → краш лаунчера на старте.
    private const int RegKeyRead = 0x00020019;
    private const int RegKeyWrite = 0x00020006; // KEY_WRITE: для RegSetValueExW (WriteString).
    private const int RegOptionReferencedClasses = 0x00B0; // RESOURCES | WAS_SESSION_SNAPSHOT

    [DllImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string subKey, int options, int access, out IntPtr result);

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr hKey, string valueName, IntPtr reserved,
        out int dataType, byte[]? data, ref int dataSize);

    [DllImport("advapi32.dll", EntryPoint = "RegQueryInfoKeyW", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(IntPtr hKey, IntPtr classBuffer, ref int classSize,
        IntPtr securityDescriptor, out int subKeyCount, IntPtr maxSubKeyLen, IntPtr subKeyClassLen,
        out int valueCount, IntPtr maxValueLen, IntPtr maxValueCount, IntPtr securityDescriptorLength, IntPtr lastWrite);

    // Упрощённые обёртки: вложенные буферы (maxSubKeyLen и т.п.) для Enum* не нужны —
    // размеры берём константами (164/163 символов — заведомо достаточно).
    private static int QueryKeyInfo(IntPtr key, out int subKeyCount, out int valueCount)
    {
        int classSize = 0;
        return RegQueryInfoKeyW(key, IntPtr.Zero, ref classSize, IntPtr.Zero,
            out subKeyCount, IntPtr.Zero, IntPtr.Zero, out valueCount,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegEnumKeyExW", CharSet = CharSet.Unicode)]
    private static extern int RegEnumKeyExW(IntPtr hKey, int index, IntPtr nameBuffer, ref int nameSize,
        IntPtr reserved, IntPtr classBuffer, IntPtr classSize, IntPtr lastWrite);

    [DllImport("advapi32.dll", EntryPoint = "RegEnumValueW", CharSet = CharSet.Unicode)]
    private static extern int RegEnumValueW(IntPtr hKey, int index, IntPtr nameBuffer, ref int nameSize,
        IntPtr reserved, IntPtr dataType, IntPtr data, IntPtr dataSize);

    [DllImport("advapi32.dll", EntryPoint = "RegSetValueExW", CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(IntPtr hKey, string valueName, IntPtr reserved,
        int dataType, byte[] data, int dataSize);

    [DllImport("advapi32.dll", EntryPoint = "RegDeleteKeyExW", CharSet = CharSet.Unicode)]
    private static extern int RegDeleteKeyExW(IntPtr hKey, string subKey, int options, IntPtr reserved);

    [DllImport("advapi32.dll", EntryPoint = "RegCloseKey")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegCloseKey(IntPtr hKey);

    public IReadOnlyList<string> GetSubKeyNames(string path)
    {
        IntPtr key = OpenKey(path, access: RegKeyRead);
        try
        {
            // Сначала выясняем количество вложенных ключей (RegEnumKeyExW иначе вернёт ERROR_INSUFFICIENT_BUFFER).
            QueryKeyInfo(key, out int subKeyCount, out _);

            var result = new List<string>(Math.Max(subKeyCount, 0));
            for (int i = 0; i < subKeyCount; i++)
            {
                int nameSize = 164;
                IntPtr buffer = Marshal.AllocHGlobal(nameSize * 2);
                try
                {
                    int hr = RegEnumKeyExW(key, i, buffer, ref nameSize, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (hr != 0)
                        break; // 0x80070190 = ERROR_NO_MORE_ITEMS
                    result.Add(Marshal.PtrToStringUni(buffer)!);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return result;
        }
        finally
        {
            ReleaseKey(key);
        }
    }

    public IReadOnlyList<string> GetValueNames(string path)
    {
        IntPtr key = OpenKey(path, access: RegKeyRead);
        try
        {
            QueryKeyInfo(key, out _, out int valueCount);

            var result = new List<string>(Math.Max(valueCount, 0));
            for (int i = 0; i < valueCount; i++)
            {
                int nameSize = 163;
                IntPtr buffer = Marshal.AllocHGlobal(nameSize * 2);
                try
                {
                    int hr = RegEnumValueW(key, i, buffer, ref nameSize, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (hr != 0)
                        break;
                    result.Add(Marshal.PtrToStringUni(buffer)!);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return result;
        }
        finally
        {
            ReleaseKey(key);
        }
    }

    public string? ReadValue(string path, string valueName)
    {
        IntPtr key = OpenKey(path, access: RegKeyRead);
        try
        {
            int dataType = 0;
            int dataSize = 0;
            int hr = RegQueryValueExW(key, valueName, IntPtr.Zero, out dataType, null, ref dataSize);
            if (hr != 0)
                return null; // значение отсутствует

            // REG_QWORD (type 11): полный VRAM 'HardwareInformation.qwMemorySize' хранится именно так
            // на свежих драйверах NVIDIA; отдаём как инвариантную строку числа
            // (код-потребитель парсит результат ulong.TryParse).
            if (dataType == 11 /* REG_QWORD */)
            {
                if (dataSize < 8)
                    return null;
                byte[] qword = new byte[8];
                hr = RegQueryValueExW(key, valueName, IntPtr.Zero, out _, qword, ref dataSize);
                if (hr != 0)
                    return null;
                return BitConverter.ToUInt64(qword, 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (dataType != 1 /* REG_SZ */ && dataType != 2 /* REG_EXPAND_SZ */)
                return null;

            byte[] buffer = new byte[Math.Max(dataSize, 1)];
            hr = RegQueryValueExW(key, valueName, IntPtr.Zero, out dataType, buffer, ref dataSize);
            if (hr != 0)
                return null;

            string text = System.Text.Encoding.Unicode.GetString(buffer, 0, dataSize);
            int end = text.IndexOf('\0');
            return (end >= 0 ? text[..end] : text).TrimEnd('\0');
        }
        finally
        {
            ReleaseKey(key);
        }
    }

    public void WriteString(string path, string valueName, string value)
    {
        IntPtr key = OpenKey(path, access: RegKeyWrite);
        try
        {
            byte[] data = System.Text.Encoding.Unicode.GetBytes(value + "\0");
            int hr = RegSetValueExW(key, valueName, IntPtr.Zero, 1 /* REG_SZ */, data, data.Length);
            if (hr != 0)
                throw new RegistryAccessException($"RegSetValueExW вернул 0x{hr:X8} для '{path}\\{valueName}'.");
        }
        finally
        {
            ReleaseKey(key);
        }
    }

    public void DeleteKey(string path)
    {
        (string rootName, string subKey) = ParsePath(path);
        IntPtr rootKey = GetRootKey(rootName);
        try
        {
            int hr = RegDeleteKeyExW(rootKey, subKey, RegOptionReferencedClasses, IntPtr.Zero);
            if (hr != 0 && hr != 2 /* ERROR_FILE_NOT_FOUND */)
                throw new RegistryAccessException($"RegDeleteKeyExW вернул 0x{hr:X8} для '{path}'.");
        }
        finally
        {
            ReleaseKey(rootKey);
        }
    }

    private static IntPtr OpenKey(string path, int access)
    {
        (string rootName, string subKey) = ParsePath(path);
        IntPtr rootKey = GetRootKey(rootName);
        try
        {
            int hr = RegOpenKeyExW(rootKey, subKey, 0, access, out IntPtr key);
            if (hr != 0)
                throw new RegistryAccessException($"Не удалось открыть ключ реестра '{path}' (0x{hr:X8}).");
            return key;
        }
        finally
        {
            ReleaseKey(rootKey);
        }
    }

    private static IntPtr GetRootKey(string rootName) => rootName.ToUpperInvariant() switch
    {
        "HKLM" or "HKEY_LOCAL_MACHINE" => new IntPtr(unchecked((int)RegHive.Hklm)),
        "HKCU" or "HKEY_CURRENT_USER" => new IntPtr(unchecked((int)RegHive.Hkcu)),
        "HKCR" or "HKEY_CLASSES_ROOT" => new IntPtr(unchecked((int)RegHive.Hkcr)),
        _ => throw new ArgumentException($"Неизвестный ROOT в пути реестра: '{rootName}'."),
    };

    private static (string root, string subKey) ParsePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string normalized = path.Replace('/', '\\');
        int firstSeparator = normalized.IndexOf('\\');
        if (firstSeparator <= 0)
            throw new ArgumentException($"Путь реестра должен содержать ROOT и хотя бы один '\\' (получено '{path}').");
        return (normalized[..firstSeparator], normalized[(firstSeparator + 1)..]);
    }

    private static void ReleaseKey(IntPtr key)
    {
        if (key != IntPtr.Zero)
            RegCloseKey(key);
    }
}