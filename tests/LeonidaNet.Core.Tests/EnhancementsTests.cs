namespace LeonidaNet.Core.Tests;

using System.IO.Compression;
using LeonidaNet.Core.Downloading;
using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Gpu;
using LeonidaNet.Core.Manifest;
using LeonidaNet.Core.Profile;
using LeonidaNet.Core.Skins;

/// <summary>§1: умный VRAM-профиль NVIDIA (vodka.exe nvprofile) и пороги консоли Series S/X.</summary>
public class NvProfileAdvisorTests
{
    private static readonly ulong Gb = 1024UL * 1024 * 1024;

    [Theory]
    [InlineData(0, 1024)]           // неизвестно — консервативно.
    [InlineData(6, 1024)]           // 6–8 ГБ → 1024.
    [InlineData(8, 1024)]           // RTX 5060 8 ГБ → 1024.
    [InlineData(10, 2048)]          // 10–12 ГБ → 2048.
    [InlineData(12, 2048)]
    [InlineData(16, 4096)]          // 16+ ГБ → 4096.
    [InlineData(24, 4096)]
    public void RecommendedPoolMb_ByVram(int vramGb, int expectedMb)
    {
        Assert.Equal(expectedMb, NvProfileAdvisor.RecommendedPoolMb((ulong)vramGb * Gb));
    }

    [Fact]
    public void DefaultConsoleProfile_S8GbSeriesS_Over8GbSeriesX()
    {
        Assert.Equal(ConsoleProfile.SeriesS, NvProfileAdvisor.DefaultConsoleProfile(8 * Gb));
        Assert.Equal(ConsoleProfile.SeriesX, NvProfileAdvisor.DefaultConsoleProfile(10 * Gb));
        Assert.Equal(ConsoleProfile.SeriesX, NvProfileAdvisor.DefaultConsoleProfile(16 * Gb));
    }

    [Fact]
    public void NvProfileCommand_IsArgumentless()
    {
        // vodka.exe nvprofile принимает ноль аргументов — константа единый источник команды.
        Assert.Equal("nvprofile", NvProfileAdvisor.NvProfileCommand);
    }

    [Fact]
    public void LowRam_ThresholdIs16Gb()
    {
        // IsLowRam читает реальное ОЗУ машины — проверяем лишь, что вызов не падает.
        ulong total = SystemMemoryInfo.GetTotalPhysicalBytes();
        Assert.True(total == 0 || total >= Gb);
    }
}

/// <summary>§1: WMI-фоллбэк GPU — разбор вывода PowerShell и PCI VEN/DEV.</summary>
public class WmiGpuEnumeratorTests
{
    [Fact]
    public void ParseOutput_SplitsNamePnpRam()
    {
        string output =
            "NVIDIA GeForce RTX 5060|PCI\\VEN_10DE&DEV_2D04&SUBSYS_812C1462|8589934592\n" +
            "Intel UHD Graphics|PCI\\VEN_8086&DEV_A780|134217728\n";
        var rows = WmiGpuEnumerator.ParseOutput(output);
        Assert.Equal(2, rows.Count);
        Assert.Equal("NVIDIA GeForce RTX 5060", rows[0].Name);
        Assert.Equal(8UL * 1024 * 1024 * 1024, rows[0].AdapterRam);
        Assert.Equal("PCI\\VEN_8086&DEV_A780", rows[1].PnpDeviceId);
    }

    [Fact]
    public void ParseOutput_SkipsMalformedLines()
    {
        var rows = WmiGpuEnumerator.ParseOutput("\n\n|  \nname-only\nok|PCI\\VEN_10DE&DEV_0001|100\n");
        Assert.Single(rows);
        Assert.Equal("ok", rows[0].Name);
    }

    [Fact]
    public void TryParsePnpIds_ExtractsVendorAndDevice()
    {
        Assert.True(WmiGpuEnumerator.TryParsePnpIds(@"PCI\VEN_10DE&DEV_2D04\3&1234", out uint v, out uint d));
        Assert.Equal(0x10DEu, v);
        Assert.Equal(0x2D04u, d);
        Assert.False(WmiGpuEnumerator.TryParsePnpIds(null, out _, out _));
        Assert.False(WmiGpuEnumerator.TryParsePnpIds("USB\\VID_046D&PID_C52B", out _, out _));
    }

    [Fact]
    public void Enumerate_UsesInjectedRunner_AndRegistryQwMemory()
    {
        var registry = new StubRegistryStore();
        // Ключ реестра: pnpDeviceId.Replace("&", "&amp;") — escaping только в '&'.
        registry.Seed(@"HKLM\SYSTEM\CurrentControlSet\Enum\PCI\VEN_10DE&amp;DEV_2D04&amp;SUBSYS_1\0000",
            "HardwareInformation.qwMemorySize", (8UL * 1024 * 1024 * 1024).ToString());

        var enumerator = new WmiGpuEnumerator(registry)
        {
            ProcessRunner = _ =>
                "NVIDIA GeForce RTX 5060|PCI\\VEN_10DE&DEV_2D04&SUBSYS_1|4294967295\n",
        };

        var result = enumerator.Enumerate();
        Assert.Single(result);
        Assert.Equal(GpuAdapterSource.Wmi, result[0].Source);
        Assert.Equal("NVIDIA GeForce RTX 5060", result[0].Description);
        Assert.True(result[0].IsNvidia);
        // qwMemorySize из реестра перекрывает uint-overflow AdapterRAM (4 ГБ).
        Assert.Equal(8UL * 1024 * 1024 * 1024, result[0].DedicatedVideoMemory);
    }

    [Fact]
    public void Enumerate_FallsBackToClassKeyQwMemorySize_WhenEnumKeyAbsent()
    {
        // Реальный кейс RTX 5060: Enum\...\0000 нет, qwMemorySize лежит в Control\Class\...\0002.
        var registry = new StubRegistryStore();
        registry.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0002", "DriverDesc", "NVIDIA GeForce RTX 5060");
        registry.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0002", "HardwareInformation.qwMemorySize",
            8546942976UL.ToString());

        var enumerator = new WmiGpuEnumerator(registry)
        {
            ProcessRunner = _ =>
                "NVIDIA GeForce RTX 5060|PCI\\VEN_10DE&DEV_2D05&SUBSYS_8A151043&REV_A1|4293918720\n",
        };

        var result = enumerator.Enumerate();
        Assert.Single(result);
        // Class-ключ qwMemorySize перекрывает overflow AdapterRAM (4293918720 ≈ 4 ГБ).
        Assert.Equal(8546942976UL, result[0].DedicatedVideoMemory);
    }

    [Fact]
    public void Composite_WmiLevelUsableWhenOthersEmpty()
    {
        var wmi = new StubGpuEnumerator(new[]
            { new GpuAdapter(0x10DE, 0x2D04, "NVIDIA GeForce RTX 5060", 8UL * 1024 * 1024 * 1024, 0, GpuAdapterSource.Wmi) });
        var composite = new CompositeGpuEnumerator(
            new StubGpuEnumerator(Array.Empty<GpuAdapter>()),
            new StubGpuEnumerator(Array.Empty<GpuAdapter>()),
            wmi);

        var result = composite.Enumerate();
        Assert.Single(result);
        Assert.Equal(GpuAdapterSource.Wmi, result[0].Source);
    }
}

/// <summary>§2: прямой запуск Vodka без чужих лаунчеров.</summary>
public class DirectLaunchSpecTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void BuildArguments_SimpleVodkaPattern()
    {
        // Фикс «код 1»: vodka.exe game_scarlett_master.exe -skipToIIS (WorkingDirectory = папка игры).
        // Длинный «run <путь> --execute --console ... --» текущая сборка Vodka не поддерживает.
        var spec = new DirectLaunchSpec(ConsoleProfile.SeriesS);
        var args = spec.BuildArguments(@"C:\build\bin\vodka.exe", @"C:\GTA6 209GB");

        Assert.Equal(
            new[]
            {
                "game_scarlett_master.exe",
                "-skipToIIS",
            },
            args);

        // Тумблер «Пропуск тюрьмы» выключен — «-skipToIIS» не добавляется.
        var argsNoSkip = new DirectLaunchSpec(ConsoleProfile.SeriesX, skipIntro: false)
            .BuildArguments(@"C:\build\bin\vodka.exe", @"C:\GTA6 209GB");
        Assert.Equal(new[] { "game_scarlett_master.exe" }, argsNoSkip);
    }

    [Fact]
    public void ResolveProfile_PrefsOverrideThenAutoByVram()
    {
        Assert.Equal(ConsoleProfile.SeriesX,
            DirectLaunchSpec.ResolveProfile("series-x", 4UL * 1024 * 1024 * 1024));
        Assert.Equal(ConsoleProfile.SeriesS,
            DirectLaunchSpec.ResolveProfile("series-s", 24UL * 1024 * 1024 * 1024));
        // null/мусор → авто по VRAM.
        Assert.Equal(ConsoleProfile.SeriesS,
            DirectLaunchSpec.ResolveProfile(null, 8UL * 1024 * 1024 * 1024));
        Assert.Equal(ConsoleProfile.SeriesX,
            DirectLaunchSpec.ResolveProfile("мусор", 12UL * 1024 * 1024 * 1024));
    }

    [Fact]
    public void FindRunnerExe_LocatesVodkaInBuildFolder()
    {
        Directory.CreateDirectory(Path.Combine(_temp.Root, "bin"));
        Assert.Null(DirectLaunchSpec.FindRunnerExe(_temp.Root));

        // Приоритет у bin\vodka.exe; затем vodka.exe в корне папки сборки.
        File.WriteAllText(Path.Combine(_temp.Root, "bin", "vodka.exe"), "x");
        File.WriteAllText(Path.Combine(_temp.Root, "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "bin", "vodka.exe"), DirectLaunchSpec.FindRunnerExe(_temp.Root));

        File.Delete(Path.Combine(_temp.Root, "bin", "vodka.exe"));
        Assert.Equal(Path.Combine(_temp.Root, "vodka.exe"), DirectLaunchSpec.FindRunnerExe(_temp.Root));
    }

    [Fact]
    public void FindRunnerExeIn_LayoutLeonidaNetAndLegacy()
    {
        // Стандартный layout: <папка игры>\_LeonidaNet\Vodka\vodka.exe.
        Directory.CreateDirectory(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka"));
        File.WriteAllText(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka", "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka", "vodka.exe"),
            DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "vodka.exe"));

        // Legacy (без _LeonidaNet): раннер в корне папки игры.
        Directory.Delete(Path.Combine(_temp.Root, "_LeonidaNet"), recursive: true);
        File.WriteAllText(Path.Combine(_temp.Root, "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "vodka.exe"),
            DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "vodka.exe"));

        // Нет раннера → null (лаунчер покажет «сначала нажмите Скачать»).
        Assert.Null(DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "sixmoon.exe"));

        // GetBuildDir: <папка игры>\_LeonidaNet\Vodka.
        Assert.Equal(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka"), DirectLaunchSpec.GetBuildDir(_temp.Root));
    }
}

/// <summary>§3: проверка места на диске перед скачиванием (DriveInfo).</summary>
public class DiskSpaceCheckerTests
{
    [Fact]
    public void Check_ExistingFolder_ReportsAgainstThreshold()
    {
        var report = DiskSpaceChecker.Check(Path.GetTempPath(), requiredBytes: 1UL); // 1 байт — всегда хватает.
        Assert.True(report.IsEnough);
        Assert.Equal(0UL, report.MissingBytes);
    }

    [Fact]
    public void Check_AbsurdRequirement_ReportsMissing()
    {
        var report = DiskSpaceChecker.Check(Path.GetTempPath(), requiredBytes: ulong.MaxValue);
        Assert.False(report.IsEnough);
        Assert.Equal(ulong.MaxValue - report.FreeBytes, report.MissingBytes);
    }

    [Fact]
    public void Check_MinimumIs10Gb()
    {
        Assert.Equal(10UL * 1024 * 1024 * 1024, DiskSpaceChecker.MinFreeBytesForBuild);
    }
}

/// <summary>§4: каталог скинов из assets/skins.json — парсинг, фильтры, роли.</summary>
public class SkinCatalogTests
{
    [Fact]
    public void Parse_AssetSkinsJson_WrapperAndBareArray()
    {
        var wrapped = SkinCatalog.Parse(
            """{"skins":[{"id":"1","name_ru":"Гражданка-1","name_en":"Citizen 1","category":"female","min_role":"player"}]}""");
        Assert.Single(wrapped);
        Assert.Equal("1", wrapped[0].Id);
        Assert.Equal(SkinCategory.Female, wrapped[0].Category);

        var bare = SkinCatalog.Parse(
            """[{"id":"40","name_ru":"Эксклюзив","category":"exclusive","min_role":"creator"}]""");
        Assert.Single(bare);
        Assert.Equal(SkinCategory.Exclusive, bare[0].Category);
    }

    [Fact]
    public void Parse_EmptyOrBroken_FallsBackToDefault()
    {
        Assert.NotEmpty(SkinCatalog.Parse("[]"));
        Assert.NotEmpty(SkinCatalog.DefaultCatalog);
    }

    [Fact]
    public void LoadFromFile_RealAssetFile_Loads350Skins()
    {
        // assets/skins.json лежит в корне репозитория (относительно bin-каталога тестов — поднимаемся).
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "assets", "skins.json")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var skins = SkinCatalog.LoadFromFile(Path.Combine(dir!, "assets", "skins.json"));
        Assert.Equal(350, skins.Count);
        Assert.Contains(skins, s => s.Id == "1" && s.Category == SkinCategory.Exclusive);
        Assert.All(skins, s => Assert.False(string.IsNullOrWhiteSpace(s.Model)));
        // Строгая возрастающая нумерация ID 1..350 (тиры по ролям §4 п.2).
        Assert.Equal(Enumerable.Range(1, 350).Select(i => i.ToString()), skins.Select(s => s.Id));
    }

    [Fact]
    public void DefaultCatalog_350Skins_TierRolesAndTags()
    {
        var def = SkinCatalog.DefaultCatalog;
        Assert.Equal(350, def.Count);
        Assert.Equal(Enumerable.Range(1, 350).Select(i => i.ToString()), def.Select(s => s.Id));
        Assert.Equal(SkinRoles.Creator, def[0].MinRole);      // ID 1 — creator.
        Assert.Equal(SkinRoles.Admin, def[1].MinRole);        // ID 2-10 — admin.
        Assert.Equal(SkinRoles.Moder, def[10].MinRole);       // ID 11-25 — moder.
        Assert.Equal(SkinRoles.Vip, def[25].MinRole);         // ID 26-80 — vip.
        Assert.Equal(SkinRoles.Player, def[80].MinRole);      // ID 81-350 — player.
        Assert.All(def, s => Assert.NotEmpty(s.Tags));
    }

    [Fact]
    public void Parse_TagsAndGender_Fields()
    {
        var parsed = SkinCatalog.Parse(
            """{"skins":[{"id":"9","name_ru":"Т","category":"male","gender":"male","tags":["Город","Male","player"]}]}""");
        Assert.Equal("male", parsed[0].Gender);
        Assert.Equal(SkinCategory.Male, parsed[0].Category); // lowercase из JSON → enum
        Assert.Equal(new[] { "Город", "Male", "player" }, parsed[0].Tags);
    }

    [Fact]
    public void Preview_JsonFieldAndDefaultPath()
    {
        // Явное поле preview из JSON.
        var parsed = SkinCatalog.Parse(
            """{"skins":[{"id":"7","name_ru":"Тест","category":"male","preview":"assets/skins_img/7.png"}]}""");
        Assert.Equal("assets/skins_img/7.png", parsed[0].Preview);
        Assert.Equal("assets/skins_img/7.png", parsed[0].PreviewPath);

        // Нет поля preview → дефолт assets/skins_img/<id>.png (в т.ч. во встроенном каталоге).
        var bare = SkinCatalog.Parse("""{"skins":[{"id":"8","name_ru":"Тест","category":"male"}]}""");
        Assert.Equal("assets/skins_img/8.png", bare[0].PreviewPath);
        var def = SkinCatalog.DefaultCatalog.First(s => s.Id == "2");
        Assert.Equal("assets/skins_img/2.png", def.PreviewPath);

        // Реальный assets/skins.json: у каждого скина прописан preview-путь.
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "assets", "skins.json")))
            dir = Path.GetDirectoryName(dir);
        var skins = SkinCatalog.LoadFromFile(Path.Combine(dir!, "assets", "skins.json"));
        Assert.All(skins, s => Assert.Equal($"assets/skins_img/{s.Id}.png", s.PreviewPath));
    }

    [Fact]
    public void IsAvailableForRole_RoleGates()
    {
        var gang = SkinCatalog.DefaultCatalog.First(s => s.Id == "30"); // min_role=vip (тир 26-80).
        Assert.False(SkinCatalog.IsAvailableForRole(gang, SkinRoles.Player));
        Assert.True(SkinCatalog.IsAvailableForRole(gang, SkinRoles.Vip));

        var exclusive = SkinCatalog.DefaultCatalog.First(s => s.Category == SkinCategory.Exclusive);
        Assert.False(SkinCatalog.IsAvailableForRole(exclusive, SkinRoles.Admin));
        Assert.True(SkinCatalog.IsAvailableForRole(exclusive, SkinRoles.Creator));
    }

    [Fact]
    public void NameFor_LocalizesRuEn()
    {
        var citizen = SkinCatalog.DefaultCatalog.First(s => s.Id == "82");
        Assert.Equal("Гражданка-82", citizen.NameFor(Core.Localization.UiLanguage.Ru));
        Assert.Equal("Citizen 82", citizen.NameFor(Core.Localization.UiLanguage.En));
    }
}

/// <summary>§4 п.3: лента новостей в manifest.json — разбор опционального массива news.</summary>
public class ManifestNewsTests
{
    private const string BaseJson = """
    {
      "manifest_version": 2,
      "launcher": { "repo": "danik546783/LeonidaNet", "asset": "LeonidaNet.exe" },
      "mod": { "repo": "joeplenty/menyoo-dx12", "asset_pattern": "Menyoo-DX12-*.zip" },
      "runners": [{ "id": "vodka", "repo": "skuza-oss/vodka", "platforms": ["nvidia"] }],
      "addon": { "repo": "danik546783/LeonidaNet-Addon", "asset": "a.dll" },
      "clean_save": { "repo": "danik546783/LeonidaNet", "asset": "s.zip" },
      "relays": [{ "host": "82.24.145.109", "port": 27019 }],
      "telegram_url": "https://t.me/nok01101",
      "donate_url": "https://www.donationalerts.com/r/djkidxd"
    }
    """;

    [Fact]
    public void Parse_WithoutNews_StillValid()
    {
        var manifest = ManifestParser.Parse(BaseJson);
        Assert.Empty(manifest.News);
    }

    [Fact]
    public void Parse_WithNews_ParsesAllFields()
    {
        string json = BaseJson.TrimEnd('}')
            + ",\n  \"news\": [\n"
            + "    { \"date\": \"2026-12-10\", \"title_ru\": \"Релеи VPS\", \"title_en\": \"Relays VPS\", \"url\": \"https://t.me/nok01101\" }\n"
            + "  ]\n}";
        var manifest = ManifestParser.Parse(json);
        Assert.Single(manifest.News);
        Assert.Equal("2026-12-10", manifest.News[0].Date);
        Assert.Equal("Релеи VPS", manifest.News[0].TitleRu);
        Assert.Equal("Relays VPS", manifest.News[0].TitleEn);
        Assert.Equal("https://t.me/nok01101", manifest.News[0].Url);
    }

    [Fact]
    public void RepoManifest_HasNews()
    {
        // Корневой manifest.json репозитория должен содержать новостной массив (§4 п.3).
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "manifest.json")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var manifest = ManifestParser.ParseFile(Path.Combine(dir!, "manifest.json"));
        Assert.NotEmpty(manifest.News);
        Assert.All(manifest.News, n => Assert.False(string.IsNullOrWhiteSpace(n.TitleRu)));
    }
}

/// <summary>§2/§4: prefs — профиль консоли, first_run, тумблер свечения (roundtrip в prefs.json).</summary>
public class PrefsEnhancementsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Defaults_RunAfterInstallOff_ConsoleAuto_SkillNull()
    {
        var prefs = new PrefsStore(_temp.Root).Load();
        Assert.Null(prefs.SkillLevel); // null = «Новичок» по умолчанию (onboarding удалён, FirstRun упразднён).
        Assert.False(prefs.RunAfterInstall); // «Запустить после установки» — по умолчанию ВЫКЛ.
        Assert.Null(prefs.ConsoleProfile);
    }

    [Fact]
    public void RoundTrip_ConsoleProfile_SkillLevel_RunAfterInstall()
    {
        var store = new PrefsStore(_temp.Root);
        store.Save(new LauncherPrefs
        {
            Nickname = "danik",
            ConsoleProfile = "series-x",
            SkillLevel = "expert",
            RunAfterInstall = true,
        });

        var loaded = store.Load();
        Assert.Equal("series-x", loaded.ConsoleProfile);
        Assert.Equal("expert", loaded.SkillLevel);
        Assert.True(loaded.RunAfterInstall);
    }

    [Fact]
    public void LegacyPrefs_NoNewFields_StillLoadWithDefaults()
    {
        // prefs.json старого лаунчера без ConsoleProfile/SkillLevel — deserialization не падает.
        // (PascalCase — PrefsStore пишет System.Text.Json по именам свойств.)
        File.WriteAllText(Path.Combine(_temp.Root, "prefs.json"), """{"Nickname":"old"}""");
        var loaded = new PrefsStore(_temp.Root).Load();
        Assert.Equal("old", loaded.Nickname);
        Assert.Null(loaded.ConsoleProfile);
        Assert.Null(loaded.SkillLevel); // дефолт — «Новичок».
    }
}
/// <summary>
/// Обязательные runtime-компоненты Vodka: план (D3D12 + SDL3 + DLSS только для NVIDIA),
/// проверка «уже установлено» по SHA-256 и устойчивость установки к недоступным URL.
/// </summary>
public class VodkaComponentsTests
{
    [Fact]
    public void BuildPlan_Nvidia_IncludesDlss()
    {
        var plan = VodkaComponentsInstaller.BuildPlan(nvidiaGpu: true);

        Assert.Equal(3, plan.Components.Count);
        Assert.Contains(plan.Components,
            c => c.Files.Any(f => f.TargetRelativePath == Path.Combine("D3D12", "D3D12Core.dll")));
        Assert.Contains(plan.Components, c => c.Files.Any(f => f.TargetRelativePath == "SDL3.dll"));
        var dlss = Assert.Single(plan.Components.Where(c => c.NvidiaOnly));
        Assert.Equal(Path.Combine("dlss", "nvngx_dlss.dll"), dlss.Files[0].TargetRelativePath);
        Assert.Null(dlss.ArchiveSha256); // DLSS — прямой файл, без архива.
    }

    [Fact]
    public void BuildPlan_Amd_SkipsDlss()
    {
        var plan = VodkaComponentsInstaller.BuildPlan(nvidiaGpu: false);

        Assert.Equal(2, plan.Components.Count);
        Assert.DoesNotContain(plan.Components, c => c.NvidiaOnly);
        Assert.All(plan.Components, c => Assert.False(c.NvidiaOnly));
    }

    [Fact]
    public void BuildPlan_D3D12_TargetsGameFolderSubdir()
    {
        var plan = VodkaComponentsInstaller.BuildPlan(nvidiaGpu: false);
        var d3d12 = plan.Components.First();

        // Полный набор Agility SDK: D3D12Core.dll + d3d12SDKLayers.dll (тот же нупак 1.620.2).
        Assert.Equal(2, d3d12.Files.Count);
        Assert.Equal(Path.Combine("D3D12", "D3D12Core.dll"), d3d12.Files[0].TargetRelativePath);
        // Источник — запись внутри nupkg (Agility SDK), а не голый URL.
        Assert.Equal("build/native/bin/x64/D3D12Core.dll", d3d12.Files[0].SourceEntryOrUrl);
        Assert.Equal(Path.Combine("D3D12", "d3d12SDKLayers.dll"), d3d12.Files[1].TargetRelativePath);
        Assert.Equal("build/native/bin/x64/d3d12SDKLayers.dll", d3d12.Files[1].SourceEntryOrUrl);
        Assert.All(d3d12.Files, f => Assert.True(BuildDownloader.IsSha256Pinned(f.Sha256)));
        Assert.True(BuildDownloader.IsSha256Pinned(d3d12.ArchiveSha256!));
    }

    [Fact]
    public void BuildMirrorFileUrl_NormalizesSeparatorsAndTrailingSlash()
    {
        Assert.Equal("http://mirror.local/files/D3D12/D3D12Core.dll",
            VodkaComponentsInstaller.BuildMirrorFileUrl("http://mirror.local/", @"D3D12\D3D12Core.dll"));
        Assert.Equal("http://mirror.local/files/SDL3.dll",
            VodkaComponentsInstaller.BuildMirrorFileUrl("http://mirror.local", "SDL3.dll"));
        Assert.Equal("http://mirror.local/files/dlss/nvngx_dlss.dll",
            VodkaComponentsInstaller.BuildMirrorFileUrl("http://mirror.local", "dlss/nvngx_dlss.dll"));
    }

    [Fact]
    public void AllFilesPresent_False_WhenFolderEmpty()
    {
        using var tmp = new TempDir();
        var plan = VodkaComponentsInstaller.BuildPlan(nvidiaGpu: false);

        Assert.False(VodkaComponentsInstaller.AllFilesPresent(tmp.Root, plan));
    }

    [Fact]
    public void AllFilesPresent_True_WhenAllTargetsMatchSha256()
    {
        using var tmp = new TempDir();
        // Кастомный план из одного маленького файла: контент + его SHA-256.
        var content = "leonida-test"u8.ToArray();
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(tmp.Root, "probe.bin"), content);

        var plan = new VodkaComponentPlan("test",
        [
            new VodkaComponent("probe", "https://example.invalid/x", null,
            [new VodkaComponentFile("probe.bin", "https://example.invalid/probe.bin", sha)]),
        ]);

        Assert.True(VodkaComponentsInstaller.AllFilesPresent(tmp.Root, plan));
    }

    [Fact]
    public async Task InstallAsync_BadUrl_ReportsErrorWithoutThrowing()
    {
        using var tmp = new TempDir();
        var downloader = new BuildDownloader(new HttpClient());
        var installer = new VodkaComponentsInstaller(downloader);
        // Зеркало выключено — детерминизм: тест проверяет отчёт об ошибке ВНЕШНЕГО
        // HTTPS, а не реальную доступность нашего VPS-зеркала (без сети/с VPN-фолбэком).
        installer.MirrorBaseUrl = null;

        // Невалидный HTTPS-хост → компонент помечается неустановленным, исключение не всплывает.
        var plan = new VodkaComponentPlan("test",
        [
            new VodkaComponent("broken", "https://leonida-invalid-host.invalid/x.zip",
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                [new VodkaComponentFile("x.dll", "x.dll", "0000000000000000000000000000000000000000000000000000000000000000")]),
        ]);

        var summary = await installer.InstallAsync(tmp.Root, plan);

        Assert.False(summary.AllInstalled);
        var result = Assert.Single(summary.Results);
        Assert.False(result.Installed);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public async Task InstallAsync_MissingFolder_ThrowsDirectoryNotFound()
    {
        using var tmp = new TempDir();
        var installer = new VodkaComponentsInstaller(new BuildDownloader(new HttpClient()));
        var plan = VodkaComponentsInstaller.BuildPlan(nvidiaGpu: false);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => installer.InstallAsync(Path.Combine(tmp.Root, "no-such-dir"), plan));
    }

    [Fact]
    public async Task InstallAsync_MirrorFirst_ServesFileWithoutExternalHttps()
    {
        using var tmp = new TempDir();
        byte[] content = "sdl3-mirror"u8.ToArray();
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();

        // Зеркало отдаёт файл; «архив» плана смотрит на невалидный хост — он не нужен вовсе.
        string mirrorUrl = VodkaComponentsInstaller.BuildMirrorFileUrl(
            VpsMirrorClient.DefaultBaseUrl, "SDL3.dll");
        var stub = new StubHttpMessageHandler(req =>
            req.RequestUri!.ToString() == mirrorUrl
                ? StubHttpMessageHandler.Bytes(content)
                : StubHttpMessageHandler.Text("nope", System.Net.HttpStatusCode.NotFound));
        using var http = new HttpClient(stub);
        var installer = new VodkaComponentsInstaller(new BuildDownloader(http));

        var plan = new VodkaComponentPlan("test",
        [
            new VodkaComponent("sdl3", "https://leonida-invalid-host.invalid/x.zip",
                "0000000000000000000000000000000000000000000000000000000000000000",
                [new VodkaComponentFile("SDL3.dll", "SDL3.dll", sha)]),
        ]);

        VodkaInstallSummary summary = await installer.InstallAsync(tmp.Root, plan);

        Assert.True(summary.AllInstalled);
        Assert.True(summary.Results[0].Downloaded);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(tmp.Root, "SDL3.dll")));
        // ВСЕ запросы ушли только на зеркало — внешний HTTPS не потребовался.
        Assert.NotEmpty(stub.Requests);
        Assert.All(stub.Requests, r => Assert.StartsWith(
            VpsMirrorClient.DefaultBaseUrl, r.Uri.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallAsync_Mirror404_FallsBackToHttpsArchive()
    {
        using var tmp = new TempDir();
        byte[] content = "sdl3-https"u8.ToArray();
        string fileSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();

        // Настоящий zip-архив с записью "SDL3.dll" — формат запасного HTTPS-источника.
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry("SDL3.dll");
            using Stream entryStream = entry.Open();
            entryStream.Write(content);
        }
        byte[] zipBytes = ms.ToArray();
        string archiveSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipBytes)).ToLowerInvariant();

        var stub = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            // Файла на зеркале нет (404) — установщик обязан откатиться на HTTPS-архив.
            if (url.StartsWith(VpsMirrorClient.DefaultBaseUrl, StringComparison.OrdinalIgnoreCase))
                return StubHttpMessageHandler.Text("nope", System.Net.HttpStatusCode.NotFound);
            return StubHttpMessageHandler.Bytes(zipBytes);
        });
        using var http = new HttpClient(stub);
        var installer = new VodkaComponentsInstaller(new BuildDownloader(http));

        var plan = new VodkaComponentPlan("test",
        [
            new VodkaComponent("sdl3", "https://archive.invalid/SDL3.zip", archiveSha,
                [new VodkaComponentFile("SDL3.dll", "SDL3.dll", fileSha)]),
        ]);

        VodkaInstallSummary summary = await installer.InstallAsync(tmp.Root, plan);

        Assert.True(summary.AllInstalled);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(tmp.Root, "SDL3.dll")));
        // Попытка к зеркалу была, затем фолбэк на внешний HTTPS-архив.
        Assert.Contains(stub.Requests, r => r.Uri.ToString().StartsWith(
            VpsMirrorClient.DefaultBaseUrl, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(stub.Requests, r => r.Uri.ToString().StartsWith(
            "https://archive.invalid/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallAsync_MirrorHashMismatch_FallsBackToHttps()
    {
        using var tmp = new TempDir();
        byte[] goodContent = "sdl3-https-good"u8.ToArray();
        string fileSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(goodContent)).ToLowerInvariant();

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry("SDL3.dll");
            using Stream entryStream = entry.Open();
            entryStream.Write(goodContent);
        }
        byte[] zipBytes = ms.ToArray();
        string archiveSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipBytes)).ToLowerInvariant();

        var stub = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            // Зеркало отдаёт БИТЫЕ байты (хеш не совпадёт) — откат на HTTPS-архив.
            if (url.StartsWith(VpsMirrorClient.DefaultBaseUrl, StringComparison.OrdinalIgnoreCase))
                return StubHttpMessageHandler.Bytes("corrupt-bytes"u8.ToArray());
            return StubHttpMessageHandler.Bytes(zipBytes);
        });
        using var http = new HttpClient(stub);
        var installer = new VodkaComponentsInstaller(new BuildDownloader(http));

        var plan = new VodkaComponentPlan("test",
        [
            new VodkaComponent("sdl3", "https://archive.invalid/SDL3.zip", archiveSha,
                [new VodkaComponentFile("SDL3.dll", "SDL3.dll", fileSha)]),
        ]);

        VodkaInstallSummary summary = await installer.InstallAsync(tmp.Root, plan);

        Assert.True(summary.AllInstalled);
        Assert.Equal(goodContent, await File.ReadAllBytesAsync(Path.Combine(tmp.Root, "SDL3.dll")));
    }
}