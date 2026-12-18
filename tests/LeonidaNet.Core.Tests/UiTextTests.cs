namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.Localization;

/// <summary>Локализация RU/EN: словарь UiText + разбор сохранённого языка (prefs.json).</summary>
public class UiTextTests
{
    [Fact]
    public void T_ReturnsRussianByDefault()
    {
        Assert.Equal("Готов к запуску.", UiText.T("status.ready", UiLanguage.Ru));
        Assert.Equal("▶  ИГРАТЬ", UiText.T("btn.play", UiLanguage.Ru));
    }

    [Fact]
    public void T_ReturnsEnglishWhenEn()
    {
        Assert.Equal("Ready to launch.", UiText.T("status.ready", UiLanguage.En));
        Assert.Equal("▶  PLAY", UiText.T("btn.play", UiLanguage.En));
        Assert.Equal("Only ready Vodka builds are supported",
            UiText.T("status.build_rejected", UiLanguage.En));
    }

    [Fact]
    public void T_UnknownKey_ReturnsKeyItself()
    {
        Assert.Equal("no.such.key", UiText.T("no.such.key", UiLanguage.Ru));
        Assert.Equal("no.such.key", UiText.T("no.such.key", UiLanguage.En));
    }

    [Fact]
    public void Format_SubstitutesArguments()
    {
        Assert.Equal("Папка игры: C:\\Games\\Vodka",
            UiText.Format("status.folder_set", UiLanguage.Ru, @"C:\Games\Vodka"));
        Assert.Equal("GPU: NVIDIA GeForce RTX 5060 (8 ГБ VRAM)",
            UiText.Format("gpu.found", UiLanguage.Ru, "NVIDIA GeForce RTX 5060", 8));
        Assert.Equal("GPU: NVIDIA GeForce RTX 5060 (8 GB VRAM)",
            UiText.Format("gpu.found", UiLanguage.En, "NVIDIA GeForce RTX 5060", 8));
    }

    [Fact]
    public void Parse_EnOnlyForEn()
    {
        Assert.Equal(UiLanguage.En, UiText.Parse("en"));
        Assert.Equal(UiLanguage.En, UiText.Parse("EN"));
        Assert.Equal(UiLanguage.Ru, UiText.Parse("ru"));
        Assert.Equal(UiLanguage.Ru, UiText.Parse(null));
        Assert.Equal(UiLanguage.Ru, UiText.Parse("de"));
    }

    [Fact]
    public void Keys_NotEmpty()
    {
        Assert.NotEmpty(UiText.Keys);
        Assert.Contains("btn.play", UiText.Keys);
        Assert.Contains("toggle.trainer", UiText.Keys);
        Assert.Contains("card.runner.subtitle", UiText.Keys);
    }

    [Fact]
    public void WeightStyle_Keys_Present()
    {
        Assert.Contains("label.weight", UiText.Keys);
        Assert.Contains("label.style", UiText.Keys);
        Assert.Contains("weight.3", UiText.Keys);
        Assert.Contains("style.5", UiText.Keys);
        Assert.Equal("1 · Повседневный", UiText.T("style.1", UiLanguage.Ru));
        Assert.Equal("4 · Heavy", UiText.T("weight.4", UiLanguage.En));
    }

    [Fact]
    public void PingValue_KeyExistsAndFormatsMilliseconds()
    {
        // Фикс бага: в шапке отображался ключ «ping.value» вместо числа миллисекунд.
        Assert.Contains("ping.value", UiText.Keys);
        Assert.Equal("45 мс", UiText.Format("ping.value", UiLanguage.Ru, 45));
        Assert.Equal("45 ms", UiText.Format("ping.value", UiLanguage.En, 45));
    }

    [Fact]
    public void VersionLatestSuffix_And_ResolvingVersion_KeyExist()
    {
        Assert.Equal("(Latest)", UiText.T("version.latest_suffix", UiLanguage.Ru));
        Assert.Equal("Скачивание Vodka v0.7.1: 45% (120 / 260 МБ)",
            UiText.Format("download.status", UiLanguage.Ru, "Vodka", "v0.7.1", "45", "120", "260"));
        Assert.Equal("Определение сборки Vodka v0.7.0…",
            UiText.Format("download.resolving_version", UiLanguage.Ru, "Vodka", "v0.7.0"));
    }

    [Fact]
    public void ExpertToolsGuide_KeysExist_AndErrorTextsPointToHelpOverlay()
    {
        // § UX 2026-12 (Часть 2): блок «Инструменты «Эксперта»» в оверлее «❓ Не могу запустить!».
        Assert.Contains("help.expert.title", UiText.Keys);
        Assert.Contains("help.expert.switch", UiText.Keys);
        Assert.Contains("help.expert.repair", UiText.Keys);
        Assert.Contains("help.expert.vram", UiText.Keys);
        Assert.Contains("help.expert.shaders", UiText.Keys);
        Assert.Contains("правом верхнем углу", UiText.T("help.expert.switch", UiLanguage.Ru));
        Assert.Contains("dxgi.dll", UiText.T("help.expert.repair", UiLanguage.Ru));
        Assert.Contains("VRAM", UiText.T("help.expert.vram", UiLanguage.Ru));
        Assert.Contains("фризы", UiText.T("help.expert.shaders", UiLanguage.Ru));

        // Ошибки запуска/краша больше не обещают скрытую в «Новичке» кнопку «🛠 Починить»:
        // текст ведёт игрока к оверлею «❓ Не могу запустить!» или к режиму «Эксперт».
        Assert.Contains("❓ Не могу запустить!", UiText.T("toast.game_crashed", UiLanguage.Ru));
        Assert.Contains("«Эксперт»", UiText.T("toast.game_crashed", UiLanguage.Ru));
        Assert.Contains("Can't launch?", UiText.T("toast.game_crashed", UiLanguage.En));
        Assert.Contains("❓ Не могу запустить!", UiText.T("help.step.4", UiLanguage.Ru));
        Assert.Contains("❓ Не могу запустить!", UiText.T("hint.dxgi_antivirus", UiLanguage.Ru));
        Assert.Contains("Can't launch?", UiText.T("hint.dxgi_antivirus", UiLanguage.En));
    }
}