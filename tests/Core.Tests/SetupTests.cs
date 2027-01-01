using System.Diagnostics;
using Microsoft.Win32;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>설치하고, 새 버전으로 바꾸고, 지우는 일. 모두 임시 폴더와 시험용 레지스트리에서만 한다.</summary>
public sealed class SetupTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "ams-setup-" + Guid.NewGuid().ToString("N")), key = @"Software\AmsTest-" + Guid.NewGuid().ToString("N");
    string From => Path.Combine(root, "받은 폴더");
    string To => Path.Combine(root, "AiModeSwitcher");
    public SetupTests() { foreach (var f in new[] { Setup.App, Setup.Hook, @"rules\default-rules.json" }) Put(From, f, "1"); }
    public void Dispose() { Registry.CurrentUser.DeleteSubKeyTree(key, false); try { Directory.Delete(root, true); } catch (IOException) { } }
    static void Put(string dir, string name, string text) { var f = Path.Combine(dir, name); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }

    [Fact]
    public void Installs_from_the_unpacked_folder_only()
    {
        var s = new Setup(From, To);
        Assert.True(s.Needed);
        Assert.Null(s.Older);
        s.Copy();
        Assert.NotNull(s.Older);
        Assert.False(new Setup(To, To).Needed);                                  // 설치된 자리에서 켜면 바로 쓴다
        Assert.True(new Setup(To + "\\", To).Here);
        var built = Path.Combine(root, "source");                                // 소스에서 빌드한 것은 규칙이 위 폴더에 있다
        Put(built, @"rules\default-rules.json", ""); Put(built, @"dist\" + Setup.Hook, ""); Put(built, @"dist\" + Setup.App, "");
        Assert.False(new Setup(Path.Combine(built, "dist"), To).Needed);
    }

    [Fact]
    public void Update_keeps_data_and_replaces_files_in_use()
    {
        new Setup(From, To).Copy();
        Put(To, @"data\state.json", "mine");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), Path.Combine(To, Setup.Hook), true);
        using var busy = Process.Start(new ProcessStartInfo(Path.Combine(To, Setup.Hook), "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        Put(From, Setup.Hook, "2");
        new Setup(From, To).Copy();                                              // AI가 훅을 쓰고 있어도 바뀐다
        Assert.Equal("2", File.ReadAllText(Path.Combine(To, Setup.Hook)));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(To, @"data\state.json")));
        Assert.NotEmpty(Directory.GetFiles(To, "*.old"));
        busy.Kill(); busy.WaitForExit();
        for (var i = 0; i < 20 && Directory.GetFiles(To, "*.old").Length > 0; i++) { Setup.Sweep(To); Thread.Sleep(100); }
        Assert.Empty(Directory.GetFiles(To, "*.old"));
        Assert.Empty(Directory.GetFiles(To, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void Erase_removes_only_the_installed_folder()
    {
        new Setup(From, To).Copy();
        Put(To, @"data\logs\a.jsonl", "");
        Assert.ThrowsAny<InvalidOperationException>(() => new Setup(From, To).Erase());       // 받은 폴더에서는 지우지 않는다
        Assert.ThrowsAny<InvalidOperationException>(() => new Setup(From, From).Erase());     // 이름이 다른 폴더도 지우지 않는다
        using var p = Process.Start(new Setup(To, To).Erase())!;
        Assert.True(p.WaitForExit(20000));
        Assert.False(Directory.Exists(To));
        Assert.True(File.Exists(Path.Combine(From, Setup.App)));
    }

    [Fact]
    public void Place_avoids_spaces()
    {
        Assert.Equal(@"C:\Users\hong\AppData\Local\Programs\AiModeSwitcher", Setup.Place(@"C:\Users\hong\AppData\Local", @"C:\"));
        Assert.Equal(@"C:\AiModeSwitcher", Setup.Place(@"C:\no such\Hong Gildong", @"C:\"));   // 짧은 이름을 구할 수 없는 폴더
        var dir = Path.Combine(root, "Hong Gil Dong");
        Put(dir, Setup.Hook, "");
        var plain = Win32.Plain(Path.Combine(dir, Setup.Hook));
        if (plain.Contains(' ')) return;                                         // 짧은 이름을 쓰지 않는 드라이브
        Assert.True(File.Exists(plain));
        Assert.EndsWith("\\" + Setup.Hook, plain);
        var home = Path.Combine(root, "home");
        var i = new Installer(new Store(home), home, Path.Combine(dir, Setup.Hook));
        foreach (var a in Installer.Agents) { i.Connect(a); Assert.False(i.Outdated(a)); Assert.True(i.Mine(a)); }
        Assert.DoesNotContain("Hong Gil", File.ReadAllText(i.FileOf("codex")));
        Assert.False(new Installer(new Store(home), home, @"D:\other\ams-hook.exe").Mine("codex"));     // 다른 폴더에 있는 같은 앱의 연결
    }

    [Theory]
    [InlineData(".claude", "claude", true)]
    [InlineData(".codex", "codex", true)]
    [InlineData(".gemini", "antigravity", false)]                                // Gemini CLI만 쓰는 컴퓨터
    [InlineData(".gemini/config", "antigravity", true)]
    [InlineData(".gemini/antigravity-cli", "antigravity", true)]
    public void Finds_installed_agents(string folder, string agent, bool found)
    {
        Directory.CreateDirectory(Path.Combine(root, "u", folder));
        Assert.Equal(found, Installer.Found(Path.Combine(root, "u"), agent));
        Assert.All(Installer.Agents.Where(a => a != agent), a => Assert.False(Installer.Found(Path.Combine(root, "u"), a)));
    }

    [Fact]
    public void Registers_as_an_installed_app()
    {
        new Setup(From, To).Copy();
        string exe = Path.Combine(To, Setup.App), menu = Path.Combine(root, "menu"), desk = Path.Combine(root, "desk");
        var s = new Shell(exe, desk, key);
        s.Register(menu, "1.0.0");
        s.AutoStart = true;
        s.CreateShortcut();
        using (var k = Registry.CurrentUser.OpenSubKey(key + @"\Uninstall\AiModeSwitcher"))
        {
            Assert.Equal($"\"{exe}\" --uninstall", k!.GetValue("UninstallString"));
            Assert.Equal("1.0.0", k.GetValue("DisplayVersion"));
        }
        Assert.Single(Directory.GetFiles(menu, "*.lnk"));
        s.Unregister(menu);
        Assert.False(s.AutoStart);
        Assert.Empty(Directory.GetFiles(menu)); Assert.Empty(Directory.GetFiles(desk));
        Assert.Null(Registry.CurrentUser.OpenSubKey(key + @"\Uninstall\AiModeSwitcher"));
        new Shell(@"D:\other\AiModeSwitcher.exe", desk, key).AutoStart = true;
        s.Unregister(menu);                                                      // 다른 폴더에 있는 같은 앱의 자동 실행은 남긴다
        Assert.True(new Shell(@"D:\other\AiModeSwitcher.exe", desk, key).AutoStart);
    }
}
