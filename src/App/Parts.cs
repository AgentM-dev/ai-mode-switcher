using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ModeSwitcher.Core;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ModeSwitcher.App;

/// <summary>
/// 화면 조각을 만든다. 만든 조각은 Sync를 부를 때마다 지금 상태에 맞게 스스로 바뀐다.
/// 다시 만들지 않으므로 누르던 버튼, 포커스, 입력하던 칸이 그대로 남는다. 앱과 가이드의 작은 화면이 같은 조각을 쓴다.
/// </summary>
sealed partial class Parts(Host app)
{
    AppState S => app.S;
    List<Action> scope = [];

    public void Sync() { foreach (var a in scope) a(); }
    /// <summary>지금 한 번, 그리고 상태가 바뀔 때마다 실행한다.</summary>
    void Bind(Action a) { a(); scope.Add(a); }
    T When<T>(T e, Func<bool> show) where T : UIElement { Bind(() => e.Visibility = show() ? Visibility.Visible : Visibility.Collapsed); return e; }

    /// <summary>목록. 열쇠가 같은 줄은 다시 만들지 않고 내용만 바꾼다.</summary>
    P Each<T, P>(P panel, Func<IEnumerable<T>> items, Func<T, object> key, Func<Func<T>, UIElement> make) where P : Panel
    {
        var rows = new Dictionary<object, (UIElement Row, List<Action> Sync, T[] Now)>();
        Bind(() =>
        {
            var now = items().DistinctBy(key).ToList();
            foreach (var k in rows.Keys.Except(now.Select(key)).ToList()) { panel.Children.Remove(rows[k].Row); rows.Remove(k); }
            for (var i = 0; i < now.Count; i++)
            {
                if (rows.TryGetValue(key(now[i]), out var r)) { r.Now[0] = now[i]; foreach (var a in r.Sync) a(); }
                else
                {
                    var (outer, box) = (scope, new[] { now[i] });
                    scope = [];
                    r = rows[key(now[i])] = (make(() => box[0]), scope, box);
                    scope = outer;
                }
                if (panel.Children.IndexOf(r.Row) == i) continue;
                panel.Children.Remove(r.Row); panel.Children.Insert(i, r.Row);
            }
        });
        return panel;
    }

    // ---------- 글 ----------
    /// <summary>한글은 단어 중간에서도 줄이 바뀌므로, 글자 사이에 보이지 않는 연결 문자를 넣어 띄어쓰기에서만 바뀌게 한다.</summary>
    static string Keep(string t) => Regex.Replace(t, @"(?<=[가-힣])(?=\S)|(?<=\S)(?=[가-힣])", "\u2060");
    public static void Put(TextBlock t, string text)
    {
        if (AutomationProperties.GetName(t) == text) return;
        t.Text = t.TextWrapping == TextWrapping.Wrap ? Keep(text) : text;
        t.Call(text);
    }
    /// <param name="style">T 보통, B 굵게, S 작은 설명, H 묶음 제목</param>
    public static TextBlock Text(string text, string style = "T") { var t = new TextBlock().Use(style); Put(t, text); return t; }
    TextBlock Text(Func<string> text, string style = "T") { var t = new TextBlock().Use(style); Bind(() => Put(t, text())); return t; }
    /// <summary>한 줄로 쓰고 넘치면 줄임표로 끊는다.</summary>
    static TextBlock One(TextBlock t) { (t.TextWrapping, t.TextTrimming, t.LineHeight) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, double.NaN); t.Text = AutomationProperties.GetName(t); return t; }

    // ---------- 놓기 ----------
    public static StackPanel Stack(params UIElement?[] items) => new StackPanel().Add(items);
    public static StackPanel Line(double gap, params UIElement?[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }.Add(items);
        foreach (var e in p.Children.OfType<FrameworkElement>().Skip(1)) e.Margin = new(gap, 0, 0, 0);
        foreach (var t in p.Children.OfType<TextBlock>()) t.LineHeight = double.NaN;       // 줄 간격이 남으면 옆 글자보다 조금 떠 보인다
        return p;
    }
    public static Border Card(params UIElement?[] rows) => new Border { Child = Stack(rows) }.Use("Card");
    static Border Ruled(UIElement e, bool line = true) => new Border { Child = e, BorderThickness = new(0, line ? 1 : 0, 0, 0) }.Paint(Border.BorderBrushProperty, "Line");

    /// <summary>제목과 설명, 오른쪽 조작 하나로 된 줄. 거의 모든 기능이 이 모양이다.</summary>
    Border Row(Func<string> title, Func<string>? sub, UIElement? side = null, bool line = true, UIElement? ask = null)
    {
        var name = Text(title, "B");
        var left = Stack(ask == null ? name : Line(6, name, ask), sub == null ? null : Text(sub, "S"));
        left.VerticalAlignment = VerticalAlignment.Center;
        var d = new DockPanel { MinHeight = 40, Margin = new(14, 7, 14, 7) };
        if (side != null) d.Add(new Border { Child = side, Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.At(Dock.Right));
        return Ruled(d.Add(left), line);
    }
    Border Row(string title, Func<string>? sub, UIElement? side = null, bool line = true, UIElement? ask = null) => Row(() => title, sub, side, line, ask);

    /// <summary>제목 옆 물음표와, 누르면 아래에 펼쳐지는 설명</summary>
    static (ToggleButton Ask, Border Help) Help(string about, TextBlock text)
    {
        var help = new Border { Child = text, CornerRadius = new(8), Padding = new(12, 9, 12, 9), Margin = new(14, 0, 14, 11), Visibility = Visibility.Collapsed }.Paint(Border.BackgroundProperty, "AccentBg");
        text.Paint(TextBlock.ForegroundProperty, "Ink");
        var ask = new ToggleButton().Use("Ask").Call(about + " 설명");
        ask.Checked += (_, _) => { help.Visibility = Visibility.Visible; help.Appear(); };
        ask.Unchecked += (_, _) => help.Visibility = Visibility.Collapsed;
        return (ask, help);
    }

    /// <summary>눌러서 펼치는 줄</summary>
    static Panel More(string title, UIElement inside, out ToggleButton head, bool line = true, string icon = "\uE70D")
    {
        var arrow = Look.Icon(icon, 11, "Sub");
        var turned = icon == "\uE70D" ? 180 : 45;                    // 더하기는 돌리면 닫기가 된다
        var name = Text(title, "S"); name.FontWeight = FontWeights.SemiBold;
        var b = head = new ToggleButton { Content = Line(9, arrow, name) }.Use("Wide").Call(title);
        var body = new Border { Child = inside, Visibility = Visibility.Collapsed };
        Turn(arrow, 0, false);
        b.Checked += (_, _) => { body.Visibility = Visibility.Visible; body.Appear(); Turn(arrow, turned); };
        b.Unchecked += (_, _) => { body.Visibility = Visibility.Collapsed; Turn(arrow, 0); };
        return Stack(Ruled(b, line), body);
    }
    static void Turn(FrameworkElement e, double angle, bool smooth = true)
    {
        if (e.RenderTransform is not RotateTransform { IsFrozen: false } t) { e.RenderTransformOrigin = new(0.5, 0.5); e.RenderTransform = t = new RotateTransform(angle); }
        t.Move(RotateTransform.AngleProperty, angle, smooth ? 160 : 0);
    }

    // ---------- 조작 ----------
    public static Button Btn(string text, Action go, string style = "Btn") { var b = new Button { Content = text }.Use(style); b.Click += (_, _) => go(); return b; }

    /// <summary>되돌릴 수 없는 일. 한 번 더 눌러야 실행하고, 4초 동안 누르지 않으면 처음으로 돌아간다.</summary>
    static Button Sure(string text, Action go, string name, bool small = false)
    {
        var b = new Button().Call(name);
        if (small) (b.Height, b.FontSize, b.Padding) = (26, 13, new(10, 0, 10, 0));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        void Ask(bool on)
        {
            timer.Stop();
            b.Use(on ? "Danger" : "Btn").Content = on ? "정말 " + text : text;
            if (on) timer.Start();
        }
        timer.Tick += (_, _) => Ask(false);
        b.Click += (_, _) => { if (timer.IsEnabled) { Ask(false); go(); } else Ask(true); };
        Ask(false);
        return b;
    }

    CheckBox Switch(string name, Func<bool> get, Func<bool, Task> set, string style = "Switch")
    {
        var c = new CheckBox().Use(style).Call(name);
        var (quiet, busy) = (false, 0);
        async void Turned() { if (quiet) return; busy++; try { await set(c.IsChecked == true); } finally { busy--; } Show(); }
        void Show() { if (busy > 0) return; quiet = true; c.IsChecked = get(); quiet = false; }     // 저장하는 동안에는 예전 값으로 튀지 않게 한다
        c.Checked += (_, _) => Turned(); c.Unchecked += (_, _) => Turned();
        Bind(Show);
        return c;
    }

    /// <summary>하나만 고르는 버튼들을 만든다. 모양은 style이 정한다.</summary>
    List<RadioButton> Choices(IEnumerable<(string Id, object Label, string Call)> items, Func<string> get, Func<string, Task> set, string style)
    {
        var (quiet, busy) = (false, 0);
        var list = new List<RadioButton>();
        var group = Guid.NewGuid().ToString();
        void Show() { if (busy > 0) return; quiet = true; var now = get(); foreach (var r in list) r.IsChecked = (string)r.Tag == now; quiet = false; }
        foreach (var (id, label, call) in items)
        {
            var r = new RadioButton { Content = label, Tag = id, GroupName = group }.Use(style).Call(call);
            r.Checked += async (_, _) => { if (quiet) return; busy++; try { await set(id); } finally { busy--; } Show(); };
            r.KeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right) e.Handled = list.ElementAtOrDefault(list.IndexOf(r) + (e.Key == System.Windows.Input.Key.Left ? -1 : 1))?.Focus() == true; };
            list.Add(r);
        }
        Bind(Show);
        return list;
    }

    Border Seg(string name, (string Id, string Label)[] items, Func<string> get, Func<string, Task> set)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal }.Add([.. Choices(items.Select(i => (i.Id, (object)i.Label, $"{name}: {i.Label}")), get, set, "Seg")]);
        System.Windows.Input.KeyboardNavigation.SetTabNavigation(p, System.Windows.Input.KeyboardNavigationMode.Once);
        return new Border { Child = p, CornerRadius = new(8), Padding = new(2), HorizontalAlignment = HorizontalAlignment.Left }.Paint(Border.BackgroundProperty, "Fill").Call(name);
    }

    // ---------- 상태 표시 ----------
    /// <param name="tone">busy 일하는 중, warn 확인할 것, 그 밖은 회색</param>
    Border Pill(Func<string> text, Func<string> tone)
    {
        var t = One(Text(text, "S")); t.FontWeight = FontWeights.SemiBold;
        var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }.Paint(System.Windows.Shapes.Shape.FillProperty, "Accent");
        var b = new Border { Child = Line(0, dot, t), CornerRadius = new(11), Padding = new(9, 2, 9, 2), VerticalAlignment = VerticalAlignment.Center };
        string? was = null;
        Bind(() =>
        {
            var now = tone();
            if (now == was) return;
            was = now;
            dot.Visibility = now == "busy" ? Visibility.Visible : Visibility.Collapsed;
            b.Paint(Border.BackgroundProperty, now switch { "busy" => "AccentBg", "warn" => "Warn", "good" => "Good", _ => "Fill" });
            t.Paint(TextBlock.ForegroundProperty, now switch { "busy" => "Accent", "warn" => "WarnInk", "good" => "GoodInk", _ => "Sub" });
        });
        return b;
    }
}

/// <summary>창이 넓으면 두 칸으로 나란히, 좁으면 위아래로 놓는다.</summary>
/// <param name="below">위아래로 놓을 때의 사이</param>
sealed class Columns(double below = 0) : Panel
{
    const double Wide = 640, Gap = 14;
    static bool Side(double w) => w >= Wide && !double.IsInfinity(w);

    protected override Size MeasureOverride(Size area)
    {
        var side = Side(area.Width);
        double w = side ? (area.Width - Gap) / 2 : area.Width, tall = 0, sum = 0, wide = 0;
        foreach (UIElement e in Children) { e.Measure(new(w, double.PositiveInfinity)); tall = Math.Max(tall, e.DesiredSize.Height); sum += e.DesiredSize.Height; wide = Math.Max(wide, e.DesiredSize.Width); }
        return new(double.IsInfinity(area.Width) ? wide : area.Width, side ? tall : sum + below * (Children.Count - 1));
    }
    protected override Size ArrangeOverride(Size area)
    {
        var side = Side(area.Width);
        var w = side ? (area.Width - Gap) / 2 : area.Width;
        double x = 0, y = 0;
        foreach (UIElement e in Children) { e.Arrange(new(x, y, w, side ? area.Height : e.DesiredSize.Height)); if (side) x += w + Gap; else y += e.DesiredSize.Height + below; }
        return area;
    }
}
