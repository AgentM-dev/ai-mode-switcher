using System.Diagnostics;
using System.Runtime.InteropServices;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>
/// 가짜 게임(문자표 복사본)과 가짜 AI(cmd 복사본)로 게임 모드 전체 흐름을 확인한다. 작은 창이 잠깐 뜬다.
/// 실행: $env:AMS_LIVE=1; dotnet test
/// 규칙에 가짜 AI만 넣으므로 실제 AI 작업은 건드리지 않는다.
/// </summary>
[Collection("engine")]
public sealed class LiveTests : IDisposable
{
    [DllImport("user32")] static extern bool IsIconic(nint h);
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-live-" + Guid.NewGuid().ToString("N"));
    readonly List<Process> started = [];

    string Copy(string name, string from) { var to = Path.Combine(home, name); File.Copy(Path.Combine(Environment.SystemDirectory, from), to, true);
        foreach (var lang in new[] { "ko-KR", "en-US" })     // 창 문구 파일이 옆에 있어야 실행된다
        {
            var mui = Path.Combine(Environment.SystemDirectory, lang, from + ".mui");
            if (!File.Exists(mui)) continue;
            Directory.CreateDirectory(Path.Combine(home, lang));
            File.Copy(mui, Path.Combine(home, lang, name + ".mui"), true);
        }
        return to;
    }
    Process Start(string exe, string args = "", bool window = false)
    {
        var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = window, CreateNoWindow = !window, WindowStyle = window ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden })!;
        started.Add(p);
        return p;
    }
    static Process? Find(string name) => Process.GetProcessesByName(name).FirstOrDefault();
    static T Wait<T>(Func<T?> f) where T : class { for (var i = 0; i < 60; i++) { if (f() is { } x) return x; Thread.Sleep(100); } throw new TimeoutException(); }

    public void Dispose()
    {
        foreach (var n in new[] { "amsagent", "amsheavy", "amsgame", "amswindow" }) foreach (var p in Process.GetProcessesByName(n)) try { p.Kill(true); p.WaitForExit(2000); } catch { }
        try { Directory.Delete(home, true); } catch { }
    }

    [Fact]
    public void Full_game_cycle()
    {
        if (Environment.GetEnvironmentVariable("AMS_LIVE") != "1") return;
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        var store = new Store(home);
        File.WriteAllText(Path.Combine(home, "rules", "default-rules.json"), System.Text.Json.JsonSerializer.Serialize(new RuleSet
        {
            Agents = [new AgentRule { Id = "fake", Name = "가짜 AI", Processes = ["amsagent.exe"] }],
            Tools = [new ToolRule { Id = "heavy", Name = "무거운 작업", Class = "gpu", Processes = ["amsheavy.exe"] }],
            Games = new GameRules { Extra = ["amsgame.exe"] },
            Limits = new Limits { GameExitSeconds = 1, AnswerSeconds = 1 },
        }, Store.Json));
        var agentExe = Copy("amsagent.exe", "cmd.exe"); var heavyExe = Copy("amsheavy.exe", "ping.exe");
        var gameExe = Copy("amsgame.exe", "charmap.exe"); var windowExe = Copy("amswindow.exe", "charmap.exe");

        var agent = Start(agentExe, $"/c \"\"{heavyExe}\" -n 600 127.0.0.1 >nul\"");
        var heavy = Wait(() => Find("amsheavy"));
        using var engine = new Engine(store, () => []) { SelfPid = -1 };
        Assert.Equal(Modes.Normal, engine.Tick().State.Mode);
        Assert.Equal(Win32.Normal, Win32.GetPriority(heavy.Id));

        // 1) 게임을 켜면 자동 전환되고, 처음 보는 게임은 고사양으로 본다
        var game = Start(gameExe, "", true);
        Wait(() => { game.Refresh(); return game.MainWindowHandle != 0 ? game : null; });
        var v = engine.Tick();
        Assert.Equal((Modes.Game, Tiers.Heavy), (v.State.Mode, v.State.Tier));
        // 2) 담당 세션이 없는 무거운 작업은 멈추고 우선순위를 낮춘다
        Assert.Equal(Win32.Idle, Win32.GetPriority(heavy.Id));
        Assert.Equal(Win32.BelowNormal, Win32.GetPriority(agent.Id));
        Assert.Contains(engine.Tick().Tasks, t => t.Title == "무거운 작업" && t.Status == "일시정지");
        Assert.Equal(Win32.Normal, Win32.GetPriority(game.Id));      // 게임은 그대로

        // 3) AI가 띄운 창은 뒤로 보내고, 사용자가 연 창은 그대로 둔다
        Start(agentExe, $"/c \"\"{windowExe}\"\"");
        var w = Wait(() => Find("amswindow") is { } p && p.MainWindowHandle != 0 ? p : null);
        engine.OnForeground(game.MainWindowHandle);
        engine.OnForeground(w.MainWindowHandle);
        Thread.Sleep(500);
        Assert.True(IsIconic(w.MainWindowHandle));
        Assert.False(IsIconic(game.MainWindowHandle));

        // 4) 가벼운 게임으로 바꾸면 다시 진행한다
        engine.SetTier(Tiers.Light);
        Assert.DoesNotContain(engine.Tick().Tasks, t => t.Status == "일시정지");
        Assert.Contains("amsgame.exe", RuleSet.Load(store).Games.Light);

        // 5) 게임을 끄면 일반 모드로 돌아오고 우선순위를 되돌린다
        game.Kill(); game.WaitForExit();
        engine.Tick(); Thread.Sleep(1300);
        Assert.Equal(Modes.Normal, engine.Tick().State.Mode);
        Assert.Equal(Win32.Normal, Win32.GetPriority(heavy.Id));

        // 6) AI가 끝난 뒤 남은 프로세스만 정리 대상이 된다 (amsheavy는 정리 목록에 없는 이름이라 남는다)
        agent.Kill(); agent.WaitForExit();
        engine.Tick(); engine.CleanNow();
        Assert.False(heavy.HasExited);
    }

    [Fact]
    public void Asks_session_then_ends_or_pauses()
    {
        if (Environment.GetEnvironmentVariable("AMS_LIVE") != "1") return;
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        var store = new Store(home);
        File.WriteAllText(Path.Combine(home, "rules", "default-rules.json"), System.Text.Json.JsonSerializer.Serialize(new RuleSet
        {
            Agents = [new AgentRule { Id = "fake", Name = "가짜 AI", Processes = ["amsagent.exe"] }],
            Tools = [new ToolRule { Id = "heavy", Name = "무거운 작업", Class = "gpu", Processes = ["amsheavy.exe"] }],
        }, Store.Json));
        var agent = Start(Copy("amsagent.exe", "cmd.exe"), $"/c \"\"{Copy("amsheavy.exe", "ping.exe")}\" -n 600 127.0.0.1 >nul\"");
        var heavy = Wait(() => Find("amsheavy"));
        store.Write("sessions.json", new SessionList { Items = { ["s"] = new SessionInfo { Id = "s", Agent = "fake", AgentPid = agent.Id, State = "working", LastSeen = DateTimeOffset.Now } } });
        using var engine = new Engine(store, () => []) { SelfPid = -1 };
        engine.SetMode(Modes.Game); engine.SetTier(Tiers.Heavy);
        engine.Tick();
        var ask = Assert.Single(store.Read<AskList>("asks.json").Items);
        Assert.Equal(heavy.Id, ask.Pid);
        engine.Tick();
        Assert.False(heavy.HasExited);                               // 답을 기다리는 동안은 그대로 둔다
        store.Update<AskList, int>("asks.json", l => { l.Items[0].Answer = "release"; return 0; });
        engine.Tick();
        Assert.True(heavy.WaitForExit(3000));                        // 필요 없다고 답하면 바로 종료
    }
}
