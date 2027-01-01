using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

/// <summary>훅 한 번의 판단. 결정할 것이 없으면 빈 출력(원래대로 진행)을 낸다.</summary>
public sealed partial class HookEngine(Store store, RuleSet rules, AppState state, string hookExe, DateTimeOffset now)
{
    static JsonObject None => [];
    readonly string mode = state.Effective(now);

    public JsonObject Run(HookInput h, int agentPid = 0, string? terminal = null)
    {
        var s = Touch(h, agentPid, terminal);
        switch (h.Event)
        {
            case "PreToolUse":
                return PreTool(h, s);
            case "PermissionRequest":
                return mode == Modes.Night ? Permission(h, s) : None;
            case "PostToolUse" or "PostToolUseFailure":
                Returned(s, h.Call);
                return Announce(h, s);
            case "SubagentStop":
                ReleaseSlot("spawn", s.Id);
                if (s.SubTold.ContainsKey(h.Sub)) SaveSession(s, x => x.SubTold.Remove(h.Sub));
                return None;
            case "SessionStart" or "UserPromptSubmit" or "PreInvocation":
                if (h.Event == "UserPromptSubmit") Returned(s, null);   // Esc로 멈춘 명령은 끝 신호가 오지 않는다
                return Announce(h, s);
            case "Stop":
                if (!h.FromSubagent) Returned(s, null);
                return Stop(h, s);
            case "StopFailure":
                if (!h.FromSubagent) Returned(s, null);
                return None;
            case "SessionEnd":
                store.Update<SlotList, int>("slots.json", l => l.Items.RemoveAll(x => x.Session == s.Id));
                return None;
            default:
                return None;
        }
    }

    // ---------- 세션 ----------
    SessionInfo Touch(HookInput h, int pid, string? terminal) => store.Update<SessionList, SessionInfo>("sessions.json", l =>
    {
        var id = h.Session == "" ? h.Agent + "-" + pid : h.Session;
        if (!l.Items.TryGetValue(id, out var s)) l.Items[id] = s = new SessionInfo { Id = id, Agent = h.Agent };
        if (pid > 0) s.AgentPid = pid;
        if (h.Cwd != "" && !h.FromSubagent) { s.Cwd = h.Cwd; s.Project = Workspace.Name(h.Cwd); }
        if (!string.IsNullOrEmpty(terminal)) s.Terminal = terminal;
        s.LastSeen = now;
        s.State = h.Event switch
        {
            "Stop" or "SessionStart" => "idle",
            "StopFailure" when !h.FromSubagent => h.Error == "rate_limit" ? "limited" : "idle",
            "StopFailure" or "SubagentStop" => s.State,      // 서브 에이전트가 끝난 것은 세션 상태와 무관하다
            "SessionEnd" => "ended",
            _ => "working",
        };
        if (h.Event == "UserPromptSubmit") s.NightContinues = 0;
        foreach (var k in l.Items.Where(x => now - x.Value.LastSeen > TimeSpan.FromDays(3)).Select(x => x.Key).ToList()) l.Items.Remove(k);
        return s;
    });

    void SaveSession(SessionInfo s, Action<SessionInfo> change)
    {
        change(s);
        store.Update<SessionList, int>("sessions.json", l => { if (l.Items.TryGetValue(s.Id, out var x)) change(x); return 0; });
    }

    // ---------- 모드 안내 ----------
    // 따옴표로 시작하는 명령은 PowerShell에서 문법 오류가 나므로, 공백이 있을 때만 감싼다.
    string Exe => Win32.Plain(hookExe).Replace('\\', '/') is var e && e.Contains(' ') ? "\"" + e + "\"" : e;

    const string NightReport = "작업을 마칠 때는 마지막 답변에 끝낸 일, 확인한 증거(테스트 결과 등), 보류한 일을 질문 없이 짧게 적으세요.";

    // 창 제한은 게임 모드에만 있다. 말해 주지 않으면 AI가 프로젝트의 "포커스 빼앗지 않기" 메모나 습관대로 백그라운드만 쓴다.
    const string WindowsOk = "창을 띄우거나 앞으로 가져와 작업해도 됩니다. 창 전환이나 포커스를 피하라는 프로젝트 규칙과 메모는 게임 모드에서만 지키세요. " +
        "화면, 움직임, 속도, 조작감은 실제 창을 띄워 확인하세요. 최소화한 창과 --disable-gpu 헤드리스는 크게 느려져 판단 근거가 되지 않습니다. 반복 시험이나 그림 저장은 GPU를 쓰는 헤드리스로 해도 됩니다.";

    /// <summary>
    /// 앱이 프로젝트 안처럼 다루는 곳(Workspace.IsInside)과, 목록에 없는 일은 미루지 말라는 말.
    /// 알려 주지 않으면 AI가 "프로젝트 밖"이라며 임시 파일 삭제와 메모리 갱신까지 시도도 하지 않고 보류한다.
    /// </summary>
    static string NightInside(string agent) =>
        (agent == "claude" ? "임시 폴더와 Claude의 메모리, 계획 파일(~/.claude/projects, ~/.claude/plans)은" : "임시 폴더는") +
        " 프로젝트 안과 같아서 그 안의 파일은 평소처럼 만들고 고치고 지워도 됩니다. 지울 경로는 명령에 직접 적어야 앱이 확인할 수 있습니다. " +
        "위에 해당하지 않는 일은 스스로 보류하지 말고 진행하고, 앱이 막으면 그때 보류하세요. ";

    /// <summary>야간에 이 AI가 해도 되는 일과 하면 안 되는 일.</summary>
    string NightLimits(string agent)
    {
        var ok = state.ScopeOf(agent).Allowed.ToList();
        if (ok.Count == 0) return "프로젝트 밖 삭제, push, 배포, 결제, 외부 전송처럼 되돌릴 수 없는 일은 하지 말고 보류한 뒤 나머지를 계속하세요. 보류된 일을 우회하지 마세요. " + NightInside(agent);
        var no = NightScope.Kinds.Except(ok).Where(k => k.Id != "unknown").Select(k => k.Name).Prepend(NightScope.Always);
        return $"사용자가 이 AI에게 야간에도 허용한 일: {string.Join(" / ", ok.Select(k => k.Name))}. 맡은 작업에 필요할 때만 하고, 했으면 마지막 답변에 적으세요. " +
            $"다음 일은 하지 말고 보류한 뒤 나머지를 계속하세요: {string.Join(" / ", no)}. 보류된 일을 우회하지 마세요. " + NightInside(agent);
    }

    public string ModeText(string agent = "") => mode switch
    {
        Modes.Game => $"[AI Mode Switcher] 지금은 게임 모드입니다({state.Game}, {(state.Tier == Tiers.Heavy ? "고사양" : "가벼운")} 게임). 사용자가 같은 PC에서 게임 중입니다. " +
            "1) 창을 띄우거나 화면을 조작하지 말고 헤드리스나 배치 모드를 쓰세요. " +
            (state.Tier == Tiers.Heavy
                ? "2) 서브 에이전트, 빌드, 렌더링, 로컬 모델 실행은 미루고 코드 작성처럼 가벼운 일을 먼저 하세요. "
                : $"2) 서브 에이전트는 최대 {rules.Limits.MaxSubagents}개까지만 쓰세요. ") +
            "3) 이 세션이 실행했고 더는 쓰지 않는 개발 서버나 백그라운드 작업은 종료하고, 올려 둔 로컬 모델은 내리세요. 차단된 명령을 다른 방법으로 우회하지 마세요.",
        Modes.Night => "[AI Mode Switcher] 지금은 야간 모드이고 사용자는 자고 있습니다. 질문하지 말고 추천안으로 진행하세요. " +
            $"중요한 선택을 할 때마다 다음 명령으로 기록하세요: {Exe} note \"질문 | 선택 | 이유 | 되돌리는 방법\" " +
            NightLimits(agent) + NightReport + " 사용자는 아침에 그 답변만 읽습니다. " + WindowsOk,
        _ => "[AI Mode Switcher] 지금은 일반 모드입니다. 앞서 받은 다른 모드의 제한은 해제되었으니 평소대로 작업하고, 필요한 확인은 사용자에게 하세요. " + WindowsOk,
    };

    JsonObject Announce(HookInput h, SessionInfo s)
    {
        if (h.Agent == "antigravity" && h.Event != "PreInvocation") return None;   // 안내를 넣을 수 있는 시점이 따로 있다
        var parts = new List<string>();
        // 압축이나 재개 뒤에는 앞선 안내가 사라졌거나 지난 모드의 안내만 남았을 수 있다. 안티그래비티는 시작 신호가 없어 첫 호출을 시작으로 본다
        var fresh = h.Event == "SessionStart" || (h.Agent == "antigravity" && s.ToldEpoch == 0);
        // 서브 에이전트에게 알린 것은 본 세션에 알린 것이 아니다. 처음 보는 서브 에이전트는 본 세션이 아는 만큼 안다고 본다
        var told = h.Sub == "" ? s.ToldEpoch : s.SubTold.GetValueOrDefault(h.Sub, s.ToldEpoch);
        if (told != state.Epoch || fresh)
        {
            if (mode != Modes.Normal || told != 0 || fresh || state.Guarding(now)) parts.Add(ModeText(h.Agent) + (state.Guarding(now) ? "\n" + GuardText : ""));
            if (h.Sub == "") SaveSession(s, x => x.ToldEpoch = state.Epoch);
        }
        if (h.Sub != "" && s.SubTold.GetValueOrDefault(h.Sub, -1) != state.Epoch) SaveSession(s, x =>
        {
            x.SubTold[h.Sub] = state.Epoch;
            if (x.SubTold.Count > 50) x.SubTold.Remove(x.SubTold.MinBy(t => t.Value).Key);    // 끝 신호를 보내지 않고 사라진 것이 쌓이지 않게 한다
        });
        if (mode == Modes.Game)
        {
            var asks = store.Read<AskList>("asks.json").Items.Where(a => a.Session == s.Id && a.Answer == "" && !s.AskedPids.Contains(a.Pid)).ToList();
            if (asks.Count > 0)
            {
                parts.Add("[AI Mode Switcher] 게임에 자원이 필요합니다. 이 세션이 실행한 다음 프로세스를 아직 쓰나요? " +
                    string.Join(", ", asks.Select(a => $"{a.Name}(PID {a.Pid})")) +
                    $". 필요 없으면 {Exe} release PID, 필요하면 {Exe} keep PID 를 실행하세요. 답이 없으면 게임이 끝날 때까지 일시정지됩니다.");
                SaveSession(s, x => x.AskedPids = x.AskedPids.Union(asks.Select(a => a.Pid)).ToList());
            }
        }
        if (parts.Count == 0) return None;
        var text = string.Join("\n", parts);
        return h.Agent == "antigravity"
            ? new JsonObject { ["injectSteps"] = new JsonArray(new JsonObject { ["systemMessage"] = new JsonObject { ["systemMessage"] = text } }) }
            : new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = h.Event, ["additionalContext"] = text } };
    }

    // ---------- 게임 ----------
    static JsonObject Deny(HookInput h, string reason) => h.Agent == "antigravity"
        ? new JsonObject { ["decision"] = "deny", ["reason"] = reason }
        : new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "deny", ["permissionDecisionReason"] = reason } };

    public ToolRule[] Match(HookInput h) => rules.Tools.Where(t => h.IsShell ? Rx.Hit(t.Shell, h.Command) : Rx.Hit(t.Tool, h.Tool)).ToArray();

    JsonObject GamePreTool(HookInput h, SessionInfo s)
    {
        var heavy = state.Tier == Tiers.Heavy;
        var hits = Match(h);

        // 1) 창이 뜨는 명령: 창 없는 형태가 있으면 알려주고, 없으면 미룬다
        foreach (var t in hits)
        {
            if (Headlessly(t, h.Command) is { } alt)
                return Deny(h, $"게임 모드라 창을 띄울 수 없습니다. 창 없는 형태로 다시 실행하세요: {alt}");
            var shows = t.Class == "window" || (h.IsShell && t.Headless?.Missing is { } miss && !Rx.Hit(miss, h.Command));
            if (shows) return Defer(h, s, $"{t.Name} 작업은 게임 화면을 가릴 수 있어 게임이 끝날 때까지 미룹니다. {t.Note}".Trim());
        }

        // 2) 자원을 많이 쓰는 명령
        foreach (var t in hits)
        {
            switch (t.Class)
            {
                case "gpu" when heavy:
                    return Defer(h, s, $"고사양 게임 중이라 {t.Name} 작업을 게임이 끝날 때까지 미룹니다.");
                case "gpu" when state.FreeVramMb < rules.Limits.GpuTaskFreeVramMb:
                    return Defer(h, s, $"남은 VRAM이 {state.FreeVramMb}MB라 {t.Name} 작업을 지금 시작할 수 없습니다.");
                case "build" when heavy && (state.CpuPercent > rules.Limits.BuildMaxCpuPercent || state.FreeRamMb < rules.Limits.BuildFreeRamMb):
                    return Defer(h, s, $"게임이 CPU나 RAM을 많이 쓰고 있어 {t.Name} 작업을 미룹니다.");
                case "spawn" when heavy:
                    return Deny(h, "고사양 게임 중이라 서브 에이전트를 새로 만들지 않습니다. 이 세션에서 직접 이어서 작업하세요.");
                case "spawn" when h.Tool == "Workflow":
                    return Deny(h, "게임 모드에서는 여러 에이전트를 한꺼번에 쓰는 워크플로를 실행하지 않습니다. 직접 작업하거나 서브 에이전트를 조금만 쓰세요.");
                case "spawn" when !TakeSlot("spawn", s.Id, rules.Limits.MaxSubagents, TimeSpan.FromMinutes(30)):
                    return Deny(h, $"게임 모드에서는 서브 에이전트를 동시에 {rules.Limits.MaxSubagents}개까지만 씁니다. 직접 작업하거나 앞선 에이전트가 끝난 뒤 다시 시도하세요.");
            }
        }
        return None;
    }

    /// <summary>
    /// 명령을 직접 바꿔 실행하지 않고 대체 명령만 제안한다.
    /// 훅이 바꾸려면 실행 승인까지 함께 내줘야 해서, 사용자의 권한 설정을 건너뛰게 되기 때문이다.
    /// </summary>
    public static string? Headlessly(ToolRule t, string cmd)
    {
        if (t.Headless is not { } x || cmd == "") return null;
        if (x.Require != null && !Rx.Hit(x.Require, cmd)) return null;
        if (x.Missing != null && Rx.Hit(x.Missing, cmd)) return null;
        var r = cmd;
        if (x.Remove != null) r = Rx.Get(x.Remove).Replace(r, "");
        if (x.After != null && x.Insert != null)
        {
            var m = Rx.Get(x.After).Match(r);
            if (m.Success) r = r.Insert(m.Index + m.Length, x.Insert);
        }
        return r == cmd ? null : r;
    }

    bool TakeSlot(string kind, string session, int max, TimeSpan life) => store.Update<SlotList, bool>("slots.json", l =>
    {
        l.Items.RemoveAll(x => now - x.At > life);
        if (l.Items.Count(x => x.Kind == kind) >= max) return false;
        l.Items.Add(new Slot { Kind = kind, Session = session, At = now });
        return true;
    });

    void ReleaseSlot(string kind, string session)
    {
        if (!store.Read<SlotList>("slots.json").Items.Any(x => x.Kind == kind && x.Session == session)) return;
        store.Update<SlotList, int>("slots.json", l =>
        {
            var i = l.Items.FindIndex(x => x.Kind == kind && x.Session == session);
            if (i >= 0) l.Items.RemoveAt(i);
            return 0;
        });
    }

    JsonObject Defer(HookInput h, SessionInfo s, string why)
    {
        AddPending(h, s, "deferred", why);
        return Deny(h, why + " 우회하지 말고 다른 작업을 먼저 하세요. 남은 일이 없으면 무엇을 기다리는지 적고 마치세요. 게임이 끝나면 사용자가 이어서 진행시킬 수 있습니다.");
    }

    // ---------- 보류 목록 ----------
    public static string What(HookInput h)
    {
        var w = h.Command != "" ? h.Command : h.Files.Count > 0 ? h.Tool + " " + string.Join(", ", h.Files) : h.Tool + " " + h.Args.ToJsonString(Store.Json);
        w = Mask(w);
        return w.Length > 600 ? w[..600] + "…" : w;
    }

    /// <summary>기록 파일에 비밀값이 남지 않게 가린다.</summary>
    static string Mask(string w)
    {
        w = Regex.Replace(w, @"(?i)((?:token|secret|password|passwd|api[_-]?key|authorization)[""']?\s*[:=]\s*[""']?(?:bearer\s+)?)[^\s""'&]+", "$1***");
        return Regex.Replace(w, @"\b(?:sk-|ghp_|github_pat_|xox[bp]-|AKIA)[\w-]{8,}", "***");
    }

    void AddPending(HookInput h, SessionInfo s, string kind, string why)
    {
        var what = What(h);
        var note = Mask(h.Note);
        var added = store.Update<PendingList, bool>("pending.json", l =>
        {
            l.Items.RemoveAll(x => (x.Status != "open" || x.Kind == "held") && now - x.At > TimeSpan.FromDays(7));
            if (l.Items.FirstOrDefault(x => x.Status == "open" && x.Session == s.Id && x.What == what) is { } old) { old.At = now; return false; }
            l.Items.Add(new Pending { At = now, Kind = kind, Agent = h.Agent, Session = s.Id, Project = s.Project, Cwd = s.Cwd, Terminal = s.Terminal, Note = note.Length > 200 ? note[..200] + "…" : note, What = what, Why = why });
            return true;
        });
        if (added) store.Log(new LogEntry { At = now, Kind = kind, Agent = h.Agent, Session = s.Id, Project = s.Project, Title = what, Reason = why });
    }

    // ---------- 야간 ----------
    /// <summary>보류할 이유와 걸린 부분. 보류하지 않으면 Why가 null이고, 허용 범위 덕분에 통과한 일은 Allowed에 있다.</summary>
    public (string? Why, string Part, List<string> Allowed) Judge(HookInput h)
    {
        var scope = state.ScopeOf(h.Agent);
        var ok = new List<string>();
        bool Stop(string kind) { if (!scope.Allows(kind)) return true; ok.Add(NightScope.Kinds.First(k => k.Id == kind).Name); return false; }
        if (h.IsShell)
        {
            // Claude Code만 셸의 종류를 도구 이름으로 알려 준다
            var c = Commands.Read(h.Command, h.Cwd, h.Tool.Equals("PowerShell", StringComparison.OrdinalIgnoreCase) ? true : h.Agent == "claude" ? false : null);
            foreach (var line in c.Lines)
                foreach (var r in rules.Holds)
                    if (Rx.Hit(r.Shell, line) && !Rx.Hit(r.Safe, line) && Stop(r.Kind)) return (r.Why, line, ok);
            if (c.Deletes.Count > 0) return (c.Deletes[0].Why, c.Deletes[0].Line, ok);
            return c.Writes.FirstOrDefault(w => Protected(w, "")) is { } own ? (OwnFile, own, ok) : (null, "", ok);
        }
        foreach (var r in rules.Holds) if (Rx.Hit(r.Tool, h.Tool) && Stop(r.Kind)) return (r.Why, "", ok);
        if (!h.IsWriter) return (null, "", ok);
        if (h.Files.FirstOrDefault(f => Protected(f, h.Cwd)) is { } mine) return (OwnFile, mine, ok);
        return h.Files.FirstOrDefault(f => !Workspace.IsInside(f, h.Cwd)) is { } far && Stop("outside") ? ("프로젝트 밖의 파일을 바꾸는 작업입니다.", far, ok) : (null, "", ok);
    }

    const string OwnFile = "야간에 허용할 일을 정하는 파일을 바꾸는 작업입니다.";
    bool Protected(string path, string at)
    {
        try { path = Workspace.Normalize(path, at); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return false; }
        return path.Equals(store.PathOf("state.json"), StringComparison.OrdinalIgnoreCase) || path.Equals(Path.Combine(store.Home, "rules", "default-rules.json"), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>보류 목록에 남기고, AI에게 알릴 말을 돌려준다. 어디가 걸렸는지 알려 주어야 AI가 그 부분만 빼고 계속할 수 있다.</summary>
    string Hold(HookInput h, SessionInfo s, string why, string part)
    {
        part = Mask(part.Replace('·', ' '));
        if (part.Length > 160) part = part[..160] + "…";
        if (part != "") why += $" 걸린 부분: {part}";
        AddPending(h, s, "held", why);
        return $"야간 모드에서 보류했습니다: {why}\n";
    }

    void LogAllowed(HookInput h, SessionInfo s, List<string> allowed)
    {
        if (allowed.Count > 0) store.Log(new LogEntry { At = now, Kind = "allowed", Agent = h.Agent, Session = s.Id, Project = s.Project, Title = What(h), Reason = "야간에 허용한 일: " + string.Join(", ", allowed.Distinct()) });
    }

    JsonObject NightPreTool(HookInput h, SessionInfo s)
    {
        if (Match(h).Any(t => t.Class == "question")) return Answer(h, s);
        var (why, part, allowed) = Judge(h);
        if (why == null) { LogAllowed(h, s, allowed); return None; }
        return Deny(h, Hold(h, s, why, part) + "우회하지 말고 이 일에 의존하지 않는 작업을 계속하고, 마지막 답변에 보류한 일로 적으세요.");
    }

    static readonly Regex SafeTools = new("^(?:ExitPlanMode|EnterPlanMode|Read|Glob|Grep|LS|WebSearch|WebFetch|Skill|Agent|Task\\w*|NotebookRead|spawn_agent|ToolSearch)$");

    JsonObject Permission(HookInput h, SessionInfo s)
    {
        static JsonObject D(JsonObject d) => new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = d } };
        var known = h.IsShell || h.IsWriter || SafeTools.IsMatch(h.Tool);
        var (why, part, allowed) = Judge(h);
        if (why == null && !known && allowed.Count == 0 && !state.ScopeOf(h.Agent).Allows("unknown")) why = "안전한지 미리 알 수 없는 도구입니다.";
        if (why != null)
        {
            return D(new JsonObject { ["behavior"] = "deny", ["message"] = Hold(h, s, why, part) + "다른 작업을 계속하고, 마지막 답변에 보류한 일로 적으세요." });
        }
        if (h.Tool == "ExitPlanMode")
        {
            store.Log(new LogEntry
            {
                At = now, Kind = "decision", Agent = h.Agent, Session = s.Id, Project = s.Project,
                Title = "작성한 계획대로 진행할까요?", Choice = "계획 승인",
                Reason = "야간 모드에서는 AI가 추천한 계획으로 진행합니다.", Undo = "Git에서 변경 내용을 되돌립니다.",
            });
            return D(new JsonObject { ["behavior"] = "allow", ["updatedInput"] = h.Args.DeepClone() });
        }
        return D(new JsonObject { ["behavior"] = "allow" });
    }

    static readonly Regex Recommended = new(@"recommended|추천|권장", RegexOptions.IgnoreCase);

    JsonObject Answer(HookInput h, SessionInfo s)
    {
        static string T(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var x) ? x : "";
        static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var x) && x;
        var qs = h.Args["questions"] as JsonArray ?? (h.Args["question"] != null ? new JsonArray(h.Args.DeepClone()) : []);
        var lines = new List<string>();
        foreach (var q in qs.OfType<JsonObject>())
        {
            var title = T(q["question"]);
            var opts = (q["options"] as JsonArray ?? [])
                .Select(o => o is JsonObject x ? (Label: T(x["label"]) is { Length: > 0 } l ? l : T(x["text"]), Desc: T(x["description"])) : (Label: T(o), Desc: ""))
                .Where(x => x.Label != "").ToList();
            var multi = B(q["multiSelect"]) || B(q["is_multi_select"]);
            var rec = opts.Where(o => Recommended.IsMatch(o.Label)).ToList();
            if (rec.Count == 0) rec = opts.Where(o => Recommended.IsMatch(o.Desc)).ToList();
            var marked = rec.Count > 0;
            if (!marked) rec = opts.Take(1).ToList();
            if (!multi) rec = rec.Take(1).ToList();
            var choice = rec.Count == 0 ? "AI가 가장 좋다고 판단한 안" : string.Join(", ", rec.Select(o => o.Label));
            var desc = string.Join(" ", rec.Select(o => o.Desc).Where(x => x != ""));
            lines.Add($"- {title} → {choice}");
            store.Log(new LogEntry
            {
                At = now, Kind = "decision", Agent = h.Agent, Session = s.Id, Project = s.Project, Title = title, Choice = choice,
                Reason = ((marked ? "AI가 추천으로 표시한 안입니다. " : "추천 표시가 없어 첫 번째 안을 골랐습니다. ") + desc).Trim(),
            });
        }
        if (lines.Count == 0) lines.Add("- 가장 좋다고 판단한 추천안으로 진행하세요.");
        return Deny(h, "야간 모드라 사용자 대신 추천안을 선택했습니다. 다시 묻지 말고 이 답으로 진행하세요.\n" + string.Join("\n", lines) +
            $"\n선택한 이유와 되돌리는 방법을 다음 명령으로 기록하세요: {Exe} note \"질문 | 선택 | 이유 | 되돌리는 방법\"\n되돌릴 수 없는 선택이면 실행하지 말고 보류하세요.");
    }

    static readonly Regex Asking = new(
        @"(?:까요|나요|가요|습니까|을지요|괜찮을지)\s*[?？]|[?？][\s*_`)]*$|(?:알려|확인해|선택해|결정해|승인해|골라|정해|말씀해)\s*주(?:세요|시면|십시오)|should I\b|would you like|do you want|let me know|which (?:one|option)|please (?:confirm|choose|approve)|shall I\b",
        RegexOptions.IgnoreCase);

    public static bool LooksLikeQuestion(string text)
    {
        text = Regex.Replace(text, "```.*?```", "", RegexOptions.Singleline).Trim();
        return text != "" && Asking.IsMatch(text.Length > 700 ? text[^700..] : text);
    }

    JsonObject Stop(HookInput h, SessionInfo s)
    {
        if (mode != Modes.Night || h.FromSubagent || s.NightContinues >= rules.Limits.NightContinues || !LooksLikeQuestion(h.LastMessage)) return None;
        SaveSession(s, x => { x.NightContinues++; x.State = "working"; });
        var m = Regex.Replace(h.LastMessage.Trim(), @"\s+", " ");
        store.Log(new LogEntry
        {
            At = now, Kind = "continue", Agent = h.Agent, Session = s.Id, Project = s.Project,
            Title = m.Length > 240 ? "…" + m[^240..] : m, Choice = "추천안으로 계속 진행",
            Reason = "질문으로 멈춰서 야간 모드가 이어가게 했습니다. 자세한 이유는 AI가 남긴 기록을 확인하세요.",
        });
        var reason = "야간 모드입니다. 사용자는 답할 수 없으니 방금 한 질문은 본인의 추천안으로 정하고 계속 진행하세요. " +
            $"먼저 {Exe} note \"질문 | 선택 | 이유 | 되돌리는 방법\" 으로 기록하세요. 되돌릴 수 없는 일은 보류하세요. " + NightReport;
        return new JsonObject { ["decision"] = h.Agent == "antigravity" ? "continue" : "block", ["reason"] = reason };
    }
}
