namespace LeonidaNet.Core.Gpu;

/// <summary>Ошибка доступа к реестру Windows (WinRegistryStore).</summary>
public class RegistryAccessException : Exception
{
    public RegistryAccessException(string message) : base(message)
    {
    }

    public RegistryAccessException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// Абстракция доступа к реестру Windows — для тестируемости GPU-детекта и UserGpuPreferences.
/// Формат пути: 'ROOT\подключ', где ROOT ∈ {HKLM, HKCU, HKCR} (регистр не важен, '/' тоже принимается).
/// </summary>
public interface IRegistryStore
{
    /// <summary>Имена вложенных ключей (напр. '0000'..'000N' в class-ключе). Пустой список, если ключа нет.</summary>
    IReadOnlyList<string> GetSubKeyNames(string path);

    /// <summary>Имена значений ключа (значение по умолчанию без имени не включается).</summary>
    IReadOnlyList<string> GetValueNames(string path);

    /// <summary>Прочитать значение (REG_SZ/REG_EXPAND_SZ → текст; REG_QWORD → строка числа); null, если значения или ключа нет.</summary>
    string? ReadValue(string path, string valueName);

    /// <summary>Записать строковое значение (REG_SZ); несуществующие вложенные ключи создаются.</summary>
    void WriteString(string path, string valueName, string value);

    /// <summary>Удалить ключ со всеми вложенными ключами и значениями; несуществующий ключ — не ошибка.</summary>
    void DeleteKey(string path);
}