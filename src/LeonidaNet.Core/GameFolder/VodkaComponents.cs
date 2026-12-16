namespace LeonidaNet.Core.GameFolder;

/// <summary>
/// Один файл внутри компонента: куда положить в папке игры + источник (имя записи в zip
/// либо, когда ArchiveSha256 == null, полный URL файла) + ожидаемый SHA-256 результата.
/// </summary>
/// <param name="TargetRelativePath">Относительный путь в папке игры (например «D3D12\\D3D12Core.dll»).</param>
/// <param name="SourceEntryOrUrl">Имя записи внутри zip-архива либо прямой URL файла.</param>
/// <param name="Sha256">Ожидаемый SHA-256 извлечённого/скачанного файла (64 hex).</param>
public sealed record VodkaComponentFile(string TargetRelativePath, string SourceEntryOrUrl, string Sha256);

/// <summary>Один компонент обязательной runtime-библиотеки Vodka (D3D12 Agility SDK / SDL3 / DLSS).</summary>
/// <param name="Name">Человекочитаемое имя для статуса (RU/EN локализация на стороне UI).</param>
/// <param name="Url">Прямая ссылка на архив компонента (только HTTPS, проверяется в живом UI).</param>
/// <param name="ArchiveSha256">
/// SHA-256 архива; null — Url ведёт напрямую на файл (без архива), тогда SourceEntryOrUrl — полный URL файла.
/// </param>
/// <param name="Files">Файлы, которые нужно извлечь/скачать и разложить по папке игры.</param>
/// <param name="NvidiaOnly">true — компонент ставится только при NVIDIA GPU (DLSS).</param>
public sealed record VodkaComponent(
    string Name,
    string Url,
    string? ArchiveSha256,
    IReadOnlyList<VodkaComponentFile> Files,
    bool NvidiaOnly = false);

/// <summary>Готовый набор обязательных компонентов для скачивания.</summary>
public sealed record VodkaComponentPlan(string RunnerVersion, IReadOnlyList<VodkaComponent> Components);

/// <summary>Результат установки одного компонента.</summary>
/// <param name="Name">Имя компонента.</param>
/// <param name="Installed">true — файл установлен/уже на месте.</param>
/// <param name="Downloaded">true — компонент был реально скачан и распакован.</param>
/// <param name="Error">Текст ошибки (null при успехе).</param>
public sealed record VodkaComponentInstallResult(string Name, bool Installed, bool Downloaded, string? Error = null);

/// <summary>Список результатов установки всех компонентов.</summary>
public sealed record VodkaInstallSummary(IReadOnlyList<VodkaComponentInstallResult> Results)
{
    /// <summary>Все компоненты установлены (или уже лежали на месте).</summary>
    public bool AllInstalled => Results.All(r => r.Installed);
}