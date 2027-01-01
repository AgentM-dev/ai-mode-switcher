using ModeSwitcher.Core;
using Forms = System.Windows.Forms;

namespace ModeSwitcher.App;

/// <summary>작업 표시줄의 로봇. 누르면 빠른 패널, 두 번 누르면 전체 창, 오른쪽 버튼은 메뉴다.</summary>
sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon icon = new();
    readonly Host app;
    readonly TrayPanel[] panels;
    string shown = "";

    public Tray(Host host, MainWindow window, TrayPanel quick, TrayPanel menu)
    {
        (app, panels) = (host, [quick, menu]);
        TrayPanel? For(Forms.MouseEventArgs x) => x.Button switch { Forms.MouseButtons.Left => quick, Forms.MouseButtons.Right => menu, _ => null };
        // 클릭은 창을 만드는 도중에도 끼어든다. 그 자리에서 열면 같은 창을 두 번 만들다 오류가 나므로, 하던 일이 끝난 뒤 차례대로 한다
        void Then(Action go) => window.Dispatcher.BeginInvoke(go);
        // 창은 다른 곳을 누르는 순간 사라지므로, 로봇을 다시 누른 것인지는 누르기 시작할 때 봐 둔다
        var closing = false;
        icon.MouseDown += (_, x) => closing = For(x) is { } p && (p.IsVisible || Environment.TickCount64 - p.HiddenAt < 300);
        icon.MouseClick += (_, x) => { if (For(x) is { } p) Then(closing ? p.Leave : p.Open); };
        icon.MouseDoubleClick += (_, x) => { if (x.Button == Forms.MouseButtons.Left) Then(() => { quick.Leave(); window.Open(); }); };
        app.Changed += Sync;
        foreach (var p in panels) p.IsVisibleChanged += (_, _) => Sync();
        Sync();
        icon.Visible = true;
    }

    void Sync()
    {
        var s = app.S;
        var text = s.Mode switch { Modes.Game => $"게임 모드, {s.Game}", Modes.Night => "야간 모드", _ => "일반 모드" };
        text = panels.Any(p => p.IsVisible) ? "" : text.Length > 60 ? text[..60] : text;        // 떠 있는 창을 풍선 글이 가리지 않게 한다
        if (icon.Text != text) icon.Text = text;
        if (shown == s.Mode) return;
        shown = s.Mode;
        using var b = Icons.Draw(s.Mode, Forms.SystemInformation.SmallIconSize.Width);
        var h = b.GetHicon();
        var old = icon.Icon;
        icon.Icon = (System.Drawing.Icon)System.Drawing.Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        old?.Dispose();
    }
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool DestroyIcon(nint h);
    public void Dispose() => icon.Dispose();
}
