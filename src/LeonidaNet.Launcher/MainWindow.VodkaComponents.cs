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
    /// Полноценная сессия докачки runtime-компонентов (D3D12 / SDL3 / DLSS): та же единая
    /// панель прогресса с %/МБ и кнопка «⏹ Остановить», что и у «⬇ Скачать». Используется
    /// «⬇ Скачать» (путь без сборки), шагом 2 «▶ ИГРАТЬ В 1 КЛИК» и «🛠 Починить».
    /// Отмена мгновенно прерывает загрузку, временные файлы удаляются, кнопки разблокируются.
    /// force=true («🛠 Починить») — не выходить по «всё уже на месте»: отсутствующие файлы
    /// (их удаляет вызывающий) докачиваются заново со сверкой SHA-256.
    /// </summary>
    private async Task InstallVodkaComponentsAsync(string folder, bool force = false)
    {
        VodkaComponentPlan plan = BuildComponentPlan();
        if (!force && VodkaComponentsInstaller.AllFilesPresent(folder, plan))
            return; // всё уже на месте — быстрый выход без сети.

        // Сессия уже открыта (скачивание сборки) — не перехватываем панель/CTS у владельца.
        if (_downloading || _downloadCts is not null)
            return;

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        _downloading = true;
        StatusText.Text = T("download.components_pending");
        SetDownloadPhase(T("download.components_pending"));
        SetDownloadingUi(true); // единая панель: полоса с % + «⏹ Остановить».
        try
        {
            VodkaInstallSummary summary = await InstallComponentsCoreAsync(folder, plan, cts.Token,
                new Progress<DownloadProgress>(p => UpdateDownloadProgress(p.DoneBytes, p.TotalBytes)));

            if (summary.AllInstalled)
            {
                // Корень игры — только минимальный набор загрузчика (best-effort).
                TryCleanupGameRoot(folder);
                StatusText.Text = T("download.components_ok");
                return;
            }

            ShowToast(FormatComponentsFailed(summary), isError: true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // «⏹ Остановить»: temp-каталоги и .part-файлы уже удалены установщиком (finally);
            // в папку игры ничего не попало без сверки SHA-256. Кнопки разблокируются в своём finally.
            StatusText.Text = T("download.cancelled");
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowToast(F("download.components_failed", ex.Message), isError: true);
        }
        finally
        {
            _downloading = false;
            cts.Dispose();
            _downloadCts = null;
            SetDownloadingUi(false);
            // Состояние «✔ Скачано»/активности кнопки «⬇ Скачать» следует за наличием компонентов.
            UpdateUpdateButton();
        }
    }

    /// <summary>
    /// Компоненты внутри УЖЕ открытой сессии загрузки (скачивание сборки через «⬇ Скачать»
    /// или «▶ ИГРАТЬ В 1 КЛИК»): делят тот же прогресс-бар с % и «⏹ Остановить»,
    /// но не трогают состояние сессии и блокировку кнопок (ими владеет вызывающая сессия).
    /// </summary>
    private async Task InstallComponentsInSessionAsync(string folder, CancellationToken ct)
    {
        VodkaComponentPlan plan = BuildComponentPlan();
        if (VodkaComponentsInstaller.AllFilesPresent(folder, plan))
            return;

        VodkaInstallSummary summary = await InstallComponentsCoreAsync(folder, plan, ct,
            new Progress<DownloadProgress>(p => UpdateDownloadProgress(p.DoneBytes, p.TotalBytes)));
        if (!summary.AllInstalled)
            ShowToast(FormatComponentsFailed(summary), isError: true);
    }

    /// <summary>Ядро установки компонентов: скачивание с прогрессом и отменой по переданному токену.</summary>
    private async Task<VodkaInstallSummary> InstallComponentsCoreAsync(
        string folder, VodkaComponentPlan plan, CancellationToken ct, IProgress<DownloadProgress> progress)
    {
        using var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var installer = new VodkaComponentsInstaller(new BuildDownloader(downloadHttp));
        return await installer.InstallAsync(folder, plan,
            status: new Progress<string>(name => SetDownloadPhase(F("download.component_status", name))),
            ct: ct,
            progress: progress);
    }

    private string FormatComponentsFailed(VodkaInstallSummary summary) =>
        F("download.components_failed", string.Join("; ", summary.Results
            .Where(r => !r.Installed)
            .Select(r => r.Error is null ? r.Name : $"{r.Name}: {r.Error}")));

    // ---------- «🗑 Удалить сборку и мод» ----------

    private void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = GameFolderBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = T("status.need_folder_short");
            return;
        }
        // Подтверждение тостом (§2: вместо MessageBox): удаляем _LeonidaNet + внедрённые файлы,
        // сейвы игрока возвращаются из последнего бэкапа .before-leonidanet. Запущенная игра
        // НЕ блокирует удаление — UninstallGameBuild сам закрывает vodka/game_scarlett_master
        // и освобождает занятые .part-файлы.
        ShowConfirmToast(T("toast.uninstall_confirm"), onYes: () => UninstallGameBuild(folder), onNo: null);
    }

    /// <summary>
    /// «🗑 Удалить сборку и мод» после подтверждения: сначала освобождаем папку игры —
    /// отменяем активную загрузку (_downloadCts) и ждём 300 мс, закрываем зависшие
    /// vodka/game_scarlett_master, удаляем остаточные .part/.tmp-файлы (до 3 ретраев
    /// с задержкой для занятых) — и только потом полная зачистка + восстановление сейвов.
    /// </summary>
    private async void UninstallGameBuild(string folder)
    {
        try
        {
            // 1) Отменить активную сессию загрузки — освобождаем .part-файлы.
            _downloadCts?.Cancel();
            await Task.Delay(300);
            await WaitForDownloadSessionToCloseAsync();

            // 2) Закрыть зависшие игру/раннер — освобождаем файлы папки игры.
            KillGameProcesses();
            await Task.Delay(300);

            // 3) Удалить остаточные .part/.tmp-файлы (до 3 ретраев с задержкой для занятых).
            BuildCleanup.DeleteTempArtifacts(folder);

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