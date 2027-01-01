using System.Diagnostics;
using System.Text.Json.Nodes;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>과부하 방지의 줄 서기. 시계를 직접 돌려 기다리는 시간 없이 확인한다.</summary>
public sealed class QueueTests : IDisposable
{
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-queue-" + Guid.NewGuid().ToString("N"));
    readonly Store store;
    readonly RuleSet rules;
    DateTimeOffset now = DateTimeOffset.Now;

    public QueueTests()
    {
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        store = new Store(home);
        rules = RuleSet.Load(store);
    }
    public void Dispose() => Directory.Delete(home, true);

    AppState State(string mode = Modes.Normal, bool guard = true, string tier = Tiers.Light, double cpu = 10, long epoch = 5)
    {
        var s = new AppState { Mode = mode, Guard = guard, Tier = tier, Epoch = epoch, Heartbeat = now, FreeVramMb = 10000, FreeRamMb = 16000, CpuPercent = cpu };
        store.Write("state.json", s);
        return s;
    }

    /// <summary>훅 한 번. step은 기다리는 동안 0.4초마다 불린다.</summary>
    JsonObject Run(AppState st, string command, string session = "a", string evt = "PreToolUse", string call = "", int wait = 0, Action<int>? step = null, string tool = "Bash")
    {
        var json = new JsonObject { ["session_id"] = session, ["cwd"] = @"Q:\work\demo", ["tool_name"] = tool, ["tool_use_id"] = call, ["tool_input"] = new JsonObject { ["command"] = command } };
        var n = 0;
        return new HookEngine(store, rules, st, @"D:\x\ams-hook.exe", now) { Wait = TimeSpan.FromSeconds(wait), Clock = () => now, Pause = t => { now += t; st.Heartbeat = now; if (step == null) return; step(++n); } }
            .Run(HookInput.Parse("claude", evt, json.ToJsonString()));
    }
    void Beat() { var s = store.Read<AppState>("state.json"); s.Heartbeat = now; store.Write("state.json", s); }
    static bool Denied(JsonObject o) => (string?)o["hookSpecificOutput"]?["permissionDecision"] == "deny";
    static string Reason(JsonObject o) => (string?)o["hookSpecificOutput"]?["permissionDecisionReason"] ?? "";
    List<Job> Jobs => store.Read<JobList>("jobs.json").Items;
    void Free(string session) => store.Update<JobList, int>("jobs.json", l => l.Items.RemoveAll(x => x.Session == session));

    [Theory]
    [InlineData(Modes.Normal, true)]
    [InlineData(Modes.Night, true)]
    [InlineData(Modes.Game, false)]                                  // 게임 모드는 스위치와 상관없이 적용한다
    public void One_heavy_job_across_all_agents(string mode, bool guard)
    {
        Assert.Empty(Run(State(mode, guard), "npm run build"));
        var o = Run(State(mode, guard), "blender -b a.blend -f 1", "b");
        Assert.True(Denied(o));
        Assert.Contains("빌드와 테스트", Reason(o));                  // 무엇을 기다리는지 알려준다
        Assert.True(Denied(Run(State(mode, guard), "{}", "b", tool: "mcp__irodori-tts__tts_generate")));
        Assert.Empty(Run(State(mode, guard), "git status", "b"));     // 가벼운 일은 그대로 한다
        Assert.Single(Jobs);                                         // 포기한 작업은 줄에 남지 않는다
    }

    [Theory]                                                         // 실제 세션에서 놓쳤던 형태
    [InlineData("nice -n 19 \"/c/Program Files/Blender Foundation/Blender 5.2/blender.exe\" -b --factory-startup -P x.py")]
    [InlineData("cmd //c start //b //wait //low \"\" 'C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe' -b a.blend -t 7")]
    [InlineData("$p = Start-Process -FilePath 'C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe' -ArgumentList '-b','a.blend'")]
    [InlineData("powershell -NoProfile -ExecutionPolicy Bypass -File D:\\Orca\\tool\\build.ps1")]
    [InlineData("cd x; ./build.ps1")]
    public void Sees_through_wrappers(string command)
    {
        Run(State(), "npm run build");
        Assert.True(Denied(Run(State(), command, "b")), command);
    }

    [Theory]
    [InlineData("cat build.ps1")]
    [InlineData("grep -n x tool/build.ps1")]
    [InlineData("Get-Process blender -ErrorAction SilentlyContinue")]
    [InlineData("git commit -m \"npm run build 고침\"")]
    public void Reading_is_not_heavy(string command)
    {
        Run(State(), "npm run build");
        Assert.False(Denied(Run(State(), command, "b")), command);
    }

    [Fact]
    public void Off_or_app_closed_never_waits()
    {
        Run(State(), "npm run build");
        Assert.Empty(Run(State(guard: false), "cargo build", "b"));
        var dead = State(); dead.Heartbeat = now.AddMinutes(-2);
        Assert.Empty(Run(dead, "cargo build", "b"));
    }

    [Fact]
    public void Waits_and_starts_when_the_first_ends()
    {
        Run(State(), "npm run build");
        var steps = 0;
        var o = Run(State(), "cargo build", "b", wait: 570, step: n => { steps = n; Beat(); if (n == 300) Free("a"); });
        Assert.Empty(o);
        Assert.Equal(300, steps);
        var job = Assert.Single(Jobs);
        Assert.Equal("b", job.Session);
        Assert.Equal(now, job.Started);
    }

    [Fact]
    public void Gives_up_before_the_hook_limit()
    {
        Assert.True(Installer.WaitSeconds + 20 < Installer.WaitLimit);
        Run(State(), "npm run build");
        var from = now;
        Assert.True(Denied(Run(State(), "cargo build", "b", wait: Installer.WaitSeconds, step: _ => Beat())));
        Assert.InRange((now - from).TotalSeconds, Installer.WaitSeconds, Installer.WaitSeconds + 1);
    }

    [Fact]
    public void Keeps_order_and_skips_the_cancelled()
    {
        Run(State(), "npm run build");
        void Queue(string s, int ago, int seen) => store.Update<JobList, int>("jobs.json", l => { l.Items.Add(new Job { Session = s, At = now.AddSeconds(-ago), Seen = now.AddSeconds(-seen) }); return 0; });
        Queue("gone", 60, 30);                                       // 사용자가 취소해 소식이 끊긴 훅
        Queue("early", 5, 0);
        var order = new List<string>();
        Assert.Empty(Run(State(), "cargo build", "late", wait: 60, step: n =>
        {
            Beat();
            if (n == 2) Free("a");
            if (n == 5) { order.Add(Jobs.Any(x => x.Session == "late" && x.Started != null) ? "late" : "early"); Free("early"); }
        }));
        Assert.Equal(["early"], order);
        Assert.Equal(["late"], Jobs.Select(x => x.Session));
    }

    [Fact]
    public void Run_now_skips_the_line()
    {
        Run(State(), "npm run build");
        Assert.Empty(Run(State(), "cargo build", "b", wait: 60, step: n =>
        {
            Beat();
            if (n == 3) store.Update<JobList, int>("jobs.json", l => { l.Items.Single(x => x.Session == "b").Go = true; return 0; });
            Assert.True(n < 5);
        }));
        Assert.Equal(2, Jobs.Count(x => x.Started != null));
    }

    [Fact]
    public void Mode_change_while_waiting_is_judged_again()
    {
        Run(State(), "npm run build");
        Assert.Empty(Run(State(), "cargo build", "b", wait: 60, step: _ => State(guard: false, epoch: 6)));                     // 끄면 바로 시작한다
        var held = Run(State(), "cargo build && git push", "c", wait: 60, step: _ => State(Modes.Night, epoch: 7));
        Assert.True(Denied(held));
        Assert.Contains("보류", Reason(held));                        // 기다리는 사이 야간 모드가 되면 야간 규칙을 따른다
        Assert.DoesNotContain(Jobs, x => x.Session is "b" or "c");
    }

    [Fact]
    public void Only_the_same_command_ends_the_job()
    {
        Run(State(), "npm run build", call: "1");
        Run(State(), "git status", evt: "PostToolUse", call: "2");
        Run(State(), "npm run build", "b", "PostToolUse", "1");
        Assert.Null(Assert.Single(Jobs).Returned);
        Run(State(), "npm run build", evt: "PostToolUse", call: "1");
        Assert.NotNull(Assert.Single(Jobs).Returned);                // 자리는 앱이 확인하고 비운다
        Free("a");
        Run(State(), "npm test");                                    // 번호를 주지 않는 AI는 내용으로 잇는다
        Run(State(), "npm run build", evt: "PostToolUse");
        Assert.Null(Assert.Single(Jobs).Returned);
        Run(State(), "npm test", evt: "PostToolUse");
        Assert.NotNull(Assert.Single(Jobs).Returned);
    }

    [Fact]
    public void Heavy_games_still_put_work_off()
    {
        Assert.Contains("게임이 끝날 때까지", Reason(Run(State(Modes.Game, tier: Tiers.Heavy), "blender -b a.blend -f 1")));
        Assert.Contains("미룹니다", Reason(Run(State(Modes.Game, tier: Tiers.Heavy, cpu: 80), "cargo build")));
        Assert.Empty(Jobs);
        Assert.Empty(Run(State(Modes.Game, tier: Tiers.Heavy), "cargo build"));
        Assert.True(Denied(Run(State(Modes.Game, tier: Tiers.Heavy), "npm test", "b")));
    }

    [Fact]
    public void Tells_agents_that_work_is_slower_and_queued()
    {
        static string Ctx(JsonObject o) => (string?)o["hookSpecificOutput"]?["additionalContext"] ?? "";
        var on = Ctx(Run(State(), "ls", evt: "PostToolUse"));
        Assert.Contains("한 번에 하나만", on);
        Assert.Contains("제한 시간", on);
        Assert.Equal("", Ctx(Run(State(), "ls", evt: "PostToolUse")));
        Assert.DoesNotContain("과부하 방지", Ctx(Run(State(guard: false, epoch: 6), "ls", evt: "PostToolUse")));
        Assert.DoesNotContain("실제 창", Ctx(Run(State(Modes.Game, epoch: 7), "ls", evt: "PostToolUse")));                      // 게임 중에는 창을 띄우라고 하지 않는다
    }

    [Fact]
    public void Only_the_start_hook_waits_long()
    {
        var ins = new Installer(store, home, @"D:\x\ams-hook.exe");
        foreach (var agent in new[] { "claude", "codex" })
            foreach (var (evt, groups) in ins.AddTo([], agent)["hooks"]!.AsObject())
            {
                var hook = groups![0]!["hooks"]![0]!;
                Assert.Equal(evt == "PreToolUse" ? Installer.WaitLimit : 10, (int)hook["timeout"]!);
                Assert.Equal(evt == "PreToolUse", hook.ToJsonString().Contains("wait"));
            }
        Assert.DoesNotContain("wait", ins.AddTo([], "antigravity").ToJsonString());
    }

    [Fact]
    public void Picks_low_power_cores()
    {
        Assert.Equal((nuint)0b1100, Win32.PickCores([(0, 1), (1, 1), (2, 0), (3, 0)]));
        Assert.Equal((nuint)0b110000, Win32.PickCores([.. Enumerable.Range(0, 6).Select(i => (i, 0))]));   // 구분이 없으면 3분의 1
        Assert.Equal((nuint)1, Win32.PickCores([(0, 0)]));
    }
}

/// <summary>실제 프로세스로 확인한다. AI는 이름만 바꾼 cmd이고, 시험용으로 직접 띄운 것만 건드린다.</summary>
public abstract class GuardBase : IDisposable
{
    protected readonly string home = Path.Combine(Path.GetTempPath(), "ams-guard-" + Guid.NewGuid().ToString("N"));
    readonly string id = Guid.NewGuid().ToString("N")[..6];
    protected readonly Store store;
    protected Engine engine;
    protected Process? agent;

    protected GuardBase()
    {
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        store = new Store(home);
        File.WriteAllText(Path.Combine(home, "rules", "default-rules.json"), System.Text.Json.JsonSerializer.Serialize(new RuleSet { Agents = [new AgentRule { Id = "fake", Name = "가짜 AI", Processes = [$"ag{id}.exe"] }], Tools = [new ToolRule { Id = "sh", Name = "숨은 작업", Class = "gpu", Processes = [$"sh{id}.exe"] }] }, Store.Json));
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(home, $"ag{id}.exe"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(home, $"sh{id}.exe"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), Path.Combine(home, $"job{id}.exe"));
        engine = New();
    }
    protected Engine New() => new(store, () => []) { SelfPid = -1 };
    public void Dispose()
    {
        engine.Dispose();
        foreach (var n in new[] { "ag", "sh", "job" }) foreach (var p in Process.GetProcessesByName(n + id)) try { p.Kill(true); p.WaitForExit(3000); } catch { }
        for (var i = 0; i < 20; i++) try { Directory.Delete(home, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }

    protected string Exe(string n) => Path.Combine(home, n + id + ".exe");
    protected void Agent(string command)
    {
        agent = Process.Start(new ProcessStartInfo(Exe("ag"), $"/c \"{command}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = home })!;
        Win32.SetCores(agent.Id, Win32.AllCores);                     // 과부하 방지를 켠 채로 시험해도 같은 조건이 되게 한다
    }
    protected string Work => $"{Exe("job")} -n 600 127.0.0.1 >nul";
    protected Process[] All(string n) => Process.GetProcessesByName(n + id);
    protected Process Find(string n) { for (var i = 0; i < 80; i++) { if (Process.GetProcessesByName(n + id).FirstOrDefault() is { } p) return p; Thread.Sleep(50); } throw new TimeoutException(n); }
    protected static void Until(Func<bool> ok, int ms = 6000) { for (var t = Stopwatch.StartNew(); !ok(); Thread.Sleep(50)) Assert.True(t.ElapsedMilliseconds < ms, "시간 안에 바뀌지 않음"); }
    protected List<Job> Jobs => store.Read<JobList>("jobs.json").Items;
    protected void Put(Job j) => store.Update<JobList, int>("jobs.json", l => { l.Items.Add(j); return 0; });
}

/// <summary>저전력 코어 상한을 걸고 푸는 일</summary>
[Collection("engine")]                                            // 엔진은 PC에 하나만 돈다. 동시에 돌리면 서로의 상한을 되돌린다
public sealed class CapTests : GuardBase
{
    [Fact]
    public void Caps_programs_but_not_the_agent_and_puts_them_back()
    {
        Agent(Work);
        var job = Find("job");
        engine.Tick();
        Assert.Equal(Win32.AllCores, Win32.GetCores(agent!.Id));
        engine.SetGuard(true); engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
        Assert.Equal(Win32.AllCores, Win32.GetCores(agent.Id));
        Assert.Equal(Win32.Normal, Win32.GetPriority(job.Id));
        engine.SetGuard(false);
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
        Assert.True(store.Read<AppState>("state.json") is { Guard: false });
    }

    [Fact]
    public void Caps_again_when_a_program_picks_its_own_cores()
    {
        Agent(Work);
        var job = Find("job");
        engine.SetGuard(true); engine.Tick();
        Win32.SetCores(job.Id, 3);
        engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
        engine.SetGuard(false);
        Assert.Equal((nuint)3, Win32.GetCores(job.Id));                                      // 되돌릴 때는 스스로 고른 값으로
    }

    [Fact]
    public void Moving_the_slider_changes_running_programs_and_still_restores_them()
    {
        Agent(Work);
        var job = Find("job");
        engine.SetGuard(true); engine.Tick();
        foreach (var n in new[] { 2, Win32.CoreCount - 1, 4 })
        {
            engine.SetGuardCores(n); engine.Tick();
            Assert.Equal(Win32.CoreMask(n), Win32.GetCores(job.Id));
        }
        engine.SetGuardCores(Win32.CoreCount); engine.Tick();                                // 끝까지 올리면 코어는 줄이지 않는다
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
        engine.SetGuardCores(4); engine.Tick();
        engine.SetGuard(false);
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
    }

    [Fact]
    public void Old_limit_is_lifted_from_orphans_after_the_slider_moved()
    {
        Agent($"ping -n 3 127.0.0.1 >nul & {Exe("sh")} /c \"ping -n 2 127.0.0.1 >nul & start /b {Exe("job")} -n 600 127.0.0.1\" >nul & ping -n 600 127.0.0.1 >nul");
        engine.SetGuardCores(6); engine.SetGuard(true); engine.Tick();
        Process? job = null;
        Until(() => { engine.Quick(); job ??= All("job").FirstOrDefault(); return job != null && Win32.GetCores(job.Id) == Win32.CoreMask(6); });
        Until(() => All("sh").Length == 0);
        engine.SetGuardCores(3); engine.Tick();
        engine.SetGuard(false);
        Assert.Equal(Win32.AllCores, Win32.GetCores(job!.Id));
    }

    [Fact]
    public void Game_mode_never_goes_above_the_low_power_cores()
    {
        Agent(Work);
        var job = Find("job");
        engine.SetGuard(true);
        foreach (var chosen in new[] { Win32.SaverCount + 4, Win32.CoreCount })                // 높여 둔 경우와 제한 없음
        {
            engine.SetGuardCores(chosen); engine.Tick();
            Assert.Equal(Win32.CoreMask(chosen), Win32.GetCores(job.Id));
            engine.SetMode(Modes.Game); engine.Tick();
            Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
            Assert.True(engine.State.Limited && engine.State.ChosenCores == chosen);           // 정해 둔 값은 바꾸지 않는다
            engine.SetMode(Modes.Normal); engine.Tick();
            Assert.Equal(Win32.CoreMask(chosen), Win32.GetCores(job.Id));                      // 게임이 끝나면 정해 둔 값으로
        }
        engine.SetGuardCores(2); engine.SetMode(Modes.Game); engine.Tick();
        Assert.Equal(Win32.CoreMask(2), Win32.GetCores(job.Id));                               // 더 낮게 두었으면 그대로 쓴다
        engine.SetGuardCores(Win32.CoreCount); engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));                                // 게임 중에 끝까지 올려도 마찬가지
        engine.SetMode(Modes.Normal); engine.SetGuard(false);
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
    }

    [Fact]
    public void Settings_are_kept_and_reset_touches_only_them()
    {
        Assert.True(engine.State.IsDefault);
        engine.SetGuard(true); engine.SetShutdown(true, 45);
        engine.SetGuardCores(999); Assert.Equal(Win32.CoreCount, engine.State.Cores); Assert.False(engine.State.Limited);
        engine.SetGuardCores(4); engine.SetOffPreset(0, 0); engine.SetOffPreset(1, 99 * 60);
        Assert.Equal([1, 24 * 60], engine.State.OffPresets);
        engine.SetOffPreset(0, 90);
        engine.Dispose(); engine = New();                                                    // 앱을 다시 켜도 남는다
        Assert.Equal(4, engine.State.Cores); Assert.Equal([90, 24 * 60], engine.State.OffPresets); Assert.False(engine.State.IsDefault);
        engine.ResetSettings();
        Assert.True(engine.State.IsDefault); Assert.Equal([60, 120], engine.State.OffPresets); Assert.Equal(Win32.SaverCount, engine.State.Cores);
        Assert.True(engine.State is { Guard: true, ShutdownWhenDone: true, ShutdownMinutes: 45 });
    }

    [Fact]
    public void Older_state_files_get_the_default_settings()
    {
        File.WriteAllText(Path.Combine(home, "data", "state.json"), """{"mode":"normal","guard":true}""");
        var s = store.Read<AppState>("state.json");
        Assert.True(s.Guard && s.IsDefault && s.Limited);
    }

    [Fact]
    public void Quick_catches_new_programs_and_frees_orphans()
    {
        Agent($"ping -n 3 127.0.0.1 >nul & {Exe("sh")} /c \"ping -n 2 127.0.0.1 >nul & start /b {Exe("job")} -n 600 127.0.0.1\" >nul & ping -n 600 127.0.0.1 >nul");
        engine.SetGuard(true); engine.Tick();
        Process? job = null;
        Until(() => { engine.Quick(); job ??= All("job").FirstOrDefault(); return job != null && Win32.GetCores(job.Id) == Win32.SaverCores; });
        Until(() => All("sh").Length == 0);       // 실행한 셸이 먼저 끝났다
        engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job!.Id));
        engine.SetGuard(false);
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
    }

    [Fact]
    public void Crash_and_restart_put_cores_back()
    {
        Agent(Work);
        var job = Find("job");
        engine.SetGuard(true); engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
        using (var next = New()) Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));      // 정리하지 못하고 꺼졌다가 다시 켠 상황
        Assert.Equal(default, store.Read<AppState>("state.json").Heartbeat);                 // 정상 종료하면 기다리던 작업이 바로 시작한다
        Assert.True(store.Read<AppState>("state.json").Guard);                               // 켠 상태는 유지된다
    }

    [Fact]
    public void Leaving_game_mode_lifts_the_cap_only_when_the_switch_is_off()
    {
        Agent(Work);
        var job = Find("job");
        engine.SetMode(Modes.Game); engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
        engine.SetMode(Modes.Normal); engine.Tick();
        Assert.Equal(Win32.AllCores, Win32.GetCores(job.Id));
        engine.SetGuard(true); engine.SetMode(Modes.Game); engine.Tick(); engine.SetMode(Modes.Night); engine.Tick();
        Assert.Equal(Win32.SaverCores, Win32.GetCores(job.Id));
        Assert.Equal(Win32.Normal, Win32.GetPriority(job.Id));                               // 낮춘 우선순위는 되돌린다
    }

}

/// <summary>빌드한 훅 실행 파일(dist)과 가짜 AI 두 개로 처음부터 끝까지 확인한다. 실행: $env:AMS_LIVE=1; dotnet test</summary>
[Collection("engine")]
public sealed class GuardLiveTests : GuardBase
{
    [Theory]
    [InlineData("claude", false)]
    [InlineData("codex", false)]
    [InlineData("claude", true)]                                      // 백그라운드로 돌려 결과가 먼저 돌아온 경우
    public void Second_agent_waits_for_the_first(string kind, bool background)
    {
        if (Environment.GetEnvironmentVariable("AMS_LIVE") != "1") return;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "AiModeSwitcher.sln"))) root = root.Parent;
        var hook = Path.Combine(root.FullName, "dist", "ams-hook.exe");
        var rules = new RuleSet { Agents = [new AgentRule { Id = kind, Name = "가짜 AI", Processes = [Path.GetFileName(Exe("ag"))] }], Tools = [new ToolRule { Id = "heavy", Name = "무거운 작업", Class = "build", Shell = @"{cmd}heavy\b" }] };
        File.WriteAllText(Path.Combine(home, "rules", "default-rules.json"), System.Text.Json.JsonSerializer.Serialize(rules, Store.Json));
        engine.ReloadRules(); engine.SetGuard(true); engine.Tick();
        Process Start(string name, string work)
        {
            File.WriteAllText(Path.Combine(home, name + ".json"), new JsonObject { ["session_id"] = name, ["cwd"] = home, ["tool_name"] = "Bash", ["tool_use_id"] = name, ["tool_input"] = new JsonObject { ["command"] = "heavy " + name } }.ToJsonString());
            File.WriteAllText(Path.Combine(home, name + ".cmd"), $"@\"{hook}\" {kind} PreToolUse wait < {name}.json > {name}.out\r\n@echo.> {name}.started\r\n{work}\r\n@\"{hook}\" {kind} PostToolUse < {name}.json > nul\r\n@ping -n 60 127.0.0.1 > nul\r\n");
            var i = new ProcessStartInfo(Exe("ag"), $"/c \"{Path.Combine(home, name + ".cmd")}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = home };
            i.Environment["AMS_HOME"] = home;
            return Process.Start(i)!;
        }
        bool Began(string name) => File.Exists(Path.Combine(home, name + ".started"));
        void Watch(Func<bool> ok, int ms) => Until(() => { engine.Tick(); engine.Quick(); return ok(); }, ms);

        var burn = $"{Exe("sh")} /c \"for /L %%i in (0,0,1) do @rem\"";
        Start("a", background ? $"@start /b {burn}" : $"@{burn}");
        Watch(() => Began("a"), 5000);
        Start("b", "@rem");
        Watch(() => Jobs.Any(j => j.Session == "b" && j.Started == null), 5000);
        for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 5000; Thread.Sleep(100)) { engine.Tick(); engine.Quick(); }
        Assert.False(Began("b"));                                     // 앞 작업이 도는 동안 기다린다
        Assert.All(All("sh"), p => Assert.Equal(Win32.SaverCores, Win32.GetCores(p.Id)));
        foreach (var p in All("sh")) p.Kill();
        Watch(() => Began("b"), 6000);                                // 끝나면 스스로 시작한다
        Assert.Equal("{}", File.ReadAllText(Path.Combine(home, "b.out")).Trim());
    }
}

/// <summary>끝난 작업의 자리를 비우는 일</summary>
[Collection("engine")]
public sealed class PlaceTests : GuardBase
{
    [Fact]
    public void Background_job_keeps_its_place_until_it_goes_quiet()
    {
        engine.SetGuard(true);
        Agent($"ping -n 2 127.0.0.1 >nul & {Exe("sh")} /c \"for /L %i in (0,0,1) do @rem\"");
        engine.Tick();
        var at = DateTimeOffset.Now;
        Put(new Job { Id = "bg", Name = "빌드", Session = "s", AgentPid = agent!.Id, Shell = true, At = at, Seen = at, Started = at });
        var busy = Find("sh");
        store.Update<JobList, int>("jobs.json", l => { l.Items[0].Returned = DateTimeOffset.Now; return 0; });   // 백그라운드라 결과는 바로 돌아왔다
        for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 5500; Thread.Sleep(250)) engine.Quick();
        Assert.Single(Jobs);                                                                 // 아직 CPU를 쓰고 있다
        Assert.Contains(engine.Tick().Tasks, t => t.Status.StartsWith("실행 중"));
        busy.Kill();
        Until(() => { engine.Quick(); return Jobs.Count == 0; });
    }

    [Fact]
    public void Heavy_program_started_inside_a_script_takes_the_place()
    {
        engine.SetGuard(true);
        Agent($"{Exe("sh")} /c \"for /L %i in (0,0,1) do @rem\"");
        var burn = Find("sh");
        engine.Tick(); Thread.Sleep(1200);
        Assert.Contains(engine.Tick().Tasks, t => t.Title == "숨은 작업" && t.Status.StartsWith("실행 중"));
        engine.Tick();
        Assert.Single(Jobs);
        burn.Kill();
        Until(() => { engine.Quick(); return Jobs.Count == 0; });
    }

    [Fact]
    public void Idle_leftovers_do_not_hold_the_place()
    {
        engine.SetGuard(true);
        Agent($"ping -n 2 127.0.0.1 >nul & {Work}");
        engine.Tick();
        var at = DateTimeOffset.Now;
        Put(new Job { Id = "fg", Session = "s", AgentPid = agent!.Id, Shell = true, At = at, Started = at });
        var job = Find("job");
        engine.Quick();
        Assert.Single(Jobs);                                                                 // 끝 신호가 없으면 실행 중으로 본다
        store.Update<JobList, int>("jobs.json", l => { l.Items[0].Returned = DateTimeOffset.Now; return 0; });
        Until(() => { engine.Quick(); return Jobs.Count == 0; });                            // 떠 있기만 한 빌드 서버 같은 것
        Assert.False(job.HasExited);
    }

    [Fact]
    public void Lost_jobs_are_cleared()
    {
        var now = DateTimeOffset.Now;
        engine.Dispose();
        engine = new Engine(store, () => []) { SelfPid = -1, Clock = () => now };
        engine.SetGuard(true);
        Agent(Work);
        Find("job");
        now = DateTimeOffset.Now.AddSeconds(1);                                                          // 이미 떠 있던 프로그램은 이 작업의 것이 아니다
        engine.Tick();
        Put(new Job { Id = "gone", AgentPid = 999999, Shell = true, At = now, Started = now });          // 닫힌 세션
        Put(new Job { Id = "asked", AgentPid = agent!.Id, Shell = true, At = now, Started = now });      // 승인을 기다리느라 시작하지 못한 명령
        Put(new Job { Id = "tool", AgentPid = agent.Id, At = now, Started = now });                      // MCP 도구는 프로그램을 새로 띄우지 않는다
        engine.Tick();
        Assert.Equal(["asked", "tool"], Jobs.Select(x => x.Id));
        now += TimeSpan.FromSeconds(61); engine.Tick();
        Assert.Equal(["tool"], Jobs.Select(x => x.Id));
        now += TimeSpan.FromMinutes(30); engine.Tick();
        Assert.Empty(Jobs);
        Put(new Job { Id = "stuck", AgentPid = agent.Id, Shell = true, At = now, Started = DateTimeOffset.Now.AddMinutes(-1) });   // 아무것도 하지 않고 기다리는 스크립트
        engine.Tick();
        Assert.Single(Jobs);
        now += TimeSpan.FromSeconds(61); engine.Tick();
        Assert.Empty(Jobs);
    }

    [Fact]
    public void Waiting_jobs_can_start_now()
    {
        engine.SetGuard(true);
        Agent(Work);
        engine.Tick();
        var at = DateTimeOffset.Now;
        Put(new Job { Id = "one", Name = "빌드", Project = "demo", AgentPid = agent!.Id, At = at, Started = at });
        Put(new Job { Id = "two", Name = "Blender", Project = "demo", AgentPid = agent.Id, At = at, Seen = at });
        var row = engine.Tick().Tasks.Single(t => t.Key == "two");
        Assert.Equal(("대기 1번, demo", TaskAction.RunNow), (row.Status, row.Action));
        engine.RunNow(row.Key);
        Assert.True(Jobs.Single(x => x.Id == "two").Go);
        engine.SetGuard(false);
        Assert.DoesNotContain(engine.Tick().Tasks, t => t.Action == TaskAction.RunNow);
    }
}
