namespace PureUninstaller.Core.Services;

/// <summary>一套界面配色。颜色按 <see cref="ThemeCatalog.Keys"/> 的顺序排列。</summary>
public sealed record ThemePalette(string Id, string Name, bool IsDark, string Colors)
{
    private readonly string[] _values = Colors.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    public string this[string key] => "#" + _values[Array.IndexOf(ThemeCatalog.Keys, key)];
    public int Count => _values.Length;
}

public static class ThemeCatalog
{
    public static readonly string[] Keys =
    [
        "Bg", "Surface", "SurfaceAlt", "Line", "LineStrong", "Text", "TextMuted", "Hover", "Selected",
        "Accent", "AccentHover", "OnAccent", "Danger", "DangerSoft", "Warn", "WarnSoft", "AccentSoft", "Thumb",
    ];

    public static readonly IReadOnlyList<ThemePalette> All =
    [
        new("pine", "青松", false, """
            F3F6F5 FFFFFF F7F9F8 DDE4E1 A9B6B1 17211E 5A6964 EAF0EE D9EDE7
            0B7A62 096551 FFFFFF B93227 FBE9E7 8A5A00 FBF0DA E0F1EC B9C4C0
            """),
        new("sky", "晴空", false, """
            F2F6FB FFFFFF F6F9FD DAE3EE A3B3C6 142033 53637A E8EFF8 D6E6FB
            1A5FB4 154E95 FFFFFF B5302B FCE9E8 855600 FBF0D9 E1ECFB B5C2D2
            """),
        new("lotus", "藕荷", false, """
            FAF4F6 FFFFFF FCF8F9 EBDDE2 C2A9B2 2A1820 705863 F5EAEE F6DCE5
            A62E5C 8A244B FFFFFF B3301F FCE9E5 815500 FAF0DA F9E4EB D2BDC5
            """),
        new("oat", "燕麦", false, """
            F7F3EB FFFDF8 FAF6EE E6DDCC B9AA90 2A2318 6A5D49 F0E9DB F3E1CC
            99481A 7F3B14 FFFFFF AC2B24 FAE6E1 7A5200 F7EBCB F6E6D6 CDBFA8
            """),
        new("paper", "素白", false, """
            F6F6F6 FFFFFF FAFAFA E1E1E1 ABABAB 161616 5C5C5C EDEDED E2E2E2
            262626 454545 FFFFFF B3261E FBE9E7 805400 FAF0DA E9E9E9 C0C0C0
            """),
        new("night-pine", "夜松", true, """
            141918 1C2321 212927 2E3835 5B6B66 E6ECEA 9AABA5 27302E 1F4038
            3CC2A2 5AD3B6 0C1A16 F08A7E 3D2421 E9B85B 3A2F19 1E3A33 46544F
            """),
        new("deep-sea", "深海", true, """
            0F1722 172231 1C293A 293A50 566C88 E4ECF6 9AACC3 213046 1D3D64
            69B1FF 8CC4FF 08182B FF8F87 41242A F0BC5E 3A301C 1B3452 40546E
            """),
        new("dusk", "暮紫", true, """
            191521 231E2E 292336 3A324C 70648A ECE7F5 AEA3C2 2F283E 443566
            BFA2FF D1BCFF 1C1030 FF8E93 45232F EDB961 3B2F20 352A50 574C6D
            """),
        new("roast", "炭焙", true, """
            1A1613 241F1A 2A241F 3C342C 75695B F1EAE1 B5A898 322B24 4E3820
            F0A54A F7BB70 231503 FF8D7C 45251F EFC25C 3D3119 40301D 5B5045
            """),
        new("ink", "墨黑", true, """
            000000 101010 161616 2A2A2A 666666 F2F2F2 A8A8A8 1E1E1E 333333
            EDEDED FFFFFF 101010 FF8A80 3A1D1B F0C060 352B14 262626 4A4A4A
            """),
    ];

    /// <summary>启用云母效果时，主题底色盖在云母上的不透明度。越高越接近主题本色，文字对比也越稳定。</summary>
    public const double MicaTint = 0.6;

    public const string DefaultLight = "pine";
    public const string DefaultDark = "night-pine";

    /// <summary>找不到、或深浅不符时返回默认主题。</summary>
    public static ThemePalette Get(string? id, bool dark) =>
        All.FirstOrDefault(t => t.Id == id && t.IsDark == dark) ?? All.First(t => t.Id == (dark ? DefaultDark : DefaultLight));
}
