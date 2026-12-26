using System.Globalization;

namespace PureUninstaller.Tests;

public class ThemeTests
{
    public static TheoryData<string> Ids => new(ThemeCatalog.All.Select(t => t.Id));

    private static double Luminance(string hex)
    {
        double C(int at)
        {
            var v = int.Parse(hex.Substring(at, 2), NumberStyles.HexNumber) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * C(1) + 0.7152 * C(3) + 0.0722 * C(5);
    }

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Theory, MemberData(nameof(Ids))]
    public void Every_theme_is_complete_and_readable(string id)
    {
        var t = ThemeCatalog.All.Single(x => x.Id == id);
        Assert.Equal(ThemeCatalog.Keys.Length, t.Count);
        Assert.Equal(t.IsDark, Luminance(t["Bg"]) < 0.2);
        (string Fore, string[] Backs)[] pairs =
        [
            ("Text", ["Bg", "Surface", "SurfaceAlt", "Hover", "Selected"]), ("TextMuted", ["Bg", "Surface", "SurfaceAlt", "Hover", "Selected"]),
            ("Accent", ["Bg", "Surface", "SurfaceAlt", "Hover", "AccentSoft"]), ("OnAccent", ["Accent", "AccentHover"]),
            ("Danger", ["Bg", "Surface", "DangerSoft"]), ("Warn", ["Bg", "Surface", "WarnSoft"]),
        ];
        var bad = pairs.SelectMany(p => p.Backs.Select(b => (p.Fore, Back: b, Ratio: Contrast(t[p.Fore], t[b])))).Where(x => x.Ratio < 4.5)
            .Select(x => $"{x.Fore}/{x.Back}={x.Ratio:0.00}").ToList();
        Assert.True(bad.Count == 0, string.Join(" ", bad));
    }

    /// <summary>云母的明暗随壁纸变化，取两端的颜色检查叠加后的文字对比。</summary>
    [Theory, MemberData(nameof(Ids))]
    public void Text_stays_readable_over_mica(string id)
    {
        var t = ThemeCatalog.All.Single(x => x.Id == id);
        foreach (var mica in t.IsDark ? new[] { 0x10, 0x20, 0x2C } : [0xE2, 0xF3, 0xFF])
        {
            int Blend(int at) => (int)Math.Round(int.Parse(t["Bg"].Substring(at, 2), NumberStyles.HexNumber) * ThemeCatalog.MicaTint + mica * (1 - ThemeCatalog.MicaTint));
            var back = $"#{Blend(1):X2}{Blend(3):X2}{Blend(5):X2}";
            foreach (var fore in new[] { "Text", "TextMuted", "Accent", "Danger" }) Assert.True(Contrast(t[fore], back) >= 4.5, $"{fore} on {back} = {Contrast(t[fore], back):0.00}");
        }
    }

    [Fact]
    public void Light_and_dark_each_offer_several_themes_and_unknown_ids_fall_back()
    {
        Assert.True(ThemeCatalog.All.Count(t => t.IsDark) >= 4);
        Assert.True(ThemeCatalog.All.Count(t => !t.IsDark) >= 4);
        Assert.Equal(ThemeCatalog.All.Count, ThemeCatalog.All.Select(t => t.Id).Distinct().Count());
        Assert.Equal(ThemeCatalog.DefaultDark, ThemeCatalog.Get("nope", true).Id);
        Assert.Equal(ThemeCatalog.DefaultLight, ThemeCatalog.Get("deep-sea", false).Id);
        Assert.Equal("deep-sea", ThemeCatalog.Get("deep-sea", true).Id);
    }
}
