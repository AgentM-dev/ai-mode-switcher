using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

public partial class App : System.Windows.Application
{
    Mutex? single;
    EventWaitHandle? showSignal, quitSignal;
    Engine? engine;
    Host host = null!;
    MainWindow window = null!;
    TrayPanel quick = null!, menu = null!;
    Tray? tray;
    Win32.WinEvent? onForeground;   // GC가 콜백을 지우지 않게 잡아 둔다
    nint winHook;
    readonly CancellationTokenSource stop = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--shot", var dir, ..]) { Shots.Run(dir, e.Args.ElementAtOrDefault(2) ?? ""); Shutdown(); return; }
        if (e.Args is ["--demo", ..]) { Demo(e.Args[1..]); return; }

        if (Store.Find() == null) { Tell("압축을 먼저 풀어 주세요. 받은 압축 파일을 오른쪽 버튼으로 눌러 '압축 풀기'를 고르고, 풀린 폴더에서 다시 실행하면 됩니다."); Shutdown(); return; }
        var setup = Places.Setup;
        if (e.Args.Contains("--uninstall")) { Uninstall(setup, e.Args.Contains("--quiet")); Shutdown(); return; }
        if (setup.Needed) { Install(setup); return; }
        Setup.Sweep(Places.Here);

        var id = Places.Id;
        single = new Mutex(true, id, out var first);
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Show");
        if (!first) { showSignal.Set(); Shutdown(); return; }

        var store = Store.Open();
        void Failed(Exception x) => store.Log(new LogEntry { Kind = "error", Title = "화면 오류", Reason = x.ToString() });
        DispatcherUnhandledException += (_, x) => { Failed(x.Exception); x.Handled = true; };
        System.Windows.Forms.Application.ThreadException += (_, x) => Failed(x.Exception);      // 트레이 쪽 오류는 위로 오지 않고 .NET 오류 창으로 뜬다
        var installer = new Installer(store, Places.User, Path.Combine(Places.Here, Setup.Hook));
        engine = new Engine(store, GpuMemory.ByPid) { ConnectedAt = installer.ConnectedAt, TabOf = new OrcaTabs(OrcaTabs.Ask).Get, CpuWatts = CpuPower.Watts, PowerOff = () => { if (!Places.Test) _ = Task.Run(() => PowerOff(store)); } };
        host = new Live(engine, store, installer, new Inventory(store, Places.User), Places.Shell(Path.Combine(Places.Here, Setup.App)), () => { Quit(); Shutdown(); });
        engine.Notice += t => Dispatcher.BeginInvoke(() => host.Say(t));
        MakeWindows();
        tray = new Tray(host, window, quick, menu);
        onForeground = (_, _, hwnd, _, _, _, _) => engine.OnForeground(hwnd);
        winHook = Win32.SetWinEventHook(3, 3, 0, onForeground, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND
        ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => Dispatcher.BeginInvoke(window.Open), null, -1, false);
        // build.ps1이 새 버전으로 바꿀 때 보낸다. 멈춘 작업을 되돌리고 끝난다.
        quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Quit");
        ThreadPool.RegisterWaitForSingleObject(quitSignal, (_, _) => Dispatcher.BeginInvoke(() => { Quit(); Shutdown(); }), null, -1, true);
        SessionEnding += (_, _) => Quit();

        var swapped = store.PathOf("after-build.txt");          // build.ps1이 남긴다. 창이 닫혀 있었으면 트레이에서만 다시 시작한다.
        var (quiet, again) = (e.Args.Contains("--tray"), File.Exists(swapped));
        if (File.Exists(swapped)) { quiet = File.ReadAllText(swapped).Trim() == "tray"; File.Delete(swapped); }
        if (!quiet) window.Open();
        if (again) host.Say("새 버전으로 바꿨습니다.");
        _ = Loop(store);
        _ = GuardLoop(store);
    }

    static void Tell(string text) => System.Windows.MessageBox.Show(text, "AI Mode Switcher", MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>받은 폴더에서 처음 켰을 때. 설치하면 설치된 자리의 프로그램을 켜고 끝난다.</summary>
    void Install(Setup setup)
    {
        single = new Mutex(true, Places.Id + "Setup", out var first);       // 처음에는 여는 데 몇 초 걸려 두 번 누르기 쉽다
        if (!first) { Shutdown(); return; }
        DispatcherUnhandledException += (_, x) => { x.Handled = true; Tell("문제가 생겨 멈췄습니다: " + x.Exception.Message); Shutdown(); };
        host = new Fresh(setup, Shutdown);
        Theme.Set(host.Shade);
        window = new MainWindow(host);
        window.IsVisibleChanged += (_, _) => { if (!window.IsVisible) Shutdown(); };
        window.Activated += (_, _) => host.Refresh();                       // 그사이 AI를 설치했을 수 있다
        window.Open();
    }

    /// <summary>AI에 넣은 연결을 먼저 풀고 지운다. 연결을 풀지 못하면 지우지 않는다. 없는 파일을 부르는 연결만 남기 때문이다.</summary>
    static void Uninstall(Setup setup, bool quiet)
    {
        if (!setup.Here) { if (!quiet) Tell("설치한 프로그램이 아니라서 제거할 것이 없습니다."); return; }
        if (!quiet && System.Windows.MessageBox.Show("AI Mode Switcher를 제거할까요?\n\nAI에 넣은 연결을 풀고, 프로그램과 설정, 기록을 모두 지웁니다.", "AI Mode Switcher", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Places.StopRunning();
            var installer = new Installer(new Store(setup.Home), Places.User, setup.HookExe);
            foreach (var a in Installer.Agents.Where(installer.Mine)) installer.Disconnect(a);
            Places.Shell(setup.Exe).Unregister(Places.Menu);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or System.Security.SecurityException)
        {
            if (!quiet) Tell("제거하지 못했습니다: " + x.Message);
            Environment.ExitCode = 1;
            return;
        }
        if (!quiet) Tell("제거했습니다. 열려 있던 AI 세션은 닫고 다시 여세요.");
        Process.Start(setup.Erase())?.Dispose();
    }

    void MakeWindows()
    {
        Theme.Set(host.Shade);
        Theme.Tint(host.S.Mode);
        window = new MainWindow(host);
        quick = new TrayPanel("빠른 패널", 360, 14, host, (parts, me) => parts.Quick(agents => { me.Leave(); if (agents) window.OpenAgents(); else window.Open(); }));
        menu = new TrayPanel("메뉴", 210, 5, host, (parts, me) => parts.Menu(me.Leave, quick.Open, window.Open, window.OpenBug));
        SystemEvents.UserPreferenceChanged += Repaint;
    }
    void Repaint(object s, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => Theme.Set(host.Shade)); }

    /// <summary>개발용: 실제 창을 예시 자료로 띄운다. 이 PC의 프로그램과 설정은 건드리지 않는다. (--demo [quick|tray] [game|night|closing] [guard] [unlinked] [light|dark])</summary>
    async void Demo(string[] args)
    {
        host = new Host();
        _ = host.SetMode(args.Contains("night") ? Modes.Night : args.Contains("game") ? Modes.Game : Modes.Normal);
        host.Shade = args.Contains("dark") ? "dark" : "light";
        if (args.Contains("guard")) _ = host.SetGuard(true);
        if (args.Contains("unlinked")) _ = host.SetLink("codex", false);
        MakeWindows();
        if (args.Contains("tray")) { tray = new Tray(host, window, quick, menu); return; }
        if (args.Contains("quick")) quick.Open(); else window.Open();
        if (args.Contains("closing")) { window.Hide(); await Task.Delay(1500); await host.With(v => v with { OffAt = DateTimeOffset.Now.AddSeconds(50) }).Refresh(); }
        foreach (var w in new Window[] { window, quick }) w.IsVisibleChanged += (_, _) => { if (!window.IsVisible && !quick.IsVisible) Dispatcher.BeginInvoke(() => { if (!window.IsVisible && !quick.IsVisible) Shutdown(); }); };
    }

    /// <summary>강제 옵션(/f)을 쓰지 않는다. 저장하지 않은 문서가 있으면 Windows가 종료를 멈추고 기다린다. /t가 0보다 크면 강제 종료가 되므로 0으로 둔다.</summary>
    void PowerOff(Store store)
    {
        string? error = null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0") { CreateNoWindow = true, UseShellExecute = false })!;
            if (p.WaitForExit(10000) && p.ExitCode != 0) error = $"shutdown.exe 오류 코드 {p.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception x) { error = x.Message; }
        if (error == null) return;
        store.Log(new LogEntry { Kind = "error", Title = "컴퓨터를 종료하지 못함", Reason = error });
        Dispatcher.BeginInvoke(() => host.Say("컴퓨터를 종료하지 못했습니다: " + error));
    }

    async Task Loop(Store store)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await host.Refresh(); }
            catch (Exception x) { store.Log(new LogEntry { Kind = "error", Title = "상태 확인 실패", Reason = x.ToString() }); }
            try { await Task.Delay(2000, stop.Token); } catch (TaskCanceledException) { }
        }
    }

    /// <summary>과부하 방지는 새로 뜬 프로그램을 바로 잡아야 해서 따로 자주 돈다. 꺼져 있으면 아무 일도 하지 않는다.</summary>
    async Task GuardLoop(Store store)
    {
        while (!stop.IsCancellationRequested)
        {
            var wait = 250;
            try { await Task.Run(engine!.Quick); }
            catch (Exception x) { store.Log(new LogEntry { Kind = "error", Title = "과부하 방지 확인 실패", Reason = x.ToString() }); wait = 10000; }
            try { await Task.Delay(wait, stop.Token); } catch (TaskCanceledException) { }
        }
    }

    bool quit;
    void Quit()
    {
        if (quit) return;
        quit = true;
        stop.Cancel();
        SystemEvents.UserPreferenceChanged -= Repaint;
        if (winHook != 0) Win32.UnhookWinEvent(winHook);
        engine?.Dispose();          // 멈춘 작업과 우선순위를 모두 되돌린다
        tray?.Dispose();
    }
    protected override void OnExit(ExitEventArgs e) { Quit(); base.OnExit(e); }
}

/// <summary>CPU가 스스로 재는 소비 전력. 관리자 권한 없이 읽을 수 있고, 지원하지 않는 PC에서는 0이다.</summary>
static class CpuPower
{
    static PerformanceCounter? counter;
    static bool tried;
    public static double Watts()
    {
        try
        {
            if (!tried) { tried = true; counter = new PerformanceCounter("Energy Meter", "Power", "RAPL_Package0_PKG"); }
            return (counter?.NextValue() ?? 0) / 1000;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { counter = null; return 0; }
    }
}

static class GpuMemory
{
    static PerformanceCounterCategory? category;
    public static Dictionary<int, long> ByPid()
    {
        var d = new Dictionary<int, long>();
        try
        {
            category ??= new PerformanceCounterCategory("GPU Process Memory");
            if (category.ReadCategory()["Dedicated Usage"] is not { } c) return d;
            foreach (InstanceData i in c.Values)
            {
                var p = i.InstanceName.Split('_');
                if (p.Length > 1 && int.TryParse(p[1], out var pid)) d[pid] = d.GetValueOrDefault(pid) + i.RawValue;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        return d;
    }
}
