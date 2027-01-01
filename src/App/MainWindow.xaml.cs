using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModeSwitcher.Core;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ModeSwitcher.App;

/// <summary>전체 창. 어느 화면이든 위의 탭에서 한 번에 연다.</summary>
public partial class MainWindow : Window
{
    readonly Host app;
    readonly Dictionary<string, (ScrollViewer View, Parts Parts)> pages = [];
    readonly Toast toast = new();
    string tab = "", face = "", before = "home";
    bool warned;

    internal MainWindow(Host host)
    {
        app = host;
        InitializeComponent();
        // 작은 화면(1920x1080에 배율 150% 등)에서는 창이 더 길어서 위쪽 버튼이 화면 밖으로 나간다
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        MinHeight = Math.Min(MinHeight, Height);
        foreach (var (id, name) in new[] { ("home", "홈"), ("log", "기록"), ("set", "설정"), ("guide", "가이드") })
        {
            var t = new RadioButton { Content = name, Tag = id, GroupName = "tab" }.Use("Tab").Call(name);
            t.Checked += (_, _) => Go(id);
            Tabs.Children.Add(t);
        }
        Grid.SetRowSpan(toast, 2);
        Root.Children.Insert(Root.Children.IndexOf(Layer), toast);
        app.Changed += Sync;
        app.Said += (text, button, act) => { if (IsVisible) toast.Say(text, button, act); };
        Theme.Changed += () => Frame.Shade(this);
        SourceInitialized += (_, _) => Frame.Shade(this);
        Closing += (_, x) => { x.Cancel = true; Hide(); };
        StateChanged += (_, _) => Root.Margin = new(WindowState == WindowState.Maximized ? 7 : 0);       // 최대화하면 창 테두리만큼 화면 밖으로 나간다
        IsVisibleChanged += (_, _) => { if (IsVisible) Sync(); else EndTour(); };
        Layer.LayoutUpdated += (_, _) => Place(false);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && tip != null) { EndTour(); e.Handled = true; } };
        KeyDown += Turn;
        Go(app.Toured ? "home" : "start");
        Sync();
    }

    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!app.Toured && !app.Closing) Go("start");
    }
    /// <summary>처음 설정을 마치고 홈으로 간다.</summary>
    void Started()
    {
        app.Toured = true;
        Go("home");
        toast.Say("어디에 무엇이 있는지 짚어 드립니다.", "둘러보기", () => Tour(Parts.Rounds));
    }
    /// <summary>빠른 패널에서 AI를 누르면 목록까지 바로 간다.</summary>
    public async void OpenAgents() { Open(); Go("home"); if (pages["home"].Parts.Spot("agents") is { } list) await Bring(list); }

    public void OpenBug() { EndTour(); Open(); Go("bug"); }

    /// <summary>화면을 넘기는 키. 무엇을 눌러 둔 때에도, 아무것도 고르지 않은 때에도 똑같이 듣는다.</summary>
    void Turn(object s, System.Windows.Input.KeyEventArgs e)
    {
        if (tip != null) return;
        var v = pages[tab].View;
        Action? go = e.Key switch { Key.Down => v.LineDown, Key.Up => v.LineUp, Key.PageDown => v.PageDown, Key.PageUp => v.PageUp, Key.Home => v.ScrollToTop, Key.End => v.ScrollToBottom, _ => null };
        go?.Invoke();
        e.Handled = go != null;
    }

    void Close_Click(object s, RoutedEventArgs e) => Hide();
    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Sync()
    {
        if (app.Closing != warned)                          // 끄기 1분 전에는 취소할 수 있게 창을 맨 앞에 띄운다
        {
            warned = Topmost = app.Closing;
            if (warned) { EndTour(); Open(); Go("home"); pages["home"].View.ScrollToTop(); }
        }
        if (face != app.S.Mode)
        {
            face = app.S.Mode;
            Theme.Tint(face);
            Face.Source = Look.Face(face);
            Icon = Icons.Window(face);
        }
        if (IsVisible) pages[tab].Parts.Sync();
    }

    public void Go(string to)
    {
        if (to == tab) return;
        if (to == "bug") before = tab;
        tab = to;
        Tabs.Visibility = to == "start" || to == "bug" && !app.Toured ? Visibility.Collapsed : Visibility.Visible;         // 처음 설정은 끝내거나 건너뛰면 다시 나오지 않는다
        foreach (var t in Tabs.Children.OfType<RadioButton>()) t.IsChecked = (string)t.Tag == to;
        if (to == "log" && pages.Remove(to, out var old)) Body.Children.Remove(old.View);       // 기록은 열 때마다 새로 읽는다
        if (!pages.TryGetValue(to, out var page))
        {
            var parts = new Parts(app);
            var inside = to switch { "home" => parts.Home(), "log" => parts.Records(), "set" => parts.Settings(() => Go("bug")), "start" => parts.Start(Started, () => Go("bug")), "bug" => parts.Bug(() => Go(before)), _ => parts.Guide(list => Tour(list)) };
            inside.MaxWidth = to is "start" or "bug" ? 560 : 1100;             // 창을 아주 넓혀도 읽기 좋은 폭까지만 늘린다
            inside.KeyDown += Turn;
            pages[to] = page = (new ScrollViewer { Content = inside.Pad(14, 6, 14, 18) }.Use("Slim"), parts);
            Body.Children.Add(page.View);
        }
        foreach (var (id, p) in pages) p.View.Visibility = id == to ? Visibility.Visible : Visibility.Collapsed;
        page.Parts.Sync();
        page.View.Appear();
        if (to is "set" or "guide") _ = app.Reread();
    }

    static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached("Offset", typeof(double), typeof(MainWindow), new PropertyMetadata(0.0, (d, e) => ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue)));
    /// <summary>이 부분이 보이도록 부드럽게 내려간다.</summary>
    async Task Bring(FrameworkElement e)
    {
        UpdateLayout();
        var view = pages[tab].View;
        if (!view.IsAncestorOf(e)) return;
        var top = e.TransformToAncestor(view).Transform(default).Y;
        if (top >= 8 && top + e.ActualHeight <= view.ActualHeight - 8) return;
        var to = Math.Clamp(view.VerticalOffset + top - Math.Max(12, (view.ActualHeight - e.ActualHeight) / 3), 0, view.ScrollableHeight);
        view.Move(OffsetProperty, to, 300, view.VerticalOffset);
        await Task.Delay(Look.Still ? 30 : 330);
    }
}
