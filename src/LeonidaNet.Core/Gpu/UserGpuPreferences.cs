using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Пользовательские GPU-предпочтения по приложениям (ROADMAP §3.1 п.3):
/// HKCU\Software\Microsoft\DirectX\UserGpuPreferences, имя значения = полный путь к exe,
/// данные = 'GpuPreference=&lt;N&gt;;' (1 = энергосбережение/iGPU, 2 = быстродействие/dGPU).
/// Пишем один раз: если значение уже есть (пользователь менял сам) — не трогаем.
/// </summary>
public static class UserGpuPreferences
{
    public const string KeyPath = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences";

    /// <summary>Возможные значения GpuPreference (настройки графики Windows).</summary>
    public const int PowerSaving = 1;
    public const int HighPerformance = 2;

    private static readonly Regex PreferenceRegex = new(
        @"GpuPreference=(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string FormatValue(int preference) => $"GpuPreference={preference};";

    /// <summary>Разбор 'GpuPreference=N;' → N; null, если строка отсутствует/повреждена.</summary>
    public static int? ParseValue(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return null;
        var match = PreferenceRegex.Match(data);
        return match.Success && int.TryParse(match.Groups[1].Value, out int preference)
            ? preference
            : null;
    }

    /// <summary>Все записи «путь к exe → GpuPreference» (повреждённые пропускаются).</summary>
    public static IReadOnlyDictionary<string, int> ReadAll(IRegistryStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string valueName in store.GetValueNames(KeyPath))
        {
            int? preference = ParseValue(store.ReadValue(KeyPath, valueName));
            if (preference is not null)
                result[valueName] = preference.Value;
        }
        return result;
    }

    /// <summary>
    /// Однократная запись GpuPreference=2 (high-performance) для exePath (ROADMAP §3.1 п.3).
    /// Возвращает true, если значение записано; false — если уже существовало (выбор пользователя не перезаписываем).
    /// </summary>
    public static bool EnsureHighPerformance(IRegistryStore store, string exePath)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        if (store.ReadValue(KeyPath, exePath) is not null)
            return false; // значение уже есть — пользователь мог задать его сам
        store.WriteString(KeyPath, exePath, FormatValue(HighPerformance));
        return true;
    }
}