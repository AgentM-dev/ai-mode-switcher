using System.Reflection;
using Microsoft.Win32;

namespace ModeSwitcher.Core;

/// <summary>Windows 시작 시 자동 실행, 작업 표시줄의 로봇, 바로가기, 설치된 앱 목록. 사용자가 설치하거나 설정에서 켤 때만 바꾼다.</summary>
public sealed class Shell(string exe, string desktop, string registryRoot = @"Software\Microsoft\Windows\CurrentVersion", string iconsKey = @"Control Panel\NotifyIconSettings")
{
    const string Name = "AiModeSwitcher";
    string RunKey => registryRoot + @"\Run";
    string ApprovedKey => registryRoot + @"\Explorer\StartupApproved\Run";   // 작업 관리자의 시작 앱에서 끈 기록
    string Command => $"\"{exe}\" --tray";
    string AppKey => registryRoot + @"\Uninstall\" + Name;
    const string Link = "AI Mode Switcher.lnk";
    string LinkPath => Path.Combine(desktop, Link);

    public bool AutoStart
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            using var off = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return run?.GetValue(Name) as string == Command && !(off?.GetValue(Name) is byte[] { Length: > 0 } b && b[0] % 2 == 1);
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) run.SetValue(Name, Command); else run.DeleteValue(Name, false);
            using var off = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
            off?.DeleteValue(Name, false);
        }
    }

    /// <summary>로봇이 작업 표시줄에 늘 보이는지. false면 숨겨진 아이콘(^) 안에 있다. Windows 설정의 '기타 시스템 트레이 아이콘'과 같은 값이고, 바꾸면 바로 옮겨진다. 이 값을 쓰지 않는 Windows에서는 null이다.</summary>
    public bool? Pinned
    {
        get { using var k = Icon(false); return k == null ? null : k.GetValue("IsPromoted") is 1; }
        set { using var k = Icon(true); k?.SetValue("IsPromoted", value == true ? 1 : 0); }
    }
    RegistryKey? Icon(bool write)
    {
        using var all = Registry.CurrentUser.OpenSubKey(iconsKey);
        foreach (var id in all?.GetSubKeyNames() ?? [])
        {
            var k = all!.OpenSubKey(id, write);
            if (exe.Equals(k?.GetValue("ExecutablePath") as string, StringComparison.OrdinalIgnoreCase)) return k;
            k?.Dispose();
        }
        return null;
    }

    public bool HasShortcut => File.Exists(LinkPath);
    public void RemoveShortcut() => File.Delete(LinkPath);

    /// <summary>설치한 앱으로 등록한다. 시작 메뉴와 Windows 설정의 '설치된 앱'에 나온다.</summary>
    public void Register(string menu, string version)
    {
        Save(Path.Combine(menu, Link));
        using var k = Registry.CurrentUser.CreateSubKey(AppKey);
        foreach (var (name, value) in new (string, object)[]
        {
            ("DisplayName", "AI Mode Switcher"), ("DisplayVersion", version), ("DisplayIcon", exe), ("InstallLocation", Path.GetDirectoryName(exe)!),
            ("UninstallString", $"\"{exe}\" --uninstall"), ("QuietUninstallString", $"\"{exe}\" --uninstall --quiet"),
            ("EstimatedSize", (int)(new FileInfo(exe).Length / 1024)), ("NoModify", 1), ("NoRepair", 1),
        }) k.SetValue(name, value);
    }
    /// <summary>이 앱이 Windows에 남긴 것을 모두 지운다. 자동 실행은 이 프로그램을 가리킬 때만 끈다.</summary>
    public void Unregister(string menu)
    {
        string? now;
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey)) now = run?.GetValue(Name) as string;
        if (now == Command) AutoStart = false;
        RemoveShortcut();
        File.Delete(Path.Combine(menu, Link));
        Registry.CurrentUser.DeleteSubKeyTree(AppKey, false);
    }

    public void CreateShortcut() => Save(LinkPath);
    void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("바로가기 기능을 쓸 수 없습니다.");
        var shell = Activator.CreateInstance(type)!;
        var link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path])!;
        void Set(string n, string v) => link.GetType().InvokeMember(n, BindingFlags.SetProperty, null, link, [v]);
        Set("TargetPath", exe);
        Set("WorkingDirectory", Path.GetDirectoryName(exe)!);
        Set("IconLocation", exe + ",0");
        Set("Description", "AI 작업을 일반, 게임, 야간 모드로 바꿉니다");
        link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }
}
