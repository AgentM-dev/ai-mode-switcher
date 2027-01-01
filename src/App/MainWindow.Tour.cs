using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ModeSwitcher.Core;
using Button = System.Windows.Controls.Button;

namespace ModeSwitcher.App;

/// <summary>실제 화면에서 짚어 줄 곳 하나. Spot은 Parts.Mark가 붙인 이름이다.</summary>
sealed record Stop(string Tab, string Spot, string Text);

/// <summary>화면 둘러보기. 사진 대신 실제 화면을 어둡게 덮고 한 곳씩 밝혀서, 화면이 바뀌어도 낡지 않는다.</summary>
public partial class MainWindow
{
    FrameworkElement? spot;
    Border? tip;
    RectangleGeometry hole = new();
    Rect lit; Size around;

    async void Tour(Stop[] list, int i = 0)
    {
        if (i >= list.Length) { EndTour(); return; }
        var (to, name, words) = list[i];
        // 게임 자동 감지는 모드에 따라 있는 곳이 다르다
        if (name == "auto" && app.S.Mode != Modes.Normal) (to, name) = app.S.Mode == Modes.Night ? ("set", "set-auto") : ("home", "auto-game");
        if (to != tab) { Go(to); await Task.Delay(Look.Still ? 0 : 200); }
        spot = name switch { "tabs" => Tabs, "close" => CloseBtn, _ => pages[to].Parts.Spot(name) };
        if (spot is not { IsVisible: true }) { Tour(list, i + 1); return; }
        await Bring(spot);

        var last = i + 1 == list.Length;
        var hidden = name == "close" && app.Pinned == false;       // 로봇이 숨어 있으면 빠른 패널을 여는 데 한 번을 더 눌러야 한다
        if (hidden) words += " 지금은 로봇이 숨겨진 아이콘(^) 안에 있습니다.";
        Button next = Parts.Btn(last ? "알겠습니다" : "다음", () => Tour(list, i + 1), "Primary"), quit = Parts.Btn("그만", EndTour);
        var text = Parts.Text(words, "B");
        (text.FontSize, text.LineHeight) = (15, 22);
        var foot = new DockPanel { Margin = new(0, 12, 0, 0) }.Add(next.Pad(8).At(Dock.Right));
        if (!last) foot.Add(quit.At(Dock.Right));
        if (hidden) foot.Add(Parts.Btn("로봇 꺼내 놓기", () => { app.Pinned = true; EndTour(); }).At(Dock.Right));
        foot.Add(Parts.Text(list.Length > 1 ? $"{i + 1} / {list.Length}" : "", "S"));

        var first = tip == null;
        if (first)
        {
            hole = new() { RadiusX = 12, RadiusY = 12 };
            var all = new RectangleGeometry(new(0, 0, 10000, 10000));
            var dim = new System.Windows.Shapes.Path { Data = new CombinedGeometry(GeometryCombineMode.Exclude, all, hole), Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA6, 0, 0, 0)) };
            var ring = new System.Windows.Shapes.Path { Data = hole, Stroke = System.Windows.Media.Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
            tip = new Border { Padding = new(15, 14, 15, 14) }.Use("Card").Call("안내");
            KeyboardNavigation.SetTabNavigation(tip, KeyboardNavigationMode.Cycle);
            Layer.Add(dim, ring, tip);
            dim.Move(OpacityProperty, 1, 200, 0);
        }
        tip!.Child = Parts.Stack(text, foot);
        lit = default;
        Place(!first);
        tip.Appear(0);              // 움직이면서 나타나면 초점 테두리가 버튼을 따라오지 못한다
        next.Focus();
    }

    void EndTour() { if (tip == null) return; tip = null; spot = null; Layer.Children.Clear(); }

    /// <summary>밝힐 칸과 안내를 놓는다. 화면이 움직이면 따라간다.</summary>
    void Place(bool smooth)
    {
        if (tip == null || spot is not { IsVisible: true }) return;
        double w = Layer.ActualWidth, h = Layer.ActualHeight;
        var limit = Body.IsAncestorOf(spot) ? Body.TransformToAncestor(Root).TransformBounds(new(Body.RenderSize)) : new Rect(0, 0, w, h);
        limit.Inflate(-4, -4);
        var b = spot.TransformToAncestor(Root).TransformBounds(new(spot.RenderSize));
        b.Inflate(6, 6);
        b.Intersect(limit);
        if (b.IsEmpty) b = default;
        if (b == lit && around == Layer.RenderSize) return;
        (lit, around) = (b, Layer.RenderSize);

        const double gap = 12;
        double wide = Math.Min(400, w - 28), x = Math.Clamp(b.X + b.Width / 2 - wide / 2, 14, w - 14 - wide), y;
        double Tall(double width) { tip.Width = width; tip.Measure(new(width, double.PositiveInfinity)); return tip.DesiredSize.Height; }
        var tall = Tall(wide);
        // 가리지 않는 곳에 놓는다. 아래, 위, 옆 순서로 보고 모두 좁으면 밝힌 칸을 줄인다
        var left = b.X > w - b.Right;
        var beside = left ? b.X : w - b.Right;
        if (h - b.Bottom >= tall + gap + 8) y = b.Bottom + gap;
        else if (b.Y >= tall + gap + 8) y = b.Y - gap - tall;
        else if (beside >= 270) { wide = Math.Min(400, beside - 28); Tall(wide); x = left ? b.X - 14 - wide : b.Right + 14; y = b.Y + 14; }
        else { b.Height = Math.Max(40, h - b.Y - tall - gap - 8); y = b.Bottom + gap; }
        Canvas.SetLeft(tip, x);
        Canvas.SetTop(tip, y);
        if (smooth && !Look.Still) hole.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(b, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else { hole.BeginAnimation(RectangleGeometry.RectProperty, null); hole.Rect = b; }
    }
}
