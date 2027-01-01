using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>색. 밝은 화면과 어두운 화면의 값을 짝으로 두고, 화면 요소는 이름으로만 쓴다(App.xaml의 DynamicResource).</summary>
static class Theme
{
    static readonly (string Name, string Light, string Dark)[] Base =
    [
        ("Bg", "#F3F3F3", "#1F1F1F"), ("Sheet", "#FFFFFF", "#2B2B2B"), ("Line", "#14000000", "#14FFFFFF"), ("Edge", "#29000000", "#33FFFFFF"),
        ("Ink", "#1A1A1A", "#F7F7F7"), ("Sub", "#5A5D63", "#C4C7CD"), ("Fill", "#0D000000", "#12FFFFFF"),
        ("Ctl", "#FDFDFD", "#383838"), ("On", "#FFFFFF", "#454545"), ("Track", "#777B83", "#A3A7AF"), ("Knob", "#62666E", "#C9CCD2"), ("Etc", "#A9ADB6", "#7D828C"),
        ("Warn", "#FFEFC9", "#4A3A14"), ("WarnInk", "#6E4500", "#FFDC96"), ("Good", "#E6F4EC", "#1D3A2A"), ("GoodInk", "#0F7340", "#74D39A"),
        ("Red", "#C42B1C", "#FF99A4"), ("OnRed", "#FFFFFF", "#30060A"),
        ("Toast", "#242529", "#F1F2F4"), ("ToastInk", "#FFFFFF", "#1A1B1E"), ("ToastLink", "#9DBBFF", "#1F4FB8"),
    ];
    static readonly Dictionary<string, (string Name, string Light, string Dark)[]> Modes = new()
    {
        [Core.Modes.Normal] = [("Accent", "#1F4FB8", "#82A8FF"), ("AccentBg", "#E7EEFC", "#2A3857"), ("OnAccent", "#FFFFFF", "#0A1636")],
        [Core.Modes.Game] = [("Accent", "#B8371B", "#FF9270"), ("AccentBg", "#FCEBE5", "#4E2C22"), ("OnAccent", "#FFFFFF", "#2B0D05")],
        [Core.Modes.Night] = [("Accent", "#43379A", "#B0A4FF"), ("AccentBg", "#ECEBFA", "#38325C"), ("OnAccent", "#FFFFFF", "#17113A")],
    };

    public static bool Dark { get; private set; }
    static ResourceDictionary App => System.Windows.Application.Current.Resources;

    static string mode = Core.Modes.Normal;
    /// <summary>밝기가 바뀌었을 때. 화면 안은 저절로 바뀌고, 창은 테두리만 다시 맞춘다.</summary>
    public static event Action? Changed;

    /// <param name="choice">system | light | dark</param>
    public static void Set(string choice)
    {
        var was = Dark;
        Dark = choice switch { "dark" => true, "light" => false, _ => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 };
        Fill(App, Base);
        Tint(mode);
        foreach (var m in Modes.Keys) App["Rest." + m] = Look.Face(m, Dark ? "#646973" : "#A7ACB6");
        if (was != Dark) Changed?.Invoke();
    }

    /// <summary>모드 색</summary>
    public static void Tint(string now) => Tint(mode = now, App);
    /// <summary>가이드의 작은 화면은 자기 자원에 따로 넣어 앱의 모드와 섞이지 않는다.</summary>
    public static void Tint(string mode, ResourceDictionary target) => Fill(target, Modes[mode]);

    static void Fill(ResourceDictionary r, (string Name, string Light, string Dark)[] colors)
    {
        foreach (var (name, light, dark) in colors)
        {
            var b = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(Dark ? dark : light));
            b.Freeze();
            r[name] = b;
        }
    }
}

/// <summary>화면 요소에 모양과 색을 이름으로 붙이는 짧은 도구.</summary>
static class Look
{
    public static T Use<T>(this T e, string style) where T : FrameworkElement { e.Style = (Style)System.Windows.Application.Current.FindResource(style); return e; }
    public static T Paint<T>(this T e, DependencyProperty p, string color) where T : FrameworkElement { e.SetResourceReference(p, color); return e; }
    /// <summary>화면 읽기 프로그램이 읽는 이름. 가이드가 짚을 곳을 찾을 때도 쓴다.</summary>
    public static T Call<T>(this T e, string name) where T : DependencyObject { AutomationProperties.SetName(e, name); return e; }
    public static T At<T>(this T e, Dock side) where T : UIElement { DockPanel.SetDock(e, side); return e; }
    public static T Pad<T>(this T e, double left, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement { e.Margin = new(left, top, right, bottom); return e; }
    public static T Add<T>(this T p, params UIElement?[] items) where T : System.Windows.Controls.Panel { foreach (var i in items) if (i != null) p.Children.Add(i); return p; }

    /// <summary>Windows에 들어 있는 아이콘 글꼴</summary>
    public static TextBlock Icon(string glyph, double size = 16, string? color = null)
    {
        var t = new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        return color == null ? t : t.Paint(TextBlock.ForegroundProperty, color);
    }

    static readonly Dictionary<(string, string?), BitmapSource> faces = [];
    public static BitmapSource Face(string mode, string? plain = null)
    {
        if (faces.TryGetValue((mode, plain), out var pic)) return pic;
        using var b = Icons.Draw(mode, 256, plain);
        using var s = new System.IO.MemoryStream();
        b.Save(s, System.Drawing.Imaging.ImageFormat.Png);
        s.Position = 0;
        return faces[(mode, plain)] = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }
    /// <summary>모드별 로봇 얼굴. rest면 고르지 않은 회색 얼굴이다.</summary>
    public static Image Robot(string mode, double size, bool rest = false)
    {
        var i = new Image { Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        if (rest) i.SetResourceReference(Image.SourceProperty, "Rest." + mode); else i.Source = Face(mode);
        return i;
    }

    /// <summary>Windows에서 애니메이션을 껐거나 화면을 그림으로 저장할 때는 움직이지 않는다.</summary>
    public static bool Still => Frozen || !SystemParameters.ClientAreaAnimation;
    public static bool Frozen;
    static readonly CubicEase Ease = new() { EasingMode = EasingMode.EaseOut };

    public static void Move(this IAnimatable e, DependencyProperty p, double to, int ms, double? from = null)
    {
        if (!Still && ms > 0) { e.BeginAnimation(p, new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = Ease }); return; }
        e.BeginAnimation(p, null);
        ((DependencyObject)e).SetValue(p, to);
    }

    /// <summary>아래에서 살짝 올라오며 나타난다.</summary>
    public static void Appear(this UIElement e, double from = 6, int ms = 180)
    {
        if (e.RenderTransform is not TranslateTransform { IsFrozen: false } t) e.RenderTransform = t = new TranslateTransform();
        t.Move(TranslateTransform.YProperty, 0, ms, from);
        e.Move(UIElement.OpacityProperty, 1, ms, 0);
    }

    /// <summary>이 이름을 가진, 지금 보이는 요소를 찾는다.</summary>
    public static FrameworkElement? Find(this DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            if (c is FrameworkElement f && AutomationProperties.GetName(f) == name) return f;
            if (c.Find(name) is { } x) return x;
        }
        return null;
    }
}
