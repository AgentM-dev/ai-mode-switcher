using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

public sealed class AgentRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Processes { get; set; } = [];
    public List<string> PathContains { get; set; } = [];
}

public sealed class Headless
{
    public string? Require { get; set; }   // 이 조건이 맞을 때만 자동 변환
    public string? Missing { get; set; }   // 이미 있으면 변환하지 않음
    public string? After { get; set; }     // 이 위치 뒤에 Insert를 넣음
    public string? Insert { get; set; }
    public string? Remove { get; set; }
}

public sealed class ToolRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>gpu | build | window | spawn | question | plan</summary>
    public string Class { get; set; } = "";
    public string? Shell { get; set; }
    public string? Tool { get; set; }
    public Headless? Headless { get; set; }
    public List<string> Processes { get; set; } = [];
    public string? Detect { get; set; }
    public string? Note { get; set; }
}

public sealed class HoldRule
{
    public string Id { get; set; } = "";
    public string? Shell { get; set; }
    public string? Tool { get; set; }
    /// <summary>조건에 맞아도 이 형태면 보류하지 않는다(실제로 보내지 않는 연습 실행 등).</summary>
    public string? Safe { get; set; }
    /// <summary>NightScope.Kinds의 이름. AI별로 허용할 수 있다. 비어 있으면 항상 보류한다.</summary>
    public string Kind { get; set; } = "";
    public string Why { get; set; } = "";
}

public sealed class ServiceRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PidFile { get; set; } = "";
    public string Stop { get; set; } = "";
    public string Start { get; set; } = "";
}

public sealed class GameRules
{
    public List<string> Light { get; set; } = [];
    public List<string> Heavy { get; set; } = [];
    public List<string> Ignore { get; set; } = [];
    public List<string> Extra { get; set; } = [];
}

public sealed class Limits
{
    public int HeavyVramMb { get; set; } = 4500;
    public int HeavyRamMb { get; set; } = 8000;
    public int MeasureSeconds { get; set; } = 90;
    public int GpuTaskFreeVramMb { get; set; } = 6000;
    public int BuildMaxCpuPercent { get; set; } = 50;
    public int BuildFreeRamMb { get; set; } = 6000;
    public int MaxSubagents { get; set; } = 2;
    public int HeavyProcessVramMb { get; set; } = 700;
    public int AnswerSeconds { get; set; } = 60;
    public int IdleMinutes { get; set; } = 30;
    public int NightContinues { get; set; } = 10;
    public int GameExitSeconds { get; set; } = 45;
    /// <summary>AI가 실행한 프로그램이 1분 평균 이만큼(코어 수) 쓰면 답변이 끝났어도 아직 작업 중으로 본다.</summary>
    public double NightBusyCores { get; set; } = 0.5;
}

public sealed class RuleSet
{
    public int Version { get; set; } = 1;
    public List<AgentRule> Agents { get; set; } = [];
    public List<ToolRule> Tools { get; set; } = [];
    public List<HoldRule> Holds { get; set; } = [];
    public List<ServiceRule> Services { get; set; } = [];
    public GameRules Games { get; set; } = new();
    public Limits Limits { get; set; } = new();
    public List<string> Disabled { get; set; } = [];

    public static RuleSet Load(Store s)
    {
        var baseRules = Store.ReadFile<RuleSet>(Path.Combine(s.Home, "rules", "default-rules.json"));
        var user = s.Read<RuleSet>("user-rules.json");
        return Merge(baseRules, user);
    }

    public static RuleSet Merge(RuleSet b, RuleSet u)
    {
        static List<T> Join<T>(List<T> x, List<T> y, Func<T, string> id) => y.Concat(x.Where(a => y.All(c => id(c) != id(a)))).ToList();
        var off = u.Disabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var userGames = u.Games.Light.Concat(u.Games.Heavy).Concat(u.Games.Ignore).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> G(List<string> x, List<string> y) => y.Concat(x.Where(a => !userGames.Contains(a))).ToList();
        return new RuleSet
        {
            Version = b.Version,
            Agents = Join(b.Agents, u.Agents, x => x.Id),
            Tools = Join(b.Tools, u.Tools, x => x.Id).Where(x => !off.Contains(x.Id)).ToList(),
            Holds = b.Holds,                       // 보류 규칙은 자동 업데이트로 약해질 수 없다
            Services = Join(b.Services, u.Services, x => x.Id).Where(x => !off.Contains(x.Id)).ToList(),
            Games = new GameRules
            {
                Light = G(b.Games.Light, u.Games.Light),
                Heavy = G(b.Games.Heavy, u.Games.Heavy),
                Ignore = G(b.Games.Ignore, u.Games.Ignore),
                Extra = b.Games.Extra.Concat(u.Games.Extra).ToList(),
            },
            Limits = b.Limits,
            Disabled = u.Disabled,
        };
    }

    static readonly string[] Classes = ["gpu", "build", "window"];

    /// <summary>AI가 만든 규칙 초안 검사. 통과하지 못하면 적용하지 않는다.</summary>
    public static List<string> Validate(ToolRule t)
    {
        var bad = new List<string>();
        if (!Regex.IsMatch(t.Id, "^[a-z0-9][a-z0-9-]{1,40}$")) bad.Add("id 형식이 올바르지 않습니다.");
        if (!Classes.Contains(t.Class)) bad.Add("class는 gpu, build, window 중 하나여야 합니다.");
        if (string.IsNullOrEmpty(t.Shell) && string.IsNullOrEmpty(t.Tool) && t.Processes.Count == 0) bad.Add("판별 조건이 없습니다.");
        foreach (var rx in new[] { t.Shell, t.Tool, t.Headless?.Require, t.Headless?.Missing, t.Headless?.After, t.Headless?.Remove })
        {
            if (string.IsNullOrEmpty(rx)) continue;
            try
            {
                var r = Rx.Get(rx);
                foreach (var common in new[] { "ls -la", "git status", "cat README.md", "Read", "Edit", "Bash", "" })
                    if ((rx == t.Shell || rx == t.Tool) && r.IsMatch(common)) { bad.Add($"너무 넓은 조건입니다: {rx}"); break; }
            }
            catch (ArgumentException) { bad.Add($"정규식 오류: {rx}"); }
        }
        if (t.Headless?.Insert is { } ins && !Regex.IsMatch(ins, @"^[\s\w\-=./:]*$")) bad.Add("삽입 문구에 허용되지 않는 문자가 있습니다.");
        string[] core = ["explorer.exe", "svchost.exe", "claude.exe", "codex.exe", "agy.exe", "orca.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "bash.exe", "node.exe", "python.exe"];
        if (t.Processes.Any(p => core.Contains(p, StringComparer.OrdinalIgnoreCase))) bad.Add("공용 프로세스는 대상으로 지정할 수 없습니다.");
        return bad;
    }
}

/// <summary>{cmd}는 셸에서 명령이 시작되는 위치를 뜻한다. 인용문 속 단어를 명령으로 오인하지 않기 위함이다.</summary>
public static class Rx
{
    const string Cmd = @"(?:^|[;&|({\n]|\b(?:then|do|else|call|time|env|sudo|npx(?:\s+-y)?|pnpm\s+dlx|timeout\s+\S+|nice(?:\s+-n)?\s+-?\d+|start(?:\s+/{1,2}\w+)+(?:\s+""[^""]*"")?|Start-Process(?:\s+-FilePath)?)\s|\bcmd(?:\.exe)?\s+/{1,2}c\s|\s-l?c\s+[""']|(?<!\w)-Command\s+[""']?)\s*(?:\w+=\S*\s+)*(?:""[^""\n]*[\\/](?=[^""\\/\n]*"")|'[^'\n]*[\\/](?=[^'\\/\n]*')|[^\s""';|&]*[\\/]|[""'])?";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Cache = new();
    public static Regex Get(string p) => Cache.GetOrAdd(p, x => new Regex(x.Replace("{cmd}", Cmd), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)));
    public static bool Hit(string? p, string text)
    {
        if (string.IsNullOrEmpty(p)) return false;
        try { return Get(p).IsMatch(text); } catch (RegexMatchTimeoutException) { return false; }
    }
}
