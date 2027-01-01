using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

public sealed class ReportTests
{
    static LogEntry Error(string title, string reason, int minutesAgo = 0) => new() { Kind = "error", Title = title, Reason = reason, At = DateTimeOffset.Now.AddMinutes(-minutesAgo) };

    [Theory]
    [InlineData(@"Could not find file 'C:\Users\Hong Gildong\AppData\Local\Programs\AiModeSwitcher\data\sessions.json'.", @"Could not find file '…\sessions.json'.")]
    [InlineData(@"Access to the path 'D:\비밀 프로젝트' is denied.", "Access to the path '…' is denied.")]
    [InlineData(@"Access to the path 'D:\Bob's, (old) work\계약서.docx' is denied.", "Access to the path '…' is denied.")]
    [InlineData(@"""C:\\Users\\hong\\.codex\\hooks.json"" 읽기 실패", @"""…\hooks.json"" 읽기 실패")]
    [InlineData(@"D:\비밀 프로젝트\a.txt", "…")]
    [InlineData(@"\\server\share\고객 명단", "…")]
    [InlineData("C:/Users/hong/.claude/settings.json", @"…\settings.json")]
    [InlineData("hong@example.com 계정", "(메일) 계정")]
    [InlineData("HONG의 컴퓨터 DESKTOP-1AB", "(이름)의 컴퓨터 (이름)")]
    [InlineData("hongkong 서버", "hongkong 서버")]
    [InlineData("shutdown.exe 오류 코드 5", "shutdown.exe 오류 코드 5")]
    public void Names_and_folders_are_removed(string text, string expected) => Assert.Equal(expected, Report.Clean(text, "hong", "DESKTOP-1AB"));

    [Fact]
    public void Two_folders_in_one_line_are_both_removed()
    {
        var t = Report.Clean(@"move D:\비밀\하나.txt to E:\고객\둘.txt");
        Assert.DoesNotContain("비밀", t); Assert.DoesNotContain("고객", t); Assert.DoesNotContain("하나", t); Assert.DoesNotContain("둘", t);
    }

    [Fact]
    public void Errors_are_listed_once_with_where_they_happened()
    {
        const string trace = "System.IO.IOException: 쓰는 중\n   at System.IO.File.Open()\n   at ModeSwitcher.Core.Store.Write()\n   at ModeSwitcher.Core.Engine.Tick()\n   at ModeSwitcher.App.Live.Refresh()";
        var e = Report.Errors([Error("상태 확인 실패", trace, 5), Error("상태 확인 실패", trace, 1), Error("화면 오류", "NullReferenceException", 3), new() { Kind = "mode", Title = "게임 모드", Reason = "비밀 게임" }]);
        Assert.Equal(4, e.Count);
        Assert.EndsWith("상태 확인 실패 (2번): System.IO.IOException: 쓰는 중", e[0]);
        Assert.Equal(["  at ModeSwitcher.Core.Store.Write()", "  at ModeSwitcher.Core.Engine.Tick()"], e[1..3]);
        Assert.EndsWith("화면 오류: NullReferenceException", e[3]);
    }

    [Fact]
    public void Only_three_kinds_of_errors_are_listed_newest_first()
    {
        var e = Report.Errors(Enumerable.Range(1, 5).Select(i => Error("오류 " + i, new string('가', 400), i)));
        Assert.Equal(3, e.Count);
        Assert.Contains("오류 1", e[0]); Assert.Contains("오류 3", e[2]);
        Assert.All(e, x => Assert.True(x.Length <= 201));
    }

    [Fact]
    public void A_short_report_is_filled_in_as_written()
    {
        var body = Report.Body("게임을 켰는데\r\n모드가 안 바뀝니다 & 100% #1", "앱 1.1.0\n@someone ```");
        Assert.Equal("게임을 켰는데\n모드가 안 바뀝니다 & 100% #1\n\n```\n앱 1.1.0\n@someone '''\n```", body);
        var (url, whole) = Report.Link("게임을 켰는데\r\n모드가", body);
        Assert.True(whole);
        var q = new Uri(url).Query.TrimStart('?').Split('&').Select(x => x.Split('=')).ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
        Assert.Equal("게임을 켰는데", q["title"]);
        Assert.Equal(body, q["body"]);
        Assert.Equal(2, q.Count);           // 이름표(labels)를 넣으면 권한이 없는 사람에게는 화면이 열리지 않는다
    }

    [Fact]
    public void A_long_report_is_pasted_instead()
    {
        var what = string.Concat(Enumerable.Repeat("가나다😀", 400));
        var (url, whole) = Report.Link(what, Report.Body(what, ""));
        Assert.False(whole);
        Assert.True(url.Length <= Report.Longest);
        Assert.Contains("Ctrl+V", Uri.UnescapeDataString(url));
    }

    [Fact]
    public void A_title_is_not_cut_in_the_middle_of_a_character() => Assert.Equal(new string('가', 59) + "…", Report.Title("\n " + new string('가', 59) + "😀😀"));

    [Fact]
    public void Without_details_only_the_words_are_sent() => Assert.Equal("안 됩니다", Report.Body(" 안 됩니다 \n", ""));
}
