namespace LeonidaNet.Launcher;

/// <summary>
/// Встроенная в бинарник версия лаунчера — с ней сравнивается последний GitHub-релиз
/// (manifest.launcher → repo danik546783/LeonidaNet) для self-update с рестартом.
/// Синхронизируется с git-тегом (v2.5); по AGENTS.md версия НЕ повышается без явной
/// команды владельца на публикацию релиза.
/// </summary>
internal static class LauncherVersion
{
    public const string CurrentTag = "v2.5.0";
}