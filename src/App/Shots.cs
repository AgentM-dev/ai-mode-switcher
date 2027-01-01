using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>개발용: 예시 자료로 각 화면을 그림 파일로 저장한다. (--shot 폴더 [이름에 들어간 글자]) 창은 화면 밖에 띄우고 앞으로 가져오지 않는다.</summary>
static class Shots
{
    static string dir = "", only = "";

    public static void Run(string to, string part)
    {
        Directory.CreateDirectory(dir = to);
        only = part;
        Look.Frozen = true;
        foreach (var shade in new[] { "light", "dark" })
        {
            Theme.Set(shade);
            Page(shade + "-1-normal", "home", new Host());
            Page(shade + "-2-game", "home", new Host().With(Game));
            Page(shade + "-3-night", "home", new Host().With(s => s.Mode = Modes.Night).With(v => v with { OffWait = "AI 2개가 작업 중입니다. 모두 끝나면 시간을 잽니다." }));
            Page(shade + "-4-guard", "home", new Host().With(s => s.Guard = true).With(v => v with { Tasks = Line }));
            Page(shade + "-5-notes", "home", new Host().With(Game).With(v => v with { Tasks = [Stopped, Later("", 1)] }), 440, 1000);
            Page(shade + "-6-log", "log", new Host());
            Page(shade + "-7-set", "set", new Host(), 440, 1720);
            Page(shade + "-8-guide", "guide", new Host(), 440, 900);
            Page(shade + "-bug", "bug", new Host());
            Page(shade + "-start-install", "start", First(@"C:\Users\hong\AppData\Local\Programs\AiModeSwitcher"));
            Page(shade + "-start-check", "start", First().With(v => v with { Agents = [.. Host.Sessions.Where(a => a.Agent == "codex")] }).Hear("claude"));
            Panel(shade + "-quick-normal", new Host());
            Panel(shade + "-quick-game", new Host().With(Game));
            Panel(shade + "-quick-night", new Host().With(s => s.Mode = Modes.Night).With(v => v with { OffAt = DateTimeOffset.Now.AddMinutes(12) }));
            Panel(shade + "-menu", new Host(), true);
        }
        Theme.Set("light");
        var custom = new Host();
        custom.SetScope(["claude"], NightScope.Custom, ["push", "discard", "deploy"]);
        Page("home-night-custom", "home", custom.With(s => s.Mode = Modes.Night), 440, 1250);
        Page("home-closing", "home", new Host().With(s => s.Mode = Modes.Night).With(v => v with { Agents = [], OffAt = DateTimeOffset.Now.AddSeconds(42) }));
        Page("home-later", "home", new Host().With(v => v with { Tasks = [Later("이어서 진행", 5)] }), 440, 1100);
        var bare = new Host();
        foreach (var a in Installer.Agents) bare.SetLink(a, false);
        Page("home-first", "home", bare.With(v => v with { Agents = [] }));
        Page("guide-first", "guide", bare, 440, 900);
        foreach (var id in new[] { "home", "set", "guide", "start", "bug" }) Page("none-" + id, id, new Host { Agents = [], Toured = id != "start" }.With(v => v with { Agents = [] }));
        Panel("none-quick", new Host { Agents = [] }.With(v => v with { Agents = [] }));
        Page("start-update", "start", First(@"C:\Users\hong\AppData\Local\Programs\AiModeSwitcher", "0.9.0"));
        Page("start-again", "start", First(@"C:\Users\hong\AppData\Local\Programs\AiModeSwitcher", Host.Version));
        Page("start-done", "start", First().Hear(Installer.Agents));
        var off = First(); off.SetLink("claude", false);
        Page("narrow-start-off", "start", off, 400);
        Page("wide-start", "start", First(@"C:\Users\hong\AppData\Local\Programs\AiModeSwitcher"), 960, 760);
        Page("home-manual-game", "home", new Host().With(s => { s.Mode = Modes.Game; s.Game = "직접 켬"; }));
        Page("narrow-night", "home", custom, 400, 1250);
        Page("narrow-set", "set", custom, 400, 1900);
        Page("narrow-start-bug", "bug", First(), 400);
        foreach (var (name, tab) in new[] { ("home", "home"), ("set", "set"), ("guide", "guide"), ("log", "log") }) Page("wide-" + name, tab, new Host(), 960, 760);

        if (only != "") return;
        File.WriteAllBytes(Path.Combine(dir, "app.ico"), Icons.Ico(null));        // src/App/app.ico는 이 파일이다
        foreach (var face in new[] { "app", Modes.Normal, Modes.Game, Modes.Night })
            foreach (var n in new[] { 16, 24, 32, 48, 256 }) { using var b = Icons.Draw(face == "app" ? null : face, n); b.Save(Path.Combine(dir, $"icon-{face}-{n}.png")); }
    }

    // ---------- 예시 ----------
    static Host First(string? to = null, string? older = null) => new() { Toured = false, Target = to, Older = older };
    static Host Hear(this Host h, params string[] agents) { foreach (var a in agents) h.Heard.Add(a); return h; }
    static void Game(AppState s) => (s.Mode, s.Game, s.GameExe, s.Tier, s.StartedByAuto) = (Modes.Game, "몬스터 헌터 와일즈", "MonsterHunterWilds.exe", Tiers.Heavy, true);
    static readonly TaskRow[] Line = [new("Blender", "실행 중, 상품 회전 영상 만들기", "", TaskAction.None, "1"), new("빌드와 테스트", "대기 1번, 쇼핑몰 결제 화면 만들기", "바로 실행", TaskAction.RunNow, "2")];
    static readonly TaskRow Stopped = new("Blender", "일시정지", "계속", TaskAction.ResumeProcess, "4");
    static TaskRow Later(string button, int n) => new("my-shop 미룬 작업", "", button, TaskAction.ContinueDeferred, "s")
    {
        Session = "쇼핑몰 결제 화면 만들기와 결제 오류 화면의 문구 다듬기",
        Notes = [.. new TaskNote[]
        {
            new(DateTimeOffset.Now, "결제 화면을 브라우저에서 확인", "ego 브라우저 작업은 게임 화면을 가릴 수 있어 게임이 끝날 때까지 미룹니다.", "ego-browser nodejs"),
            new(DateTimeOffset.Now.AddDays(-1), "blender a-very-long-file-name-for-the-product-turntable.blend --python scripts/render_turntable.py -- --samples 256", "고사양 게임 중이라 Blender 작업을 게임이 끝날 때까지 미룹니다.", "blender"),
            new(DateTimeOffset.Now.AddDays(-1), "Unity.exe -projectPath .", "Unity 작업은 게임 화면을 가릴 수 있어 게임이 끝날 때까지 미룹니다.", "Unity"),
            new(DateTimeOffset.Now.AddDays(-2), "4", "4", "4"), new(DateTimeOffset.Now.AddDays(-2), "5", "5", "5"),
        }[..n]],
    };

    // ---------- 찍기 ----------
    static void Page(string name, string tab, Host host, int width = 440, int height = 820)
    {
        if (!name.Contains(only)) return;
        var w = new MainWindow(host) { Width = width, Height = height };
        w.Go(tab);
        Shoot(w, w.Root, name);
    }
    static void Panel(string name, Host host, bool menu = false)
    {
        if (!name.Contains(only)) return;
        Theme.Tint(host.S.Mode);
        var parts = new Parts(host);
        var body = new Border { Padding = new(menu ? 5 : 14), Child = menu ? parts.Menu(() => { }, () => { }, () => { }, () => { }) : parts.Quick(_ => { }) }.Paint(Border.BackgroundProperty, "Bg");
        Shoot(new Window { Width = menu ? 210 : 360, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height, Content = body, FontFamily = new("Pretendard, Malgun Gothic, Segoe UI"), FontSize = 14 }, body, name);
    }
    static void Shoot(Window w, FrameworkElement root, string name)
    {
        (w.WindowStartupLocation, w.Left, w.Top, w.ShowInTaskbar, w.ShowActivated) = (WindowStartupLocation.Manual, -5000, 0, false, false);
        w.Show();
        Wait(260);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(Path.Combine(dir, name + ".png"))) png.Save(f);
        w.Hide();
    }
    static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }
}
