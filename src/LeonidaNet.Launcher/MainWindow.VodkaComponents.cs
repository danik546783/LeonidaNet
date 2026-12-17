using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using LeonidaNet.Core.Downloading;
using LeonidaNet.Core.GameFolder;

namespace LeonidaNet.Launcher;

/// <summary>
/// Обязательные runtime-компоненты Vodka (D3D12 Agility SDK / SDL3 / NVIDIA DLSS):
/// те же версии, URL и SHA-256, что фиксирует оригинальный scripts\get-runtimes.ps1 пакета Vodka.
/// Ставятся автоматически после скачивания сборки, при «Починить» и при тихом автообновлении;
/// DLSS — только при NVIDIA GPU (_gpu.IsNvidia). Ошибки одного компонента не ломают остальные.
/// </summary>
public partial class MainWindow
{
    /// <summary>План компонентов под текущее железо: DLSS только для карт NVIDIA.</summary>
    private VodkaComponentPlan BuildComponentPlan() =>
        VodkaComponentsInstaller.BuildPlan(_gpu?.IsNvidia == true);

    /// <summary>
    /// Установка компонентов в папку игры (идемпотентно: файлы с верным SHA-256 пропускаются).
    /// Никогда не бросает: сбой сети/диска — красный Toast со списком компонентов и причиной.
    /// </summary>
    private async Task InstallVodkaComponentsAsync(string folder)
    {
        var plan = BuildComponentPlan();
        if (VodkaComponentsInstaller.AllFilesPresent(folder, plan))
            return; // всё уже на месте — быстрый выход без сети.

        try
        {
            using var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var installer = new VodkaComponentsInstaller(new BuildDownloader(downloadHttp));
            StatusText.Text = T("download.components_pending");

            VodkaInstallSummary summary = await installer.InstallAsync(folder, plan);
            if (summary.AllInstalled)
            {
                StatusText.Text = T("download.components_ok");
                return;
            }

            string failed = string.Join("; ", summary.Results
                .Where(r => !r.Installed)
                .Select(r => r.Error is null ? r.Name : $"{r.Name}: {r.Error}"));
            ShowToast(F("download.components_failed", failed), isError: true);
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowToast(F("download.components_failed", ex.Message), isError: true);
        }
        finally
        {
            // Состояние «✔ Скачано»/активности кнопки «⬇ Скачать» следует за наличием компонентов.
            UpdateUpdateButton();
        }
    }

    // ---------- «🗑 Удалить сборку и мод» ----------

    private void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        if (IsGameRunning())
        {
            ShowToast(T("toast.uninstall_running"), isError: true);
            return;
        }

        // Подтверждение тостом (§2: вместо MessageBox): удаляем _LeonidaNet + внедрённые файлы,
        // сейвы игрока возвращаются из последнего бэкапа .before-leonidanet.
        ShowConfirmToast(T("toast.uninstall_confirm"), onYes: () => UninstallGameBuild(folder), onNo: null);
    }

    private void UninstallGameBuild(string folder)
    {
        try
        {
            string profile = Path.Combine(AppContext.BaseDirectory, "profile");
            BuildUninstallResult result = BuildCleanup.UninstallBuild(folder, profile);
            StatusText.Text = F("toast.uninstall_ok", folder);
            UpdateStatusPills();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast(F("toast.uninstall_failed", ex.Message), isError: true);
        }
    }
}