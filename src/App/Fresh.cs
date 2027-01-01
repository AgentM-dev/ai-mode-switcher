using System.Diagnostics;
using System.IO;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>설치하기 전. 고른 것을 기억만 하다가 설치를 누르면 한 번에 적용한다. 그 전에는 이 컴퓨터에 아무것도 만들거나 바꾸지 않는다.</summary>
sealed class Fresh : Host
{
    readonly Setup setup;
    readonly Action leave;
    readonly List<LogEntry> failed = [];            // 설치하기 전이라 기록할 곳이 없다

    public Fresh(Setup setup, Action leave) : base(new View(new AppState(), new(0, 0), new(0, 0), new(0, 0), [], [], 0, 0, 0))
    {
        (this.setup, this.leave) = (setup, leave);
        (Target, Older, Shortcut, Toured) = (setup.Home, setup.Older, true, false);
        Refresh();
    }

    public override Task Refresh() { Agents = [.. Installer.Agents.Where(a => Installer.Found(Places.User, a))]; return Done(); }

    public override async Task Install()
    {
        if (Busy) return;
        Busy = true;
        await Done();
        try
        {
            await Task.Run(() => { Places.StopRunning(); setup.Copy(); });
            var store = new Store(setup.Home);
            var shell = Places.Shell(setup.Exe);
            shell.Register(Places.Menu, Version);
            if (Older != null) File.WriteAllText(store.PathOf("after-build.txt"), "window");       // 새 버전으로 바꾸었다고 알리게 한다
            else
            {
                if (AutoStart) shell.AutoStart = true;
                if (Shortcut) shell.CreateShortcut();
                var installer = new Installer(store, Places.User, setup.HookExe);
                foreach (var a in Agents.Where(Picked.Contains))
                    try { installer.Connect(a); }
                    catch (Exception x) when (Known(x)) { }       // 다음 화면에 연결 버튼이 남고, 누르면 이유를 알려 준다
            }
            Process.Start(new ProcessStartInfo(setup.Exe) { UseShellExecute = false, WorkingDirectory = setup.Home })?.Dispose();
            leave();
        }
        catch (Exception x) when (Known(x))
        {
            Busy = false;
            failed.Add(new LogEntry { Kind = "error", Title = "설치 실패", Reason = x.ToString() });
            Say("설치하지 못했습니다: " + (x.InnerException ?? x).Message);
            await Done();
        }
    }
    // ---------- 버그 제보 ----------
    public override string Details() => Reporter.Facts(this, failed);
    public override void SendReport(string what, string details) => Reporter.Open(this, what, details);
    public override void CopyReport(string what, string details) => Reporter.Copy(this, what, details);

    static bool Known(Exception x) => x is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or System.Security.SecurityException
        or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or System.Reflection.TargetInvocationException;
}
