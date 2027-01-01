using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

public static class Workspace
{
    public static string Root(string cwd)
    {
        if (string.IsNullOrEmpty(cwd)) return "";
        try
        {
            var full = Normalize(cwd, "");
            for (var d = new DirectoryInfo(full); d != null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return d.FullName;
            return full;
        }
        catch (ArgumentException) { return cwd; }
    }

    public static string Name(string cwd) => Root(cwd) is { Length: > 0 } r ? Path.GetFileName(r.TrimEnd('\\', '/')) : "";

    public static string Normalize(string p, string cwd)
    {
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"', '\''));
        if (p == "~" || p.StartsWith("~/") || p.StartsWith("~\\")) p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p[1..];
        var m = Regex.Match(p, "^/([a-zA-Z])(/|$)");   // Git Bash의 /d/... 표기
        if (m.Success) p = m.Groups[1].Value + ":\\" + p[m.Length..];
        else if (p == "/tmp" || p.StartsWith("/tmp/")) p = Path.Combine(Path.GetTempPath(), p[4..].TrimStart('/'));
        p = p.Replace('/', '\\');
        return Path.GetFullPath(Path.IsPathFullyQualified(p) || cwd == "" ? p : Path.Combine(Normalize(cwd, ""), p));
    }

    static bool Under(string p, string root) => root != "" && (p.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>프로젝트 안, 임시 폴더, AI 자신의 작업 메모만 되돌릴 수 있는 범위로 본다.</summary>
    public static bool IsInside(string path, string cwd)
    {
        try
        {
            var p = Normalize(path, cwd);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Under(p, Root(cwd)) || Under(p, Path.GetTempPath()) || Under(p, Path.Combine(home, ".claude", "projects")) || Under(p, Path.Combine(home, ".claude", "plans"));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    /// <summary>현재 폴더와 상관없이 위치가 정해진 경로인가.</summary>
    public static bool IsRooted(string p) => p.StartsWith('~') || Path.IsPathRooted(p);

    /// <summary>지우면 되돌릴 수 없는 곳이면 이유를 돌려준다. at은 명령이 실행되는 폴더, cwd는 AI가 맡은 프로젝트의 폴더.</summary>
    public static string? DeleteReason(string path, string at, string cwd)
    {
        string full;
        try { full = Normalize(path, at).TrimEnd('\\'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return "무엇을 지우는지 확인할 수 없습니다."; }
        if (!IsInside(full, cwd)) return "프로젝트 밖의 파일을 지우는 작업입니다.";
        bool Same(string p) => full.Equals(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (Same(Root(cwd))) return "프로젝트 전체를 지우는 작업입니다.";
        if (Same(Path.GetTempPath())) return "임시 폴더 전체를 지우는 작업입니다.";
        var notes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        if (Same(notes) || Same(Path.Combine(notes, "..", "plans")) || Path.GetDirectoryName(full)!.Equals(notes, StringComparison.OrdinalIgnoreCase)) return "AI의 대화 기록을 지우는 작업입니다.";
        return Regex.IsMatch(full + "\\", @"\\\.git\\", RegexOptions.IgnoreCase) ? "Git 기록을 지우는 작업입니다." : null;
    }
}
