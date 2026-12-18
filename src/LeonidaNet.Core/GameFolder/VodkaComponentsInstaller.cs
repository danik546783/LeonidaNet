using System.IO.Compression;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.GameFolder;

/// <summary>
/// Установщик обязательных runtime-компонентов Vodka (те же версии, URL и SHA-256,
/// что в оригинальном scripts\get-runtimes.ps1 пакета Vodka):
/// D3D12 Agility SDK 1.620.2 (nuget.org), SDL3 3.4.20 (GitHub) и DLSS 310.9.16 (NVIDIA, NVIDIA GPU).
///
/// ПРИОРИТЕТ — наше VPS-зеркало (http://82.24.145.109:8088/files/&lt;путь&gt;, см. VpsMirrorClient):
/// каждый файл компонента (SDL3.dll, D3D12\D3D12Core.dll, D3D12\d3d12SDKLayers.dll,
/// dlss\nvngx_dlss.dll) сначала пробуется скачать напрямую с зеркала (sync_mirror.py
/// всегда держит там полный комплект). Внешние HTTPS-источники (nuget.org / github.com)
/// используются ТОЛЬКО как запасной вариант — в РФ без VPN они падают с
/// «The SSL connection could not be established». Зеркало недоступно / файла там нет /
/// хеш не совпал — молча откат на HTTPS.
///
/// ЖЁСТКИЙ ЗАПРЕТ на засорение корня игры: в корень папки с GTA 6 кладутся ТОЛЬКО файлы
/// минимального набора загрузчика (BuildCleanup.AllowedRootFiles/AllowedRootDirectories) —
/// D3D12\ (Agility SDK), SDL3.dll и dlss\ (резолвится относительно папки игры: WorkingDirectory
/// vodka.exe — см. LaunchGame). Имена сборки/мода (vodka.exe, README, LICENSE, *.bat и т.п.)
/// в корень не класть НИКОГДА — MoveToGameFolder отклоняет их явно.
/// Архивы компонентов (nupkg/zip) распаковываются во временный каталог, а в папку игры
/// переносятся только зафиксированные записи после сверки SHA-256 — весь мусор архива
/// (README, licenses, *.txt/*.md/*.bat) в папку игры не попадает.
/// </summary>
public sealed class VodkaComponentsInstaller
{
    private readonly BuildDownloader _downloader;

    public VodkaComponentsInstaller(BuildDownloader downloader)
    {
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
    }

    /// <summary>
    /// Базовый адрес нашего VPS-зеркала для прямых файлов runtime-компонентов
    /// (http://82.24.145.109:8088/files/&lt;TargetRelativePath&gt;). null/пусто — зеркалирование
    /// отключено, компонент сразу качается с внешнего HTTPS-источника (юнит-тесты).
    /// </summary>
    public string? MirrorBaseUrl { get; set; } = VpsMirrorClient.DefaultBaseUrl;

    /// <summary>
    /// URL файла компонента на VPS-зеркале: базовый адрес + '/files/' + относительный путь
    /// в папке игры (разделители нормализуются в '/', ведущий '/' срезается).
    /// </summary>
    public static string BuildMirrorFileUrl(string mirrorBaseUrl, string targetRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mirrorBaseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRelativePath);
        string normalized = targetRelativePath.Replace('\\', '/').TrimStart('/');
        return $"{mirrorBaseUrl.Trim().TrimEnd('/')}/files/{normalized}";
    }

    // Microsoft Direct3D 12 Agility SDK 1.620.2 (nuget.org; тот же нупак и хэши,
    // что фиксирует get-runtimes.ps1 Vodka).
    public const string AgilitySdkVersion = "1.620.2";
    public const string AgilitySdkUrl =
        "https://api.nuget.org/v3-flatcontainer/microsoft.direct3d.d3d12/1.620.2/microsoft.direct3d.d3d12.1.620.2.nupkg";
    private const string AgilitySdkArchiveSha256 =
        "70489669c2bbeaf318b62d72b0ac3e753d521387bfc848c9763791c4e920bfcc";
    private const string AgilitySdkD3D12CoreSha256 =
        "70a6d47d335b4a15180544c01a35b84474522a369dc582d85fe057313a3aeaa0";
    // d3d12SDKLayers.dll — слой отладки Agility SDK (тот же нупак 1.620.2); хеш
    // вычислен по build/native/bin/x64/d3d12SDKLayers.dll того же nupkg.
    private const string AgilitySdkD3D12SdkLayersSha256 =
        "3140822f550003d322b0a0681e0c40af7364c561296a1d7eeb96b3258c9cd32d";

    // SDL3 3.4.20 win-x64 (libsdl-org/SDL, релиз release-3.4.20).
    public const string Sdl3Version = "3.4.20";
    public const string Sdl3Url =
        "https://github.com/libsdl-org/SDL/releases/download/release-3.4.20/SDL3-3.4.20-win32-x64.zip";
    private const string Sdl3ArchiveSha256 =
        "368bed8b24e44ad9ea372990814f2343fcfb9e468abb7f8f4a3bc146c7304752";
    private const string Sdl3DllSha256 =
        "66844f10251cc1c10619ed5d8e4e3224f564900ee6d69ba87d63de782addae40";

    // NVIDIA DLSS 310.9.16 — прямые файлы из репозитория NVIDIA/DLSS (get-runtimes.ps1
    // скачивает их по сырой ссылке, без архива; тот же commit и те же хэши).
    public const string DlssVersion = "310.9.16";
    private const string DlssRawBase =
        "https://github.com/NVIDIA/DLSS/raw/9981c6350dc58c0ce21f024fd65e31e851c31689";
    private const string DlssDllSha256 =
        "d00b5b0ab29c3ca101b70c3a5ecb3a01b7ef33766a3383a28a18623083e6123e";

    /// <summary>
    /// План установки: D3D12 + SDL3 всегда, DLSS — только при NVIDIA GPU (gated вызывающим кодом).
    /// </summary>
    public static VodkaComponentPlan BuildPlan(bool nvidiaGpu, string runnerVersion = "vodka")
    {
        var components = new List<VodkaComponent>
        {
            new(
                Name: "D3D12 Agility SDK " + AgilitySdkVersion,
                Url: AgilitySdkUrl,
                ArchiveSha256: AgilitySdkArchiveSha256,
                Files:
                [
                    new VodkaComponentFile(
                        TargetRelativePath: Path.Combine("D3D12", "D3D12Core.dll"),
                        SourceEntryOrUrl: "build/native/bin/x64/D3D12Core.dll",
                        Sha256: AgilitySdkD3D12CoreSha256),
                    new VodkaComponentFile(
                        TargetRelativePath: Path.Combine("D3D12", "d3d12SDKLayers.dll"),
                        SourceEntryOrUrl: "build/native/bin/x64/d3d12SDKLayers.dll",
                        Sha256: AgilitySdkD3D12SdkLayersSha256),
                ]),
            new(
                Name: "SDL3 " + Sdl3Version,
                Url: Sdl3Url,
                ArchiveSha256: Sdl3ArchiveSha256,
                Files:
                [
                    new VodkaComponentFile(
                        TargetRelativePath: "SDL3.dll",
                        SourceEntryOrUrl: "SDL3.dll",
                        Sha256: Sdl3DllSha256),
                ]),
        };

        if (nvidiaGpu)
        {
            // dlss\ — в КОРНЕ папки игры: vodka.exe/игра резолвит dlss\ относительно папки игры
            // (WorkingDirectory = папка игры, см. LaunchGame) — это единственная допустимая
            // альтернатива _LeonidaNet\ из правила «dlss\ только если требуется в корень».
            // Скачивается ОДНИМ файлом nvngx_dlss.dll (без архива) — лишних .txt/.md/.bat рядом нет.
            components.Add(new VodkaComponent(
                Name: "NVIDIA DLSS " + DlssVersion,
                Url: DlssRawBase + "/lib/Windows_x86_64/rel/nvngx_dlss.dll",
                ArchiveSha256: null,
                Files:
                [
                    new VodkaComponentFile(
                        TargetRelativePath: Path.Combine("dlss", "nvngx_dlss.dll"),
                        SourceEntryOrUrl: DlssRawBase + "/lib/Windows_x86_64/rel/nvngx_dlss.dll",
                        Sha256: DlssDllSha256),
                ],
                NvidiaOnly: true));
        }

        return new VodkaComponentPlan(runnerVersion, components);
    }

    /// <summary>Все ли файлы плана уже лежат в папке игры с верным SHA-256 (без скачивания).</summary>
    public static bool AllFilesPresent(string gameFolder, VodkaComponentPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var component in plan.Components)
            foreach (var file in component.Files)
                if (!FileMatches(gameFolder, file))
                    return false;
        return true;
    }

    private static bool FileMatches(string gameFolder, VodkaComponentFile file)
    {
        var target = Path.Combine(gameFolder, file.TargetRelativePath);
        return File.Exists(target)
            && BuildDownloader.IsSha256Pinned(file.Sha256)
            && string.Equals(
                BuildDownloader.ComputeSha256(target),
                file.Sha256,
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Установить все компоненты плана: скачать архив (или прямой файл), сверить SHA-256,
    /// извлечь нужные записи и положить в папку игры. Ошибка одного компонента не ломает остальные.
    /// Отмена (ct) мгновенно прерывает скачивание; временные файлы удаляются в любом случае —
    /// папка игры остаётся чистой (частично скачанные DLL в неё не попадают до сверки SHA-256).
    /// </summary>
    /// <param name="progress">Прогресс каждого файла: байты + общий размер (для единой полоски лаунчера).</param>
    public async Task<VodkaInstallSummary> InstallAsync(
        string gameFolder,
        VodkaComponentPlan plan,
        IProgress<string>? status = null,
        CancellationToken ct = default,
        IProgress<DownloadProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentNullException.ThrowIfNull(plan);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        var results = new List<VodkaComponentInstallResult>();
        foreach (var component in plan.Components)
        {
            ct.ThrowIfCancellationRequested(); // «⏹ Остановить» — не начинаем следующий компонент.
            status?.Report(component.Name);
            results.Add(await InstallComponentAsync(gameFolder, component, ct, progress).ConfigureAwait(false));
        }

        return new VodkaInstallSummary(results);
    }

    private async Task<VodkaComponentInstallResult> InstallComponentAsync(
        string gameFolder, VodkaComponent component, CancellationToken ct, IProgress<DownloadProgress>? progress)
    {
        try
        {
            // Компонент уже стоит — пропускаем скачивание.
            if (component.Files.All(f => FileMatches(gameFolder, f)))
                return new VodkaComponentInstallResult(component.Name, Installed: true, Downloaded: false);

            var tempDir = Path.Combine(
                Path.GetTempPath(), "leonidanet-vodka-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1) ПРИОРИТЕТ — наше VPS-зеркало (http://82.24.145.109:8088/files/<путь>):
                //    прямые файлы без внешнего SSL. В РФ без VPN nuget.org/github.com падают
                //    с «The SSL connection could not be established», зеркало отдаёт по http.
                if (await TryInstallFromMirrorAsync(
                        gameFolder, component, tempDir, ct, progress).ConfigureAwait(false))
                    return new VodkaComponentInstallResult(component.Name, Installed: true, Downloaded: true);

                // 2) ЗАПАСНОЙ ВАРИАНТ — оригинальные HTTPS-источники (nupkg/zip/raw).
                if (component.ArchiveSha256 is { } archiveSha)
                {
                    var archivePath = await DownloadToTempAsync(component.Url, tempDir, ct, progress).ConfigureAwait(false);
                    VerifySha256(archivePath, archiveSha, component.Name);
                    ExtractFiles(gameFolder, archivePath, component, ct);
                }
                else
                {
                    // Прямой файл (DLSS): Url == SourceEntryOrUrl.
                    foreach (var file in component.Files)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (FileMatches(gameFolder, file))
                            continue;
                        var tempFile = await DownloadToTempAsync(
                            file.SourceEntryOrUrl, tempDir, ct, progress).ConfigureAwait(false);
                        VerifySha256(tempFile, file.Sha256, component.Name);
                        MoveToGameFolder(gameFolder, file, tempFile);
                    }
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }

            return new VodkaComponentInstallResult(component.Name, Installed: true, Downloaded: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VodkaComponentInstallResult(
                component.Name, Installed: false, Downloaded: false, Error: ex.Message);
        }
    }

    /// <summary>
    /// Попытка установить компонент напрямую с нашего VPS-зеркала
    /// (http://82.24.145.109:8088/files/&lt;TargetRelativePath&gt;): каждый файл скачивается
    /// поштучно, сверяется по SHA-256 и переносится в папку игры (те же проверки, что
    /// и у внешнего источника). Зеркало недоступно / файла там нет (404) / хеш не совпал
    /// — false, и вызывающий код откатывается на внешний HTTPS-источник.
    /// Отмена (ct) пробрасывается наверх — «⏹ Остановить» прерывает и скачивание с зеркала.
    /// </summary>
    private async Task<bool> TryInstallFromMirrorAsync(
        string gameFolder, VodkaComponent component, string tempDir,
        CancellationToken ct, IProgress<DownloadProgress>? progress)
    {
        string? mirrorBase = MirrorBaseUrl;
        if (string.IsNullOrWhiteSpace(mirrorBase))
            return false; // зеркалирование отключено — сразу внешний HTTPS.

        try
        {
            foreach (var file in component.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (FileMatches(gameFolder, file))
                    continue;
                string url = BuildMirrorFileUrl(mirrorBase!, file.TargetRelativePath);
                // http разрешён ТОЛЬКО здесь: URL гарантированно собран из базового адреса
                // нашего зеркала (та же защита, что у VpsMirrorClient.IsAllowedUrl).
                var tempFile = await DownloadToTempAsync(
                    url, tempDir, ct, progress, allowHttp: true).ConfigureAwait(false);
                VerifySha256(tempFile, file.Sha256, component.Name);
                MoveToGameFolder(gameFolder, file, tempFile);
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false; // 404/5xx/SSL/таймаут/битый хеш — молча откатываемся на HTTPS.
        }
    }

    private async Task<string> DownloadToTempAsync(
        string url, string tempDir, CancellationToken ct, IProgress<DownloadProgress>? progress,
        bool allowHttp = false)
    {
        var asset = new GitHubAsset
        {
            Name = Path.GetFileName(new Uri(url).AbsolutePath),
            BrowserDownloadUrl = url,
        };
        return await _downloader
            .DownloadAsync(asset, Path.Combine(tempDir, asset.Name + ".download"), null, progress, ct, allowHttp)
            .ConfigureAwait(false);
    }

    private static void ExtractFiles(string gameFolder, string archivePath, VodkaComponent component, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var file in component.Files)
        {
            ct.ThrowIfCancellationRequested(); // «⏹ Остановить» — распаковка тоже прерывается.
            if (FileMatches(gameFolder, file))
                continue;

            var entry = zip.GetEntry(file.SourceEntryOrUrl)
                ?? throw new DownloadException(
                    $"в архиве '{Path.GetFileName(archivePath)}' нет записи '{file.SourceEntryOrUrl}'.");

            var tempFile = Path.Combine(
                Path.GetTempPath(), "leonidanet-vodka-" + Guid.NewGuid().ToString("N") + ".tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(tempFile)!);
            ZipFileExtensions.ExtractToFile(entry, tempFile, overwrite: true);
            try
            {
                VerifySha256(tempFile, file.Sha256, component.Name);
                MoveToGameFolder(gameFolder, file, tempFile);
            }
            finally
            {
                TryDeleteFile(tempFile);
            }
        }
    }

    private static void VerifySha256(string path, string expectedSha256, string componentName)
    {
        if (!BuildDownloader.IsSha256Pinned(expectedSha256))
            return; // хэш не зафиксирован — сверку пропускаем (семантика IsSha256Pinned)

        var actual = BuildDownloader.ComputeSha256(path);
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new ChecksumMismatchException(path, expectedSha256, actual);
    }

    private static void MoveToGameFolder(string gameFolder, VodkaComponentFile file, string stagedFile)
    {
        // Zip Slip guard: TargetRelativePath обязан лежать строго внутри папки игры.
        var target = SafeArchive.ResolveInside(gameFolder, file.TargetRelativePath);

        // ЖЁСТКИЙ запрет засорения корня: верхний сегмент пути обязан быть допустимым
        // (D3D12\, dlss\, SDL3.dll и т.п.); имена сборки/мода (vodka.exe, README, *.bat, *.md,
        // addons\, bins\, config\ и пр.) в корень папки GTA 6 класть нельзя никогда.
        string topSegment = Path.GetRelativePath(gameFolder, target)
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)[0];
        if (BuildCleanup.IsRootJunkName(topSegment))
            throw new DownloadException(
                $"runtime-компонент '{file.TargetRelativePath}' не может попадать в корень папки игры — " +
                "засорение корня GTA 6 запрещено (только минимальный набор загрузчика).");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target))
            File.Replace(stagedFile, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
        else
            File.Move(stagedFile, target);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}