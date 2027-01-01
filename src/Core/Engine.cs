using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

public enum TaskAction { None, EndSession, ResumeProcess, ContinueDeferred, DropDeferred, RunNow }
public sealed record TaskRow(string Title, string Status, string Button, TaskAction Action, string Key, bool Confirm = false)
{
    /// <summary>미룬 작업에서만 쓴다. 담당 세션의 제목과 미룬 일 목록(최근 것부터).</summary>
    public string Session { get; init; } = "";
    public IReadOnlyList<TaskNote> Notes { get; init; } = [];
}
/// <summary>미룬 일 하나. What은 하려던 일, Command는 막힌 명령 원문.</summary>
public sealed record TaskNote(DateTimeOffset At, string What, string Why, string Command);
/// <summary>AI 세션 한 줄. State: working | idle | limit(사용 한도로 멈춤) | new(다시 열거나 연결해야 함) | wait(첫 입력 전) | app(데스크톱 앱)</summary>
public sealed record AgentRow(string Agent, string Name, int Pid, string Title, string Model, string Effort, string Project, string Ram, string State, string StateText, string Help, bool CanEnd)
{
    /// <summary>사용자가 연 것이 아니라 Orca의 자동 실행이 연 세션</summary>
    public bool Auto { get; init; }
}
public sealed record Meter(double Ai, double Other);
public sealed record View(AppState State, Meter Cpu, Meter Ram, Meter Vram, IReadOnlyList<AgentRow> Agents, IReadOnlyList<TaskRow> Tasks, int Held, int Deferred, int DecisionsTonight)
{
    /// <summary>컴퓨터를 끌 시각. 아직 시간을 재지 않으면 null이고, 그 이유는 OffWait에 있다.</summary>
    public DateTimeOffset? OffAt { get; init; }
    public string OffWait { get; init; } = "";
    /// <summary>CPU가 쓰는 전력(W). 읽을 수 없으면 0.</summary>
    public double Watts { get; init; }
}

/// <summary>2초마다 PC 상태를 보고 모드에 맞게 AI 쪽 프로세스만 조절한다. 게임 프로세스는 읽기만 한다.</summary>
public sealed partial class Engine : IDisposable
{
    readonly Store store;
    readonly ProcessControl control;
    readonly Func<Dictionary<int, long>> vramByPid;
    readonly object gate = new();
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(3) };
    GameCatalog games = GameCatalog.Load();
    DateTime gamesAt = DateTime.Now;

    public RuleSet Rules { get; private set; }
    public AppState State { get; }
    /// <summary>AI를 마지막으로 연결한 시각. 연결하지 않았으면 null.</summary>
    public Func<string, DateTimeOffset?> ConnectedAt { get; init; } = _ => DateTimeOffset.MinValue;
    /// <summary>세션이 열려 있는 Orca 탭. 모르면 null.</summary>
    public Func<string?, OrcaTab?> TabOf { get; init; } = _ => null;
    readonly SessionMeta meta = new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public int SelfPid { get; init; } = Environment.ProcessId;
    /// <summary>컴퓨터를 실제로 끄는 일은 앱이 넣어 준다. 시험 중에 꺼지지 않게 기본은 아무것도 하지 않는다.</summary>
    public Action PowerOff { get; init; } = () => { };
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;
    readonly NightTimer night = new();
    double toolCores;                        // AI가 실행한 프로그램의 1분 평균 CPU(코어 수)

    sealed record Seen(long Start, string Path);
    sealed record Owned(long Start, int Agent, long AgentStart, string Session);
    readonly Dictionary<int, Seen> paths = [];
    readonly Dictionary<int, Owned> owned = [];
    readonly Dictionary<int, long> cpuTimes = [];
    readonly Dictionary<int, double> busy = [];   // AI가 실행한 프로그램이 지난 Tick부터 쓴 코어 수
    long cpuAt;
    Dictionary<int, Proc> snap = [];
    HashSet<int> agentPids = [];
    Dictionary<int, int> tree = [];          // AI 프로세스 → 그 프로세스를 띄운 에이전트
    Dictionary<int, long> vram = [];
    int gamePid; long gameStart; DateTime gameSince, gameGone = DateTime.MaxValue;
    long gamePeakVram, gamePeakRam;
    (int Pid, long Start) declined;          // 사용자가 직접 다른 모드를 고른 게임은 다시 자동 전환하지 않는다
    DateTime serviceQuietSince = DateTime.MaxValue; long serviceCpu;
    nint lastForeground;
    readonly HashSet<int> exempt = [];       // 사용자가 "계속"을 누른 프로세스는 이번 게임 동안 다시 멈추지 않는다

    public event Action<string>? Notice;

    public Engine(Store s, Func<Dictionary<int, long>> gpu)
    {
        store = s;
        vramByPid = gpu;
        Rules = RuleSet.Load(s);
        control = new ProcessControl(s);
        State = s.Read<AppState>("state.json");
        if (control.HadCaps)                  // 비정상 종료 직전에 코어 상한을 물려받고 기록되지 못한 프로그램까지 되돌린다
            foreach (var pid in Win32.Snapshot().Keys.Where(p => State.Limited && Win32.GetCores(p) == Win32.CoreMask(State.Cores))) Win32.SetCores(pid, Win32.AllCores);
        control.RestoreAll();                 // 지난번에 비정상 종료됐다면 여기서 되돌린다
        foreach (var id in control.StoppedServices.ToList()) StartService(id);
        s.Write("asks.json", new AskList());
        s.Write("slots.json", new SlotList());
        if (State.Mode != Modes.Normal) { if (State.Mode == Modes.Night) EndNight(); State.Mode = Modes.Normal; State.Epoch++; }
        ClearGame();
    }

    public void ReloadRules() { lock (gate) { Rules = RuleSet.Load(store); games = GameCatalog.Load(); gamesAt = DateTime.Now; } }

    // ---------- 모드 전환 ----------
    public void SetMode(string mode, bool byAuto = false)
    {
        lock (gate)
        {
            if (State.Mode == mode) return;
            if (State.Mode == Modes.Game)
            {
                LeaveGame();
                if (!byAuto && gamePid != 0) declined = (gamePid, gameStart);
            }
            if (State.Mode == Modes.Night) EndNight();
            State.Mode = mode;
            State.StartedByAuto = byAuto;
            State.Epoch++;
            if (mode == Modes.Game && State.Game == null)
            {
                if (gamePid != 0 && snap.ContainsKey(gamePid)) AdoptGame();   // 자동 감지를 껐거나 거절했던 게임
                else { State.Game = "직접 켬"; State.Tier = Tiers.Light; }
            }
            exempt.Clear();
            night.Restart();
            if (mode != Modes.Game) { State.Game = null; State.GameExe = null; }
            store.Log(new LogEntry { Kind = "mode", Title = mode switch { Modes.Game => "게임 모드", Modes.Night => "야간 모드", _ => "일반 모드" }, Reason = byAuto ? State.Game ?? "게임 종료" : "직접 전환" });
            SaveState();
        }
    }

    /// <summary>야간에 AI 하나가 할 수 있는 일을 정한다. allow는 직접 설정에서만 쓴다.</summary>
    public void SetNightScope(string agent, string level, IEnumerable<string>? allow = null)
    {
        lock (gate)
        {
            // 화면이 읽는 중일 수 있어 새로 만들어 바꾼다
            State.NightScopes = new(State.NightScopes) { [agent] = new() { Level = level, Allow = level == NightScope.Custom ? [.. allow ?? []] : [] } };
            if (State.Mode == Modes.Night) State.Epoch++;              // 달라진 범위를 일하는 AI에게 다시 알린다
            SaveState();
        }
    }

    /// <summary>하룻밤만 허용한 일은 야간 모드가 끝나면 다시 보류한다.</summary>
    void EndNight() => State.NightScopes = State.NightScopes.ToDictionary(x => x.Key, x => new NightScope { Level = x.Value.Level, Allow = [.. x.Value.Allow.Where(a => NightScope.Kinds.Any(k => k.Id == a && !k.Tonight))] });

    public void SetAuto(bool on) { lock (gate) { State.Auto = on; SaveState(); } }

    /// <summary>야간 자동 종료를 켜고 끄거나 시간을 바꾼다. 바꾸면 그때부터 다시 잰다.</summary>
    public void SetShutdown(bool on, int minutes)
    {
        lock (gate)
        {
            minutes = Math.Clamp(minutes, 1, 24 * 60);
            if (State.ShutdownWhenDone == on && State.ShutdownMinutes == minutes) return;
            State.ShutdownWhenDone = on;
            State.ShutdownMinutes = minutes;
            night.Restart();
            SaveState();
        }
    }

    /// <summary>게임 판정을 바로잡고 그 게임의 설정으로 기억한다.</summary>
    public void SetTier(string tier)
    {
        lock (gate)
        {
            if (State.GameExe is { } exe) SaveGameRule(Path.GetFileName(exe), tier);
            ChangeTier(tier);
            SaveState();
        }
    }

    /// <summary>지금 게임으로 본 프로그램을 앞으로 게임으로 보지 않고, 일반 모드로 돌아간다.</summary>
    public void NotGame()
    {
        lock (gate)
        {
            if (State.GameExe is not { } exe) return;
            SaveGameRule(Path.GetFileName(exe), "ignore");
            ClearGame();                      // 이 프로그램이 켜져 있어도 다른 게임은 계속 찾는다
            SetMode(Modes.Normal);
        }
    }

    /// <param name="kind">light | heavy | ignore. 비어 있으면 정한 것을 지우고 자동 판단에 맡긴다.</param>
    public void SaveGameRule(string exe, string kind)
    {
        lock (gate)
        {
            store.Update<RuleSet, int>("user-rules.json", r =>
            {
                foreach (var l in new[] { r.Games.Light, r.Games.Heavy, r.Games.Ignore }) l.RemoveAll(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase));
                (kind switch { Tiers.Light => r.Games.Light, Tiers.Heavy => r.Games.Heavy, "ignore" => r.Games.Ignore, _ => null })?.Add(exe);
                return 0;
            });
            Rules = RuleSet.Load(store);
        }
    }

    void ChangeTier(string tier)
    {
        if (State.Tier == tier) return;
        State.Tier = tier;
        State.Epoch++;
        if (tier == Tiers.Light) { ResumeEverything(); RestartServices(); }
    }

    void ResumeEverything()
    {
        foreach (var a in control.Suspended.ToList()) control.Resume(a.Pid);
        store.Write("asks.json", new AskList());
        control.Save();
    }

    void LeaveGame()
    {
        var n = LiftCap();                    // 코어 상한도 풀리지만, 과부하 방지를 켜 두었으면 다음 Tick에서 다시 건다
        RestartServices();
        store.Write("asks.json", new AskList());
        store.Write("slots.json", new SlotList());
        if (n > 0) Notice?.Invoke($"멈춰 둔 작업 {n}개를 다시 시작했습니다.");
    }

    void ClearGame() { gamePid = 0; State.Game = null; State.GameExe = null; gamePeakVram = gamePeakRam = 0; gameGone = DateTime.MaxValue; }

    void SaveState() { State.Heartbeat = DateTimeOffset.Now; store.Write("state.json", State); }

    // ---------- 2초마다 ----------
    public View Tick()
    {
        lock (gate)
        {
            if (Guarding && snap.Count > 0) CapNow(Catch()); else snap = Win32.Snapshot();
            foreach (var p in paths.Keys.Where(p => !snap.ContainsKey(p)).ToList()) paths.Remove(p);
            vram = vramByPid();
            var sessions = store.Read<SessionList>("sessions.json").Items.Values.ToList();
            var live = sessions.Where(Alive).ToList();
            BuildTree(live);
            var (cpu, ram, gpu) = Measure();
            DetectGame(sessions);
            if (State.Mode == Modes.Game) ApplyGame(sessions);
            ApplyGuard();
            control.Forget(snap);
            SaveState();
            return MakeView(live, cpu, ram, gpu);
        }
    }

    /// <summary>
    /// 기록할 때의 AI가 지금도 켜져 있는가. Windows는 끝난 프로그램의 PID를 다른 프로그램에 다시 쓰므로,
    /// PID만 보면 며칠 전에 끝난 세션이 엉뚱한 프로그램에 붙는다.
    /// </summary>
    bool Alive(SessionInfo s) => snap.TryGetValue(s.AgentPid, out var p) && IsAgent(p, out var rule) && rule.Id == s.Agent
        && (Win32.Times(p.Pid).Start is 0 || Started(p.Pid) <= s.LastSeen);

    string PathFor(int pid)
    {
        var start = Win32.Times(pid).Start;
        if (paths.TryGetValue(pid, out var s) && s.Start == start) return s.Path;
        var p = Win32.PathOf(pid);
        paths[pid] = new Seen(start, p);
        return p;
    }

    bool IsAgent(Proc p, out AgentRule rule)
    {
        foreach (var a in Rules.Agents)
            if (a.Processes.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || (a.PathContains.Count > 0 && a.PathContains.Any(x => PathFor(p.Pid).Contains(x, StringComparison.OrdinalIgnoreCase)))) { rule = a; return true; }
        rule = null!;
        return false;
    }

    void BuildTree(List<SessionInfo> sessions)
    {
        tree = [];
        var agents = agentPids = snap.Values.Where(p => IsAgent(p, out _)).Select(p => p.Pid).ToHashSet();
        foreach (var p in snap.Values)
        {
            int cur = p.Pid, top = 0;
            for (var i = 0; i < 24 && snap.TryGetValue(cur, out var q); i++)
            {
                if (q.Pid == SelfPid) { top = 0; break; }   // 이 앱과 자식은 대상이 아니다
                if (agents.Contains(q.Pid)) top = q.Pid;
                if (q.Parent == cur) break;
                cur = q.Parent;
            }
            if (top != 0) tree[p.Pid] = top;
        }
        var byPid = sessions.Where(s => s.AgentPid != 0).GroupBy(s => s.AgentPid).ToDictionary(g => g.Key, g => g.MaxBy(s => s.LastSeen)!.Id);
        foreach (var (pid, top) in tree)
        {
            if (agents.Contains(pid)) continue;
            var start = Win32.Times(pid).Start;
            if (start == 0 || Win32.Times(top).Start > start) continue;   // 부모보다 먼저 시작했으면 PID가 재사용된 것
            if (!owned.TryGetValue(pid, out var o) || o.Start != start || o.Session == "")
                owned[pid] = new Owned(start, top, Win32.Times(top).Start, SessionOf(pid, byPid));
        }
        foreach (var pid in owned.Keys.Where(p => !snap.ContainsKey(p)).ToList()) owned.Remove(pid);
    }

    string SessionOf(int pid, Dictionary<int, string> byPid)
    {
        for (var i = 0; i < 24 && snap.TryGetValue(pid, out var p); i++, pid = p.Parent)
            if (byPid.TryGetValue(pid, out var s)) return s;
        return "";
    }

    (Meter, Meter, Meter) Measure()
    {
        var total = Win32.CpuPercent();
        var nowTicks = Stopwatch.GetTimestamp();
        double elapsed = cpuAt == 0 ? 0 : (nowTicks - cpuAt) * 1e7 / Stopwatch.Frequency, ai = 0, tools = 0;
        long ram = 0, aiVram = 0;
        busy.Clear();
        foreach (var pid in tree.Keys)
        {
            var t = Win32.Times(pid).Cpu;
            if (cpuTimes.TryGetValue(pid, out var old) && t > old && elapsed > 0) { ai += t - old; if (!agentPids.Contains(pid)) { tools += t - old; busy[pid] = (t - old) / elapsed; } }
            cpuTimes[pid] = t;
            ram += Win32.WorkingSet(pid);
            aiVram += vram.GetValueOrDefault(pid);
        }
        foreach (var pid in cpuTimes.Keys.Where(p => !tree.ContainsKey(p)).ToList()) cpuTimes.Remove(pid);
        cpuAt = nowTicks;
        if (elapsed > 0) toolCores += (tools / elapsed - toolCores) * (1 - Math.Exp(-elapsed / 6e8));
        var aiCpu = elapsed > 0 ? Math.Min(total, 100 * ai / elapsed / Win32.CoreCount) : 0;
        var (rt, rf) = Win32.Ram();
        var (vt, vf) = Win32.Vram();
        State.CpuPercent = State.CpuPercent * 0.6 + total * 0.4;
        State.FreeRamMb = (int)(rf >> 20);
        State.FreeVramMb = vt == 0 ? int.MaxValue : (int)(vf >> 20);
        static Meter M(double part, double used, double all) => all <= 0 ? new(0, 0) : new(Math.Min(part, used) * 100 / all, Math.Max(0, used - part) * 100 / all);
        return (new(aiCpu, total - aiCpu), M(ram, rt - rf, rt), M(aiVram, vt - vf, vt));
    }

    // ---------- 게임 감지 ----------
    void AdoptGame()
    {
        var exe = PathFor(gamePid);
        State.GameExe = exe;
        State.Game = GameCatalog.Title(exe);
        // 처음 보는 게임은 측정될 때까지 고사양으로 본다
        State.Tier = Rules.Games.Light.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase) ? Tiers.Light : Tiers.Heavy;
    }

    void DetectGame(List<SessionInfo> sessions)
    {
        if (DateTime.Now - gamesAt > TimeSpan.FromMinutes(3)) { games = GameCatalog.Load(); gamesAt = DateTime.Now; }
        if (gamePid != 0 && (!snap.ContainsKey(gamePid) || Win32.Times(gamePid).Start is var st && st != 0 && st != gameStart))
        {
            gamePid = 0;
            gameGone = DateTime.Now;
        }
        if (gamePid == 0 && State.Mode != Modes.Night)
        {
            var projects = sessions.Select(s => s.Cwd.Replace('/', '\\')).Where(d => d != "").Distinct().ToList();
            var found = snap.Values.Where(p => !tree.ContainsKey(p.Pid) && !owned.ContainsKey(p.Pid) && p.Pid != SelfPid && games.IsGame(PathFor(p.Pid), Rules.Games, projects)).ToList();
            if (found.Count > 0)
            {
                var shown = Win32.PidsWithWindows();
                var g = found.Where(p => shown.Contains(p.Pid)).OrderByDescending(p => vram.GetValueOrDefault(p.Pid)).FirstOrDefault();
                if (g.Pid != 0)
                {
                    gamePid = g.Pid; gameStart = Win32.Times(g.Pid).Start; gameSince = DateTime.Now; gameGone = DateTime.MaxValue;
                    gamePeakVram = gamePeakRam = 0;
                    if (State.Mode == Modes.Game || (State.Auto && declined != (gamePid, gameStart)))
                    {
                        AdoptGame();
                        State.Epoch++;
                        SetMode(Modes.Game, true);
                    }
                }
            }
        }
        if (State.Mode != Modes.Game) return;

        if (gamePid != 0)
        {
            gamePeakVram = Math.Max(gamePeakVram, vram.GetValueOrDefault(gamePid) >> 20);
            gamePeakRam = Math.Max(gamePeakRam, Win32.WorkingSet(gamePid) >> 20);
            var name = snap[gamePid].Name;
            var fixedTier = Rules.Games.Light.Concat(Rules.Games.Heavy).Contains(name, StringComparer.OrdinalIgnoreCase);
            if (!fixedTier && DateTime.Now - gameSince > TimeSpan.FromSeconds(Rules.Limits.MeasureSeconds))
                ChangeTier(gamePeakVram >= Rules.Limits.HeavyVramMb || gamePeakRam >= Rules.Limits.HeavyRamMb ? Tiers.Heavy : Tiers.Light);
        }
        else if (State.StartedByAuto && DateTime.Now - gameGone > TimeSpan.FromSeconds(Rules.Limits.GameExitSeconds) && gameGone != DateTime.MaxValue)
        {
            SetMode(Modes.Normal, true);
            ClearGame();
        }
    }

    // ---------- 게임 모드에서 AI 조절 ----------
    static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "cmd.exe", "powershell.exe", "pwsh.exe", "bash.exe", "sh.exe", "conhost.exe", "ams-hook.exe", "orca-agent-hook.exe", "git.exe" };
    static readonly HashSet<string> Disposable = new(StringComparer.OrdinalIgnoreCase) { "node.exe", "python.exe", "pythonw.exe", "bun.exe", "deno.exe", "uv.exe", "uvx.exe", "cargo.exe", "ffmpeg.exe", "blender.exe", "Unity.exe", "esbuild.exe", "chrome-headless-shell.exe", "ollama.exe", "llama-server.exe" };

    HashSet<int> ServicePids()
    {
        var set = new HashSet<int>();
        foreach (var s in Rules.Services)
            if (s.PidFile != "" && File.Exists(s.PidFile) && int.TryParse(File.ReadAllText(s.PidFile).Trim(), out var pid) && snap.ContainsKey(pid))
                set.UnionWith(Descendants(pid));
        return set;
    }

    HashSet<int> Descendants(int root)
    {
        var set = new HashSet<int> { root };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var p in snap.Values) if (set.Contains(p.Parent) && set.Add(p.Pid)) grew = true;
        }
        return set;
    }

    void ApplyGame(List<SessionInfo> sessions)
    {
        var heavy = State.Tier == Tiers.Heavy;
        var changed = false;
        foreach (var pid in tree.Keys.OrderBy(x => Win32.Times(x).Start))     // 부모부터
        {
            if (!snap.TryGetValue(pid, out var p)) continue;
            var agent = IsAgent(p, out _);
            changed |= control.Lower(pid, p.Name, !agent && heavy ? Win32.Idle : Win32.BelowNormal, !agent, p.Parent, tree[pid]);
        }
        var services = ServicePids();
        EndOrphans(services);
        if (heavy) { FreeHeavy(sessions, services); QuietServices(services); }
        if (changed) control.Save();
    }

    /// <summary>에이전트는 이미 끝났는데 남아 있는 개발 도구 프로세스를 종료한다. 창이 있는 프로그램은 건드리지 않는다.</summary>
    int EndOrphans(HashSet<int> services)
    {
        var shown = Win32.PidsWithWindows();
        var n = 0;
        foreach (var (pid, o) in owned.ToList())
        {
            if (!snap.TryGetValue(pid, out var p) || Win32.Times(o.Agent).Start == o.AgentStart) continue;
            if (!Disposable.Contains(p.Name) || services.Contains(pid) || shown.Contains(pid) || tree.ContainsKey(pid)) continue;
            if (!Win32.Kill(pid, o.Start)) continue;
            n++;
            owned.Remove(pid);
            store.Log(new LogEntry { Kind = "process", Title = p.Name + " 종료", Reason = "이 프로세스를 실행한 AI 세션이 이미 끝났습니다.", Session = o.Session });
        }
        return n;
    }

    HashSet<string> HeavyNames() => Rules.Tools.Where(t => t.Class is "gpu" or "build").SelectMany(t => t.Processes).ToHashSet(StringComparer.OrdinalIgnoreCase);

    void FreeHeavy(List<SessionInfo> sessions, HashSet<int> services)
    {
        var names = HeavyNames();
        var asks = store.Read<AskList>("asks.json").Items;
        foreach (var pid in tree.Keys)
        {
            if (!snap.TryGetValue(pid, out var p) || !owned.TryGetValue(pid, out var o)) continue;
            if (services.Contains(pid) || Shells.Contains(p.Name) || IsAgent(p, out _) || exempt.Contains(pid) || control.IsSuspended(pid)) continue;
            if (!names.Contains(p.Name) && vram.GetValueOrDefault(pid) >> 20 < Rules.Limits.HeavyProcessVramMb) continue;
            var s = sessions.FirstOrDefault(x => x.Id == o.Session);
            var ask = asks.FirstOrDefault(a => a.Pid == pid);
            if (ask == null && s is { State: "working" })
            {
                store.Update<AskList, int>("asks.json", l => { l.Items.Add(new ProcessAsk { Pid = pid, Name = p.Name, Session = s.Id, At = DateTimeOffset.Now }); return 0; });
                continue;
            }
            if (ask?.Answer == "release")
            {
                if (Win32.Kill(pid, o.Start)) store.Log(new LogEntry { Kind = "process", Title = p.Name + " 종료", Reason = "담당 AI가 더는 필요 없다고 답했습니다.", Session = o.Session, Project = s?.Project ?? "" });
                continue;
            }
            if (ask is { Answer: "" } && DateTimeOffset.Now - ask.At < TimeSpan.FromSeconds(Rules.Limits.AnswerSeconds)) continue;
            foreach (var d in Descendants(pid)) if (snap.TryGetValue(d, out var q)) control.Suspend(d, q.Name);
            store.Log(new LogEntry { Kind = "process", Title = p.Name + " 일시정지", Reason = ask?.Answer == "keep" ? "담당 AI가 필요하다고 답해 게임이 끝날 때까지 멈춥니다." : "담당 AI의 답이 없어 게임이 끝날 때까지 멈춥니다.", Session = o.Session, Project = s?.Project ?? "" });
        }
    }

    // ---------- 로컬 모델 ----------
    void QuietServices(HashSet<int> services)
    {
        if (Rules.Tools.Any(t => t.Id == "ollama") && snap.Values.Any(p => p.Name.Equals("ollama.exe", StringComparison.OrdinalIgnoreCase))) _ = UnloadOllama();
        if (services.Count == 0) { serviceQuietSince = DateTime.MaxValue; return; }
        // 생성 중인 음성을 잃지 않도록 10초 동안 조용할 때만 끈다
        var cpu = services.Sum(p => Win32.Times(p).Cpu);
        var busy = cpu - serviceCpu > 1_000_000;
        serviceCpu = cpu;
        if (busy || serviceQuietSince == DateTime.MaxValue) { serviceQuietSince = DateTime.Now; return; }
        if (DateTime.Now - serviceQuietSince < TimeSpan.FromSeconds(10)) return;
        serviceQuietSince = DateTime.MaxValue;
        foreach (var s in Rules.Services.Where(s => File.Exists(s.Stop) && !control.StoppedServices.Contains(s.Id) && File.Exists(s.PidFile)))
        {
            control.StoppedServices.Add(s.Id);
            control.Save();
            RunScript(s.Stop);
            store.Log(new LogEntry { Kind = "process", Title = s.Name + " 잠시 종료", Reason = "고사양 게임에 VRAM을 내줍니다. 게임이 끝나면 다시 켭니다." });
        }
    }

    DateTime ollamaAt;
    async Task UnloadOllama()
    {
        if (DateTime.Now - ollamaAt < TimeSpan.FromSeconds(30)) return;
        ollamaAt = DateTime.Now;
        try
        {
            var ps = await http.GetFromJsonAsync<JsonObject>("http://127.0.0.1:11434/api/ps");
            foreach (var m in ps?["models"] as JsonArray ?? [])
            {
                var name = (string?)m?["name"];
                using var r = await http.PostAsJsonAsync("http://127.0.0.1:11434/api/generate", new { model = name, keep_alive = 0 });
                store.Log(new LogEntry { Kind = "process", Title = $"Ollama 모델 {name} 내림", Reason = "쉬고 있는 모델이 쓰던 VRAM을 비웁니다." });
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
    }

    void RestartServices() { foreach (var id in control.StoppedServices.ToList()) StartService(id); }

    void StartService(string id)
    {
        control.StoppedServices.Remove(id);
        control.Save();
        if (Rules.Services.FirstOrDefault(s => s.Id == id) is { } s && File.Exists(s.Start)) RunScript(s.Start);
    }

    static void RunScript(string ps1)
    {
        var i = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", ps1 }) i.ArgumentList.Add(a);
        Process.Start(i)?.Dispose();
    }

    // ---------- 버튼 ----------
    public string CleanNow()
    {
        lock (gate)
        {
            var n = EndOrphans(ServicePids());
            ollamaAt = default;
            _ = UnloadOllama();
            return n > 0 ? $"남은 프로그램 {n}개를 껐습니다." : "정리할 프로그램이 없습니다.";
        }
    }

    public void ResumeProcess(int pid) { lock (gate) { foreach (var d in Descendants(pid)) { exempt.Add(d); control.Resume(d); } control.Save(); store.Update<AskList, int>("asks.json", l => l.Items.RemoveAll(a => a.Pid == pid)); } }

    public bool EndSession(int agentPid)
    {
        lock (gate)
        {
            if (!snap.TryGetValue(agentPid, out var p) || !IsAgent(p, out var rule)) return false;
            foreach (var d in Descendants(agentPid).Where(d => d != agentPid)) Win32.Kill(d, Win32.Times(d).Start);
            var ok = Win32.Kill(agentPid, Win32.Times(agentPid).Start);
            store.Log(new LogEntry { Kind = "process", Agent = rule.Id, Title = rule.Name + " 세션 종료", Reason = "사용자가 앱에서 종료했습니다.", Undo = "AI의 대화 재개 기능으로 다시 열 수 있습니다." });
            return ok;
        }
    }

    // ---------- 화면 전환 방지 ----------
    public void OnForeground(nint hwnd)
    {
        var previous = lastForeground;
        lastForeground = hwnd;
        if (State.Mode != Modes.Game || gamePid == 0 || hwnd == 0 || previous == 0 || previous == hwnd) return;
        // 사용자가 Alt+Tab이나 작업 표시줄로 바꾸면 중간에 탐색기 창을 거친다. 게임에서 곧바로 넘어간 경우만 막는다.
        if (Win32.PidOf(previous) != gamePid) return;
        var pid = Win32.PidOf(hwnd);
        if (pid == gamePid || !StartedByAi(pid)) return;
        Win32.ShowWindowAsync(hwnd, 7);      // 활성화하지 않고 최소화
        Win32.SetForegroundWindow(previous);
        lastForeground = previous;
        store.Log(new LogEntry { Kind = "process", Title = "AI가 띄운 창을 뒤로 보냄", Reason = Path.GetFileName(Win32.PathOf(pid)) });
    }

    bool StartedByAi(int pid)
    {
        var all = Win32.Snapshot();
        if (!all.TryGetValue(pid, out var me)) return false;
        var agents = Rules.Agents.SelectMany(a => a.Processes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cur = pid;
        for (var i = 0; i < 24 && all.TryGetValue(cur, out var p); i++, cur = p.Parent)
        {
            if (agents.Contains(p.Name)) return true;
            if (p.Parent == cur) break;
        }
        // 이미 떠 있던 브라우저 서비스에 요청해 새로 만든 창처럼, 부모를 알 수 없는 경우
        var age = DateTime.UtcNow.Ticks - DateTime.FromFileTimeUtc(Win32.Times(pid).Start).Ticks;
        return age < TimeSpan.FromSeconds(15).Ticks && Rules.Tools.Any(t => t.Processes.Contains(me.Name, StringComparer.OrdinalIgnoreCase));
    }

    // ---------- 화면에 보여줄 내용 ----------
    View MakeView(List<SessionInfo> sessions, Meter cpu, Meter ram, Meter gpu)
    {
        var rows = new List<TaskRow>();
        var agents = new List<(int Order, int Rank, DateTimeOffset Seen, AgentRow Row)>();
        HashSet<int>? shown = null;
        foreach (var g in tree.GroupBy(x => x.Value))
        {
            if (!snap.TryGetValue(g.Key, out var root) || !IsAgent(root, out var rule)) continue;
            if (Win32.IsService(root.Pid)) continue;   // AI가 쓰는 백그라운드 서비스는 세션이 아니다. 조절 대상에는 남긴다
            var pids = g.Select(x => x.Key).ToHashSet();
            var s = sessions.Where(x => pids.Contains(x.AgentPid)).MaxBy(x => x.LastSeen);
            var gb = pids.Sum(Win32.WorkingSet) / 1073741824.0;
            var idle = s == null ? TimeSpan.Zero : DateTimeOffset.Now - s.LastSeen;
            var ram1 = $"{gb:0.0}GB";
            AgentRow row;
            if (s != null)
            {
                var m = meta.Get(s.Agent, s.Id);
                var rest = s.State is "idle" or "ended";
                // 자동 실행은 Orca 탭에 예약 이름이 붙는다. AI가 지은 제목으로는 그 탭을 찾을 수 없다
                var tab = TabOf(s.Terminal) is { Auto: true } t ? t : null;
                row = new(rule.Id, rule.Name, root.Pid, tab is { Title: not "" } ? tab.Title : m.Title != "" ? m.Title : s.Project != "" ? s.Project : "새 세션", m.Model, m.Effort, s.Project, ram1,
                    s.State == "limited" ? "limit" : rest ? "idle" : "working", s.State == "limited" ? "한도 대기" : rest ? $"쉬는 중 ({Ago(idle)})" : "작업 중", "", s.State == "idle" && idle.TotalMinutes >= Rules.Limits.IdleMinutes) { Auto = tab != null };
            }
            else if (rule.PathContains.Any(x => PathFor(root.Pid).Contains(x, StringComparison.OrdinalIgnoreCase)))
            {
                // 설치 폴더에는 브라우저 연결 프로그램 같은 보조 프로그램도 있다. 창이 떠 있을 때만 데스크톱 앱으로 본다
                if (!pids.Overlaps(shown ??= Win32.PidsWithWindows())) continue;
                row = new(rule.Id, rule.Name, root.Pid, "데스크톱 앱", "", "", "", ram1, "app", "실행 중", "세션별 정보는 표시하지 않습니다", false);
            }
            else
            {
                var (state, text, help) = ConnectedAt(rule.Id) switch
                {
                    null => ("new", "연결 필요", "연결하면 상태가 표시됩니다"),
                    { } at when at > DateTimeOffset.MinValue && Started(root.Pid) < at => ("new", "새로 시작 필요", "닫고 다시 열면 표시됩니다"),
                    _ => ("wait", "입력 대기", "첫 입력을 하면 표시됩니다"),
                };
                row = new(rule.Id, rule.Name, root.Pid, "제목 없는 세션", "", "", "", ram1, state, text, help, false);
            }
            agents.Add((Rules.Agents.FindIndex(a => a.Id == rule.Id), row.State switch { "working" => 0, "idle" or "limit" => 1, _ => 2 }, s?.LastSeen ?? default, row));
        }
        foreach (var a in control.Suspended.Where(a => !Shells.Contains(a.Name)).GroupBy(a => a.Name).Select(x => x.First()))
            rows.Add(new TaskRow(Rules.Tools.FirstOrDefault(t => t.Processes.Contains(a.Name, StringComparer.OrdinalIgnoreCase))?.Name ?? a.Name, "일시정지", "계속", TaskAction.ResumeProcess, a.Pid.ToString()));
        rows.AddRange(JobRows());
        var open = store.Read<PendingList>("pending.json").Items.Where(x => x.Status == "open").ToList();
        rows.AddRange(DeferredRows(open, State.Mode == Modes.Game, x => meta.Get(x.Agent, x.Session).Title));
        var since = DateTimeOffset.Now.AddHours(-14);
        var held = open.Count(x => x.Kind == "held" && x.At > since);
        var decisions = State.Mode == Modes.Night ? store.ReadLogs(2).Count(x => x.At > since && x.Kind is "decision" or "continue") : 0;
        var list = agents.OrderBy(x => x.Order).ThenBy(x => x.Rank).ThenByDescending(x => x.Rank == 0 ? default : x.Seen).ThenBy(x => x.Row.Pid).Select(x => x.Row).ToList();
        var (offAt, wait) = State.Mode == Modes.Night && State.ShutdownWhenDone ? CheckShutdown(list, sessions) : (null, "");
        return new View(State, cpu, ram, gpu, list, rows, held, open.Count(x => x.Kind == "deferred"), decisions) { OffAt = offAt, OffWait = wait, Watts = CpuWatts() };
    }

    /// <summary>게임 때문에 미룬 일을 세션별로 묶는다. 무슨 일을 왜 미뤘는지 알아야 이어갈지 지울지 정할 수 있다.</summary>
    public static IEnumerable<TaskRow> DeferredRows(IEnumerable<Pending> open, bool game, Func<Pending, string> title) =>
        open.Where(x => x.Kind == "deferred").GroupBy(x => x.Session).Select(g => new TaskRow($"{g.First().Project} 미룬 작업 {g.Count()}개",
            game ? "게임이 끝나길 기다리는 중" : "다시 진행할 수 있음", game ? "" : "이어서 진행", TaskAction.ContinueDeferred, g.Key)
        {
            Session = title(g.First()),
            Notes = [.. g.OrderByDescending(x => x.At).Select(x => new TaskNote(x.At, x.Note != "" ? x.Note : Gist(x.What), x.Why, x.What))],
        });

    /// <summary>설명이 없는 명령은 앞쪽의 폴더 이동과 변수 지정을 빼고 첫 줄만 보여준다.</summary>
    public static string Gist(string command)
    {
        const string value = @"(?:""[^""]*""|'[^']*'|[^\s;&]*)";
        var rest = Regex.Replace(command, $@"^(?:\s*(?:(?:cd|Set-Location)\s+{value}|\$?\w+\s*=\s*{value})\s*(?:;|&&|\n))+", "");
        return (rest.Trim() is { Length: > 0 } r ? r : command.Trim()).Split('\n')[0].Trim();
    }

    /// <summary>확실히 끝난 것만 끝난 것으로 본다. 상태를 모르는 AI가 계속 떠 있으면 끄지 않고 이유를 보여준다.</summary>
    (DateTimeOffset? At, string Wait) CheckShutdown(List<AgentRow> agents, List<SessionInfo> sessions)
    {
        int working = agents.Count(a => a.State == "working"), limit = agents.Count(a => a.State == "limit"), unknown = agents.Count(a => a.State is "new" or "wait" or "app");
        var wait = working > 0 ? $"AI {working}개가 작업 중입니다. 모두 끝나면 시간을 잽니다."
            : limit > 0 ? $"AI {limit}개가 사용 한도가 풀리기를 기다립니다."
            : toolCores >= Rules.Limits.NightBusyCores ? "AI가 실행한 프로그램이 아직 작업 중입니다." : "";
        // 한 프로세스에 세션이 여럿이면 목록에는 하나만 나오므로, 움직인 시각은 전부 본다
        var seen = sessions.Where(s => tree.ContainsKey(s.AgentPid)).Select(s => s.LastSeen).DefaultIfEmpty().Max();
        var now = Clock();
        var at = night.Check(now, wait != "", unknown > 0, seen, TimeSpan.FromMinutes(State.ShutdownMinutes));
        if (at == null && wait == "") wait = $"상태를 알 수 없는 AI {unknown}개를 닫아야 시간을 잽니다.";
        if (at is not { } due || now < due) return (at, wait);
        store.Log(new LogEntry { Kind = "process", Title = "컴퓨터 종료", Reason = $"모든 AI가 작업을 마치고 {NightTimer.Span(TimeSpan.FromMinutes(State.ShutdownMinutes))}이 지났습니다." });
        night.Restart();                     // 저장하지 않은 문서 때문에 꺼지지 않았으면 처음부터 다시 잰다
        PowerOff();
        return (null, "컴퓨터를 종료하는 중입니다.");
    }

    static string Ago(TimeSpan t) => t.TotalMinutes < 1 ? "방금" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}분" : $"{(int)t.TotalHours}시간";
    static DateTimeOffset Started(int pid) { var t = Win32.Times(pid).Start; return t == 0 ? DateTimeOffset.MaxValue : DateTimeOffset.FromFileTime(t); }

    public void Dispose()
    {
        lock (gate)
        {
            if (State.Mode != Modes.Normal) { State.Mode = Modes.Normal; State.Epoch++; }
            LiftCap();
            RestartServices();
            State.Heartbeat = default;        // 앱이 없으면 자리를 비워 줄 수 없으니, 기다리던 작업이 바로 시작하게 한다
            store.Write("state.json", State);
        }
        http.Dispose();
    }
}
