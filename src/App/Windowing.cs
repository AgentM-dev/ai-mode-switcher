using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ModeSwitcher.App;

/// <summary>화면 아래의 짧은 알림. 되돌리기 같은 버튼 하나를 붙일 수 있다.</summary>
sealed class Toast : Border
{
    readonly TextBlock text = Parts.Text("").Paint(TextBlock.ForegroundProperty, "ToastInk");
    readonly System.Windows.Controls.Button button = new System.Windows.Controls.Button { FontSize = 14 }.Use("Link").Paint(System.Windows.Controls.Control.ForegroundProperty, "ToastLink");
    readonly DispatcherTimer timer = new();
    Action? act;

    public Toast()
    {
        this.Paint(BackgroundProperty, "Toast");
        (CornerRadius, Padding, Margin, MaxWidth, VerticalAlignment, Visibility) = (new(9), new(15, 9, 9, 9), new(14), 520, VerticalAlignment.Bottom, Visibility.Collapsed);
        Child = new DockPanel { MinHeight = 28 }.Add(button.Pad(10).At(Dock.Right), text);
        button.Click += (_, _) => { Gone(); act?.Invoke(); };
        timer.Tick += (_, _) => Gone();
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
    }
    void Gone() { timer.Stop(); Visibility = Visibility.Collapsed; }

    public void Say(string words, string? label, Action? go)
    {
        Parts.Put(text, words);
        act = go;
        button.Content = label;
        button.Call(label ?? "");
        button.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        Visibility = Visibility.Visible;
        this.Appear(20, 200);
        timer.Stop();
        timer.Interval = TimeSpan.FromSeconds((label == null ? 4 : 7) + words.Length * 0.05);
        timer.Start();
        UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}

/// <summary>Windows가 맡는 창 테두리와 자리</summary>
static class Frame
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h, int what, ref int value, int size);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    static nint Handle(Window w) => new WindowInteropHelper(w).EnsureHandle();
    static void Set(nint h, int what, int value) => _ = DwmSetWindowAttribute(h, what, ref value, 4);
    /// <summary>테두리도 화면 밝기에 맞춘다.</summary>
    public static void Shade(Window w) => Set(Handle(w), 20, Theme.Dark ? 1 : 0);
    public static void Round(Window w) => Set(Handle(w), 33, 2);
    /// <summary>자리와 크기를 한 번에 바꾼다. 따로 바꾸면 창이 커질 때 한 번 출렁인다. 단위는 실제 픽셀이다.</summary>
    public static void Put(Window w, double x, double y, double wide, double tall) => SetWindowPos(Handle(w), 0, (int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(wide), (int)Math.Round(tall), 0x14);     // SWP_NOZORDER | SWP_NOACTIVATE
}
