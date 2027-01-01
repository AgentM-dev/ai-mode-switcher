using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ModeSwitcher.Core;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ModeSwitcher.App;

/// <summary>가이드의 상황 하나. Part는 보여 줄 화면 조각, Go는 직접 해 볼 때 짚을 실제 화면이다.</summary>
sealed record Case(string Icon, string Title, Func<Parts, FrameworkElement> Part, (string Text, Func<Demo, Task>? Act)[] Steps, string Tip, Stop Go, string Where)
{
    /// <summary>시작할 때의 예시 상태</summary>
    public Action<Host> Start { get; init; } = _ => { };
}

/// <summary>가이드. 기능 이름이 아니라 지금 겪는 상황으로 찾고, 작은 실제 화면이 스스로 움직이며 보여 준다.</summary>
sealed partial class Parts
{
    public static readonly Stop[] Rounds =
    [
        new("home", "mode", "여기서 모드를 바꿉니다. 한 번 누르면 바로 적용됩니다."),
        new("home", "options", "고른 모드의 설정이 바로 아래에 나옵니다. 모드를 바꾸면 내용도 바뀝니다."),
        new("home", "guard", "컴퓨터가 시끄러우면 과부하 방지를 켜고, 막대를 왼쪽으로 옮기세요."),
        new("home", "agents", "실행 중인 AI가 모두 보입니다. 노란 표시가 있는 세션만 확인하면 됩니다."),
        new("home", "tabs", "기록, 설정, 가이드는 어느 화면에서나 한 번에 열립니다."),
        new("home", "close", "창을 닫아도 계속 동작합니다. 작업 표시줄의 로봇을 누르면 빠른 패널이 뜹니다."),
    ];

    static readonly Case[] Cases =
    [
        new("\uE7FC", "게임할 때", p => p.ModeCard(),
        [
            ("게임을 켜면 저절로 게임 모드로 바뀝니다.", d => d.Now(a => a.SetMode(Modes.Game))),
            ("무거운 AI 작업은 멈추고, 게임이 컴퓨터를 먼저 씁니다.", d => d.Show("게임 처리 방식: 고사양")),
            ("게임을 끄면 일반 모드로 돌아옵니다.", d => d.Now(a => a.SetMode(Modes.Normal))),
        ], "처음 보는 게임은 90초 동안 사용량을 재서 가벼움과 고사양을 정합니다.", new("home", "auto", "켜 두면 따로 할 일이 없습니다. 게임을 시작하고 끝낼 때 저절로 바뀝니다."), "게임 자동 감지"),
        new("\uE708", "자러 갈 때", p => p.ModeCard(),
        [
            ("야간을 누르면 AI가 묻지 않고 추천안으로 진행합니다.", d => d.Click("야간 모드")),
            ("모두 끝난 뒤 컴퓨터를 끌 시간을 고릅니다.", d => d.Click("30분")),
            ("밤에 자주 멈추면 허용 범위를 넓게로 바꿉니다.", d => d.Click("모든 AI 허용 범위: 넓게")),
        ], "AI가 이미 던진 질문은 먼저 답하세요. 멈춰 있던 세션은 스스로 이어가지 않습니다.", new("set", "set-night", "야간 모드를 켜지 않아도 여기서 미리 정해 둘 수 있습니다."), "설정의 야간 모드"),
        new("\uE74F", "컴퓨터가 시끄러울 때", p => p.PcCard(),
        [
            ("과부하 방지를 켜면 무거운 작업을 하나씩 합니다.", d => d.Click("과부하 방지")),
            ("막대를 왼쪽으로 옮길수록 조용하고 느려집니다.", d => d.Drag("AI가 쓸 CPU 상한", 0.25)),
        ], "직접 연 프로그램은 느려지지 않습니다. 코드 작성과 검색도 그대로 동시에 합니다.", new("home", "guard", "이 스위치를 켜세요. 더 조용하게 하려면 막대를 왼쪽으로 옮기세요."), "홈의 과부하 방지") { Start = a => a.SetCores(a.S.GuardCores * 8 / 5) },
        new("\uE7BA", "AI가 멈춘 것 같을 때", p => p.AgentList(),
        [
            ("한도 대기는 사용 한도가 풀리기를 기다리는 중입니다.", d => d.Show("한도 대기")),
            ("오래 쉬는 세션은 종료하면 메모리가 빕니다.", async d => { await d.Click("로그인 오류 수정 종료"); await d.Click("로그인 오류 수정 종료"); }),
            ("새로 시작 필요는 세션을 닫고 다시 열면 됩니다.", async d => { await d.Click("Codex 2개, 펼치기"); await d.Show("새로 시작 필요"); }),
        ], "종료한 세션의 대화는 AI의 재개 기능으로 다시 열 수 있습니다.", new("home", "agents", "노란 표시가 있는 세션만 확인하면 됩니다."), "홈의 AI 에이전트") { Start = a => a.Fold("codex") },
        new("\uE721", "게임을 못 알아볼 때", p => Card(p.GameRows()),
        [
            ("게임을 켜 둔 채로 게임 추가를 누릅니다.", d => d.Click("게임 추가")),
            ("실행 중인 프로그램에서 고릅니다. 이름을 적지 않아도 됩니다.", d => d.Click("MonsterHunterWilds.exe")),
        ], "게임이 아닌데 게임 모드로 바뀌면 홈에서 게임 아님을 누르세요. 다음부터 바뀌지 않습니다.", new("set", "set-game", "게임 추가를 누르고 실행 중인 프로그램에서 고르세요."), "설정의 게임"),
        new("\uE71B", "새 AI를 설치했을 때", p => Card(p.LinkRows(false)),
        [
            ("설정에서 새 AI의 연결을 누릅니다.", d => d.Click("Codex 연결")),
            ("Codex는 /hooks를 열어 한 번 승인해야 합니다.", null),
        ], "이미 열려 있던 세션은 닫고 다시 여세요. 기존 설정은 먼저 백업합니다.", new("set", "set-ai", "여기서 연결을 누르면 끝입니다."), "설정의 AI와 도구") { Start = a => a.SetLink("codex", false) },
    ];

    /// <param name="tour">실제 화면에서 짚어 주기</param>
    public FrameworkElement Guide(Action<Stop[]> tour)
    {
        var now = Cases[0];
        var stage = new Border();
        var icons = Cases.ToDictionary(c => c.Title, c => Look.Icon(c.Icon, 18));
        void Play()
        {
            foreach (var (title, icon) in icons) icon.Paint(TextBlock.ForegroundProperty, title == now.Title ? "Accent" : "Sub");
            var c = now;
            stage.Child = new Demo(c, () => tour([c.Go]));
            stage.Appear();
        }
        var pick = new UniformGrid { Columns = 2, Margin = new(-3.5, 0, -3.5, 3) }.Add([.. Choices(Cases.Select(c =>
        {
            var name = Text(c.Title, "B");
            return (c.Title, (object)new DockPanel().Add(icons[c.Title].Pad(0, 0, 10).At(Dock.Left), name), c.Title);
        }), () => now.Title, title => { now = Cases.First(c => c.Title == title); Play(); return Task.CompletedTask; }, "Case").Select(r => r.Pad(3.5, 0, 3.5, 7))]);
        Play();

        var round = new Button { Content = new DockPanel().Add(Look.Icon("\uE794", 19, "Accent").Pad(0, 0, 12).At(Dock.Left), Look.Icon("\uE72A", 14, "Sub").At(Dock.Right), Stack(Text("화면 둘러보기", "B"), Text($"{Rounds.Length}곳을 차례로 짚어 줍니다. 언제든 그만둘 수 있습니다.", "S"))), MinHeight = 48 }.Use("Wide").Call("화면 둘러보기");
        round.Click += (_, _) => tour(Rounds);
        return new Columns().Add(Stack(Ready().Pad(0, 4), Text("어떤 상황인가요?", "H").Pad(2, 6, 2, 8), pick), Stack(stage.Pad(0, 4), Card(round).Pad(0, 10)));
    }

    /// <summary>지금 바로 써도 되는지, 아니면 무엇을 해야 하는지</summary>
    FrameworkElement Ready()
    {
        string[] Rest() => [.. app.Agents.Where(a => app.LinkOf(a) != Link.On)];
        return Stack(
            When(Note("\uEC61", () => "준비가 끝났습니다", () => $"AI {app.Agents.Length}개 연결, 게임 자동 감지 {(S.Auto ? "켜짐" : "꺼짐")}", "good"), () => app.Agents.Length > 0 && Rest().Length == 0),
            When(Note("\uE71B", () => string.Join(", ", Rest().Select(Host.Name)) + " 연결 필요", () => "연결해야 질문 자동 선택과 명령 제한이 동작합니다.", "warn", Btn("연결", async () => { foreach (var a in Rest()) await app.SetLink(a, true); }, "Primary")), () => Rest().Length > 0),
            When(Note("\uE783", () => "설치된 AI를 찾지 못했습니다", () => "Claude Code, Codex, Antigravity 중 하나를 설치하세요.", ""), () => app.Agents.Length == 0));
    }
}

/// <summary>상황 하나를 작은 실제 화면으로 보여 준다. 앱과 같은 조각을 예시 자료로 움직인다.</summary>
sealed class Demo : Border
{
    const double Scale = 0.82, Tall = 214, Wide = 412;
    readonly Case what;
    readonly Canvas stage = new() { Height = Tall, ClipToBounds = true, IsHitTestVisible = false };
    readonly Canvas hand = new() { Width = 1, Height = 1 };
    readonly TranslateTransform at = new();
    readonly System.Windows.Shapes.Ellipse press = new() { Width = 30, Height = 30, Opacity = 0 };
    readonly List<(Border Dot, TextBlock Number, TextBlock Text)> steps = [];
    readonly Button hold;
    Border mini = new();
    Host app = new();
    CancellationTokenSource? run;
    bool paused, moved, over;

    public Demo(Case c, Action go)
    {
        what = c;
        this.Use("Card");
        KeyboardNavigation.SetTabNavigation(stage, KeyboardNavigationMode.None);
        Canvas.SetLeft(press, -15); Canvas.SetTop(press, -15);
        hand.Add(press.Paint(System.Windows.Shapes.Shape.FillProperty, "Accent"), new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 V17 L4.2,13.2 L7,19.6 L9.9,18.3 L7.2,12.1 H12.7 Z"), Fill = System.Windows.Media.Brushes.Black, Stroke = System.Windows.Media.Brushes.White, StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round });
        hand.RenderTransform = at;
        stage.SizeChanged += (_, _) => Canvas.SetLeft(mini, (stage.ActualWidth - Wide * Scale) / 2);

        var list = new StackPanel { Margin = new(14, 11, 14, 2) };
        foreach (var (text, i) in c.Steps.Select((s, i) => (s.Text, i)))
        {
            var number = Parts.Text((i + 1).ToString(), "S");
            (number.FontSize, number.FontWeight, number.HorizontalAlignment, number.LineHeight) = (12, FontWeights.Bold, HorizontalAlignment.Center, 16);
            var dot = new Border { Width = 20, Height = 20, CornerRadius = new(10), Child = number, VerticalAlignment = VerticalAlignment.Top };
            var words = Parts.Text(text);
            steps.Add((dot, number, words));
            list.Add(new DockPanel { Margin = new(0, 0, 0, 8) }.Add(dot.Pad(0, 0, 10).At(Dock.Left), words));
        }
        list.Add(new DockPanel { Margin = new(0, 1, 0, 0) }.Add(Look.Icon("\uE946", 15, "Sub").Pad(2, 2, 13).At(Dock.Left), Parts.Text(c.Tip, "S")));
        ((TextBlock)((DockPanel)list.Children[^1]).Children[0]).VerticalAlignment = VerticalAlignment.Top;

        hold = new Button { Width = 32, Height = 32, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 }.Use("Plain");
        hold.Click += (_, _) => { if (over) { Start(); return; } paused = !paused; Hold(); };
        Hold();
        var foot = new DockPanel { Margin = new(14, 9, 10, 12) }.Add(Parts.Btn("직접 해 보기", go, "Primary").At(Dock.Left), hold.At(Dock.Right), Parts.Text(c.Where, "S").Pad(11, 0, 8));
        Child = Parts.Stack(new Picture { Child = stage, CornerRadius = new(9, 9, 0, 0) }.Paint(BackgroundProperty, "AccentBg").Call("움직이는 예시 화면: " + c.Title), list, foot);

        Fresh();
        IsVisibleChanged += (_, _) => Start();
    }
    void Start()
    {
        run?.Cancel();
        if (over) { (over, paused) = (false, false); Hold(); }
        if (IsVisible) _ = Play((run = new()).Token);
    }
    void Hold() { hold.Content = paused ? "\uE768" : "\uE769"; hold.Call(paused ? "이어 보기" : "멈추기"); hold.Visibility = Look.Still ? Visibility.Collapsed : Visibility.Visible; }

    /// <summary>예시 화면을 처음 상태로 다시 만든다.</summary>
    void Fresh()
    {
        app = new();
        what.Start(app);
        var parts = new Parts(app);
        mini = new Border { Width = Wide, LayoutTransform = new ScaleTransform(Scale, Scale) };
        Theme.Tint(app.S.Mode, mini.Resources);
        mini.Child = what.Part(parts);
        app.Changed += () => { Theme.Tint(app.S.Mode, mini.Resources); parts.Sync(); };
        Canvas.SetTop(mini, 14);
        Canvas.SetLeft(mini, (stage.ActualWidth - Wide * Scale) / 2);
        stage.Children.Clear();
        stage.Add(mini, hand);
        moved = false;
        hand.Visibility = Visibility.Hidden;
    }

    void Mark(int now)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var on = i == now || Look.Still;
            steps[i].Dot.Paint(BackgroundProperty, on ? "Accent" : "Fill");
            steps[i].Number.Paint(TextBlock.ForegroundProperty, on ? "OnAccent" : "Sub");
            steps[i].Text.Paint(TextBlock.ForegroundProperty, on ? "Ink" : "Sub");
        }
    }

    CancellationToken stop;
    async Task Play(CancellationToken stop)
    {
        this.stop = stop;
        try
        {
            // 창을 켜 둔 채 보지 않아도 계속 그리지 않도록 세 번만 보여 준다. 애니메이션을 끈 컴퓨터에서는 마지막 모습만 보여 준다
            for (var round = 0; round < (Look.Still ? 1 : 3); round++)
            {
                Fresh(); Mark(-1);
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);      // 자리를 재려면 먼저 놓여야 한다
                await Wait(600);
                for (var i = 0; i < what.Steps.Length; i++)
                {
                    Mark(i);
                    await Wait(600);
                    if (what.Steps[i].Act is { } act) await act(this);
                    await Wait(2400);
                }
            }
            over = paused = true;
            Hold();
        }
        catch (OperationCanceledException) { }
    }
    /// <summary>멈춰 두었거나 창을 내려 둔 동안에는 시간이 흐르지 않는다.</summary>
    async Task Wait(int ms)
    {
        stop.ThrowIfCancellationRequested();
        if (Look.Still) return;
        for (var t = 0; t < ms || paused; t += 60) { await Task.Delay(60, stop); while (Window.GetWindow(this) is null or { WindowState: WindowState.Minimized }) await Task.Delay(500, stop); }
    }

    // ---------- 예시 화면에서 하는 일 ----------
    public async Task Now(Func<Host, Task> change) => await change(app);

    Rect Box(FrameworkElement e) => e.TransformToAncestor(stage).TransformBounds(new(e.RenderSize));
    /// <summary>안 보이는 곳이면 화면을 올리고, 커서를 옮긴다.</summary>
    async Task<FrameworkElement?> Reach(string name, double part = 0.5)
    {
        stage.UpdateLayout();
        if (mini.Find(name) is not { } e) return null;
        var (b, top) = (Box(e), Canvas.GetTop(mini));
        var to = Math.Min(14, Math.Max(Tall - 14 - mini.ActualHeight * Scale, Tall * 0.62 - (b.Bottom - top)));
        if (Math.Abs(to - top) > 1) { mini.Move(Canvas.TopProperty, to, 450, top); await Wait(480); b = Box(e); }
        if (!moved) { moved = true; (at.X, at.Y) = (stage.ActualWidth * 0.62, Tall * 0.8); hand.Visibility = Look.Still ? Visibility.Hidden : Visibility.Visible; }
        await Go(b.X + b.Width * part, b.Y + b.Height / 2, 560);
        return e;
    }
    async Task Go(double x, double y, int ms) { at.Move(TranslateTransform.XProperty, x, ms); at.Move(TranslateTransform.YProperty, y, ms); await Wait(ms + 40); }

    public Task Show(string name) => Reach(name);
    public async Task Click(string name)
    {
        if (await Reach(name) is not { } e) return;
        press.Move(OpacityProperty, 0.4, 90);
        await Wait(90);
        switch (e) { case RadioButton r: r.IsChecked = true; break; case ToggleButton t: t.IsChecked = t.IsChecked != true; break; case ButtonBase b: b.RaiseEvent(new(ButtonBase.ClickEvent)); break; }
        press.Move(OpacityProperty, 0, 260);
        await Wait(280);
    }
    /// <param name="to">막대의 어디까지 옮길지. 0은 왼쪽 끝, 1은 오른쪽 끝</param>
    public async Task Drag(string name, double to)
    {
        stage.UpdateLayout();
        if (mini.Find(name) is not System.Windows.Controls.Slider s) return;
        double Part(double v) => 0.05 + 0.9 * (v - s.Minimum) / (s.Maximum - s.Minimum);
        var from = s.Value;
        if (await Reach(name, Part(from)) == null) return;
        press.Move(OpacityProperty, 0.4, 90);
        to = s.Minimum + (s.Maximum - s.Minimum) * to;
        for (var i = 1; i <= 14; i++)
        {
            var v = from + (to - from) * i / 14;
            s.Value = s.Minimum + Math.Round((v - s.Minimum) / s.TickFrequency) * s.TickFrequency;
            var b = Box(s);
            await Go(b.X + b.Width * Part(v), b.Y + b.Height / 2, 20);
        }
        press.Move(OpacityProperty, 0, 260);
    }
}

/// <summary>화면 읽기 프로그램에는 그림 하나로 알려 준다. 안의 버튼은 눌러지지 않기 때문이다.</summary>
sealed class Picture : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(Picture p) : FrameworkElementAutomationPeer(p)
    {
        protected override List<AutomationPeer> GetChildrenCore() => [];
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(Picture);
        protected override bool IsControlElementCore() => true;
    }
}
