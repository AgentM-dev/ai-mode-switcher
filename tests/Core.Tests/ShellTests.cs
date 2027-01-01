using Microsoft.Win32;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>실제 시작 앱 목록과 바탕화면은 건드리지 않고 시험용 위치만 쓴다.</summary>
public sealed class ShellTests : IDisposable
{
    readonly string root = @"Software\AmsTest-" + Guid.NewGuid().ToString("N"), dir = Path.Combine(Path.GetTempPath(), "ams-shell-" + Guid.NewGuid().ToString("N"), "바탕 화면");
    public ShellTests() => Directory.CreateDirectory(dir);
    public void Dispose() { Registry.CurrentUser.DeleteSubKeyTree(root, false); Directory.Delete(Path.GetDirectoryName(dir)!, true); }

    [Fact]
    public void Auto_start_turns_on_and_off()
    {
        var s = new Shell(@"D:\my app\AiModeSwitcher.exe", dir, root);
        Assert.False(s.AutoStart);
        s.AutoStart = true;
        Assert.True(s.AutoStart);
        using (var k = Registry.CurrentUser.OpenSubKey(root + @"\Run")) Assert.Equal("\"D:\\my app\\AiModeSwitcher.exe\" --tray", k!.GetValue("AiModeSwitcher"));
        Assert.False(new Shell(@"D:\moved\AiModeSwitcher.exe", dir, root).AutoStart);        // 폴더를 옮기면 다시 켜야 한다
        using (var k = Registry.CurrentUser.CreateSubKey(root + @"\Explorer\StartupApproved\Run")) k.SetValue("AiModeSwitcher", new byte[] { 3, 0, 0, 0 });
        Assert.False(s.AutoStart);                                                           // 작업 관리자에서 끈 경우
        s.AutoStart = true;
        Assert.True(s.AutoStart);
        s.AutoStart = false;
        Assert.False(s.AutoStart);
    }

    [Fact]
    public void Taskbar_icon_follows_the_windows_setting()
    {
        var s = new Shell(@"D:\my app\AiModeSwitcher.exe", dir, root, root + @"\Icons");
        Assert.Null(s.Pinned);                                                               // 이 값을 쓰지 않는 Windows
        using (var other = Registry.CurrentUser.CreateSubKey(root + @"\Icons\1")) other.SetValue("ExecutablePath", @"D:\other.exe");
        Assert.Null(s.Pinned);
        using (var mine = Registry.CurrentUser.CreateSubKey(root + @"\Icons\2")) mine.SetValue("ExecutablePath", @"D:\my app\AiModeSwitcher.exe");
        Assert.False(s.Pinned);
        s.Pinned = true;
        Assert.True(s.Pinned);
        using (var other = Registry.CurrentUser.OpenSubKey(root + @"\Icons\1")) Assert.Null(other!.GetValue("IsPromoted"));     // 다른 프로그램은 그대로
        s.Pinned = false;
        Assert.False(s.Pinned);
    }

    [Fact]
    public void Shortcut_points_to_the_program()
    {
        var exe = Path.Combine(dir, "AiModeSwitcher.exe");
        File.WriteAllText(exe, "");
        var s = new Shell(exe, dir, root);
        Assert.False(s.HasShortcut);
        s.CreateShortcut();
        Assert.True(s.HasShortcut);
        Assert.Contains("AiModeSwitcher.exe", System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(Path.Combine(dir, "AI Mode Switcher.lnk"))) + System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(dir, "AI Mode Switcher.lnk"))));
        s.RemoveShortcut();
        Assert.False(s.HasShortcut);
    }
}
