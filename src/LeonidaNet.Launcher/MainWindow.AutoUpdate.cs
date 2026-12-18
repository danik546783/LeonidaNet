using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Windows;
using LeonidaNet.Core.Downloading;
using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Manifest;
using LeonidaNet.Core.Updating;

namespace LeonidaNet.Launcher;

/// <summary>
/// Тихое автообновление при запуске (решение владельца, 2026-12, без участия игрока):
/// 1) self-update самого лаунчера — ВСЕГДА (manifest.launcher, rename-обмен + рестарт);
/// 2) сборка Vodka, аддон LeonidaNet_Addon.dll, мод Menyoo DX12 — только при тумблере
///    (prefs.AutoUpdateEnabled).
/// Защита данных игрока: prefs/сейвы — вне папки игры; в папке игры — protect-лист ModFileFilter.
/// Любой сбой сети/диска — только строка статуса; лаунчер работает как прежде, повтор — при
/// следующем запуске (стейджинг-замены доводятся до конца автоматически).
/// </summary>
public partial class MainWindow
{
    /// <summary>Идёт автообновление: ручное скачивание не должно конфликтовать за каталог сборки.</summary>
    private bool _autoUpdating;

    /// <summary>Прогресс тихих загрузок → единая полоска прогресса лаунчера (создаётся на UI-потоке).</summary>
    private IProgress<DownloadProgress>? _autoUpdateProgress;

    private IProgress<DownloadProgress> AutoUpdateProgress =>
        _autoUpdateProgress ??= new Progress<DownloadProgress>(p => UpdateDownloadProgress(p.DoneBytes, p.TotalBytes));

    // Стейджинг-каталоги внутри <папка игры>\_LeonidaNet\: сборка и мод.
    private const string VodkaStagingDirName = ".staging-vodka";
    private const string ModStagingDirName = ".staging-mod";

    /// <summary>Оркестрация при запуске. Никогда не бросает: каждый шаг самодостаточен.</summary>
    private async Task RunAutoUpdateAsync()
    {
        _autoUpdating = true;
        // Единая полоса прогресса видна сразу при запуске: «Проверка обновлений…» вместо
        // невидимой фоновой работы (ранее — только тихая строка статуса, лаунчер выглядел
        // «не работающим»). Кнопки при этом НЕ блокируются.
        BeginAutoUpdatePhase(T("auto.checking"));
        try
        {
            // 0) Очистка остатков предыдущего self-update ('…exe.old').
            if (Environment.ProcessPath is { } exePath)
                SelfUpdateSwap.TryCleanupOld(exePath);

            // 1) Self-update лаунчера — всегда, независимо от тумблера.
            if (await TrySelfUpdateAsync())
                return; // процесс перезапускается — дальнейшие шаги невозможны

            // 2) Сборка/аддон/мод — только при включённом тумблере.
            var prefs = _prefs.Load();
            if (!prefs.AutoUpdateEnabled)
                return;

            string? folder = prefs.GameFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return; // папка игры не выбрана — обновлять нечего

            LauncherManifest? manifest = LoadManifest();
            if (manifest is null)
                return;

            bool gameRunning = IsGameRunning();
            if (gameRunning)
                AutoStatus(T("auto.game_running"));

            // 3) Довести замену сборки, подготовленную при предыдущем запуске.
            if (!gameRunning)
                TryApplyPendingStagedSwap(folder);

            // 4) VPS-зеркало http://82.24.145.109:8088 (Часть 2 из 3): прямое пофайловое
            //    скачивание сборки/компонентов/мода БЕЗ .zip — manifest.json + files/SHA256SUMS.txt,
            //    сверка SHA-256, докачка только недостающих/изменённых файлов в папку игры.
            //    Зеркало недоступно (или игрок закрепил старую версию) — GitHub Releases (резерв).
            bool mirrored = await TrySyncFromMirrorAsync(folder, gameRunning);

            // 5) Сборка Vodka + мод Menyoo DX12 — только если зеркало не синхронизировалось.
            if (!mirrored)
            {
                await TryAutoUpdateVodkaAsync(manifest, folder, gameRunning);
                await TryAutoUpdateModAsync(manifest, folder, gameRunning);
            }

            // 6) Аддон (всегда GitHub: лежит рядом с .exe лаунчера, вне папки игры).
            // 7) Runtime-компоненты (идемпотентны по SHA-256: если зеркало их доставило — сети не требуется).
            await TryAutoUpdateAddonAsync(manifest, folder, gameRunning);
            await TryAutoInstallVodkaComponentsAsync(folder, gameRunning);
        }
        catch (Exception ex)
        {
            // Подстраховка: автообновление не должно ронять лаунчер ни при каком исходе.
            AutoStatus(F("auto.failed", ex.Message));
        }
        finally
        {
            EndAutoUpdatePhase();
            _autoUpdating = false;
        }
    }

    /// <summary>Строка статуса автообновления: не затираем прогресс ручного скачивания.</summary>
    private void AutoStatus(string text)
    {
        if (_downloading)
            return;
        StatusText.Text = text;
    }

    /// <summary>
    /// Показывает единую полосу прогресса (та же панель <see cref="DownloadPanel"/>, что у
    /// «⬇ Скачать») во время тихого автообновления: фаза + % + МБ. Кнопки НЕ блокируются;
    /// «⏹ Остановить» скрыт — тихие шаги доводятся до конца сами, игрок может играть параллельно.
    /// </summary>
    private void BeginAutoUpdatePhase(string phaseText)
    {
        _downloadPhaseText = phaseText;
        DownloadStatusText.Text = phaseText;
        _downloadPercent = 0;
        DownloadProgressFill.Width = 0;
        CancelDownloadButton.Visibility = Visibility.Collapsed;
        DownloadPanel.Visibility = Visibility.Visible;
    }

    /// <summary>Спрятать полосу автообновления; «⏹ Остановить» возвращён ручным сессиям.</summary>
    private void EndAutoUpdatePhase()
    {
        DownloadPanel.Visibility = Visibility.Collapsed;
        CancelDownloadButton.Visibility = Visibility.Visible;
    }

    /// <summary>Игра/раннер запущены → файлы папки игры заняты, обновления откладываются.</summary>
    private static bool IsGameRunning()
    {
        try
        {
            return Process.GetProcessesByName("game_scarlett_master").Length > 0
                || Process.GetProcessesByName("vodka").Length > 0;
        }
        catch (Exception)
        {
            return false; // сбой пробы — считаем, что не запущена
        }
    }

    /// <summary>vodka.exe в каталоге сборки: корень или bin\ (оба layout'а FindRunnerExeIn).</summary>
    private static bool HasVodkaExe(string dir) =>
        File.Exists(Path.Combine(dir, DirectLaunchSpec.VodkaExeName))
        || File.Exists(Path.Combine(dir, "bin", DirectLaunchSpec.VodkaExeName));

    // ---------- Self-update лаунчера (всегда) ----------

    /// <summary>
    /// Self-update лаунчера: последний стабильный релиз manifest.launcher против встроенной
    /// LauncherVersion.CurrentTag. Схема обмена работающего .exe: exe → exe.old, новый → exe,
    /// запуск новой версии и shutdown текущего (переименование работающего .exe в Windows разрешено).
    /// True — обновление установлено, процесс перезапускается (вызывающий должен немедленно завершиться).
    /// </summary>
    private async Task<bool> TrySelfUpdateAsync()
    {
        LauncherManifest? manifest = LoadManifest();
        RepoRef? launcherRef = manifest?.Launcher;
        if (launcherRef is null || string.IsNullOrWhiteSpace(launcherRef.Repo))
            return false;

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return false;

        try
        {
            string pattern = !string.IsNullOrWhiteSpace(launcherRef.Asset) ? launcherRef.Asset
                : !string.IsNullOrWhiteSpace(launcherRef.AssetPattern) ? launcherRef.AssetPattern
                : "*.exe";

            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(launcherRef.Repo, pattern);

            if (!TagVersion.IsNewer(release.TagName, LauncherVersion.CurrentTag))
                return false; // версия актуальна (или релизов нет — Resolve выше бросил бы)

            AutoStatus(F("auto.self_restarting", release.TagName));
            SetDownloadPhase(F("auto.self_updating", release.TagName));

            // Скачивание с неограниченным таймаутом в '<текущий exe>.new' — с полосой прогресса.
            string newPath = exePath + ".new";
            using (var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            {
                var downloader = new BuildDownloader(downloadHttp);
                await downloader.DownloadAsync(asset, newPath, launcherRef.Sha256, AutoUpdateProgress);
            }

            if (!SelfUpdateSwap.IsPeFile(newPath))
            {
                // Скачан не PE-файл — отказываемся устанавливаться (старая версия цела).
                TryDeleteFileSilently(newPath);
                return false;
            }

            SelfUpdateSwap.ApplyFileSwap(exePath, newPath);

            // Запуск новой версии и тихое завершение старой.
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath),
            };
            Process.Start(psi);
            Application.Current?.Shutdown();
            return true;
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException)
        {
            // Сети/диска/лимитов нет — продолжаем работать в старой версии.
            return false;
        }
    }

    private static void TryDeleteFileSilently(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ---------- Доведение стейджинг-замены сборки с предыдущего запуска ----------

    /// <summary>
    /// Если при предыдущем запуске сборка была скачана/распакована, но не заменена (шла игра) —
    /// довести замену до конца. Стейджинг валиден только с vodka.exe внутри.
    /// </summary>
    private void TryApplyPendingStagedSwap(string folder)
    {
        try
        {
            string buildDir = DirectLaunchSpec.GetBuildDir(folder);
            string staging = Path.Combine(Path.GetDirectoryName(buildDir)!, VodkaStagingDirName);

            if (!HasVodkaExe(staging))
                return;

            StagedSwap.Apply(staging, buildDir);
            StagedSwap.TryCleanupOld(buildDir);
            AutoStatus(T("auto.pending_applied"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Каталог занят или сбой диска — повтор при следующем запуске.
        }
    }

    // ---------- VPS-зеркало: прямое пофайловое скачивание (Часть 2 из 3) ----------

    /// <summary>
    /// protect-лист для пофайловой синхронизации зеркала: всё ВНЕ '_LeonidaNet\' проходит
    /// через ModFileFilter.IsProtected (сейвы data\, конфиги, маркеры, *.lock/*.log —
    /// NEVER перезаписываются содержимым зеркала). Файлы внутри '_LeonidaNet\' — наши
    /// (сборка Vodka, мод, staging) — зеркало их обновляет свободно.
    /// </summary>
    internal static bool ShouldSkipMirrorFile(string relativePath)
    {
        string top = relativePath.Replace('\\', '/').Split('/')[0];
        if (string.Equals(top, DirectLaunchSpec.LeonidaNetDirName, StringComparison.OrdinalIgnoreCase))
            return false;
        return ModFileFilter.IsProtected(relativePath);
    }

    /// <summary>
    /// Тихая синхронизация папки игры с VPS-зеркалом http://82.24.145.109:8088 (Часть 2 из 3):
    /// manifest.json + files/SHA256SUMS.txt → сверка SHA-256 локальных файлов → поштучная
    /// докачка только недостающих/изменённых сразу в папку игры (корень + '_LeonidaNet\'),
    /// БЕЗ промежуточного .zip и распаковки. True — синхронизация состоялась (вызывающий
    /// пропускает GitHub-шаги сборки/мода); false — зеркало недоступно, не доставило сборку
    /// или игрок закрепил старую версию: вызывающий откатывается на GitHub Releases (резерв).
    /// </summary>
    private async Task<bool> TrySyncFromMirrorAsync(string folder, bool gameRunning)
    {
        if (gameRunning || _downloading)
            return false; // каталог занят игрой / игрок качает вручную — повтор в след. запуске

        // Закреплённая игроком старая версия скачивается только с GitHub: зеркало всегда
        // отдаёт latest, подмена закреплённой версии был бы нарушена семантика выбора.
        var prefs = _prefs.Load();
        if (prefs.SelectedVersions is not null
            && prefs.SelectedVersions.TryGetValue("vodka", out string? pinned)
            && !string.IsNullOrWhiteSpace(pinned))
            return false;

        try
        {
            var client = new VpsMirrorClient(_http);
            MirrorManifest mirror = await client.FetchManifestAsync();
            string? version = mirror.EffectiveVersion;

            string phaseVersion = string.IsNullOrWhiteSpace(version) ? "VPS" : version;
            AutoStatus(F("auto.build_updating", phaseVersion));
            SetDownloadPhase(F("auto.build_updating", phaseVersion));

            await client.SyncAsync(
                folder,
                shouldSkip: ShouldSkipMirrorFile,
                progress: AutoUpdateProgress);

            string buildDir = DirectLaunchSpec.GetBuildDir(folder);
            if (!HasVodkaExe(buildDir))
                return false; // зеркало не доставило сборку — GitHub Releases (резерв)

            // Маркер версии сборки: пишем только если зеркало сообщило версию и она новее.
            string markerPath = Path.Combine(buildDir, VersionMarkers.BuildMarkerName);
            if (!string.IsNullOrWhiteSpace(version) && TagVersion.IsNewer(version, VersionMarkers.Read(markerPath)))
                VersionMarkers.Write(markerPath, version);

            AutoStatus(F("auto.build_updated", phaseVersion));
            return true;
        }
        catch (MirrorUnavailableException)
        {
            return false; // VPS недоступен — тихий откат на GitHub Releases (резерв)
        }
        catch (Exception ex) when (ex is DownloadException or IOException or UnauthorizedAccessException)
        {
            // Зеркало достижимо, но сбой (файл/хеш/диск) — тихий пропуск: GitHub-шаги отработают,
            // повтор с зеркала — при следующем запуске.
            AutoStatus(F("auto.failed", ex.Message));
            return false;
        }
    }

    // ---------- Сборка Vodka: тихая стейджинг-замена ----------

    /// <summary>
    /// Автообновление сборки: тег latest (или закреплённый игроком в карточке «СБОРКА» —
    /// семантика SelectedVersions: нет ключа = всегда самая свежая) против маркера
    /// '.leonidanet-version' внутри каталога сборки. ZIP скачивается в стейджинг, распаковывается,
    /// маркер версии кладётся ВНУТРИ стейджинга (переезжает вместе с ним), затем атомарный обмен.
    /// </summary>
    private async Task TryAutoUpdateVodkaAsync(LauncherManifest manifest, string folder, bool gameRunning)
    {
        RunnerRef? runner = manifest.Runners.FirstOrDefault(r =>
            string.Equals(r.Id, "vodka", StringComparison.OrdinalIgnoreCase));
        if (runner is null || string.IsNullOrWhiteSpace(runner.Repo))
            return;

        string buildDir = DirectLaunchSpec.GetBuildDir(folder);
        string staging = Path.Combine(Path.GetDirectoryName(buildDir)!, VodkaStagingDirName);
        string markerPath = Path.Combine(buildDir, VersionMarkers.BuildMarkerName);

        try
        {
            // Закреплённая игроком версия приоритетнее 'latest' (SelectedVersions['vodka']).
            var prefs = _prefs.Load();
            string? pinnedTag = prefs.SelectedVersions is not null
                && prefs.SelectedVersions.TryGetValue("vodka", out string? pinned) ? pinned : null;

            string pattern = !string.IsNullOrWhiteSpace(runner.Asset) ? runner.Asset
                : !string.IsNullOrWhiteSpace(runner.AssetPattern) ? runner.AssetPattern
                : "*.zip";

            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(runner.Repo, pattern, tag: pinnedTag);

            string installedTag = VersionMarkers.Read(markerPath) ?? "";
            if (!TagVersion.IsNewer(release.TagName, installedTag))
                return; // уже актуально (или 'latest' старее установленной — не понижаем)

            if (gameRunning || _downloading)
                return; // каталог занят игрой / игрок качает вручную — повтор в след. запуске

            // Стейджинг от предыдущей неудачной загрузки (без vodka.exe) — удалить мусор.
            if (Directory.Exists(staging) && !HasVodkaExe(staging))
                StagedSwap.TryCleanupDir(staging);

            AutoStatus(F("auto.build_updating", release.TagName));
            SetDownloadPhase(F("auto.build_updating", release.TagName));

            Directory.CreateDirectory(staging);
            string zipPath = Path.Combine(staging, asset.Name);
            using (var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            {
                var downloader = new BuildDownloader(downloadHttp);
                await downloader.DownloadAsync(asset, zipPath, null, AutoUpdateProgress);
            }

            SetDownloadPhase(T("download.extracting"));
            await Task.Run(() => SafeArchive.ExtractToDirectory(zipPath, staging));
            TryDeleteFileSilently(zipPath);

            // «Расплющить» одну верхнюю папку архива, если она есть (плоский архив — typical case).
            string extractedRoot = ModFileFilter.FlattenTopLevel(staging) ?? staging;

            if (!HasVodkaExe(extractedRoot))
            {
                // В архиве нет vodka.exe — отказываемся трогать рабочую сборку.
                StagedSwap.TryCleanupDir(staging);
                return;
            }

            // Маркер версии — внутри распакованного корня: переедет вместе с каталогом при обмене.
            VersionMarkers.Write(Path.Combine(extractedRoot, VersionMarkers.BuildMarkerName), release.TagName);

            StagedSwap.Apply(extractedRoot, buildDir);
            if (Directory.Exists(staging))
                StagedSwap.TryCleanupDir(staging);

            AutoStatus(F("auto.build_updated", release.TagName));
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Сеть/диск/архив — тихий пропуск: повтор при следующем запуске (маркер не записан).
        }
    }

    // ---------- Аддон LeonidaNet_Addon.dll ----------

    /// <summary>
    /// Автообновление аддона: latest-релиз manifest.addon против маркера '.addon-version'
    /// рядом с .exe лаунчера. DLL скачивается во временный файл, проверяется PE-заголовок и
    /// занимает место рабочей копии. После обновления — идемпотентная Co-Op-подкладка
    /// в папку игры (когда игра не запущена).
    /// </summary>
    private async Task TryAutoUpdateAddonAsync(LauncherManifest manifest, string folder, bool gameRunning)
    {
        RepoRef? addonRef = manifest.Addon;
        if (string.IsNullOrWhiteSpace(addonRef?.Repo) || string.IsNullOrWhiteSpace(addonRef.Asset))
            return;

        string baseDir = AppContext.BaseDirectory;
        string targetDll = Path.Combine(baseDir, addonRef.Asset);
        string markerPath = Path.Combine(baseDir, VersionMarkers.AddonMarkerName);

        try
        {
            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(addonRef.Repo, addonRef.Asset);

            string installedTag = VersionMarkers.Read(markerPath) ?? "";
            if (!TagVersion.IsNewer(release.TagName, installedTag))
            {
                // Аддон актуален — но синхронизируем его копию в папке игры (идемпотентно).
                if (!gameRunning)
                    TryApplyCoopSync(folder, baseDir);
                return;
            }

            if (_downloading)
                return; // игрок качает вручную — не мешаем

            SetDownloadPhase(F("auto.addon_updating", release.TagName));
            string tempDll = targetDll + ".new";
            using (var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            {
                var downloader = new BuildDownloader(downloadHttp);
                await downloader.DownloadAsync(asset, tempDll, addonRef.Sha256, AutoUpdateProgress);
            }

            if (!SelfUpdateSwap.IsPeFile(tempDll))
            {
                // Скачан не PE-файл — рабочая копия цела, повтор в след. запуске.
                TryDeleteFileSilently(tempDll);
                return;
            }

            try
            {
                File.Move(tempDll, targetDll, overwrite: true);
            }
            catch (IOException)
            {
                // Файл занят — повтор при следующем запуске (мусор удаляем).
                TryDeleteFileSilently(tempDll);
                return;
            }

            VersionMarkers.Write(markerPath, release.TagName);
            AutoStatus(F("auto.addon_updated", release.TagName));

            if (!gameRunning)
                TryApplyCoopSync(folder, baseDir);
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Тихий пропуск: маркер не записан — повтор при следующем запуске.
        }
    }

    /// <summary>Co-Op-подкладка (аддон + install_mode.txt) в папку игры; сбои диска не критичны.</summary>
    private void TryApplyCoopSync(string folder, string sourceDir)
    {
        try { InstalledBuildApplier.ApplyCoop(folder, sourceDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* папка игры занята */ }
    }

    /// <summary>
    /// Автоустановка обязательных runtime-компонентов (D3D12 Agility SDK / SDL3 / DLSS):
    /// тихий шаг, если файлы не на месте и каталог не занят игрой/ручным скачиванием.
    /// Ошибки — только строка статуса; повтор при следующем запуске (идемпотентно по SHA-256).
    /// </summary>
    private async Task TryAutoInstallVodkaComponentsAsync(string folder, bool gameRunning)
    {
        if (gameRunning || _downloading)
            return;

        try
        {
            VodkaComponentPlan plan = BuildComponentPlan();
            if (VodkaComponentsInstaller.AllFilesPresent(folder, plan))
                return; // компоненты уже стоят — сети не требуем.

            SetDownloadPhase(F("download.components_pending"));
            using var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var installer = new VodkaComponentsInstaller(new BuildDownloader(downloadHttp));
            VodkaInstallSummary summary = await installer.InstallAsync(folder, plan, progress: AutoUpdateProgress);
            if (!summary.AllInstalled)
            {
                string failed = string.Join("; ", summary.Results
                    .Where(r => !r.Installed)
                    .Select(r => r.Error is null ? r.Name : $"{r.Name}: {r.Error}"));
                AutoStatus(F("download.components_failed", failed)); // тихий пропуск: повтор при следующем запуске.
            }
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Сеть/диск/архив — тихий пропуск: повтор при следующем запуске.
        }
    }

    // ---------- Мод Menyoo DX12 (manifest.mod) ----------

    /// <summary>
    /// Автообновление мода: latest-релиз manifest.mod против маркера '_LeonidaNet\mod.version'.
    /// ZIP распаковывается в стейджинг, «расплющивается», затем файлы копируются в корень игры
    /// с protect-листом (сейвы/конфиги/маркеры НЕ перезаписываются). Постороннее не удаляется.
    /// При запущенной игре шаг пропускается (файлы заняты) — повтор в след. запуске.
    /// </summary>
    private async Task TryAutoUpdateModAsync(LauncherManifest manifest, string folder, bool gameRunning)
    {
        RepoRef? modRef = manifest.Mod;
        if (string.IsNullOrWhiteSpace(modRef?.Repo))
            return;

        string leonidaDir = Path.Combine(folder, DirectLaunchSpec.LeonidaNetDirName);
        string staging = Path.Combine(leonidaDir, ModStagingDirName);
        string markerPath = Path.Combine(leonidaDir, VersionMarkers.ModMarkerName);

        try
        {
            string pattern = !string.IsNullOrWhiteSpace(modRef.Asset) ? modRef.Asset
                : !string.IsNullOrWhiteSpace(modRef.AssetPattern) ? modRef.AssetPattern
                : "*.zip";

            var resolver = new ReleaseResolver(_http);
            var (release, asset) = await resolver.ResolveAssetAsync(modRef.Repo, pattern);

            string installedTag = VersionMarkers.Read(markerPath) ?? "";
            if (!TagVersion.IsNewer(release.TagName, installedTag))
                return;

            if (gameRunning || _downloading)
                return; // файлы мода заняты игрой — повтор в след. запуске

            AutoStatus(F("auto.mod_updating", release.TagName));
            SetDownloadPhase(F("auto.mod_updating", release.TagName));

            // Стейджинг создаётся чистым (мусор предыдущей неудачной распаковки удаляем).
            StagedSwap.TryCleanupDir(staging);
            Directory.CreateDirectory(staging);

            string zipPath = Path.Combine(staging, asset.Name);
            using (var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            {
                var downloader = new BuildDownloader(downloadHttp);
                await downloader.DownloadAsync(asset, zipPath, modRef.Sha256, AutoUpdateProgress);
            }

            SetDownloadPhase(T("download.extracting"));
            await Task.Run(() => SafeArchive.ExtractToDirectory(zipPath, staging));
            TryDeleteFileSilently(zipPath);

            string contentRoot = ModFileFilter.FlattenTopLevel(staging) ?? staging;
            CopyModFiles(contentRoot, folder);

            StagedSwap.TryCleanupDir(staging);
            VersionMarkers.Write(markerPath, release.TagName);
            AutoStatus(F("auto.mod_updated", release.TagName));
        }
        catch (Exception ex) when (ex is DownloadException or HttpRequestException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Тихий пропуск: маркер не записан — повтор при следующем запуске.
            StagedSwap.TryCleanupDir(staging);
        }
    }

    /// <summary>
    /// Копирование файлов мода из распакованного архива в корень игры: защита от traversal ('..'),
    /// protect-лист ModFileFilter (сейвы/конфиги/маркеры), постороннее не удаляется.
    /// </summary>
    private static void CopyModFiles(string contentRoot, string gameRoot)
    {
        string fullRoot = Path.GetFullPath(gameRoot);
        foreach (string file in Directory.GetFiles(contentRoot, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(contentRoot, file);
            if (rel.StartsWith("..") || Path.IsPathRooted(rel))
                continue; // guard против враждебного архива
            if (ModFileFilter.IsProtected(rel))
                continue; // сейвы, конфиги, маркеры — никогда не перезаписываем

            string target = Path.GetFullPath(Path.Combine(fullRoot, rel));
            if (!target.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue; // дополнительный guard против traversal

            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.Copy(file, target, overwrite: true);
        }
    }
}