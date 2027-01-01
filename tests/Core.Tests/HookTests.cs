using System.Text.Json.Nodes;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

public sealed class HookTests : IDisposable
{
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-test-" + Guid.NewGuid().ToString("N"));
    // 임시 폴더는 "되돌릴 수 있는 범위"라서, 프로젝트 경계 시험에는 실제로 없는 경로를 쓴다
    const string Project = @"Q:\work\demo";
    readonly Store store;
    readonly RuleSet rules;
    static readonly DateTimeOffset Now = DateTimeOffset.Now;

    public HookTests()
    {
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        store = new Store(home);
        rules = RuleSet.Load(store);
    }
    public void Dispose() => Directory.Delete(home, true);

    AppState State(string mode, string tier = Tiers.Light, int vram = 10000, double cpu = 10, int ram = 16000) =>
        new() { Mode = mode, Tier = tier, Game = "테스트 게임", Epoch = 5, Heartbeat = Now, FreeVramMb = vram, CpuPercent = cpu, FreeRamMb = ram };

    JsonObject Run(AppState st, string evt, string tool = "Bash", object? input = null, string agent = "claude", string session = "s1", string last = "")
    {
        var args = input is string c ? new JsonObject { [agent == "antigravity" ? "CommandLine" : "command"] = c } : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(input ?? new { }))!.AsObject();
        var json = agent == "antigravity"
            ? new JsonObject { ["conversationId"] = session, ["cwd"] = Project, ["toolCall"] = new JsonObject { ["name"] = tool, ["args"] = args } }
            : new JsonObject { ["session_id"] = session, ["cwd"] = Project, ["tool_name"] = tool, ["tool_input"] = args, ["last_assistant_message"] = last };
        return new HookEngine(store, rules, st, @"D:\x\ams-hook.exe", Now).Run(HookInput.Parse(agent, evt, json.ToJsonString()));
    }
    static bool Denied(JsonObject o) => (string?)o["hookSpecificOutput"]?["permissionDecision"] == "deny" || (string?)o["decision"] == "deny";
    static string Reason(JsonObject o) => (string?)o["hookSpecificOutput"]?["permissionDecisionReason"] ?? (string?)o["reason"] ?? "";

    [Theory]
    [InlineData("git push origin main")]
    [InlineData("cd x && git -C D:/a push")]
    [InlineData("git reset --hard HEAD~1")]
    [InlineData("git clean -fd")]
    [InlineData("gh pr create --fill")]
    [InlineData("npm publish")]
    [InlineData("npx vercel --prod")]
    [InlineData("curl -X POST https://example.com -d a=b")]
    [InlineData("rm -rf /d/other")]
    [InlineData("rm -rf ../other")]
    [InlineData("rm -rf ~/Documents")]
    [InlineData("rm -rf $TARGET")]
    [InlineData("rm -rf .")]
    [InlineData("rm -rf *")]
    [InlineData("rm -rf .git")]
    [InlineData("Remove-Item -Recurse -Force C:\\Users\\a")]
    [InlineData("powershell -Command \"Remove-Item C:\\x\"")]
    [InlineData("bash -c \"git push\"")]
    [InlineData("find . -name x -delete")]
    [InlineData("Get-ChildItem C:\\x | Remove-Item")]
    [InlineData("shutdown /s")]
    [InlineData("format D: /q")]
    public void Night_holds_irreversible(string cmd)
    {
        Assert.True(Denied(Run(State(Modes.Night), "PreToolUse", input: cmd)), cmd);
        Assert.Single(store.Read<PendingList>("pending.json").Items);
    }

    [Theory]
    [InlineData("git commit -m \"prepare git push\"")]
    [InlineData("git status")]
    [InlineData("git checkout -b feature")]
    [InlineData("npm install")]
    [InlineData("npm test")]
    [InlineData("rm -rf dist")]
    [InlineData("rm -f ./a.txt 2>/dev/null")]
    [InlineData("Remove-Item -Recurse -Force -ErrorAction SilentlyContinue dist")]
    [InlineData("curl http://localhost:3000 -X POST -d a")]
    [InlineData("curl -s https://example.com")]
    [InlineData("grep -rn \"rm -rf\" docs")]
    [InlineData("npm run format")]
    [InlineData("Get-Process | Format-List Name,Id")]
    [InlineData("Get-Process | format-table")]
    [InlineData("dotnet build")]
    public void Night_allows_reversible(string cmd) => Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", input: cmd)), cmd);

    [Fact]
    public void Night_holds_writes_outside_project()
    {
        Assert.True(Denied(Run(State(Modes.Night), "PreToolUse", "Write", new { file_path = @"C:\Windows\x.txt", content = "a" })));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", "Write", new { file_path = Project + @"\a.txt", content = "a" })));
        Assert.True(Denied(Run(State(Modes.Night), "PreToolUse", "apply_patch", "*** Begin Patch\n*** Update File: ../../etc/a\n", "codex")));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", "apply_patch", "*** Begin Patch\n*** Update File: src/a.ts\n", "codex")));
    }

    [Fact]
    public void Night_holds_external_mcp_but_not_reads()
    {
        Assert.True(Denied(Run(State(Modes.Night), "PreToolUse", "mcp__claude_ai_Notion__notion-create-pages", new { })));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", "mcp__claude_ai_Notion__notion-fetch", new { })));
        Assert.True(Denied(Run(State(Modes.Night), "PreToolUse", "mcp__coplay-mcp__generate_3d_model_from_text", new { })));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", "mcp__blender__object", new { })));
    }

    [Theory]
    [InlineData("claude", "AskUserQuestion")]
    [InlineData("codex", "request_user_input")]
    [InlineData("antigravity", "ask_question")]
    public void Night_answers_with_recommended_and_logs(string agent, string tool)
    {
        var q = new { questions = new[] { new { question = "저장 방식?", options = new[] { new { label = "DB", description = "빠름" }, new { label = "JSON (Recommended)", description = "단순함" } } } } };
        var r = Run(State(Modes.Night), "PreToolUse", tool, q, agent);
        Assert.Contains("저장 방식? → JSON (Recommended)", Reason(r));
        var log = Assert.Single(store.ReadLogs(1), x => x.Kind == "decision");
        Assert.Contains("단순함", log.Reason);
    }

    [Fact]
    public void Night_question_options_may_be_plain_strings() =>
        Assert.Contains("→ B 추천", Reason(Run(State(Modes.Night), "PreToolUse", "ask_question", new { questions = new[] { new { question = "q", options = new[] { "A", "B 추천" } } } }, "antigravity")));

    [Fact]
    public void Night_stop_continues_on_question_with_cap()
    {
        for (var i = 0; i < rules.Limits.NightContinues; i++)
            Assert.Equal("block", (string?)Run(State(Modes.Night), "Stop", last: "두 방식이 있습니다. 어느 쪽으로 진행할까요?")["decision"]);
        Assert.Empty(Run(State(Modes.Night), "Stop", last: "진행할까요?"));
        Run(State(Modes.Night), "UserPromptSubmit");
        Assert.NotEmpty(Run(State(Modes.Night), "Stop", last: "진행할까요?"));
    }

    [Theory]
    [InlineData("작업을 마쳤습니다. 테스트 12개가 통과했습니다.", false)]
    [InlineData("이대로 제작을 시작할까요?", true)]
    [InlineData("원하는 쪽을 알려주세요.", true)]
    [InlineData("Should I continue with option A", true)]
    [InlineData("```\nif (a ?? b)\n```\n완료했습니다.", false)]
    public void Detects_questions(string text, bool yes) => Assert.Equal(yes, HookEngine.LooksLikeQuestion(text));

    [Fact]
    public void Stop_does_nothing_outside_night()
    {
        Assert.Empty(Run(State(Modes.Normal), "Stop", last: "진행할까요?"));
        Assert.Empty(Run(State(Modes.Game), "Stop", last: "진행할까요?"));
    }

    [Fact]
    public void Night_asks_for_a_report_in_the_last_answer_that_is_not_a_question()
    {
        var engine = new HookEngine(store, rules, State(Modes.Night), "x", Now);
        Assert.Contains("보류한 일", engine.ModeText());
        Assert.Contains("보류한 일", Reason(Run(State(Modes.Night), "PreToolUse", input: "git push")));
        Assert.Empty(Run(State(Modes.Night), "Stop", last: "끝낸 일: 로그인 오류 수정\n확인한 증거: 테스트 12개 통과\n보류한 일: git push"));
    }

    [Fact]
    public void Usage_limit_is_not_shown_as_working()
    {
        string After(string evt, string error = "", string agent = "")
        {
            var json = new JsonObject { ["session_id"] = "s1", ["cwd"] = Project, ["error"] = error, ["agent_id"] = agent };
            Assert.Empty(new HookEngine(store, rules, State(Modes.Normal), "x", Now).Run(HookInput.Parse("claude", evt, json.ToJsonString())));
            return store.Read<SessionList>("sessions.json").Items["s1"].State;
        }
        Assert.Equal("working", After("UserPromptSubmit"));
        Assert.Equal("working", After("StopFailure", "rate_limit", "sub1"));
        Assert.Equal("limited", After("StopFailure", "rate_limit"));
        Assert.Equal("limited", After("SubagentStop", agent: "sub1"));
        Assert.Equal("working", After("UserPromptSubmit"));
        Assert.Equal("idle", After("StopFailure", "server_error"));
    }

    [Fact]
    public void Permission_requests()
    {
        static string? B(JsonObject o) => (string?)o["hookSpecificOutput"]?["decision"]?["behavior"];
        Assert.Equal("allow", B(Run(State(Modes.Night), "PermissionRequest", input: "npm install")));
        Assert.Equal("deny", B(Run(State(Modes.Night), "PermissionRequest", input: "git push")));
        Assert.Equal("deny", B(Run(State(Modes.Night), "PermissionRequest", "mcp__unknown__thing", new { })));
        var plan = Run(State(Modes.Night), "PermissionRequest", "ExitPlanMode", new { plan = "p" });
        Assert.Equal("p", (string?)plan["hookSpecificOutput"]?["decision"]?["updatedInput"]?["plan"]);
        Assert.Empty(Run(State(Modes.Game), "PermissionRequest", input: "npm install"));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Unity\\Hub\\Editor\\6000.3.6f1\\Editor\\Unity.exe\" -runTests -projectPath .", "Unity.exe\" -batchmode -runTests")]
    [InlineData("blender a.blend --python x.py", "blender -b a.blend --python x.py")]
    [InlineData("\"C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe\" a.blend -P x.py", "blender.exe\" -b a.blend -P x.py")]
    [InlineData("npx playwright test --headed", "playwright test")]
    [InlineData("npm run dev -- --open", "npm run dev --")]
    public void Game_suggests_headless(string cmd, string expect)
    {
        var r = Run(State(Modes.Game), "PreToolUse", input: cmd);
        Assert.True(Denied(r));
        Assert.Contains(expect, Reason(r));
        Assert.Empty(store.Read<PendingList>("pending.json").Items);
    }

    [Theory]
    [InlineData("Unity.exe -projectPath .")]
    [InlineData("start https://example.com")]
    [InlineData("Start-Process notepad")]
    [InlineData("blender a.blend")]
    [InlineData("ego-browser nodejs -e \"1\"")]
    [InlineData("orca computer click")]
    public void Game_defers_windows(string cmd)
    {
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", input: cmd)), cmd);
        Assert.Equal("deferred", Assert.Single(store.Read<PendingList>("pending.json").Items).Kind);
    }

    [Theory]
    [InlineData("blender --version")]
    [InlineData("\"C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe\" --help")]
    [InlineData("git log --oneline")]
    [InlineData("echo start building")]
    public void Game_allows_harmless(string cmd) => Assert.False(Denied(Run(State(Modes.Game, Tiers.Heavy), "PreToolUse", input: cmd)), cmd);

    [Fact]
    public void Game_blocks_browser_tools_night_does_not()
    {
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", "mcp__claude-in-chrome__navigate", new { })));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", "mcp__claude-in-chrome__navigate", new { })));
        Assert.False(Denied(Run(State(Modes.Night), "PreToolUse", input: "start https://example.com")));
    }

    [Fact]
    public void Game_gpu_depends_on_tier_and_vram()
    {
        const string c = "blender -b a.blend -f 1";
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", input: c)));
        Assert.True(Denied(Run(State(Modes.Game, vram: 2000), "PreToolUse", input: c)));
        Assert.True(Denied(Run(State(Modes.Game, Tiers.Heavy), "PreToolUse", input: c)));
    }

    [Fact]
    public void Game_runs_one_build_at_a_time()
    {
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", input: "npm run build")));
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", input: "cargo build", session: "s2")));
        Run(State(Modes.Game), "PostToolUse", input: "git status");
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", input: "cargo build", session: "s2")));     // 다른 명령이 끝났다고 자리가 비지 않는다
        store.Write("jobs.json", new JobList());                                                         // 앱이 끝난 것을 확인하고 비운 상태
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", input: "cargo build", session: "s2")));
        Assert.True(Denied(Run(State(Modes.Game, Tiers.Heavy, cpu: 80), "PreToolUse", input: "cargo build", session: "s3")));
    }

    [Fact]
    public void Game_limits_subagents()
    {
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", "Agent", new { })));
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", "spawn_agent", new { }, "codex", "c")));
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", "invoke_subagent", new { }, "antigravity", "g")));
        Run(State(Modes.Game), "SubagentStop");
        Assert.False(Denied(Run(State(Modes.Game), "PreToolUse", "Agent", new { })));
        Assert.True(Denied(Run(State(Modes.Game, Tiers.Heavy), "PreToolUse", "Agent", new { }, session: "z")));
    }

    [Fact]
    public void Normal_and_stale_states_never_interfere()
    {
        Assert.Empty(Run(State(Modes.Normal), "PreToolUse", input: "git push"));
        var dead = State(Modes.Game); dead.Heartbeat = Now.AddMinutes(-5);
        Assert.Empty(Run(dead, "PreToolUse", input: "start https://example.com"));
        var old = State(Modes.Night); old.Heartbeat = Now.AddHours(-13);
        Assert.Empty(Run(old, "PreToolUse", input: "git push"));
    }

    [Fact]
    public void Announces_once_per_change()
    {
        static string Ctx(JsonObject o) => (string?)o["hookSpecificOutput"]?["additionalContext"] ?? "";
        Assert.Equal("", Ctx(Run(State(Modes.Normal), "PostToolUse")));
        var night = State(Modes.Night); night.Epoch = 6;
        Assert.Contains("야간 모드", Ctx(Run(night, "PostToolUse")));
        Assert.Equal("", Ctx(Run(night, "PostToolUse")));
        var back = State(Modes.Normal); back.Epoch = 7;
        Assert.Contains("지금은 일반 모드", Ctx(Run(back, "UserPromptSubmit")));
        var ag = Run(night, "PreInvocation", agent: "antigravity", session: "g");
        Assert.Contains("야간 모드", (string?)ag["injectSteps"]?[0]?["systemMessage"]?["systemMessage"]);
    }

    [Fact]
    public void Subagents_do_not_use_up_the_announcement()
    {
        string Tell(AppState st, string sub = "", string evt = "PostToolUse")
        {
            var json = new JsonObject { ["session_id"] = "p", ["cwd"] = Project, ["tool_name"] = "Bash", ["tool_input"] = new JsonObject { ["command"] = "ls" }, ["agent_id"] = sub };
            return (string?)new HookEngine(store, rules, st, @"D:\x\ams-hook.exe", Now).Run(HookInput.Parse("claude", evt, json.ToJsonString()))["hookSpecificOutput"]?["additionalContext"] ?? "";
        }
        var day = State(Modes.Normal);
        Assert.NotEqual("", Tell(day, evt: "SessionStart"));
        Assert.Equal("", Tell(day, "a"));
        Assert.Equal("", Tell(day, "b"));
        var night = State(Modes.Night); night.Epoch = 6;
        Assert.Contains("야간 모드", Tell(night, "a"));
        Assert.Equal("", Tell(night, "a"));
        Assert.Contains("야간 모드", Tell(night));                     // 서브 에이전트가 먼저 받았어도 본 세션이 받는다
        Assert.Equal("", Tell(night));
        Assert.Contains("야간 모드", Tell(night, "b"));                // 함께 돌던 다른 서브 에이전트도 받는다
        Assert.Equal("", Tell(night, "c"));                            // 모드가 바뀐 뒤에 시작한 것에는 되풀이하지 않는다
        Tell(night, "a", "SubagentStop");
        Assert.Equal(["b", "c"], store.Read<SessionList>("sessions.json").Items["p"].SubTold.Keys.Order());
    }

    [Fact]
    public void Deferred_work_goes_to_the_current_terminal()
    {
        void Hook(string mode, string evt, string terminal, string cmd = "ls") => new HookEngine(store, rules, State(mode), @"D:\x\ams-hook.exe", Now).Run(HookInput.Parse("claude", evt,
            new JsonObject { ["session_id"] = "t", ["cwd"] = Project, ["tool_name"] = "Bash", ["tool_input"] = new JsonObject { ["command"] = cmd } }.ToJsonString()), 1, terminal);
        Hook(Modes.Game, "PreToolUse", "old", "start https://example.com");
        var p = store.Read<PendingList>("pending.json").Items.Single();
        string? Target() => store.Read<SessionList>("sessions.json").TerminalOf(p);
        Assert.Equal("old", Target());
        Hook(Modes.Normal, "SessionStart", "new");                     // 다른 터미널에서 이어서 열었다
        Assert.Equal("new", Target());
        Hook(Modes.Normal, "SessionEnd", "new");                       // 끝난 세션의 터미널에는 보내지 않는다
        Assert.Null(Target());
        store.Write("sessions.json", new SessionList());
        Assert.Equal("old", Target());
    }

    [Fact]
    public void Only_game_mode_limits_windows()
    {
        const string ok = "창을 띄우거나 앞으로 가져와 작업해도 됩니다";
        string Start(string mode, string evt = "SessionStart", string agent = "claude", string id = "w") => Run(State(mode), evt, agent: agent, session: id).ToJsonString(Store.Json);
        Assert.Contains(ok, Start(Modes.Night));
        Assert.Contains(ok, Start(Modes.Normal));                      // 새 세션에도 알린다
        Assert.Contains(ok, Start(Modes.Normal, "PreInvocation", "antigravity", "g"));
        Assert.DoesNotContain(ok, Start(Modes.Normal, "PreInvocation", "antigravity", "g"));
        Assert.DoesNotContain(ok, Start(Modes.Game));
        Assert.Contains("창을 띄우거나 화면을 조작하지 말고", Start(Modes.Game));
        Assert.Contains("제한은 해제", Start(Modes.Normal));           // 게임 중이던 세션을 일반 모드에서 재개
    }

    [Theory]
    [InlineData("start https://example.com")]
    [InlineData("Start-Process notepad")]
    [InlineData("blender a.blend --python x.py")]
    [InlineData("npx playwright test --headed")]
    [InlineData("orca computer click")]
    public void Windows_open_freely_outside_game(string cmd)
    {
        Assert.Empty(Run(State(Modes.Normal), "PreToolUse", input: cmd));
        Assert.Empty(Run(State(Modes.Night), "PreToolUse", input: cmd));
        Assert.True(Denied(Run(State(Modes.Game), "PreToolUse", input: cmd)), cmd);
    }

    [Fact]
    public void Asks_only_the_owning_session_once()
    {
        store.Write("asks.json", new AskList { Items = [new ProcessAsk { Pid = 777, Name = "blender.exe", Session = "s1" }] });
        Run(State(Modes.Game), "PostToolUse", session: "s2");
        Assert.DoesNotContain("777", Run(State(Modes.Game), "PostToolUse", session: "s2").ToJsonString());
        Assert.Contains("777", Run(State(Modes.Game), "PostToolUse").ToJsonString());
        Assert.DoesNotContain("777", Run(State(Modes.Game), "PostToolUse").ToJsonString());
    }

    [Fact]
    public void Secrets_are_masked_in_records()
    {
        Run(State(Modes.Night), "PreToolUse", input: "curl -X POST https://a.b -H \"Authorization: Bearer abcdef123456\" -d token=zzz999");
        var w = store.Read<PendingList>("pending.json").Items[0].What;
        Assert.DoesNotContain("abcdef123456", w);
        Assert.DoesNotContain("zzz999", w);
    }

    [Fact]
    public void Deferred_work_shows_what_and_why()
    {
        Run(State(Modes.Game), "PreToolUse", input: new { command = "ego-browser nodejs", description = "결제 화면 확인 token=zzz999" });
        Run(State(Modes.Game), "PreToolUse", input: "cd /d/a && ego-browser nodejs a.mjs");
        Run(State(Modes.Game), "PreToolUse", input: "orca computer click", session: "s2");
        var open = store.Read<PendingList>("pending.json").Items;
        var rows = Engine.DeferredRows(open, false, p => p.Session == "s1" ? "쇼핑몰 만들기" : "").ToList();
        Assert.Equal(["s1", "s2"], rows.Select(r => r.Key));
        Assert.Equal(("demo 미룬 작업 2개", "쇼핑몰 만들기", "이어서 진행"), (rows[0].Title, rows[0].Session, rows[0].Button));
        Assert.Equal(["ego-browser nodejs a.mjs", "결제 화면 확인 token=***"], rows[0].Notes.Select(n => n.What).Order(StringComparer.Ordinal));
        Assert.All(rows.SelectMany(r => r.Notes), n => Assert.Contains("게임 화면", n.Why));
        Assert.All(Engine.DeferredRows(open, true, _ => ""), r => Assert.Equal("", r.Button));      // 게임 중에는 이어갈 수 없다
        Assert.Empty(Engine.DeferredRows([new Pending { Kind = "held" }], false, _ => ""));
    }

    [Theory]
    [InlineData("blender a.blend", "blender a.blend")]
    [InlineData("P=\"/c/a b/x\"; cd $P; ego-browser nodejs <<'EOF' 2>&1 | tail -1\nconst a = 1;\nEOF", "ego-browser nodejs <<'EOF' 2>&1 | tail -1")]
    [InlineData("cd 'D:/my work' && npm run dev", "npm run dev")]
    [InlineData("$s=\"C:\\a\"; $b = 'x'\nSet-Location $s; node a.mjs", "node a.mjs")]
    [InlineData("FOO=1 npm test", "FOO=1 npm test")]
    [InlineData("cd /d/a;", "cd /d/a;")]
    public void Gist_skips_setup(string command, string expect) => Assert.Equal(expect, Engine.Gist(command));

    [Fact]
    public void Installer_keeps_other_hooks_and_is_reversible()
    {
        var user = Path.Combine(home, "user");
        var exe = Path.Combine(home, "ams-hook.exe"); File.WriteAllText(exe, "");
        var seeds = new Dictionary<string, string>
        {
            ["claude"] = """{"model":"한글","hooks":{"Stop":[{"hooks":[{"type":"command","command":"orca"}]}]}}""",
            ["codex"] = """{"hooks":{"Stop":[{"hooks":[{"type":"command","command":"orca"}]}]}}""",
            ["antigravity"] = """{"orca-status":{"Stop":[]}}""",
        };
        var ins = new Installer(store, user, exe);
        foreach (var (a, json) in seeds)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ins.FileOf(a))!);
            File.WriteAllText(ins.FileOf(a), json);
            ins.Connect(a); ins.Connect(a);
            Assert.True(ins.Connected(a));
            ins.Disconnect(a);
            Assert.False(ins.Connected(a));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(File.ReadAllText(ins.FileOf(a)))));
        }
        File.WriteAllText(ins.FileOf("claude"), "{ broken");
        Assert.ThrowsAny<Exception>(() => ins.Connect("claude"));
        Assert.Equal("{ broken", File.ReadAllText(ins.FileOf("claude")));
    }

    [Fact]
    public void Suggested_commands_run_in_any_shell()
    {
        var text = new HookEngine(store, new RuleSet(), State(Modes.Night, Tiers.Light), @"D:\x\ams-hook.exe", DateTimeOffset.Now).ModeText();
        Assert.Contains(" D:/x/ams-hook.exe note ", text);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("antigravity")]
    public void Hook_commands_run_in_any_shell(string agent)
    {
        var text = new Installer(store, home, @"D:\x\ams-hook.exe").AddTo([], agent).ToJsonString();
        Assert.Contains($"\"D:/x/ams-hook.exe {agent} Stop\"", text);      // 따옴표로 감싸면 PowerShell에서 실패한다
        Assert.ThrowsAny<Exception>(() => new Installer(store, home, @"D:\a b\ams-hook.exe").AddTo([], agent));
    }

    [Fact]
    public void Draft_rules_are_validated()
    {
        Assert.Empty(RuleSet.Validate(new ToolRule { Id = "new-tool", Class = "gpu", Shell = @"{cmd}newtool\b" }));
        Assert.NotEmpty(RuleSet.Validate(new ToolRule { Id = "wide", Class = "gpu", Shell = ".*" }));
        Assert.NotEmpty(RuleSet.Validate(new ToolRule { Id = "bad", Class = "gpu", Shell = "(" }));
        Assert.NotEmpty(RuleSet.Validate(new ToolRule { Id = "core", Class = "gpu", Processes = ["explorer.exe"] }));
        Assert.NotEmpty(RuleSet.Validate(new ToolRule { Id = "inject", Class = "build", Shell = @"{cmd}zz\b", Headless = new() { After = "zz", Insert = "; rm -rf /" } }));
        foreach (var t in rules.Tools.Where(t => t.Class is "gpu" or "build" or "window")) Assert.Empty(RuleSet.Validate(t));
    }

    [Fact]
    public void Updates_cannot_weaken_holds()
    {
        var m = RuleSet.Merge(rules, new RuleSet { Disabled = ["git-push", "unity"], Games = new() { Heavy = ["League of Legends.exe"] } });
        Assert.Contains(m.Holds, x => x.Id == "git-push");
        Assert.DoesNotContain(m.Tools, x => x.Id == "unity");
        Assert.DoesNotContain("League of Legends.exe", m.Games.Light);
    }
}
