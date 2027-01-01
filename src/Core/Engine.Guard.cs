namespace ModeSwitcher.Core;

/// <summary>과부하 방지. AI가 실행한 프로그램의 코어를 줄이고, 끝난 무거운 작업의 자리를 비워 다음 작업을 시작하게 한다.</summary>
public sealed partial class Engine
{
    const double BusyCores = 0.2;                                     // 이보다 적게 쓰면 할 일을 마치고 떠 있기만 한 것으로 본다(빌드 서버, 개발 서버 등)
    const double HeavyCores = 0.5;                                    // 무거운 프로그램이 정말 일하는 중인지 가르는 기준. GPU 렌더링도 1코어 가까이 쓴다
    static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3), Gap = TimeSpan.FromSeconds(10), NoShow = TimeSpan.FromSeconds(60), Longest = TimeSpan.FromMinutes(30);

    static readonly HashSet<string> Helpers = new(StringComparer.OrdinalIgnoreCase) { "ams-hook.exe", "orca-agent-hook.exe", "conhost.exe" };
    sealed class Watch { public DateTimeOffset Alive, Busy, At; public long Cpu; }
    readonly Dictionary<string, Watch> watches = [];

    public bool Guarding => State.Guard || State.Mode == Modes.Game;
    /// <summary>CPU가 쓰는 전력(W). 읽을 수 없으면 0. 앱이 넣어 준다.</summary>
    public Func<double> CpuWatts { get; init; } = () => 0;

    public void SetGuard(bool on)
    {
        lock (gate)
        {
            if (State.Guard == on) return;
            State.Guard = on;
            State.Epoch++;
            if (!Guarding) LiftCap();
            store.Log(new LogEntry { Kind = "mode", Title = on ? "과부하 방지 켬" : "과부하 방지 끔", Reason = "직접 전환" });
            SaveState();
        }
    }

    /// <summary>AI가 실행한 프로그램이 쓸 코어 수를 바꾼다. 이미 돌고 있는 프로그램은 다음 Tick에서 바뀐다.</summary>
    public void SetGuardCores(int cores)
    {
        lock (gate)
        {
            var was = State.Limited;
            State.GuardCores = Math.Clamp(cores, 0, Win32.CoreCount);
            if (Guarding && was != State.Limited) State.Epoch++;       // 느려진다는 안내가 맞지 않게 되므로 다시 알린다
            SaveState();
        }
    }

    public void SetOffPreset(int index, int minutes)
    {
        lock (gate)
        {
            var next = State.OffPresets.ToArray();
            next[index] = Math.Clamp(minutes, 1, 24 * 60);
            State.OffPresets = next;
            SaveState();
        }
    }

    /// <summary>조절한 값만 처음으로 되돌린다. 켜고 끈 상태, AI 연결, 게임 목록은 그대로 둔다.</summary>
    public void ResetSettings()
    {
        SetGuardCores(0);
        for (var i = 0; i < AppState.DefaultPresets.Length; i++) SetOffPreset(i, AppState.DefaultPresets[i]);
        foreach (var a in State.NightScopes.Keys.ToList()) SetNightScope(a, NightScope.Basic);
    }

    /// <summary>1초에 네 번. 무거운 작업은 대개 몇 초면 끝나서 2초마다 보는 Tick만으로는 상한을 걸기 전에 끝난다.</summary>
    public void Quick()
    {
        lock (gate)
        {
            if (!Guarding || snap.Count == 0) return;
            CapNow(Catch());
            WatchJobs();
        }
    }

    /// <summary>지난번 이후에 새로 뜬 AI 쪽 프로그램을 찾는다.</summary>
    List<int> Catch()
    {
        var before = snap;
        snap = Win32.Snapshot();
        var fresh = new List<int>();
        foreach (var p in snap.Values)
        {
            if (before.ContainsKey(p.Pid) || p.Pid == SelfPid) continue;
            int top = 0, cur = p.Pid;
            for (var i = 0; i < 24 && snap.TryGetValue(cur, out var q) && q.Pid != SelfPid; i++, cur = q.Parent)
                if (tree.TryGetValue(cur, out top) || q.Parent == cur) break;
            var start = Win32.Times(p.Pid).Start;
            if (top != 0 && start != 0 && Win32.Times(top).Start <= start)
            {
                if (IsAgent(p, out _)) continue;                       // 새 에이전트는 다음 Tick이 처음부터 살핀다
                tree[p.Pid] = top;
                owned[p.Pid] = new Owned(start, top, Win32.Times(top).Start, "");
                fresh.Add(p.Pid);
            }
            else if (control.IsCap(Win32.GetCores(p.Pid))) fresh.Add(p.Pid);   // 실행한 셸이 먼저 끝나 AI와의 연결은 끊겼지만 줄어든 코어를 물려받은 프로그램
        }
        return fresh;
    }

    /// <summary>에이전트 자신은 줄이지 않는다. 사용자가 보고 있는 창도 느려지지 않게 뺀다(게임 모드는 게임이 먼저라 빼지 않는다).</summary>
    void CapNow(IEnumerable<int> pids)
    {
        var shown = State.Mode == Modes.Game ? [] : Win32.PidsWithWindows();
        var cores = Win32.CoreMask(State.Cores);
        foreach (var pid in pids)
        {
            if (!snap.TryGetValue(pid, out var p) || Helpers.Contains(p.Name)) continue;
            if (!State.Limited || agentPids.Contains(pid) || Visible(pid, shown)) capped |= control.Uncap(pid);
            else capped |= control.Cap(pid, p.Name, cores, p.Parent, tree.GetValueOrDefault(pid));
        }
    }
    bool capped;                                                      // 바뀐 것이 있으면 Tick이 파일에 기록한다

    /// <summary>창이 떠 있는 프로그램이거나 그 프로그램이 띄운 것인가(브라우저의 그래픽 프로세스 등).</summary>
    bool Visible(int pid, HashSet<int> shown)
    {
        for (var i = 0; i < 24 && shown.Count > 0 && snap.TryGetValue(pid, out var p) && !agentPids.Contains(pid); i++, pid = p.Parent)
            if (shown.Contains(pid) && !Shells.Contains(p.Name)) return true;
        return false;
    }

    /// <summary>Tick에서 전체를 다시 살핀다. 창이 뜨거나 닫힌 것이 여기서 반영된다.</summary>
    void ApplyGuard()
    {
        if (!Guarding) return;
        CapNow(tree.Keys.Union(control.Capped).ToList());            // 셸이 끝나 AI와의 연결이 끊긴 것도 계속 살핀다
        AddHidden();
        WatchJobs();
        if (capped) control.Save();
        capped = false;
    }

    int LiftCap()
    {
        if (snap.Count > 0) CapNow(Catch());                          // 방금 물려받은 프로그램까지 찾아 함께 푼다
        return control.RestoreAll();
    }

    // ---------- 무거운 작업의 자리 ----------
    void WatchJobs()
    {
        var jobs = store.Read<JobList>(HookEngine.JobFile).Items;
        foreach (var id in watches.Keys.Where(k => jobs.All(j => j.Id != k)).ToList()) watches.Remove(id);
        var done = jobs.Where(j => j.Started != null && Finished(j)).Select(j => j.Id).ToHashSet();
        if (done.Count > 0) store.Update<JobList, int>(HookEngine.JobFile, l => l.Items.RemoveAll(x => done.Contains(x.Id)));
    }

    /// <summary>스크립트 안에서 시작해 훅이 알아보지 못한 무거운 프로그램. 이미 돌고 있으니 막지는 못하지만, 다음 작업이 겹치지 않게 자리를 차지한 것으로 본다.</summary>
    void AddHidden()
    {
        var names = HeavyNames();
        var heavy = busy.Where(b => b.Value >= HeavyCores && snap.TryGetValue(b.Key, out var p) && names.Contains(p.Name)).Select(b => b.Key).ToList();
        if (heavy.Count == 0) return;
        var known = store.Read<JobList>(HookEngine.JobFile).Items.Where(j => j.Started != null).SelectMany(j => Members(j, tree.GetValueOrDefault(j.AgentPid, j.AgentPid))).ToHashSet();
        foreach (var pid in heavy.Where(p => !known.Contains(p) && owned.ContainsKey(p)))
        {
            var o = owned[pid];
            var start = DateTimeOffset.FromFileTime(o.Start);
            var s = store.Read<SessionList>("sessions.json").Items.GetValueOrDefault(o.Session);
            var tool = Rules.Tools.First(t => t.Class is "gpu" or "build" && t.Processes.Contains(snap[pid].Name, StringComparer.OrdinalIgnoreCase));
            store.Update<JobList, int>(HookEngine.JobFile, l =>
            {
                if (l.Items.All(x => x.Id != "pid" + pid)) l.Items.Add(new Job { Id = "pid" + pid, Name = tool.Name, Agent = s?.Agent ?? "", Session = o.Session, Project = s?.Project ?? "", AgentPid = o.Agent, Shell = true, At = start, Seen = start, Started = start, Returned = start });
                return 0;
            });
        }
    }

    bool Finished(Job j)
    {
        var now = Clock();
        var age = now - j.Started!.Value;
        if (j.AgentPid == 0) return j.Returned != null || age > Longest;   // 어느 AI인지 모르면 신호만 믿는다
        if (!snap.ContainsKey(j.AgentPid)) return true;

        var pids = Members(j, tree.GetValueOrDefault(j.AgentPid, j.AgentPid));
        if (!watches.TryGetValue(j.Id, out var w)) watches[j.Id] = w = new Watch { Busy = now, At = now };
        if (pids.Count > 0) w.Alive = now;
        if (j.Returned == null)
        {
            if (!j.Shell) return age > Longest;
            // 승인을 기다리거나 거절된 명령은 프로그램이 뜨지 않고, Esc로 멈춘 명령은 끝 신호가 오지 않는다
            if (pids.Count == 0) return w.Alive == default ? age > NoShow : now - w.Alive > Gap;
        }
        else if (pids.Count == 0) return true;
        var cpu = pids.Sum(p => Win32.Times(p).Cpu);
        var span = now - w.At;
        if (span >= TimeSpan.FromSeconds(1))
        {
            if (w.Cpu != 0 && cpu - w.Cpu > BusyCores * span.Ticks) w.Busy = now;
            w.Cpu = cpu; w.At = now;
        }
        // 끝 신호가 없어도 1분 동안 CPU를 쓰지 않으면(입력이나 다른 일을 기다리는 스크립트) 다음 작업을 막지 않는다
        return j.Returned is { } r ? now - (w.Busy > r ? w.Busy : r) > Quiet : now - w.Busy > NoShow;
    }

    /// <summary>이 작업이 실행한 프로그램. 결과를 받은 뒤에 시작한 것은 이 작업의 자식일 때만 넣는다(AI가 다음 일을 한 것일 수 있다).</summary>
    List<int> Members(Job j, int top)
    {
        if (!j.Shell) { var names = HeavyNames(); return [.. owned.Where(o => o.Value.Agent == top && snap.TryGetValue(o.Key, out var p) && names.Contains(p.Name)).Select(o => o.Key)]; }
        long from = j.Started!.Value.ToFileTime(), until = (j.Returned?.AddSeconds(1) ?? DateTimeOffset.MaxValue.AddYears(-1)).ToFileTime();
        var mine = owned.Where(o => o.Value.Agent == top && o.Value.Start >= from && snap.ContainsKey(o.Key)).ToDictionary(o => o.Key, o => o.Value.Start);
        bool Part(int pid) { for (var i = 0; i < 24 && mine.TryGetValue(pid, out var start); i++, pid = snap[pid].Parent) if (start <= until) return true; return false; }
        return [.. mine.Keys.Where(p => !Helpers.Contains(snap[p].Name) && Part(p))];     // 셸이 살아 있으면 다음 명령이 남은 것이다
    }

    /// <summary>기다리지 않고 바로 시작하게 한다. 코어 상한은 그대로 걸린다.</summary>
    public void RunNow(string id) => store.Update<JobList, int>(HookEngine.JobFile, l => { foreach (var x in l.Items.Where(x => x.Id == id)) x.Go = true; return 0; });

    IEnumerable<TaskRow> JobRows()
    {
        if (!Guarding) yield break;
        var jobs = store.Read<JobList>(HookEngine.JobFile).Items;
        string Where(Job j) => meta.Get(j.Agent, j.Session).Title is { Length: > 0 } t ? t : j.Project;
        foreach (var j in jobs.Where(j => j.Started != null).OrderBy(j => j.Started)) yield return new TaskRow(j.Name, "실행 중, " + Where(j), "", TaskAction.None, j.Id);
        var n = 0;
        foreach (var j in jobs.Where(j => j.Started == null).OrderBy(j => j.At)) yield return new TaskRow(j.Name, $"대기 {++n}번, {Where(j)}", "바로 실행", TaskAction.RunNow, j.Id);
    }
}
