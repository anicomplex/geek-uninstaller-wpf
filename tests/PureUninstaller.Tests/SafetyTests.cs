using Microsoft.Win32;

namespace PureUninstaller.Tests;

public class SafetyTests
{
    private static readonly SystemLayout L = new()
    {
        Windows = @"C:\Windows", ProgramFiles = @"C:\Program Files", ProgramFilesX86 = @"C:\Program Files (x86)", ProgramData = @"C:\ProgramData",
        UserProfile = @"C:\Users\me", Roaming = @"C:\Users\me\AppData\Roaming", Local = @"C:\Users\me\AppData\Local",
        UserStartMenu = @"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu", CommonStartMenu = @"C:\ProgramData\Microsoft\Windows\Start Menu",
        UserDesktop = @"C:\Users\me\Desktop", CommonDesktop = @"C:\Users\Public\Desktop",
        OtherProtected = [@"C:\Users\me\Documents", @"D:\MyDocs"],
    };
    private static readonly SafetyGuard G = new(L, @"D:\Tools\Pure");

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("C:")] [InlineData(@"C:\")] [InlineData(@"D:\")] [InlineData(@"\\server\share\x")] [InlineData(@"relative\x")]
    [InlineData(@"C:\Windows")] [InlineData(@"c:\windows\")] [InlineData(@"C:\Windows\System32\foo")] [InlineData(@"C:\Users")] [InlineData(@"C:\Users\me")]
    [InlineData(@"C:\Users\bob\AppData\Local\Foo")] [InlineData(@"C:\Users\me\AppData")] [InlineData(@"C:\Users\me\AppData\Local")]
    [InlineData(@"C:\Users\me\AppData\Local\Programs")] [InlineData(@"C:\Users\me\AppData\Local\Microsoft\Foo")] [InlineData(@"C:\Users\me\AppData\Local\Packages\Foo")]
    [InlineData(@"C:\Users\me\Documents")] [InlineData(@"C:\Users\me\Desktop")] [InlineData(@"D:\MyDocs")]
    [InlineData(@"C:\Program Files")] [InlineData(@"C:\Program Files\")] [InlineData(@"C:\Program Files\Foo\..")] [InlineData(@"C:\Program Files\Foo\..\..\Windows")]
    [InlineData(@"C:\Program Files\Common Files")] [InlineData(@"C:\Program Files\Common Files\microsoft shared")] [InlineData(@"C:\Program Files\WindowsApps\Foo")]
    [InlineData(@"C:\Program Files\dotnet")] [InlineData(@"C:\ProgramData")] [InlineData(@"C:\ProgramData\Microsoft")] [InlineData(@"C:\ProgramData\Package Cache\x")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu")] [InlineData(@"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData(@"D:\Tools")] [InlineData(@"D:\Tools\Pure")] [InlineData(@"C:\Program Files\*")] [InlineData(@"C:\System Volume Information")] [InlineData(@"C:\$Recycle.Bin\x")]
    [InlineData(@"C:\Program Files. ")] [InlineData(@"C:\Program Files .\")] [InlineData(@"C:\Windows.\Foo")] [InlineData(@"C:\Users \me\Documents")] [InlineData(@"C:\...")] [InlineData(@"C:\Program Files\Foo:stream")]
    public void Refuses_dangerous_folders(string? path) => Assert.False(G.CanDeleteFolder(path));

    [Theory]
    [InlineData(@"C:\Program Files\Foo")] [InlineData(@"C:\Program Files (x86)\Foo\Bar")] [InlineData(@"C:\Program Files\Common Files\Foo")]
    [InlineData(@"C:\ProgramData\Foo")] [InlineData(@"C:\Users\me\AppData\Roaming\Foo")] [InlineData(@"C:\Users\me\AppData\Local\Programs\Foo")]
    [InlineData(@"C:\Users\me\AppData\LocalLow\Foo")] [InlineData(@"D:\Games\Foo")] [InlineData(@"D:\Foo")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Foo")]
    public void Allows_application_folders(string path) => Assert.True(G.CanDeleteFolder(path));

    [Theory]
    [InlineData(@"SOFTWARE")] [InlineData(@"SOFTWARE\Microsoft")] [InlineData(@"SOFTWARE\Microsoft\Windows")] [InlineData(@"SOFTWARE\WOW6432Node")]
    [InlineData(@"SOFTWARE\WOW6432Node\Microsoft")] [InlineData(@"SOFTWARE\Classes")] [InlineData(@"SOFTWARE\Classes\CLSID")] [InlineData(@"SOFTWARE\Policies\Foo")]
    [InlineData(@"SOFTWARE\Google")] [InlineData(@"SOFTWARE\Foo\")] [InlineData(@"SYSTEM\CurrentControlSet\Services\Foo")] [InlineData(@"HARDWARE\Foo")]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")] [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\")]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")]
    public void Refuses_dangerous_keys(string path) => Assert.False(G.CanDeleteKey(new(RegistryHive.LocalMachine, path)));

    [Theory]
    [InlineData(@"SOFTWARE\Foo")] [InlineData(@"SOFTWARE\WOW6432Node\Foo\Bar")] [InlineData(@"SOFTWARE\Google\Foo")]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Foo")] [InlineData(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\foo.exe")]
    public void Allows_application_keys(string path) => Assert.True(G.CanDeleteKey(new(RegistryHive.CurrentUser, path)));

    [Fact]
    public void Other_hives_refused() => Assert.False(G.CanDeleteKey(new(RegistryHive.Users, @"SOFTWARE\Foo")));

    [Fact]
    public void Values_only_in_known_places()
    {
        Assert.True(G.CanDeleteValue(new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"), "Foo"));
        Assert.False(G.CanDeleteValue(new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"), ""));
        Assert.False(G.CanDeleteValue(new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon"), "Shell"));
    }
}
