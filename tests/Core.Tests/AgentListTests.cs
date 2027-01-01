using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>AI 목록에 어떤 세션이 어떤 이름으로 나오는가.</summary>
[Collection("engine")]
public sealed class AgentListTests : GuardBase
{
    void Put(string id, TimeSpan ago, string agent = "fake", string? terminal = null, string state = "idle") => store.Update<SessionList, int>("sessions.json", l =>
    {
        l.Items[id] = new SessionInfo { Id = id, Agent = agent, AgentPid = this.agent!.Id, Project = id, Terminal = terminal, State = state, LastSeen = DateTimeOffset.Now - ago };
        return 0;
    });

    [Fact]
    public void Ended_sessions_do_not_stick_to_a_program_that_reuses_the_pid()
    {
        Agent(Work);
        Put("old", TimeSpan.FromHours(65), state: "working");                   // 이 프로그램이 켜지기 전에 끝난 세션
        var row = Assert.Single(engine.Tick().Agents);
        Assert.NotEqual("old", row.Project);
        Assert.NotEqual("working", row.State);                                  // 가짜 작업 중은 야간 자동 종료를 막는다
        Put("other", TimeSpan.Zero, "claude");                                  // 종류가 다른 AI의 기록
        Assert.NotEqual("other", Assert.Single(engine.Tick().Agents).Project);
        Put("now", TimeSpan.Zero);
        Assert.Equal(("now", "idle"), (engine.Tick().Agents[0].Project, engine.Tick().Agents[0].State));
    }

    [Fact]
    public void Automation_sessions_show_the_orca_tab_name()
    {
        engine.Dispose();
        engine = new Engine(store, () => []) { SelfPid = -1, TabOf = t => t switch { "auto" => new("메일 확인 run 10", true), "mine" => new("다른 이름", false), _ => null } };
        Agent(Work);
        Put("s", TimeSpan.Zero, terminal: "auto");
        var row = Assert.Single(engine.Tick().Agents);
        Assert.Equal(("메일 확인 run 10", true), (row.Title, row.Auto));
        foreach (var t in new[] { "mine", "gone", null })                       // 직접 연 탭과 모르는 탭은 그대로 보여준다
        {
            Put("s", TimeSpan.Zero, terminal: t);
            row = Assert.Single(engine.Tick().Agents);
            Assert.Equal(("s", false), (row.Title, row.Auto));
        }
    }

    [Fact]
    public void A_brief_sessionless_ai_does_not_restart_the_shutdown_timer()
    {
        var (now, off) = (DateTimeOffset.Now, 0);
        engine.Dispose();
        engine = new Engine(store, () => []) { SelfPid = -1, Clock = () => now, PowerOff = () => off++ };
        engine.SetShutdown(true, 15); engine.SetMode(Modes.Night);
        View Pass(int seconds) { View v = null!; for (; seconds > 0; seconds -= 30) { now = now.AddSeconds(30); v = engine.Tick(); } return v; }
        engine.Tick();
        var at = now.AddMinutes(15);
        Pass(10 * 60);
        Agent(Work);                                                            // 훅을 부르지 않는 AI(Orca의 사용량 확인)
        Assert.Equal("wait", Assert.Single(engine.Tick().Agents).State);
        Assert.Equal((at, ""), (engine.Tick().OffAt, engine.Tick().OffWait));
        agent!.Kill(true); agent.WaitForExit(3000);
        Assert.Equal(at, Pass(4 * 60 + 30).OffAt);
        Assert.Equal(0, off);
        Agent(Work);
        var v = Pass(90);                                                       // 1분 넘게 떠 있으면 끄지 않고 이유를 보여준다
        Assert.Equal((null, "상태를 알 수 없는 AI 1개를 닫아야 시간을 잽니다."), (v.OffAt, v.OffWait));
        agent!.Kill(true); agent.WaitForExit(3000);
        Pass(14 * 60);
        Assert.Equal(0, off);
        Pass(2 * 60);
        Assert.Equal(1, off);
    }
}

public sealed class OrcaTabsTests
{
    const string List = """{"ok":true,"result":{"terminals":[{"handle":"term_a","tabId":"t1","leafId":"l1","title":"메일 확인 run 10"},{"handle":"term_b","tabId":"t2","leafId":"l2","title":"직접 연 탭"}]}}""";
    static string Runs(string pane) => """{"ok":true,"result":{"runs":[{"runNumber":10,"terminalPaneKey":PANE},{"runNumber":9,"terminalPaneKey":null}]}}""".Replace("PANE", pane);

    [Fact]
    public async Task Knows_which_tabs_an_automation_opened()
    {
        string? list = List, runs = Runs("\"t1:l1\"");
        var asked = 0;
        var tabs = new OrcaTabs(a => { asked++; return Task.FromResult<string?>(a[0] == "terminal" ? list : runs); });
        Assert.Null(tabs.Get(null)); Assert.Null(tabs.Get(""));
        Assert.Equal(0, asked);                                                 // Orca 밖의 세션만 있으면 묻지 않는다
        tabs.Get("term_a"); await tabs.Reading;
        Assert.Equal(new OrcaTab("메일 확인 run 10", true), tabs.Get("term_a"));
        Assert.Equal(2, asked);                                                 // 아는 터미널은 바로 다시 묻지 않는다
        runs = Runs("null");
        tabs.Get("term_b"); await tabs.Reading;
        Assert.Equal(new OrcaTab("직접 연 탭", false), tabs.Get("term_b"));
        Assert.True(tabs.Get("term_a")!.Auto);                                  // 실행 기록에서 탭 번호가 지워져도 기억한다
        foreach (var bad in new[] { null, "", "{}", "Orca is not running", "[1]" })
        {
            list = bad;
            tabs.Get("term_" + bad); await tabs.Reading;
            Assert.True(tabs.Get("term_a")!.Auto);                              // 답이 없거나 형식이 달라도 지난 값을 쓴다
        }
    }
}
