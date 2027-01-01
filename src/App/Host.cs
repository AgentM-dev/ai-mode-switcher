using ModeSwitcher.Core;

namespace ModeSwitcher.App;

enum Link { Off, On, Old }
/// <summary>설치된 도구가 규칙과 달라진 점 하나.</summary>
sealed record News(Found Item, bool Added, string Note, bool Drafted = false, bool Busy = false);

/// <summary>
/// 화면이 보여 주고 바꾸는 모든 것. 이 클래스는 메모리 안의 예시로만 움직여서, 가이드의 작은 화면과 시험(--demo, --shot)에 그대로 쓴다.
/// 실제 컴퓨터를 보고 바꾸는 일은 Live가 한다.
/// </summary>
class Host
{
    public View View { get; protected set; }
    public AppState S => View.State;
    /// <summary>화면을 지금 상태에 다시 맞출 때</summary>
    public event Action? Changed;
    /// <summary>짧은 알림. 글, 버튼 이름, 버튼을 눌렀을 때 할 일</summary>
    public event Action<string, string?, Action?>? Said;
    public HashSet<string> Folded { get; protected init; } = [];
    public string[] Agents { get; internal set; } = Installer.Agents;

    protected Task Done() { Changed?.Invoke(); return Task.CompletedTask; }
    public void Say(string text, string? button = null, Action? act = null) => Said?.Invoke(text, button, act);

    public static string Name(string agent) => agent switch { "claude" => "Claude Code", "codex" => "Codex", "antigravity" => "Antigravity", _ => agent };
    public static string Span(int minutes) => NightTimer.Span(TimeSpan.FromMinutes(minutes));
    public static string Percent(int cores) => $"{100.0 * cores / Win32.CoreCount:0}%";
    public bool Guarding => S.Guard || S.Mode == Modes.Game;
    /// <summary>컴퓨터를 끌 때까지 남은 시간</summary>
    public TimeSpan? Left => View.OffAt - DateTimeOffset.Now;
    public bool Closing => Left <= TimeSpan.FromSeconds(NightTimer.WarnSeconds);

    // ---------- 예시 ----------
    public static readonly AgentRow[] Sessions =
    [
        new("claude", "Claude Code", 1, "쇼핑몰 결제 화면 만들기", "Opus 5.5", "medium", "my-shop", "0.7GB", "working", "작업 중", "", false),
        new("claude", "Claude Code", 2, "첫 화면 문구 다듬기", "Opus 5.5", "medium", "website", "0.6GB", "limit", "한도 대기", "", false),
        new("claude", "Claude Code", 3, "로그인 오류 수정", "Sonnet 5.5", "high", "website", "1.2GB", "idle", "쉬는 중 (42분)", "", true),
        new("claude", "Claude Code", 6, "아침 뉴스 정리 run 4", "Sonnet 5.5", "medium", "daily-news", "0.6GB", "idle", "쉬는 중 (9분)", "", false) { Auto = true },
        new("codex", "Codex", 4, "날씨 앱 화면 다듬기", "GPT-6.2 Sol", "low", "weather-app", "1.1GB", "working", "작업 중", "", false),
        new("codex", "Codex", 5, "제목 없는 세션", "", "", "", "0.3GB", "new", "새로 시작 필요", "닫고 다시 열면 표시됩니다", false),
    ];
    const string Game = "몬스터 헌터 와일즈";
    protected Host(View first) => View = first;
    public Host() : this(new View(new AppState { ShutdownWhenDone = true, ShutdownMinutes = 15, OffPresets = [15, 30], GuardCores = Win32.CoreCount / 2 }, new(0, 0), new(0, 0), new(0, 0), Sessions, [], 2, 0, 7)) => Load();

    /// <summary>예시의 사용량. 모드와 상한에 맞춰 그럴듯하게 움직인다.</summary>
    void Load()
    {
        var game = S.Mode == Modes.Game;
        var ai = game ? 6 : S.Guard ? 62 * S.Cores / Win32.CoreCount : 58;
        var etc = game ? 48 : 11;
        View = View with { Cpu = new(ai, etc), Ram = new(26, game ? 44 : 30), Vram = new(game ? 2 : 18, game ? 71 : 21), Watts = 38 + (ai + etc) * 1.35 };
    }
    protected virtual Task Update(Action change) { change(); Load(); return Done(); }
    public Host With(Action<AppState> change) { change(S); Load(); return this; }
    public Host With(Func<View, View> change) { View = change(View); return this; }

    public virtual Task Refresh() => Done();
    /// <summary>설정 화면을 열 때 파일과 설치 목록을 다시 본다.</summary>
    public virtual Task Reread() => Done();
    public virtual void Fold(string agent) { if (!Folded.Remove(agent)) Folded.Add(agent); Done(); }

    // ---------- 모드 ----------
    public virtual Task SetMode(string mode) => Update(() =>
    {
        S.Mode = mode;
        (S.Game, S.GameExe, S.Tier, S.StartedByAuto) = mode == Modes.Game ? (Game, "MonsterHunterWilds.exe", Tiers.Heavy, true) : (null, null, Tiers.Light, false);
    });
    public virtual Task SetAuto(bool on) => Update(() => S.Auto = on);
    public virtual Task SetGuard(bool on) => Update(() => S.Guard = on);
    public virtual Task SetCores(int cores) => Update(() => S.GuardCores = cores);
    /// <param name="tier">light | heavy | ignore(게임이 아님)</param>
    public virtual async Task SetTier(string tier)
    {
        if (tier != "ignore") { await Update(() => S.Tier = tier); return; }
        await SetMode(Modes.Normal);
        Say("게임이 아닌 것으로 기억하고 일반 모드로 돌아왔습니다.", "되돌리기", () => SetMode(Modes.Game));
    }
    public virtual Task SetOff(bool on, int minutes) => Update(() => (S.ShutdownWhenDone, S.ShutdownMinutes) = (on, minutes));
    public virtual Task SetPreset(int i, int minutes) => Update(() => { var p = S.OffPresets.ToArray(); p[i] = minutes; S.OffPresets = p; });
    public virtual Task SetScopes(Dictionary<string, NightScope> scopes) => Update(() => S.NightScopes = scopes);
    public Task SetScope(IEnumerable<string> agents, string level, IEnumerable<string>? allow = null)
    {
        var all = new Dictionary<string, NightScope>(S.NightScopes);
        foreach (var a in agents) all[a] = new() { Level = level, Allow = level == NightScope.Custom ? [.. allow ?? []] : [] };
        return SetScopes(all);
    }

    // ---------- 작업 ----------
    public virtual Task Clean() { Say("남은 프로그램 2개를 껐습니다."); return Done(); }
    public virtual Task Do(TaskRow t)
    {
        View = View with { Tasks = [.. View.Tasks.Where(x => x.Key != t.Key)] };
        Say(t.Action switch { TaskAction.RunNow => "기다리지 않고 바로 시작합니다.", TaskAction.ResumeProcess => "다시 시작했습니다.", TaskAction.DropDeferred => "목록에서 지웠습니다.", _ => "맡았던 AI에게 알렸습니다." });
        return Done();
    }
    public virtual Task End(AgentRow a)
    {
        View = View with { Agents = [.. View.Agents.Where(x => x.Pid != a.Pid)] };
        Say("세션을 종료했습니다. 대화는 다시 열 수 있습니다.");
        return Done();
    }

    // ---------- 게임 목록 ----------
    public IReadOnlyList<(string Exe, string Kind)> Games { get; protected set; } = [("Cyberpunk2077.exe", Tiers.Heavy), ("StardewValley.exe", Tiers.Light)];
    public virtual Task SetGame(string exe, string kind)
    {
        var list = Games.ToList();
        var i = list.FindIndex(g => g.Exe == exe);
        if (i < 0) list.Add((exe, kind)); else if (kind == "") list.RemoveAt(i); else list[i] = (exe, kind);
        Games = list;
        return Done();
    }
    /// <summary>창이 떠 있는 프로그램. 그래픽 메모리를 많이 쓰는 것부터라 게임이 위에 온다.</summary>
    public virtual Task<List<(string Exe, string Title)>> Running() => Task.FromResult<List<(string, string)>>([("MonsterHunterWilds.exe", Game), ("Palworld-Win64-Shipping.exe", "Palworld"), ("obs64.exe", "obs64")]);
    public virtual string? Browse() => null;

    // ---------- AI와 도구 ----------
    protected Dictionary<string, Link> links = Installer.Agents.ToDictionary(a => a, _ => Link.On);
    public Link LinkOf(string agent) => links.GetValueOrDefault(agent);
    /// <summary>Codex는 사용자가 /hooks에서 한 번 승인해야 동작한다. 아직 승인하지 않았으면 true</summary>
    public bool Unapproved { get; protected set; }
    public virtual Task SetLink(string agent, bool on)
    {
        links[agent] = on ? Link.On : Link.Off;
        if (agent == "codex") Unapproved = on;
        Say(on ? $"{Name(agent)} 연결을 마쳤습니다." : $"{Name(agent)} 연결을 해제했습니다.");
        return Done();
    }
    /// <summary>바뀐 도구. 아직 찾는 중이면 null</summary>
    public IReadOnlyList<News>? Tools { get; protected set; } = [new(new() { Id = "app:comfyui", Kind = "app", Name = "ComfyUI" }, true, "기본 규칙으로 처리합니다. 사용량과 창 표시 여부를 봅니다."), new(new() { Id = "app:blender", Kind = "app", Name = "Blender", Covered = true }, true, "전용 규칙이 있습니다.")];
    public bool CanUndoTools { get; protected set; }
    public virtual Task ApplyTools() { var old = Tools; Tools = []; CanUndoTools = true; Say("규칙에 추가했습니다.", "되돌리기", () => { Tools = old; CanUndoTools = false; Done(); }); return Done(); }
    public virtual Task UndoTools() { CanUndoTools = false; Say("이전 규칙으로 되돌렸습니다."); return Done(); }
    public virtual Task Draft(News n) { Say("예시 화면에서는 규칙을 만들지 않습니다."); return Done(); }

    // ---------- 프로그램 ----------
    /// <summary>system | light | dark</summary>
    public virtual string Shade { get; set; } = "system";
    public virtual bool AutoStart { get; set; } = true;
    public virtual bool Shortcut { get; set; }
    /// <summary>작업 표시줄에 로봇이 늘 보이는지. 알 수 없으면 null</summary>
    public virtual bool? Pinned { get; set; } = false;
    public virtual void Quit() => Say("예시 화면에서는 끝내지 않습니다.");
    /// <summary>설치한 앱이라 지울 수 있다. 소스에서 빌드해 쓰는 것은 폴더째 관리하므로 아니다.</summary>
    public virtual bool Removable => true;
    public virtual void Uninstall() => Say("예시 화면에서는 제거하지 않습니다.");
    public virtual Task Reset()
    {
        var (cores, presets, scopes) = (S.GuardCores, S.OffPresets, S.NightScopes);
        Say("처음 값으로 되돌렸습니다.", "되돌리기", () => Update(() => (S.GuardCores, S.OffPresets, S.NightScopes) = (cores, presets, scopes)));
        return Update(() => (S.GuardCores, S.OffPresets, S.NightScopes) = (0, [.. AppState.DefaultPresets], []));
    }

    // ---------- 처음 설정 ----------
    public static readonly string Version = typeof(Host).Assembly.GetName().Version?.ToString(3) ?? "";
    /// <summary>처음 설정을 마쳤거나 건너뛰었다. 아니면 창을 열 때 처음 설정 화면이 나온다.</summary>
    public virtual bool Toured { get; set; } = true;
    /// <summary>설치하기 전이면 설치할 폴더. 이미 설치했으면 null</summary>
    public string? Target { get; init; }
    /// <summary>설치하기 전인데 이미 있는 버전. 처음이면 null</summary>
    public string? Older { get; init; }
    /// <summary>설치하면서 연결할 AI</summary>
    public HashSet<string> Picked { get; } = [.. Installer.Agents];
    public bool Busy { get; protected set; }
    public virtual Task Install() { Say("예시 화면에서는 설치하지 않습니다."); return Done(); }
    /// <summary>연결한 뒤에 신호가 온 AI. 연결이 정말 동작한다는 뜻이다.</summary>
    public HashSet<string> Heard { get; } = [];

    // ---------- 기록 ----------
    static LogEntry Entry(double hoursAgo, string kind, string title, string reason, string agent = "") => new() { At = DateTimeOffset.Now.AddHours(-hoursAgo), Kind = kind, Title = title, Reason = reason, Agent = agent };
    public virtual List<LogEntry> Logs(int days) =>
    [
        Entry(0.1, "mode", "일반 모드", "게임 종료"), Entry(0.1, "process", "blender.exe 다시 시작", "게임이 끝나 멈춘 작업을 이어갑니다."), Entry(2.5, "process", "blender.exe 일시정지", "담당 AI의 답이 없어 게임이 끝날 때까지 멈춥니다."),
        Entry(2.6, "mode", "게임 모드", Game), Entry(24, "mode", "일반 모드", "직접 전환"), Entry(28, "allowed", "git push origin main", "야간 허용 범위에 있는 일입니다.", "claude"), Entry(30, "mode", "야간 모드", "직접 전환"),
    ];
    public virtual void OpenLogs() => Say("기록이 저장된 폴더를 엽니다.");

    // ---------- 버그 제보 ----------
    /// <summary>제보에 함께 넣을 정보. 화면에 그대로 보여 준다.</summary>
    public virtual string Details() => $"앱 {Version}\nWindows 11 (26200)\n화면 1920x1080, 배율 125%\n그래픽카드 NVIDIA GeForce RTX 4070\nAI Claude Code 연결됨, Codex 승인 필요\n모드 일반, 게임 자동 감지 켬, 과부하 방지 끔\n사용량 CPU 69%, 메모리 56%, 그래픽 메모리 39%\n\n최근 오류\n01-01 15:20 상태 확인 실패: System.IO.IOException: The process cannot access the file '…\\sessions.json'.\n  at ModeSwitcher.Core.Store.Write()";
    public virtual void SendReport(string what, string details) => Say("예시 화면에서는 보내지 않습니다.");
    public virtual void CopyReport(string what, string details) => Say("예시 화면에서는 복사하지 않습니다.");
}
