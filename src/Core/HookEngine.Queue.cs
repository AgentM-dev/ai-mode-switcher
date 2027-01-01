using System.Text.Json.Nodes;

namespace ModeSwitcher.Core;

/// <summary>과부하 방지의 줄 서기. 무거운 명령이 시작되기 전에 훅이 차례를 기다린다.</summary>
public sealed partial class HookEngine
{
    public const string JobFile = "jobs.json";
    static readonly TimeSpan Alive = TimeSpan.FromSeconds(10);      // 이만큼 소식이 없는 훅은 사용자가 취소한 것으로 본다

    /// <summary>차례를 기다리는 시간. 훅의 제한 시간보다 짧아야 한다.</summary>
    public TimeSpan Wait { get; init; }
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;
    public Action<TimeSpan> Pause { get; init; } = Thread.Sleep;
    DateTimeOffset? queued;                                          // 기다리는 중에 모드가 바뀌어도 줄 선 순서는 지킨다

    string GuardText => "[AI Mode Switcher] 과부하 방지가 적용 중입니다. 빌드, 테스트, 렌더링, 로컬 AI 생성은 이 PC의 모든 AI를 통틀어 한 번에 하나만 실행합니다. " +
        "앞선 작업이 있으면 명령이 시작 전에 자동으로 기다리니 다시 시도하거나 우회하지 마세요. " +
        (!state.Limited ? "" : "AI가 실행한 프로그램은 CPU 코어를 일부만 써서 평소보다 몇 배 오래 걸릴 수 있습니다. 무거운 명령은 제한 시간을 넉넉히 주거나 백그라운드로 실행하고, 느려진 것을 오류로 판단하지 마세요." +
        (mode == Modes.Game ? "" : " 실행 속도는 실제 창을 띄워 재세요. 보이는 창에는 이 제한이 없습니다."));

    JsonObject PreTool(HookInput h, SessionInfo s)
    {
        var o = mode == Modes.Game ? GamePreTool(h, s) : mode == Modes.Night ? NightPreTool(h, s) : None;
        if (o.Count > 0 || !state.Guarding(now)) return o;
        return Match(h).FirstOrDefault(t => t.Class is "gpu" or "build") is { } t ? Queue(h, s, t) : None;
    }

    JsonObject Queue(HookInput h, SessionInfo s, ToolRule t)
    {
        var me = new Job { Call = h.Call, Name = t.Name, Agent = h.Agent, Session = s.Id, Project = s.Project, AgentPid = s.AgentPid, Shell = h.IsShell, At = queued ?? Clock() };
        var until = Clock() + Wait;
        while (true)
        {
            if (Turn(me)) return None;
            if (Clock() >= until)
            {
                Leave(me);
                var busy = store.Read<JobList>(JobFile).Items.FirstOrDefault(x => x.Started != null);
                return Deny(h, $"과부하 방지: 다른 무거운 작업({busy?.Name ?? "앞선 작업"})이 아직 끝나지 않아 {t.Name} 작업을 시작하지 못했습니다. 우회하지 말고 다른 일을 먼저 한 뒤 같은 명령을 다시 실행하세요. 남은 일이 이것뿐이면 바로 다시 실행하면 이어서 기다립니다.");
            }
            Pause(TimeSpan.FromMilliseconds(400));
            var live = store.Read<AppState>("state.json");
            if (live.Epoch == state.Epoch && live.Guarding(Clock())) continue;
            Leave(me);                                               // 그사이 모드가 바뀌었으면 새 모드의 규칙으로 다시 판단한다
            return new HookEngine(store, rules, live, hookExe, Clock()) { Wait = until - Clock(), Clock = Clock, Pause = Pause, queued = me.At }.PreTool(h, s);
        }
    }

    static bool Next(JobList l, Job me, DateTimeOffset now) => l.Items.FirstOrDefault(x => x.Id == me.Id) is { Go: true }
        || !l.Items.Any(x => x.Id != me.Id && (x.Started != null || (now - x.Seen < Alive && (x.At, x.Id).CompareTo((me.At, me.Id)) < 0)));

    /// <summary>차례가 되었으면 자리를 잡는다.</summary>
    bool Turn(Job me)
    {
        var at = Clock();
        // 파일을 계속 고쳐 쓰지 않게, 바뀐 것이 없으면 읽기만 한다
        if (at - me.Seen < Alive / 3 && !Next(store.Read<JobList>(JobFile), me, at)) return false;
        me.Seen = at;
        return store.Update<JobList, bool>(JobFile, l =>
        {
            var go = Next(l, me, at);
            me.Go = l.Items.FirstOrDefault(x => x.Id == me.Id)?.Go ?? false;
            me.Started = go ? at : null;
            l.Items.RemoveAll(x => x.Id == me.Id || (x.Started == null && at - x.Seen >= Alive));
            l.Items.Add(me);
            return go;
        });
    }

    void Leave(Job me) => store.Update<JobList, int>(JobFile, l => l.Items.RemoveAll(x => x.Id == me.Id));

    /// <summary>명령이 끝났거나 답변이 멈췄다고 표시한다. 자리는 앱이 실제로 끝난 것을 확인하고 비운다.</summary>
    void Returned(SessionInfo s, string? call)
    {
        bool Mine(Job x) => x.Session == s.Id && x.Started != null && x.Returned == null && (call == null || x.Call == call);
        if (!store.Read<JobList>(JobFile).Items.Any(Mine)) return;
        store.Update<JobList, int>(JobFile, l => { foreach (var x in l.Items.Where(Mine)) x.Returned = Clock(); return 0; });
    }
}
