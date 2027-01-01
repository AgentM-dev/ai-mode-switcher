using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ModeSwitcher.Core;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace ModeSwitcher.App;

/// <summary>홈과 빠른 패널. 모드를 고르면 그 모드의 설정이 바로 아래에 나온다.</summary>
sealed partial class Parts
{
    static readonly (string Id, string Name, string Short)[] ModeNames = [(Modes.Normal, "일반", "평소처럼"), (Modes.Game, "게임", "게임 먼저"), (Modes.Night, "야간", "알아서 진행")];

    public FrameworkElement Home() => new Columns(10).Add(Stack(Notes(), ModeCard(), PcCard().Pad(0, 10)), AgentList());

    // ---------- 모드 ----------
    /// <summary>모드 고르기. 고른 칸 표시가 옆으로 미끄러진다.</summary>
    FrameworkElement Tiles()
    {
        var grid = new Grid { Margin = new(8) };
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new());
        var slide = new TranslateTransform();
        var mark = new Border { CornerRadius = new(8), BorderThickness = new(1.5), Margin = new(3), RenderTransform = slide }.Paint(Border.BackgroundProperty, "On").Paint(Border.BorderBrushProperty, "Accent");
        var back = new Border { CornerRadius = new(10) }.Paint(Border.BackgroundProperty, "Fill");
        Grid.SetColumnSpan(back, 3);
        grid.Add(back, mark);
        var (at, busy) = ("", false);
        var faces = new List<(string Mode, Image Lit, Image Grey, TextBlock Name)>();
        var tiles = Choices(ModeNames.Select(m =>
        {
            Image lit = Look.Robot(m.Id, 42), rest = Look.Robot(m.Id, 42, true);
            TextBlock name = Text(m.Name, "B"), sub = Text(m.Short, "S");
            faces.Add((m.Id, lit, rest, name));
            name.FontSize = 15; name.Margin = new(0, 5, 0, 0);
            name.HorizontalAlignment = sub.HorizontalAlignment = HorizontalAlignment.Center;
            return (m.Id, (object)Stack(new Grid().Add(rest, lit), name, sub), m.Name + " 모드");
        }), () => S.Mode, async id => { busy = true; Place(id, true); try { await app.SetMode(id); } finally { busy = false; } }, "Tile");       // 누르는 순간 먼저 움직이고, 실제로 바뀌는 일은 이어서 한다
        for (var i = 0; i < 3; i++) { Grid.SetColumn(tiles[i], i); tiles[i].Margin = new(3); grid.Add(tiles[i]); }

        void Place(string mode, bool smooth)
        {
            if (mode == at && smooth) return;
            at = mode;
            slide.Move(TranslateTransform.XProperty, Array.FindIndex(ModeNames, m => m.Id == mode) * grid.ActualWidth / 3, smooth && grid.IsVisible ? 260 : 0);
            foreach (var (m, lit, rest, name) in faces) { lit.Move(UIElement.OpacityProperty, m == mode ? 1 : 0, grid.IsVisible ? 200 : 0); rest.Opacity = m == mode ? 0 : 1; name.Paint(TextBlock.ForegroundProperty, m == mode ? "Ink" : "Sub"); }
        }
        grid.SizeChanged += (_, _) => Place(S.Mode, false);
        Bind(() => { if (!busy) Place(S.Mode, true); });
        spots["mode"] = grid;
        return grid.Call("모드");
    }
    /// <summary>둘러보기와 가이드가 짚어 줄 곳</summary>
    readonly Dictionary<string, FrameworkElement> spots = [];
    public FrameworkElement? Spot(string name) => spots.GetValueOrDefault(name);
    T Mark<T>(string name, T e) where T : FrameworkElement { spots[name] = e; return e; }

    string Summary() => S.Mode switch
    {
        Modes.Game => "게임에 컴퓨터를 먼저 씁니다.",
        Modes.Night => "묻지 않고 추천안으로 진행합니다.",
        _ => S.Guard ? "AI가 평소대로 작업합니다." : "AI가 제한 없이 작업합니다.",
    };
    string About() => Summary() + S.Mode switch
    {
        Modes.Game => " AI 창은 뒤로 보냅니다.",
        Modes.Night => $" 결과는 각 AI의 마지막 답변에 남습니다. 지금까지 자동 결정 {app.View.DecisionsTonight}건, 보류 {app.View.Held}건입니다.",
        _ => S.Guard ? " 무거운 작업만 순서대로 합니다." : "",
    };

    public FrameworkElement ModeCard()
    {
        (string Mode, StackPanel Rows)[] all =
        [
            (Modes.Normal, Stack(AutoRow("auto"), Row("남은 프로그램", () => "끝난 AI가 켜 둔 채 남긴 프로그램을 끕니다.", Btn("정리", () => app.Clean())))),
            (Modes.Game, Stack(Mark("tier", TierRows()), AutoRow("auto-game"))),
            (Modes.Night, NightOptions()),
        ];
        var options = new Grid().Add([.. all.Select(x => x.Rows)]);
        var at = "";
        Bind(() =>
        {
            if (at == S.Mode) return;
            foreach (var (mode, rows) in all) rows.Visibility = mode == S.Mode ? Visibility.Visible : Visibility.Collapsed;
            if (at != "") options.Appear();
            at = S.Mode;
        });
        return Card(Tiles(), Text(About, "S").Pad(14, 2, 14, 11), Mark("options", Ruled(options)));
    }

    Border AutoRow(string spot, bool line = false) => Mark(spot, Row("게임 자동 감지", () => !S.Auto ? "게임을 켜도 모드를 바꾸지 않습니다."
        : S.Mode != Modes.Game ? "게임을 켜면 게임 모드로 바꿉니다." : S.StartedByAuto ? "게임을 끄면 일반 모드로 돌아갑니다." : "직접 켠 게임 모드는 직접 끕니다.", Switch("게임 자동 감지", () => S.Auto, app.SetAuto), line || spot == "auto-game"));

    static readonly (string Id, string Label)[] GameKinds = [(Tiers.Light, "가벼움"), (Tiers.Heavy, "고사양"), ("ignore", "게임 아님")];
    /// <summary>지금 하는 게임의 처리 방식. 직접 켠 게임 모드에는 게임이 없어 두 가지만 고른다.</summary>
    /// <param name="narrow">고르는 칸을 아래 줄에 놓는다</param>
    StackPanel TierRows(bool narrow = false)
    {
        var (ask, help) = Help("처리 방식", Text("가벼움은 서브 에이전트 2개, 빌드 하나까지 뒤에서 합니다. 고사양은 새 작업을 미루고, 돌고 있던 무거운 작업은 AI에게 물어본 뒤 멈춥니다. 고른 값은 이 게임의 설정으로 기억합니다."));
        var pick = new Grid().Add(When(Seg("게임 처리 방식", GameKinds, () => S.Tier, app.SetTier), () => S.GameExe != null), When(Seg("처리 방식", GameKinds[..2], () => S.Tier, app.SetTier), () => S.GameExe == null));
        return Stack(Row(() => S.GameExe == null ? "직접 켠 게임 모드" : S.Game ?? "", () => S.Tier == Tiers.Heavy ? "무거운 AI 작업은 멈춥니다." : "가벼운 작업만 뒤에서 합니다.", narrow ? null : pick, false, ask),
            help, narrow ? pick.Pad(14, 0, 14, 12) : null);
    }

    // ---------- 야간 ----------
    public StackPanel NightOptions()
    {
        var (ask, help) = Help("허용 범위", Text($"밤에는 AI가 물어볼 사람이 없습니다. 보류하지 않고 해도 되는 일을 여기서 정합니다. {NightScope.Always}는 무엇을 골라도 항상 보류합니다."));
        var apart = false;
        var all = When(Stack(
            Row("허용 범위", () => Common() switch { NightScope.Basic => "되돌릴 수 없는 일은 모두 보류합니다.", NightScope.Wide => "자주 막히는 세 가지를 허용합니다.", NightScope.Custom => "아래에서 켠 일만 허용합니다.", _ => "AI마다 다르게 정했습니다." },
                Levels("모든 AI 허용 범위", () => app.Agents, Common), true, ask),
            help,
            When(Kinds("모든 AI", () => app.Agents), () => Common() == NightScope.Custom && !apart)), () => app.Agents.Length > 0);
        var each = Each(new StackPanel { Margin = new(14, 0, 14, 8) }, () => app.Agents, a => a, a => Stack(
            new DockPanel { Margin = new(0, 3, 0, 4) }.Add(Levels(Host.Name(a()) + " 허용 범위", () => [a()], () => S.ScopeOf(a()).Level).At(Dock.Right), Text(Host.Name(a()))),
            When(Kinds(Host.Name(a()), () => [a()]), () => S.ScopeOf(a()).Level == NightScope.Custom)));
        var more = More("AI마다 다르게", each, out var open, false);
        open.Checked += (_, _) => { apart = true; Sync(); };
        open.Unchecked += (_, _) => { apart = false; Sync(); };
        if (app.Agents.Length > 0 && Common() == "") open.IsChecked = true;             // 이미 다르게 정했으면 펼쳐서 보여 준다
        return Stack(Mark("off", Row("끝나면 컴퓨터 끄기", OffText, Switch("끝나면 컴퓨터 끄기", () => S.ShutdownWhenDone, on => app.SetOff(on, S.ShutdownMinutes)), false)),
            When(OffTime(), () => S.ShutdownWhenDone), Mark("scope", all), When(more, () => app.Agents.Length > 1));
    }

    string OffText()
    {
        var wait = $"모두 끝나고 {Host.Span(S.ShutdownMinutes)} 뒤에 끕니다.";
        if (!S.ShutdownWhenDone) return "꺼져 있습니다. 컴퓨터를 계속 켜 둡니다.";
        if (S.Mode != Modes.Night) return "야간 모드에서 " + wait;
        return app.View.OffAt is { } at ? $"{at.ToLocalTime():HH:mm}에 끕니다. {NightTimer.Span(app.Left!.Value)} 남았습니다." : app.View.OffWait != "" ? app.View.OffWait : wait;
    }

    /// <summary>모든 AI의 범위가 같으면 그 값, 다르면 빈 글자</summary>
    string Common()
    {
        var all = app.Agents.Select(S.ScopeOf).ToList();
        return all.Count > 0 && all.All(x => x.Level == all[0].Level && x.Allow.ToHashSet().SetEquals(all[0].Allow)) ? all[0].Level : "";
    }
    Border Levels(string name, Func<string[]> who, Func<string> now) => Seg(name, [(NightScope.Basic, "기본"), (NightScope.Wide, "넓게"), (NightScope.Custom, "직접")], now,
        level => app.SetScope(who(), level, S.ScopeOf(who()[0]).Allowed.Select(k => k.Id).ToList()));                 // 직접은 지금 허용한 것에서 시작한다

    /// <summary>허용할 일을 하나씩 고르는 목록</summary>
    StackPanel Kinds(string who, Func<string[]> agents) => new StackPanel { Margin = new(14, 0, 14, 8) }.Add([.. NightScope.Kinds.Select(k =>
    {
        NightScope Now() => S.ScopeOf(agents().FirstOrDefault() ?? "");            // 설치된 AI가 하나도 없을 수 있다
        var name = Text(k.Name);
        var tag = new Border { Child = Text("오늘 밤만", "S").Paint(TextBlock.ForegroundProperty, "WarnInk"), CornerRadius = new(4), Padding = new(6, 0, 6, 0) }.Paint(Border.BackgroundProperty, "Warn");
        var c = Switch($"{who} {k.Name}", () => Now().Allows(k.Id), on =>
        {
            var allow = Now().Allow;
            return app.SetScope(agents(), NightScope.Custom, on ? allow.Append(k.Id).Distinct() : allow.Where(x => x != k.Id));
        }, "Check");
        c.Content = Stack(k.Tonight ? Line(7, name, tag) : name, Text(k.Note, "S")).Pad(0, 3, 0, 4);
        return (UIElement)c;
    })]);

    // ---------- 끄는 시간 ----------
    /// <summary>빠른 선택 버튼과 직접 입력. 버튼의 시간도 그 자리에서 바꾼다.</summary>
    FrameworkElement OffTime()
    {
        const double gap = 7;
        var pick = new WrapPanel();
        for (var i = 0; i < S.OffPresets.Length; i++)
        {
            var n = i;
            var chip = Choices([("on", "", "")], () => S.OffPresets[n] == S.ShutdownMinutes ? "on" : "", _ => app.SetOff(true, S.OffPresets[n]), "Chip")[0];
            Bind(() => { var t = Host.Span(S.OffPresets[n]); chip.Content = t; chip.Call(t); });
            pick.Add(chip.Pad(0, 0, gap, gap));
        }
        TextBox h = Number("종료까지 시간", 2), m = Number("종료까지 분", 2);
        Typed([h, m], () => [S.ShutdownMinutes / 60, S.ShutdownMinutes % 60], v => app.SetOff(true, v[0] * 60 + v[1]), v => v[0] * 60 + v[1] is > 0 and <= 24 * 60);
        var edit = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        void Edit(bool on) { edit.Visibility = on ? Visibility.Visible : Visibility.Collapsed; pick.Visibility = on ? Visibility.Collapsed : Visibility.Visible; }
        pick.Add(Line(5, h, Text("시간", "S")).Pad(0, 0, gap, gap), Line(5, m, Text("분", "S")).Pad(0, 0, gap, gap), Btn("버튼 바꾸기", () => Edit(true), "Link").Pad(0, 0, 0, gap));
        for (var i = 0; i < S.OffPresets.Length; i++)
        {
            var n = i;
            var t = Number($"빠른 버튼 {n + 1} 분", 4); t.Width = 52;
            Typed([t], () => [S.OffPresets[n]], v => app.SetPreset(n, v[0]), v => v[0] is > 0 and <= 24 * 60);
            edit.Add(Line(5, t, Text("분", "S")).Pad(0, 0, 14, gap));
        }
        edit.Add(Btn("완료", () => Edit(false), "Primary").Pad(0, 0, 0, gap));
        return new Grid { Margin = new(14, 0, 14, 5) }.Add(pick, edit);
    }
    static TextBox Number(string name, int digits) => new TextBox { MaxLength = digits }.Use("Num").Call(name);
    /// <summary>숫자 칸들. 입력하는 대로 저장해 칸을 벗어나지 않고 자러 가도 남는다. 빈칸이나 맞지 않는 값은 저장하지 않고, 칸을 벗어나면 저장된 값으로 돌아온다.</summary>
    void Typed(TextBox[] boxes, Func<int[]> get, Func<int[], Task> set, Func<int[], bool> fits)
    {
        var quiet = false;
        void Fill()
        {
            if (boxes.Any(b => b.IsKeyboardFocused)) return;
            quiet = true;
            foreach (var (b, v) in boxes.Zip(get())) if (b.Text != v.ToString()) b.Text = v.ToString();
            quiet = false;
        }
        foreach (var b in boxes)
        {
            b.TextChanged += async (_, _) =>
            {
                if (quiet) return;
                var v = boxes.Select(x => int.TryParse(x.Text, out var n) && n >= 0 ? n : -1).ToArray();
                if (!v.Contains(-1) && fits(v)) await set(v);
            };
            b.GotKeyboardFocus += (_, _) => b.SelectAll();
            b.LostKeyboardFocus += (_, _) => Fill();
        }
        Bind(Fill);
    }

    // ---------- 컴퓨터 ----------
    public FrameworkElement PcCard()
    {
        var meters = new UniformGrid { Columns = 3, Margin = new(7, 12, 7, 6) }.Add(
            Gauge(() => app.View.Watts >= 1 ? $"CPU {app.View.Watts:0}W" : "CPU", () => app.View.Cpu), Gauge(() => "RAM", () => app.View.Ram), Gauge(() => "VRAM", () => app.View.Vram));
        FrameworkElement Key(string color, string name) => Line(5, new Border { Width = 8, Height = 8, CornerRadius = new(2) }.Paint(Border.BackgroundProperty, color), Text(name, "S"));
        return Card(meters, Line(12, Key("Accent", "AI"), Key("Etc", "게임과 기타")).Pad(14, 0, 14, 9), Mark("guard", Stack(GuardRow())));
    }

    FrameworkElement Gauge(Func<string> name, Func<Meter> get)
    {
        var bar = new Grid { Height = 6, Margin = new(0, 5, 0, 0) };
        for (var i = 0; i < 3; i++) bar.ColumnDefinitions.Add(new());
        foreach (var (color, i) in new[] { ("Accent", 0), ("Etc", 1), ("Fill", 2) }) { var b = new Border().Paint(Border.BackgroundProperty, color); Grid.SetColumn(b, i); bar.Add(b); }
        bar.SizeChanged += (_, e) => bar.Clip = new RectangleGeometry(new Rect(e.NewSize), 3, 3);
        double Ai() => Math.Clamp(get().Ai, 0, 100);
        double Etc() => Math.Clamp(get().Other, 0, 100 - Ai());
        Bind(() => { foreach (var (c, v) in bar.ColumnDefinitions.Zip(new[] { Ai(), Etc(), 100 - Ai() - Etc() })) c.Width = new(v, GridUnitType.Star); });
        var sum = One(Text(() => $"{Ai() + Etc():0}%", "S")).Paint(TextBlock.ForegroundProperty, "Ink"); sum.FontWeight = FontWeights.SemiBold;
        return Stack(new DockPanel().Add(sum.At(Dock.Right), One(Text(name, "S")).Paint(TextBlock.ForegroundProperty, "Ink")), bar).Pad(7, 0, 7);
    }

    /// <summary>과부하 방지. 켜면 조용함과 빠름을 고르는 막대와, 돌고 있거나 기다리는 작업이 이어서 나온다.</summary>
    public UIElement[] GuardRow(bool line = true)
    {
        var (ask, help) = Help("과부하 방지", Text(() => "AI가 시작한 렌더링, 빌드 같은 무거운 작업을 한 번에 하나씩, 정한 CPU 안에서만 돌립니다. 막대를 왼쪽으로 옮길수록 조용하고 느립니다."
            + (S.ChosenCores > Win32.SaverCount ? $" 게임 모드에서는 {Host.Percent(Win32.SaverCount)}까지만 씁니다." : "")));
        var on = Switch("과부하 방지", () => app.Guarding, app.SetGuard);
        Bind(() => on.IsEnabled = S.Mode != Modes.Game);
        return
        [
            Row("과부하 방지", () => S.Mode == Modes.Game ? "게임 모드에서는 항상 켜집니다." : S.Guard ? "무거운 작업을 한 번에 하나씩 합니다." : "무거운 작업도 제한 없이 합니다.", on, line, ask), help,
            When(Cap().Pad(14, 0, 14, 10), () => app.Guarding),
            Each(new StackPanel(), () => app.View.Tasks.Where(t => t.Notes.Count == 0 && t.Action is TaskAction.None or TaskAction.RunNow), t => t.Key,
                t => Row(() => t().Title, () => t().Status, When(Btn("바로 실행", () => app.Do(t())), () => t().Action == TaskAction.RunNow))),
        ];
    }

    /// <summary>AI가 쓸 CPU 상한. 옮기는 대로 바로 저장한다. 게임 모드에서는 고성능 코어를 게임에 남기려고 더 올라가지 않는다.</summary>
    FrameworkElement Cap()
    {
        int all = Win32.CoreCount, step = all >= 8 ? 2 : 1, busy = 0;
        var quiet = false;
        var bar = new Slider { Minimum = step, Maximum = all, TickFrequency = step, SmallChange = step, LargeChange = step }.Use("Level").Call("AI가 쓸 CPU 상한");
        void Show() { if (busy > 0 || bar.IsMouseCaptureWithin) return; quiet = true; bar.Value = S.Cores; quiet = false; }
        bar.ValueChanged += async (_, _) =>
        {
            if (quiet) return;
            if (S.Mode == Modes.Game && bar.Value > Win32.SaverCount) { quiet = true; bar.Value = Win32.SaverCount; quiet = false; }
            busy++;
            try { await app.SetCores((int)bar.Value); } finally { busy--; }
        };
        bar.LostMouseCapture += (_, _) => Show();
        Bind(Show);
        var value = One(Text(() => S.Limited ? "CPU " + Host.Percent(S.Cores) : "제한 없음", "S")).Paint(TextBlock.ForegroundProperty, "Ink");
        (value.FontWeight, value.MinWidth, value.TextAlignment) = (FontWeights.SemiBold, 62, TextAlignment.Right);
        return new DockPanel().Add(One(Text("조용함", "S")).At(Dock.Left), value.At(Dock.Right), One(Text("빠름", "S")).At(Dock.Right), bar.Pad(9, 0, 9));
    }

    // ---------- AI 에이전트 ----------
    static bool Check(AgentRow r) => r.State is "limit" or "new";
    static string Tone(AgentRow r) => r.State == "working" ? "busy" : Check(r) ? "warn" : "";

    public FrameworkElement AgentList()
    {
        int Checks() => app.View.Agents.Count(Check);
        var head = new DockPanel { Margin = new(2, 4, 2, 7), LastChildFill = false }.Add(
            Line(6, Text("AI 에이전트", "B"), Text(() => app.View.Agents.Count > 0 ? app.View.Agents.Count.ToString() : "", "S")),
            When(Pill(() => $"확인할 것 {Checks()}", () => "warn"), () => Checks() > 0).At(Dock.Right));
        var groups = Each(new StackPanel(), () => app.View.Agents.GroupBy(a => a.Agent).Select(g => (Id: g.Key, g.First().Name, Rows: g.ToList())), g => g.Id, g => Group(() => g().Id, () => g().Name, () => g().Rows));
        return Mark("agents", Stack(head, groups, When(Card(Text("실행 중인 AI가 없습니다.", "S").Pad(14, 12, 14, 12)), () => app.View.Agents.Count == 0)));
    }

    /// <summary>AI 하나의 세션 묶음. 제목을 누르면 접고, 접어 두어도 개수는 보인다.</summary>
    FrameworkElement Group(Func<string> id, Func<string> name, Func<List<AgentRow>> rows)
    {
        bool Open() => !app.Folded.Contains(id());
        var arrow = Look.Icon("\uE70D", 12, "Sub");
        var head = new DockPanel { LastChildFill = false }.Add(Line(8, arrow, One(Text(name, "B")), Text(() => rows().Count.ToString(), "S")), When(Counts(rows).At(Dock.Right), () => !Open()));
        var b = new System.Windows.Controls.Button { Content = head, MinHeight = 36 }.Use("Wide");
        b.Click += (_, _) => app.Fold(id());
        var body = Each(new StackPanel(), rows, r => r.Pid, Session);
        bool? was = null;
        Bind(() =>
        {
            var open = Open();
            b.Call($"{name()} {rows().Count}개, {(open ? "접기" : "펼치기")}");
            if (open == was) return;
            Turn(arrow, open ? 0 : -90, was != null);
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (was != null && open) body.Appear();
            was = open;
        });
        return Card(b, body).Pad(0, 0, 0, 8);
    }
    StackPanel Counts(Func<List<AgentRow>> rows)
    {
        int Busy() => rows().Count(r => r.State == "working");
        int Checks() => rows().Count(Check);
        return new StackPanel { Orientation = Orientation.Horizontal }.Add(When(Pill(() => $"작업 중 {Busy()}", () => "busy"), () => Busy() > 0), When(Pill(() => $"확인 {Checks()}", () => "warn").Pad(6), () => Checks() > 0),
            When(Pill(() => "쉬는 중", () => ""), () => Busy() + Checks() == 0));
    }

    FrameworkElement Session(Func<AgentRow> r)
    {
        var pill = Pill(() => r().StateText, () => Tone(r()));
        var tag = new Border { CornerRadius = new(5), Padding = new(7, 1, 7, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) }.Paint(Border.BackgroundProperty, "Fill");
        TextBlock model = One(Text(() => r().Model, "S")).Paint(TextBlock.ForegroundProperty, "Ink"), effort = One(Text(() => r().Effort, "S")).Paint(TextBlock.ForegroundProperty, "Ink");
        model.FontWeight = FontWeights.SemiBold;
        tag.Child = Line(5, model, effort);
        var auto = new Border { CornerRadius = new(5), Padding = new(7, 1, 7, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0), Child = Line(5, Look.Icon("\uE823", 12, "Ink"), Text("자동 실행", "S").Paint(TextBlock.ForegroundProperty, "Ink")) }.Paint(Border.BackgroundProperty, "Fill");
        var end = When(Sure("종료", () => app.End(r()), $"{r().Title} 종료", true).Pad(10), () => r().CanEnd);
        var link = Btn("연결", () => app.SetLink(r().Agent, true)).Pad(10); (link.Height, link.FontSize, link.Padding) = (26, 13, new(10, 0, 10, 0));
        var side = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(10, 0, 0, 0) }.Add(One(Text(() => r().Ram, "S")), end, When(link, () => app.LinkOf(r().Agent) == Link.Off && r().State == "new"));
        return Ruled(Stack(
            new DockPanel().Add(pill.Pad(8).At(Dock.Right), When(auto, () => r().Auto).At(Dock.Left), One(Text(() => r().Title, "B"))),
            new DockPanel { MinHeight = 26, Margin = new(0, 3, 0, 0) }.Add(side.At(Dock.Right), When(tag, () => r().Model != "").At(Dock.Left),
                When(Look.Icon("\uE8B7", 14, "Sub").Pad(0, 0, 5), () => r().Help == "" && r().Project != "").At(Dock.Left), One(Text(() => r().Help != "" ? r().Help : r().Project, "S")))).Pad(14, 8, 14, 9));
    }

    // ---------- 지금 알아야 할 것 ----------
    /// <summary>맨 위의 안내. 곧 꺼짐, 다시 연결, 멈춘 작업, 미룬 작업이 있을 때만 나온다.</summary>
    public StackPanel Notes()
    {
        string[] Old() => [.. app.Agents.Where(a => app.LinkOf(a) == Link.Old)];
        var notes = Stack(
            When(Note("\uE7E8", () => $"{NightTimer.Span(app.Left ?? TimeSpan.Zero)} 뒤 컴퓨터를 끕니다", () => "저장하지 않은 문서가 있으면 지금 저장하세요.", "warn", Btn("종료 취소", async () => { await app.SetOff(false, S.ShutdownMinutes); app.Say("종료를 취소하고 자동 종료를 껐습니다."); }, "Primary")), () => app.Closing),
            When(Note("\uE71B", () => string.Join(", ", Old().Select(Host.Name)) + " 다시 연결 필요", () => "앱이 바뀌어 예전 연결로는 일부 기능이 동작하지 않습니다.", "warn", Btn("다시 연결", async () => { foreach (var a in Old()) await app.SetLink(a, true); }, "Primary")), () => Old().Length > 0),
            When(Note("\uE71B", () => "아직 연결한 AI가 없습니다", () => "연결해야 질문 자동 선택과 명령 제한이 동작합니다.", "", Btn("모두 연결", async () => { foreach (var a in app.Agents) await app.SetLink(a, true); }, "Primary")), () => app.Agents.Length > 0 && app.Agents.All(a => app.LinkOf(a) == Link.Off)));
        notes.Add(Each(new StackPanel(), () => app.View.Tasks.Where(t => t.Action == TaskAction.ResumeProcess), t => t.Key,
            t => Note("\uE769", () => "멈춘 작업: " + t().Title, () => "게임이 끝나면 저절로 이어집니다.", "", Btn("지금 계속", () => app.Do(t())))));
        notes.Add(Each(new StackPanel(), () => app.View.Tasks.Where(t => t.Notes.Count > 0), t => t.Key, Later));
        return Mark("notes", notes);
    }

    /// <param name="tone">warn 확인할 것, good 다 된 것, 비어 있으면 모드 색</param>
    Border Note(string icon, Func<string> title, Func<string> sub, string tone, params FrameworkElement[] buttons)
    {
        var (back, front) = tone switch { "warn" => ("Warn", "WarnInk"), "good" => ("Good", "GoodInk"), _ => ("AccentBg", "Accent") };
        var text = Stack(Text(title, "B"), Text(sub, "S"));
        var d = new DockPanel().Add(Look.Icon(icon, 17, front).Pad(0, 0, 11).At(Dock.Left), new Border { Child = Line(7, buttons), Margin = new(10, 0, 0, 0) }.At(Dock.Right), text);
        if (tone != "") foreach (var t in text.Children.OfType<TextBlock>()) t.Paint(TextBlock.ForegroundProperty, front);
        return new Border { Child = d, CornerRadius = new(10), Padding = new(14, 11, 14, 11), Margin = new(0, 0, 0, 10) }.Paint(Border.BackgroundProperty, back);
    }

    /// <summary>게임 때문에 미룬 작업. 하려던 일만 보이고, 이유와 명령은 자세히를 누르면 나온다.</summary>
    FrameworkElement Later(Func<TaskRow> t)
    {
        const int most = 3;
        var detail = false;
        var list = Each(new StackPanel { Margin = new(28, 6, 0, 0) }, () => t().Notes.Take(detail ? 20 : most), n => (n.At, n.What), n =>
        {
            var command = Text(() => n().Command.Trim() is { Length: > 300 } c ? c[..300] + "…" : n().Command.Trim(), "S");
            command.FontFamily = new("Consolas, Malgun Gothic");
            var why = When(Stack(Text(() => $"{Stamp(n().At)}, {n().Why}", "S"), command), () => detail);
            return Stack(One(Text(() => "· " + n().What, "S")).Paint(TextBlock.ForegroundProperty, "Ink"), why).Pad(0, 0, 0, 3);
        });
        System.Windows.Controls.Button more = null!;
        more = Btn("자세히", () => { detail = !detail; more.Content = detail ? "간단히" : "자세히"; Sync(); }, "Link");
        var buttons = Line(7, Btn("지우기", () => app.Do(t() with { Action = TaskAction.DropDeferred })), When(Btn("이어서 진행", () => app.Do(t()), "Primary"), () => t().Button != ""));
        return new Border
        {
            CornerRadius = new(10), Padding = new(14, 11, 14, 11), Margin = new(0, 0, 0, 10),
            Child = Stack(
                new DockPanel().Add(Look.Icon("\uE823", 17, "Accent").Pad(0, 0, 11).At(Dock.Left), Stack(Text(() => $"게임하는 동안 미룬 작업 {t().Notes.Count}개", "B"),
                    One(Text(() => t().Button == "" ? "게임이 끝나면 이어갈 수 있습니다." : t().Session != "" ? t().Session : "맡았던 AI에게 이어서 하라고 알릴 수 있습니다.", "S")))),
                list, new DockPanel { Margin = new(22, 6, 0, 0), LastChildFill = false }.Add(more, buttons.At(Dock.Right))),
        }.Paint(Border.BackgroundProperty, "AccentBg");
    }
    static string Stamp(DateTimeOffset t) { var l = t.ToLocalTime(); return l.Date == DateTime.Today ? l.ToString("HH:mm") : l.ToString("M월 d일 HH:mm"); }

    // ---------- 오른쪽 버튼 메뉴 ----------
    /// <summary>모드 셋과 자주 쓰지 않는 명령. 지금 모드에는 체크 표시가 붙는다.</summary>
    public FrameworkElement Menu(Action leave, Action quick, Action open, Action bug)
    {
        FrameworkElement Item(string name, FrameworkElement mark, Action go, Func<bool>? on = null)
        {
            var b = new System.Windows.Controls.Button { MinHeight = 34, Padding = new(9, 0, 10, 0), Content = new DockPanel().Add(When(Look.Icon("\uE73E", 13, "Accent"), on ?? (() => false)).At(Dock.Right), mark.Pad(0, 0, 11).At(Dock.Left), One(Text(name))) }.Use("Wide");
            b.Click += (_, _) => { go(); leave(); };
            Bind(() => b.Call(on?.Invoke() == true ? name + ", 지금 모드" : name));
            return b;
        }
        FrameworkElement Icon(string glyph) { var i = Look.Icon(glyph, 16, "Sub"); (i.Width, i.TextAlignment) = (20, TextAlignment.Center); return i; }
        var list = Stack([.. ModeNames.Select(m => Item(m.Name + " 모드", Look.Robot(m.Id, 20), () => app.SetMode(m.Id), () => S.Mode == m.Id))]);
        list.Add(Ruled(Item("전체 창 열기", Icon("\uE8A7"), open)).Pad(0, 5, 0, 0), Item("남은 프로그램 정리", Icon("\uE75C"), () => { quick(); app.Clean(); }), Item("버그 제보", Icon("\uEBE8"), bug), Ruled(Item("프로그램 종료", Icon("\uE7E8"), app.Quit)).Pad(0, 5, 0, 0));
        return list;
    }

    // ---------- 빠른 패널 ----------
    /// <param name="open">전체 창을 연다. true면 AI 목록까지 내려간다.</param>
    public FrameworkElement Quick(Action<bool> open)
    {
        FrameworkElement Toggle(string icon, string name, Func<bool> get, Func<bool, Task> set, Func<string> state)
        {
            var c = Switch(name, get, set, "Big");
            c.Content = Look.Icon(icon, 19);
            if (name == "과부하 방지") Bind(() => c.IsEnabled = S.Mode != Modes.Game);
            TextBlock label = Text(name, "S").Paint(TextBlock.ForegroundProperty, "Ink"), sub = One(Text(state, "S"));
            label.HorizontalAlignment = sub.HorizontalAlignment = HorizontalAlignment.Center;
            return Stack(c, label.Pad(0, 5), sub).Pad(4, 0, 4);
        }
        var toggles = new UniformGrid { Columns = 3, Margin = new(-4, 4, -4, 0) }.Add(
            Toggle("\uE7FC", "게임 감지", () => S.Auto, app.SetAuto, () => S.Auto ? "켜짐" : "꺼짐"),
            Toggle("\uE74F", "과부하 방지", () => app.Guarding, app.SetGuard, () => app.Guarding ? "켜짐" : "꺼짐"),
            Toggle("\uE7E8", "끝나면 끄기", () => S.ShutdownWhenDone, on => app.SetOff(on, S.ShutdownMinutes), () => !S.ShutdownWhenDone ? "꺼짐" : app.View.OffAt is { } at ? $"{at.ToLocalTime():HH:mm}에 끔" : S.Mode == Modes.Night ? Host.Span(S.ShutdownMinutes) + " 뒤" : "야간에만"));
        var agents = Each(new StackPanel(), () => app.View.Agents.GroupBy(a => a.Agent).Select(g => (Id: g.Key, g.First().Name, Rows: g.ToList())), g => g.Id, g =>
        {
            var b = new System.Windows.Controls.Button { Content = new DockPanel { LastChildFill = false }.Add(Line(7, One(Text(() => g().Name, "B")), Text(() => g().Rows.Count.ToString(), "S")), Counts(() => g().Rows).At(Dock.Right)), Margin = new(0) }.Use("Wide");
            b.Click += (_, _) => open(true);
            Bind(() => b.Call($"{g().Name} {g().Rows.Count}개, 전체 창에서 보기"));
            return b;
        });
        var tiles = Tiles(); tiles.Margin = new(0);
        return Stack(Notes(), tiles,
            When(new Border { Child = TierRows(true), CornerRadius = new(8), Margin = new(0, 10, 0, 0) }.Paint(Border.BackgroundProperty, "Fill"), () => S.Mode == Modes.Game),
            toggles.Pad(-4, 12, -4), When(Cap().Pad(2, 10, 2, 0), () => app.Guarding),
            Ruled(agents).Pad(0, 12, 0, 0), When(Text("실행 중인 AI가 없습니다.", "S").Pad(2, 10, 2, 4), () => app.View.Agents.Count == 0),
            Ruled(new DockPanel { Margin = new(2, 10, 0, 0) }.Add(Btn("전체 창 열기", () => open(false)).Pad(10).At(Dock.Right), Text(Summary, "S"))).Pad(0, 4, 0, 0));
    }
}
