using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>설정과 기록. 들어가는 화면을 더 만들지 않고 한 장에 모두 놓는다.</summary>
sealed partial class Parts
{
    /// <param name="bug">버그 제보를 연다</param>
    public FrameworkElement Settings(Action bug) => new Columns().Add(
        Stack(Block("야간 모드", "set-night", NightOptions()), Block("컴퓨터", "set-guard", [.. GuardRow(false)])),
        Stack(Block("게임", "set-game", GameRows()), Block("AI와 도구", "set-ai", LinkRows()), Block("프로그램", "set-app", AppRows(bug))));

    FrameworkElement Block(string title, string spot, params UIElement[] rows) => Mark(spot, Stack(Text(title, "H").Pad(2, 12, 2, 8), Card(rows)));

    // ---------- 게임 ----------
    public StackPanel GameRows()
    {
        var list = Each(new StackPanel(), () => app.Games, g => g.Exe.ToLowerInvariant(), g => Row(() => GameCatalog.Title(g().Exe), () => g().Exe, Seg(g().Exe, GameKinds, () => g().Kind, kind => app.SetGame(g().Exe, kind))));

        // 실행 중인 프로그램에서 고르므로 이름을 적지 않아도 된다
        var running = new List<(string Exe, string Title)>();
        ToggleButton add = null!;
        async Task Take(string exe) { add.IsChecked = false; await app.SetGame(exe, Tiers.Heavy); app.Say("고사양 게임으로 추가했습니다."); }
        var picks = Each(new StackPanel(), () => running, x => x.Exe.ToLowerInvariant(), x =>
        {
            var b = Btn("", () => _ = Take(x().Exe), "Wide").Call(x().Exe);
            b.Content = Line(9, Look.Icon("\uECAA", 15, "Sub"), One(Text(() => x().Title)), One(Text(() => x().Title + ".exe" == x().Exe ? "" : x().Exe, "S")));
            return b.Pad(0);
        });
        var look = Btn("파일에서 찾기", () => { if (app.Browse() is { } exe) _ = Take(exe); }, "Link"); look.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        var more = More("게임 추가", Stack(Text("지금 실행 중인 프로그램에서 고르세요.", "S").Pad(10, 0, 0, 4), picks, look.Pad(4, 4, 0, 0)).Pad(4, 0, 4, 10), out add, true, "\uE710");
        add.Checked += async (_, _) => { running = await app.Running(); Sync(); };
        return Stack(AutoRow("set-auto"), list, more);
    }

    // ---------- AI와 도구 ----------
    /// <param name="tools">새로 설치한 도구까지 보일지</param>
    public StackPanel LinkRows(bool tools = true)
    {
        var first = true;
        var links = Each(new StackPanel(), () => app.Agents, a => a, a =>
        {
            Link Now() => app.LinkOf(a());
            var go = Btn("", () => app.SetLink(a(), Now() != Link.On));
            Bind(() => { var t = Now() switch { Link.On => "해제", Link.Old => "다시 연결", _ => "연결" }; go.Use(Now() == Link.On ? "Btn" : "Primary").Content = t; go.Call($"{Host.Name(a())} {t}"); });
            var row = Row(Host.Name(a()), () => Now() switch { Link.Old => "앱이 바뀌어 다시 연결해야 합니다.", Link.Off => "연결하면 모드에 맞춰 스스로 조절합니다.", _ => a() == "codex" && app.Unapproved ? "연결됨. Codex의 /hooks에서 한 번 승인해야 동작합니다." : "연결됨" }, go, !first);
            first = false;
            return row;
        });
        var none = When(Text("설치된 AI를 찾지 못했습니다. Claude Code, Codex, Antigravity를 설치하면 여기에 나옵니다.", "S").Pad(14, 12, 14, 12), () => app.Agents.Length == 0);
        if (!tools) return Stack(links, none);

        List<News> New() => [.. app.Tools ?? []];
        var one = Each(new StackPanel { Margin = new(14, 0, 14, 6) }, New, n => n.Item.Id, n =>
        {
            var draft = Btn("AI로 규칙 만들기", () => app.Draft(n())); (draft.Height, draft.FontSize, draft.Padding) = (26, 13, new(10, 0, 10, 0));
            Bind(() => { draft.IsEnabled = !n().Busy; draft.Content = n().Busy ? "만드는 중" : n().Drafted ? "초안 빼기" : "AI로 규칙 만들기"; });
            return new DockPanel { MinHeight = 34, Margin = new(0, 3, 0, 3) }.Add(When(draft.Pad(10), () => n() is { Added: true, Item.Covered: false }).At(Dock.Right), Stack(Text(() => n().Item.Name + (n().Added ? "" : " (지움)")), Text(() => n().Note, "S")));
        });
        var cost = When(Text("AI로 규칙 만들기는 Claude 사용량을 조금 씁니다. 도구 이름만 전달합니다.", "S").Pad(14, 0, 14, 10), () => New().Any(n => n is { Added: true, Item.Covered: false }));
        var undo = When(Btn("마지막 적용 되돌리기", () => app.UndoTools(), "Link"), () => app.CanUndoTools && app.Tools is { Count: 0 });
        return Stack(links, none,
            Mark("tools", Row(() => app.Tools is not { Count: > 0 } n ? "새로 설치한 도구" : n.All(x => x.Added) ? $"새로 설치한 도구 {n.Count}개" : $"바뀐 도구 {n.Count}개",
                () => app.Tools == null ? "찾는 중입니다." : New().Count == 0 ? "모두 규칙에 들어 있습니다." : string.Join(", ", New().Take(4).Select(n => n.Item.Name)) + (New().Count > 4 ? $" 외 {New().Count - 4}개" : ""),
                new Grid().Add(When(Btn("적용", () => app.ApplyTools(), "Primary"), () => New().Count > 0), undo))),
            When(More("하나씩 정하기", Stack(one, cost), out _, false), () => New().Count > 0));
    }

    // ---------- 프로그램 ----------
    StackPanel AppRows(Action bug) => Stack(
        Row("화면 밝기", null, Seg("화면 밝기", [("system", "Windows 설정"), ("light", "밝게"), ("dark", "어둡게")], () => app.Shade, v => { app.Shade = v; Theme.Set(v); return Task.CompletedTask; }), false),
        When(PinRow(), () => app.Pinned != null),
        Row("Windows를 켤 때 함께 실행", () => "창 없이 트레이에서 시작합니다.", Switch("Windows를 켤 때 함께 실행", () => app.AutoStart, v => { app.AutoStart = v; return Task.CompletedTask; })),
        Row("바탕화면 바로가기", null, Switch("바탕화면 바로가기", () => app.Shortcut, v => { app.Shortcut = v; return Task.CompletedTask; })),
        Row("버그 제보", () => "이상하거나 불편한 점을 만든 사람에게 알립니다.", Btn("제보", bug).Call("버그 제보")),
        Row("처음 값으로 되돌리기", () => "CPU 상한, 종료 시간 버튼, 허용 범위만 바꿉니다.", ResetButton()),
        Row("프로그램 종료", () => "창을 닫아도 트레이에서 계속 동작합니다.", Sure("종료", app.Quit, "프로그램 종료")),
        When(Row("프로그램 제거", () => "AI 연결을 풀고 프로그램과 설정, 기록을 지웁니다.", Btn("제거", app.Uninstall).Call("프로그램 제거")), () => app.Removable),
        Text("버전 " + Host.Version, "S").Pad(14, 4, 14, 11));
    Border PinRow(bool line = true) => Row("작업 표시줄에 로봇 보이기", () => app.Pinned == true ? "한 번 누르면 빠른 패널이 뜹니다." : "지금은 숨겨진 아이콘(^) 안에 있습니다.", Switch("작업 표시줄에 로봇 보이기", () => app.Pinned == true, v => { app.Pinned = v; return Task.CompletedTask; }), line);

    UIElement ResetButton() { var b = Btn("되돌리기", () => app.Reset()).Call("처음 값으로 되돌리기"); Bind(() => b.IsEnabled = !S.IsDefault); return b; }

    // ---------- 기록 ----------
    static (string Icon, string Group) Sort(LogEntry l) => l.Kind switch { "mode" => ("\uE823", "mode"), "allowed" => ("\uEA18", "night"), "error" => ("\uE7BA", "all"), _ => ("\uE769", "work") };
    static string Why(LogEntry l) => l.Kind switch
    {
        "mode" => l.Reason switch { "직접 전환" or "직접 켬" => "직접 바꿨습니다.", "게임 종료" => "게임이 끝나 저절로 돌아왔습니다.", _ => l.Reason + " 시작을 알아보고 바꿨습니다." },
        "allowed" => $"{Host.Name(l.Agent)}, {l.Reason}",
        "error" => l.Reason.Split('\n')[0].Trim(),
        _ => l.Reason,
    };

    public FrameworkElement Records()
    {
        var (filter, days) = ("all", 2);
        var logs = app.Logs(days);
        var list = new StackPanel();
        void Draw()
        {
            list.Children.Clear();
            var shown = logs.Where(l => filter == "all" || Sort(l).Group == filter).ToList();
            foreach (var day in shown.GroupBy(l => l.At.LocalDateTime.Date))
            {
                var rows = day.Select((l, i) => (UIElement)Ruled(new DockPanel { Margin = new(14, 8, 14, 9) }.Add(
                    Look.Icon(Sort(l).Icon, 16, l.Kind == "error" ? "WarnInk" : "Sub").Pad(0, 0, 12).At(Dock.Left), Text(l.At.LocalDateTime.ToString("HH:mm"), "S").Pad(10).At(Dock.Right),
                    Stack(One(Text(l.Kind is "allowed" or "deferred" or "defer" ? Engine.Gist(l.Title) : l.Title.Split('\n')[0], "B")), Text(Why(l), "S"))), i > 0));
                list.Add(Text(day.Key == DateTime.Today ? "오늘" : day.Key == DateTime.Today.AddDays(-1) ? "어제" : day.Key.ToString("M월 d일"), "H"), Card([.. rows]));
            }
            if (shown.Count == 0) list.Add(Card(Text(days == 2 ? "최근 이틀 동안 남은 기록이 없습니다." : "남은 기록이 없습니다.", "S").Pad(14, 14, 14, 14)).Pad(0, 14));
        }
        var kinds = Seg("기록 종류", [("all", "전체"), ("mode", "모드"), ("work", "작업 조절"), ("night", "야간 허용")], () => filter, v => { filter = v; Draw(); return Task.CompletedTask; });
        System.Windows.Controls.Button more = null!;
        more = Btn("30일 모두 보기", () => { days = days == 2 ? 30 : 2; logs = app.Logs(days); more.Content = days == 2 ? "30일 모두 보기" : "최근 이틀만 보기"; Draw(); });
        more.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        Draw();
        return Stack(new DockPanel { LastChildFill = false, Margin = new(0, 4, 0, 0) }.Add(kinds.At(Dock.Left), Btn("폴더 열기", app.OpenLogs, "Link").At(Dock.Right)), list, more.Pad(0, 14));
    }
}
