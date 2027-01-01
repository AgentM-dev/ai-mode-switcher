using System.Windows;
using System.Windows.Controls;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>처음 설정. 설치와 연결은 버튼 하나로 하고, 사람이 직접 해야 하는 일만 남겨 됐는지 확인해 준다.</summary>
sealed partial class Parts
{
    /// <param name="finish">설정을 마치고 홈으로 간다</param>
    /// <param name="bug">버그 제보를 연다. 설치나 연결이 안 되는 사람도 알릴 수 있어야 한다</param>
    public FrameworkElement Start(Action finish, Action bug)
    {
        var help = Btn("잘 안 되나요? 버그 제보", bug, "Link");
        help.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        return Stack(app.Target != null ? Install() : Check(finish), help.Pad(0, 12));
    }

    static FrameworkElement Head(TextBlock title, TextBlock sub)
    {
        (title.FontSize, title.LineHeight) = (20, 28);
        return Stack(new DockPanel().Add(Look.Robot(Modes.Normal, 52).Pad(0, 0, 14).At(Dock.Left), new Border { Child = Stack(title, sub), VerticalAlignment = VerticalAlignment.Center })).Pad(4, 8, 4, 8);
    }
    static System.Windows.Controls.Button Wide(System.Windows.Controls.Button b) { (b.MinHeight, b.FontSize, b.HorizontalAlignment) = (44, 15, System.Windows.HorizontalAlignment.Stretch); return b; }

    /// <summary>설치하기 전. 무엇이 바뀌는지 보여 주고 고르게 한다.</summary>
    FrameworkElement Install()
    {
        var go = Wide(Btn("", () => app.Install(), "Primary"));
        Bind(() =>
        {
            go.IsEnabled = !app.Busy;
            go.Content = app.Busy ? "설치하는 중" : app.Older == Host.Version ? "다시 설치" : app.Older != null ? "새 버전으로 바꾸기" : app.Agents.Any(app.Picked.Contains) ? "설치하고 연결" : "설치";
        });
        if (app.Older != null)
            return Stack(Head(Text(app.Older == Host.Version ? "이미 설치되어 있습니다" : "새 버전으로 바꿉니다", "B"), Text(app.Older == Host.Version ? "버전 " + app.Older : $"설치된 버전 {app.Older}, 새 버전 {Host.Version}", "S")),
                Card(Text("설정과 기록, AI 연결은 그대로 둡니다. 켜져 있으면 잠시 껐다가 다시 켭니다.").Pad(14, 12, 14, 12)), go.Pad(0, 14));

        var first = true;
        var agents = Each(new StackPanel(), () => app.Agents, a => a, a =>
        {
            var row = Row(Host.Name(a()), null, Switch(Host.Name(a()) + " 연결", () => app.Picked.Contains(a()), on => { if (on) app.Picked.Add(a()); else app.Picked.Remove(a()); Sync(); return Task.CompletedTask; }), !first);
            first = false;
            return row;
        });
        return Stack(
            Head(Text("AI Mode Switcher 설치", "B"), Text("AI에게 일을 맡겨 둔 채 게임을 하거나 잠을 잘 수 있게 합니다.", "S")),
            Text("연결할 AI", "H").Pad(2, 8, 2, 8),
            Card(agents, When(Text("설치된 AI를 찾지 못했습니다. Claude Code, Codex, Antigravity를 한 번 실행하면 여기에 나옵니다. 먼저 설치하고 나중에 연결해도 됩니다.", "S").Pad(14, 12, 14, 12), () => app.Agents.Length == 0),
                When(Ruled(Text("AI의 설정 파일에 이 앱을 부르는 줄을 넣습니다. 지금 설정은 먼저 백업하고, 언제든 해제할 수 있습니다.", "S").Pad(14, 10, 14, 11)), () => app.Agents.Length > 0)),
            Text("컴퓨터", "H").Pad(2, 14, 2, 8),
            Card(
                Row("Windows를 켤 때 함께 실행", () => "창 없이 작업 표시줄에서 시작합니다.", Switch("Windows를 켤 때 함께 실행", () => app.AutoStart, v => { app.AutoStart = v; return Task.CompletedTask; }), false),
                Row("바탕화면 바로가기", null, Switch("바탕화면 바로가기", () => app.Shortcut, v => { app.Shortcut = v; return Task.CompletedTask; })),
                Row("설치할 곳", () => app.Target ?? "")),
            go.Pad(0, 14),
            Text("설치하면 압축을 푼 폴더는 지워도 됩니다.", "S").Pad(2, 10, 2));
    }

    /// <summary>설치한 뒤. AI마다 신호가 실제로 오는지 보고, 아직이면 무엇을 해야 하는지 알려 준다.</summary>
    FrameworkElement Check(Action finish)
    {
        bool Ready(string a) => app.LinkOf(a) == Link.On && app.Heard.Contains(a);
        bool All() => app.Agents.Length > 0 && app.Agents.All(Ready);
        string Todo(string a) => app.LinkOf(a) switch
        {
            Link.Off => "연결하면 모드에 맞춰 스스로 조절합니다.",
            Link.Old => "앱이 바뀌어 다시 연결해야 합니다.",
            _ when Ready(a) => "잘 연결되었습니다. 이제 저절로 동작합니다.",
            _ when a == "codex" => "Codex를 새로 열고 /hooks에서 새 훅을 승인한 뒤, 아무 말이나 보내세요.",
            _ when app.View.Agents.Count(r => r.Agent == a && r.State == "new") is > 0 and var n => $"열려 있던 세션 {n}개를 닫고 다시 연 뒤, 아무 말이나 보내세요.",
            _ => "새로 열고 아무 말이나 보내세요.",
        };
        var first = true;
        var agents = Each(new StackPanel(), () => app.Agents, a => a, a =>
        {
            var link = Btn("", () => app.SetLink(a(), true), "Primary");
            Bind(() => { link.Content = app.LinkOf(a()) == Link.Old ? "다시 연결" : "연결"; link.Call($"{Host.Name(a())} {link.Content}"); });
            var state = Pill(() => Ready(a()) ? "확인됨" : a() == "codex" ? "승인 필요" : "확인 전", () => Ready(a()) ? "good" : a() == "codex" ? "warn" : "");
            var row = Row(Host.Name(a()), () => Todo(a()), new Grid().Add(When(link, () => app.LinkOf(a()) != Link.On), When(state, () => app.LinkOf(a()) == Link.On)), !first);
            first = false;
            return row;
        });
        var go = Wide(Btn("", finish, "Primary"));
        Bind(() => { var done = All() || app.Agents.Length == 0; go.Use(done ? "Primary" : "Btn").Content = done ? "시작하기" : "나중에 하고 시작하기"; });
        return Stack(
            Head(Text(() => All() ? "준비가 끝났습니다" : "연결을 확인합니다", "B"), Text(() => All() ? "모든 AI가 이 앱을 알아봅니다." : "AI마다 한 번만 하면 됩니다. 확인되면 표시가 저절로 바뀝니다.", "S")),
            Card(agents, When(Text("설치된 AI를 찾지 못했습니다. Claude Code, Codex, Antigravity를 한 번 실행하면 여기에 나옵니다.", "S").Pad(14, 12, 14, 12), () => app.Agents.Length == 0)),
            When(Card(PinRow(false)).Pad(0, 12), () => app.Pinned != null),
            go.Pad(0, 14));
    }
}
