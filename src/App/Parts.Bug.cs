using System.Windows;
using System.Windows.Controls;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>버그 제보. 적을 칸 하나와 보내는 버튼 둘이 전부다. 함께 넣는 정보는 보내기 전에 그대로 볼 수 있다.</summary>
sealed partial class Parts
{
    /// <param name="back">열기 전에 보던 화면으로 돌아간다</param>
    public FrameworkElement Bug(Action back)
    {
        var (with, details) = (true, "");
        var box = new System.Windows.Controls.TextBox { MaxLength = 3000 }.Use("Memo").Call("무슨 일이 있었나요?");
        var hint = Text("예: 게임을 켰는데 게임 모드로 바뀌지 않았습니다. 무엇을 하던 중이었는지도 적어 주시면 찾기 쉽습니다.", "S").Pad(13, 10, 13);
        (hint.IsHitTestVisible, hint.VerticalAlignment) = (false, VerticalAlignment.Top);
        var list = Text("", "S");

        string Extra() => with ? details : "";
        var send = Wide(Btn("깃허브에 올리기", () => app.SendReport(box.Text, Extra()), "Primary"));
        var copy = Wide(Btn("내용 복사", () => app.CopyReport(box.Text, Extra())));
        void Typed() { send.IsEnabled = copy.IsEnabled = box.Text.Trim() != ""; hint.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Hidden; }
        box.TextChanged += (_, _) => Typed();
        Typed();

        var page = Stack(
            new DockPanel { Margin = new(4, 8, 0, 8), LastChildFill = false }.Add(Title("버그 제보").At(Dock.Left), Btn("돌아가기", back, "Link").At(Dock.Right)),
            Text("무슨 일이 있었나요?", "H").Pad(2, 4, 2, 8),
            new Grid().Add(box, hint),
            Card(
                Row("컴퓨터와 앱 정보도 넣기", () => "원인을 찾는 데 씁니다. 대화, 작업 제목, 폴더와 게임 이름은 넣지 않습니다.", Switch("컴퓨터와 앱 정보도 넣기", () => with, on => { with = on; Sync(); return Task.CompletedTask; }), false),
                When(More("넣을 정보 보기", list.Pad(14, 0, 14, 12), out _), () => with)).Pad(0, 12),
            send.Pad(0, 14), Text("브라우저에서 확인한 뒤에 올라갑니다. 깃허브 계정이 필요하고, 누구나 볼 수 있습니다. 화면을 찍은 그림도 그때 붙일 수 있습니다.", "S").Pad(2, 6, 2),
            copy.Pad(0, 14), Text("깃허브 계정이 없으면 복사해서 이 앱을 알려 준 사람에게 보내 주세요.", "S").Pad(2, 6, 2));
        // 보이는 것과 보내는 것이 같도록, 열 때 한 번만 모은다
        page.IsVisibleChanged += (_, _) => { if (page.IsVisible) Put(list, details = app.Details()); };
        page.Loaded += (_, _) => box.Focus();
        return page;
    }
    static TextBlock Title(string text) { var t = Text(text, "B"); (t.FontSize, t.LineHeight) = (20, 28); return t; }
}
