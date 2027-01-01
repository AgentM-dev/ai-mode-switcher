using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

/// <summary>버그 제보에 넣을 글을 만든다. 깃허브에 올리면 누구나 볼 수 있으므로 이름과 폴더는 지운다.</summary>
public static class Report
{
    public const string Site = "https://github.com/AgentM-dev/ai-mode-switcher";
    /// <summary>주소가 이보다 길면 깃허브의 로그인 화면을 거치면서 내용이 사라진다. 2027-01-01에 재니 3,671자까지 남고 4,571자부터 사라졌다.</summary>
    public const int Longest = 3600;
    const string Paste = "이 줄을 지우고 Ctrl+V로 붙여 넣어 주세요. 제보 내용을 복사해 두었습니다.";

    // .NET은 경로를 따옴표로 묶어 알려 준다. 폴더 이름에도 따옴표가 있을 수 있어, 뒤에 글자가 이어지면 끝으로 보지 않는다
    static readonly Regex Quoted = new(@"(['""])(?:[A-Za-z]:[\\/]|\\\\).*?\1(?![\p{L}\p{N}])");
    static readonly Regex Bare = new(@"(?:\b[A-Za-z]:[\\/]|\\\\)(?:(?!\b[A-Za-z]:[\\/])[^'""<>|*?\r\n])*");
    static readonly Regex Mail = new(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+");
    static readonly Regex Ours = new(@"^[\w.-]+\.(?:json|jsonl|toml|dll)$");

    /// <summary>폴더, 메일 주소, 사용자와 컴퓨터 이름을 지운다. 설정 파일의 이름은 원인을 찾는 데 필요해 남긴다.</summary>
    public static string Clean(string text, params string[] names)
    {
        static string Short(string path) => path.Split('\\', '/')[^1].Trim() is var n && Ours.IsMatch(n) ? "…\\" + n : "…";
        text = Quoted.Replace(text, m => m.Groups[1].Value + Short(m.Value[1..^1]) + m.Groups[1].Value);
        text = Bare.Replace(text, m => Short(m.Value));
        text = Mail.Replace(text, "(메일)");
        foreach (var n in names.Where(n => n.Length > 1).OrderByDescending(n => n.Length))
            text = Regex.Replace(text, $"(?<![A-Za-z0-9]){Regex.Escape(n)}(?![A-Za-z0-9])", "(이름)", RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>최근 오류를 종류마다 한 번씩만 적는다. 이 앱의 어디에서 났는지도 두 줄까지 남긴다.</summary>
    public static List<string> Errors(IEnumerable<LogEntry> logs, params string[] names)
    {
        static string Cut(string s) => s.Length > 200 ? s[..200] + "…" : s;
        static string First(LogEntry l) => l.Reason.Split('\n')[0].Trim();
        return [.. logs.Where(l => l.Kind == "error").GroupBy(l => (l.Title, First(l))).OrderByDescending(g => g.Max(l => l.At)).Take(3).SelectMany(g =>
        {
            var last = g.MaxBy(l => l.At)!;
            var where = last.Reason.Split('\n').Skip(1).Select(x => x.Trim()).Where(x => x.Contains("ModeSwitcher.")).Take(2).Select(x => "  " + x);
            return where.Prepend($"{last.At.LocalDateTime:MM-dd HH:mm} {last.Title}{(g.Count() > 1 ? $" ({g.Count()}번)" : "")}: {First(last)}").Select(x => Cut(Clean(x, names)));
        })];
    }

    public static string Title(string what)
    {
        var t = what.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x != "") ?? "";
        return t.Length <= 60 ? t : t[..(char.IsHighSurrogate(t[59]) ? 59 : 60)] + "…";
    }

    /// <param name="details">함께 넣을 정보. 안의 기호가 꾸밈이나 사람 호출로 바뀌지 않게 코드로 묶는다.</param>
    public static string Body(string what, string details) =>
        what.Replace("\r\n", "\n").Trim() + (details == "" ? "" : $"\n\n```\n{details.Replace("```", "'''")}\n```");

    /// <summary>내용을 채운 제보 화면의 주소. 너무 길어 다 넣지 못하면 Whole이 false이고, 붙여 넣으라는 말만 넣는다.</summary>
    public static (string Url, bool Whole) Link(string what, string body)
    {
        string To(string text) => $"{Site}/issues/new?title={Uri.EscapeDataString(Title(what))}&body={Uri.EscapeDataString(text)}";
        var url = To(body);
        return url.Length <= Longest ? (url, true) : (To(Paste), false);
    }
}
