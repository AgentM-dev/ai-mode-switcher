using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace ModeSwitcher.App;

/// <summary>작업 표시줄의 로봇 위에 잠깐 뜨는 작은 창. 빠른 패널과 오른쪽 버튼 메뉴에 쓴다. 다른 곳을 누르면 사라진다.</summary>
sealed class TrayPanel : Window
{
    const double Edge = 12;
    readonly ScrollViewer view = new ScrollViewer().Use("Slim");
    readonly Toast toast = new();
    readonly Parts parts;
    readonly FrameworkElement inside;
    System.Drawing.Rectangle area;           // 놓을 화면의 작업 영역(실제 픽셀)
    int near;                                // 누른 곳의 가로 자리(실제 픽셀)
    bool low;                                // 작업 표시줄이 아래에 있어 아래쪽을 붙여 놓는지

    /// <summary>마지막으로 사라진 때. 로봇을 다시 누른 것이 닫으려는 것인지 알아보는 데 쓴다.</summary>
    public long HiddenAt { get; private set; }

    public TrayPanel(string name, double wide, double pad, Host host, Func<Parts, TrayPanel, FrameworkElement> make)
    {
        (Title, Width, WindowStyle, ResizeMode, ShowInTaskbar, Topmost, UseLayoutRounding, FontSize) = ("AI Mode Switcher " + name, wide, WindowStyle.None, ResizeMode.NoResize, false, true, true, 14);
        FontFamily = new("Pretendard, Malgun Gothic, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.Manual;
        this.Paint(BackgroundProperty, "Bg").Paint(ForegroundProperty, "Ink");
        parts = new(host);
        inside = make(parts, this).Pad(pad, pad, pad, pad);
        inside.VerticalAlignment = VerticalAlignment.Top;
        inside.SizeChanged += (_, _) => { if (IsVisible) Fit(); };
        view.Content = inside;
        Content = new Grid().Add(view, toast);
        host.Changed += () => { if (IsVisible) parts.Sync(); };
        host.Said += (text, button, act) => { if (IsVisible) toast.Say(text, button, act); };
        Theme.Changed += () => Frame.Shade(this);
        SourceInitialized += (_, _) => { Frame.Round(this); Frame.Shade(this); };
        Deactivated += (_, _) => Leave();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Leave();
            else if (e.Key is Key.Down or Key.Up && Keyboard.FocusedElement is null or TrayPanel) e.Handled = MoveFocus(new(e.Key == Key.Down ? FocusNavigationDirection.First : FocusNavigationDirection.Last));
        };
        // 화살표로 칸을 옮긴다. 막대와 선택지가 쓰고 남은 화살표를, 스크롤 영역이 가져가기 전에 받는다
        KeyboardNavigation.SetDirectionalNavigation(inside, KeyboardNavigationMode.Cycle);
        inside.KeyDown += (_, e) =>
        {
            FocusNavigationDirection? to = e.Key switch { Key.Down => FocusNavigationDirection.Down, Key.Up => FocusNavigationDirection.Up, Key.Left => FocusNavigationDirection.Left, Key.Right => FocusNavigationDirection.Right, _ => null };
            if (to is { } d && Keyboard.FocusedElement is UIElement now) e.Handled = now.MoveFocus(new(d));
        };
        Closing += (_, x) => { x.Cancel = true; Leave(); };
    }

    public void Leave() { if (!IsVisible) return; HiddenAt = Environment.TickCount64; Hide(); }

    public void Open()
    {
        var at = Forms.Cursor.Position;
        area = Forms.Screen.FromPoint(at).WorkingArea;
        near = at.X;
        low = at.Y > area.Top + area.Height / 2;
        parts.Sync();
        Fit();
        Show();
        Activate();
        view.ScrollToTop();
        inside.Appear(low ? 14 : -14);
    }

    /// <summary>내용만큼 키우고, 작업 표시줄 쪽 끝은 움직이지 않는다.</summary>
    void Fit()
    {
        inside.Measure(new(Width, double.PositiveInfinity));
        var k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double w = Width * k, h = Math.Min(Math.Ceiling(inside.DesiredSize.Height) * k, area.Height - 2 * Edge * k);
        Frame.Put(this, Math.Clamp(near - w / 2, area.Left + Edge * k, area.Right - Edge * k - w), low ? area.Bottom - Edge * k - h : area.Top + Edge * k, w, h);
    }
}
