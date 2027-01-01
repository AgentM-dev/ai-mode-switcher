using System.Text.Json.Nodes;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>야간 보류의 판정과 AI별 허용 범위.</summary>
public sealed class NightTests : IDisposable
{
    const string Project = @"Q:\work\demo";
    static readonly string Temp = Path.GetTempPath().Replace('\\', '/') + "claude/s/1/scratchpad";
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-night-" + Guid.NewGuid().ToString("N"));
    readonly Store store;
    readonly RuleSet rules;
    static readonly DateTimeOffset Now = DateTimeOffset.Now;

    public NightTests()
    {
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        store = new Store(home);
        rules = RuleSet.Load(store);
    }
    public void Dispose() => Directory.Delete(home, true);

    HookEngine Engine(params (string Agent, string Level, string[] Allow)[] scopes) =>
        new(store, rules, new AppState { Mode = Modes.Night, Epoch = 5, Heartbeat = Now, NightScopes = scopes.ToDictionary(x => x.Agent, x => new NightScope { Level = x.Level, Allow = [.. x.Allow] }) }, @"D:\x\ams-hook.exe", Now);
    static HookInput Input(string tool, string? command = null, string agent = "claude", string evt = "PreToolUse", object? args = null) => HookInput.Parse(agent, evt, new JsonObject
    {
        ["session_id"] = "s1", ["cwd"] = Project, ["tool_name"] = tool,
        ["tool_input"] = command != null ? new JsonObject { ["command"] = command } : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args ?? new { })),
    }.ToJsonString());
    string? Why(string command, string tool = "Bash", string agent = "claude") => Engine().Judge(Input(tool, command, agent)).Why;

    // ---------- 글자를 명령으로 오인하지 않는다 ----------
    public static TheoryData<string> Harmless() =>
    [
        // 실제로 잘못 보류됐던 명령들
        "node - <<'E'\nconst fs=require('fs');let s=fs.readFileSync('a.js','utf8');\nfs.writeFileSync('a.js',s);\nE\ncat > stage3d.js <<'E'\nconst d = (az - w.z) * (bz - w.z);\naz += 1;\nE",
        "sed -i \"s/after(() => rmSync(d, { recursive: true })); return d;/process.on('exit', () => rmSync(d, { recursive: true })); return d;/\" tests/help.ts",
        "cat > report.md <<'E'\n# 보고서\ngit push\nrm -rf /d/other\nformat D:\nE\necho ok",
        "cat > shot.mjs <<'E'\nconst r = await send('Page.captureScreenshot', { format: 'png' });\nE\nnode shot.mjs",
        "S=\"" + Temp + "\"; rm -f \"$S/out.txt\"\ncat > \"$S/t.cmd\" <<'EOF'\n@echo off\nEOF",
        "B=\".cache/눈 고치기 전\"; mkdir -p \"$B/scripts\" && rm -rf \"$B/scripts/__pycache__\"",
        "git push --dry-run; git remote -v",
        "WRANGLER_SEND_METRICS=false npx wrangler deploy --dry-run --outdir .tmp/dry 2>&1 | tail -3",
        "cat > edit.mjs <<'E'\ns = s.replace(\"rmSync(root)\", 'execSync(\"git push\")');\nE\nnode edit.mjs",
        "cat > a.mjs <<'E'\nimport { rmSync } from 'node:fs';\nrmSync(process.argv[2]);\nE\nnpx biome check a.mjs",
        "node -e \"const m=/(?:^|[\\s;|&(])(az|aws|gcloud|vercel)\\s.{0,40}/g; console.log(m)\"",
        "python - <<'E'\nimport io\ns='''\n  fs.rmSync(root);\n  git push\n'''\nio.open('a','w').write(s)\nE",
        "git commit -m \"$(cat <<'EOF'\n정리 (don't)\ngit push\nrm -rf /\nEOF\n)\"",
        "gh pr list; grep -rnE \"rm -rf|child_process|exec\\(\" src | head",
        // 되돌릴 수 있는 삭제
        "for f in a.png b.png; do rm \"img/$f\" \"" + Temp + "/$f\"; done",
        "cd \"" + Temp + "\" && rm -rf out/*",
        "D=$(mktemp -d); rm -rf \"$D\"",
        "rm -rf \"$TEMP/ams-x\" build/{a,b}",
        "rmdir /d/empty",
        "node -e \"const d = fs.mkdtempSync(p); fs.rmSync(d, { recursive: true })\"",
        "node -e \"fs.rmSync('dist', { recursive: true })\"",
        "curl -s -G https://example.com/api --data-urlencode q=a",
        "curl -s -D head.txt https://example.com",
        "npm run build 2>&1 | grep -v \"warn; rm -rf /\" # git push",
    ];
    [Theory, MemberData(nameof(Harmless))]
    public void Text_and_reversible_work_pass(string command) => Assert.Null(Why(command));

    // ---------- 실제로 실행되는 것은 숨어 있어도 찾는다 ----------
    [Theory]
    [InlineData("cd /d/other && rm -rf build")]
    [InlineData("cd ../other; rm -rf build")]
    [InlineData("cd /d/other && rm x && cd - && ls")]
    [InlineData("S=/d/other; rm -rf \"$S/build\"")]
    [InlineData("S=dist; S=/d/other; rm -rf $S")]
    [InlineData("S=dist rm -rf $S")]
    [InlineData("for d in dist /d/other; do rm -rf \"$d\"; done")]
    [InlineData("rm -rf {dist,/d/other}")]
    [InlineData("rm -rf \"$TEMP\"/*")]
    [InlineData("rm -rf ~/.claude/projects/D--demo")]
    [InlineData("ls | while read f; do rm \"$f\"; done")]
    [InlineData("echo \"$(rm -rf /d/other)\"")]
    [InlineData("bash <<'E'\ngit push\nE")]
    [InlineData("cat <<'E' | bash\ngit push\nE")]
    [InlineData("echo 'git push' | sh")]
    [InlineData("cat > a.sh <<'E'\ngit push\nE\nbash a.sh")]
    [InlineData("cat > a.sh <<'E'\nrm -rf /d/other\nE\nchmod +x a.sh; ./a.sh")]
    [InlineData("cat > a.mjs <<'E'\nimport { rmSync } from 'node:fs';\nrmSync('D:/other', { recursive: true });\nE\nnode a.mjs")]
    [InlineData("node - <<'E'\nrequire('child_process').execSync('git push origin main')\nE")]
    [InlineData("python -c \"import subprocess; subprocess.run(['git', 'push'])\"")]
    [InlineData("python - <<'E'\nimport shutil\nshutil.rmtree(target)\nE")]
    [InlineData("node -e 'console.log(`${require(\"fs\").rmSync(\"D:/other\")}`)'")]
    [InlineData("eval \"git push\"")]
    [InlineData("powershell -NoProfile -ExecutionPolicy Bypass -Command \"Remove-Item -Recurse 'D:\\other'\"")]
    [InlineData("cmd //c rmdir //s //q \"D:\\other\"")]
    [InlineData("git -C \"D:/a b\" push")]
    [InlineData("git push --dry-run && git push")]
    [InlineData("npm run deploy --dry-run")]
    [InlineData("echo don't; git push")]
    [InlineData("if true; then git push; fi")]
    [InlineData("(cd /d/other; rm -rf x)")]
    [InlineData("curl -s https://a.b/c -d a=1")]
    [InlineData("curl -d a=1 https://a.b/c")]
    public void Executed_work_is_held(string command) => Assert.NotNull(Why(command));

    [Fact]
    public void A_folder_change_ends_with_its_parentheses() => Assert.Null(Why("(cd /d/other; ls); rm -rf dist"));

    [Theory]
    [InlineData("$s = 'Q:\\work\\demo\\out'; Remove-Item \"$s\\review\\*.png\"", false)]
    [InlineData("$s = \"D:\\other\\\"; Remove-Item \"$s\\a\" -Recurse", true)]
    [InlineData("$s = 'Q:\\work\\demo'; foreach ($s in Get-Content list.txt) { Remove-Item $s }", true)]
    [InlineData("Get-ChildItem D:\\x | ForEach-Object { Remove-Item $_.FullName }", true)]
    [InlineData("Remove-Item dist, D:\\other", true)]
    [InlineData("@'\ngit push\nRemove-Item D:\\other\n'@ | Set-Content notes.md", false)]
    [InlineData("@'\ngit push\n'@ | bash", true)]
    [InlineData("Invoke-RestMethod -Uri (Get-Url) -Headers @{ a = 'b' } -Method Post", true)]
    [InlineData("$r = git push", true)]
    [InlineData("Get-Command shutdown.exe", false)]
    public void PowerShell(string command, bool held)
    {
        Assert.Equal(held, Why(command, "PowerShell") != null);
        if (held) Assert.NotNull(Why(command, "Bash", "codex"));      // 셸을 알려 주지 않는 AI는 두 문법으로 모두 살핀다
    }

    [Fact]
    public void Says_which_part_was_held()
    {
        var r = Engine().Run(Input("Bash", "npm test && git push origin main && echo done")).ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.Contains("걸린 부분: git push origin main", r);
        Assert.Contains("걸린 부분: git push origin main", store.Read<PendingList>("pending.json").Items.Single().Why);
    }

    // ---------- 허용 범위 ----------
    [Theory]
    [InlineData("git push origin main", "push")]
    [InlineData("git reset --hard", "discard")]
    [InlineData("gh pr create --fill", "edit")]
    [InlineData("gh pr merge 3", "send")]
    [InlineData("curl -X POST https://a.b -d x=1", "send")]
    [InlineData("npx wrangler deploy", "deploy")]
    [InlineData("npm publish", "deploy")]
    public void A_command_passes_only_when_its_kind_is_allowed(string command, string kind)
    {
        var others = NightScope.Kinds.Select(k => k.Id).Where(k => k != kind).ToArray();
        Assert.NotNull(Engine(("claude", NightScope.Custom, others)).Judge(Input("Bash", command)).Why);
        var v = Engine(("claude", NightScope.Custom, [kind])).Judge(Input("Bash", command));
        Assert.Null(v.Why);
        Assert.Single(v.Allowed);
        Assert.NotNull(Engine(("codex", NightScope.Custom, [kind])).Judge(Input("Bash", command)).Why);   // 다른 AI의 허용은 상관없다
    }

    [Theory]
    [InlineData("mcp__claude_ai_Notion__notion-create-pages", "edit")]
    [InlineData("mcp__claude_ai_Figma__use_figma", "edit")]
    [InlineData("mcp__claude-artifacts__publish_files", "edit")]
    [InlineData("mcp__claude_ai_Google_Sheets__append_values", "edit")]
    [InlineData("mcp__claude_ai_Notion__notion-delete-pages", "send")]
    [InlineData("mcp__claude_ai_Google_Drive__share_file", "send")]
    [InlineData("mcp__claude_ai_Google_Drive__trash_file", "send")]
    [InlineData("mcp__claude_ai_Figma__generate_image", "paid")]
    [InlineData("mcp__claude_ai_Figma__weave_run_model", "paid")]
    [InlineData("mcp__coplay-mcp__generate_music", "paid")]
    [InlineData("RemoteTrigger", "send")]
    [InlineData("mcp__claude_ai_Notion__notion-get-comments", "")]
    [InlineData("mcp__claude-artifacts__read_shared_artifact", "")]
    [InlineData("mcp__claude_ai_Google_Drive__list_file_revisions", "")]
    public void Outside_services_by_kind(string tool, string kind)
    {
        Assert.Equal(kind == "", Engine().Judge(Input(tool)).Why == null);
        if (kind == "") return;
        Assert.Null(Engine(("claude", NightScope.Custom, [kind])).Judge(Input(tool)).Why);
        Assert.NotNull(Engine(("claude", NightScope.Custom, NightScope.Kinds.Select(k => k.Id).Where(k => k != kind).ToArray())).Judge(Input(tool)).Why);
    }

    [Theory]
    [InlineData("rm -rf /d/other")]
    [InlineData("rm -rf .git")]
    [InlineData("git push --force origin main")]
    [InlineData("git push -f")]
    [InlineData("git push origin +main")]
    [InlineData("git push origin --delete old")]
    [InlineData("shutdown /s /t 0")]
    [InlineData("reg add HKCU\\x")]
    public void Some_work_is_held_whatever_is_allowed(string command) =>
        Assert.NotNull(Engine(("claude", NightScope.Custom, NightScope.Kinds.Select(k => k.Id).ToArray())).Judge(Input("Bash", command)).Why);

    [Fact]
    public void Wide_allows_the_common_three_only()
    {
        var wide = Engine(("claude", NightScope.Wide, []));
        Assert.Null(wide.Judge(Input("Bash", "git push")).Why);
        Assert.Null(wide.Judge(Input("mcp__claude_ai_Notion__notion-update-page")).Why);
        foreach (var c in new[] { "npx wrangler deploy", "git reset --hard", "git push && npm publish", "curl -T a https://a.b" }) Assert.NotNull(wide.Judge(Input("Bash", c)).Why);
        Assert.NotNull(wide.Judge(Input("Write", args: new { file_path = @"C:\Windows\x.txt" })).Why);
        Assert.Null(Engine(("claude", NightScope.Custom, ["outside"])).Judge(Input("Write", args: new { file_path = @"C:\Windows\x.txt" })).Why);

        static string? B(JsonObject o) => (string?)o["hookSpecificOutput"]?["decision"]?["behavior"];
        Assert.Equal("allow", B(wide.Run(Input("mcp__unknown__thing", evt: "PermissionRequest"))));
        Assert.Equal("deny", B(Engine().Run(Input("mcp__unknown__thing", evt: "PermissionRequest"))));
        Assert.Equal("allow", B(Engine(("claude", NightScope.Custom, ["edit"])).Run(Input("mcp__claude_ai_Notion__notion-update-page", evt: "PermissionRequest"))));
    }

    [Fact]
    public void An_ai_cannot_widen_its_own_scope()
    {
        var all = Engine(("claude", NightScope.Custom, NightScope.Kinds.Select(k => k.Id).ToArray()));
        foreach (var f in new[] { store.PathOf("state.json"), Path.Combine(home, "rules", "default-rules.json") })
        {
            Assert.NotNull(all.Judge(Input("Edit", args: new { file_path = f })).Why);
            Assert.NotNull(all.Judge(Input("Bash", $"echo '{{}}' > \"{f.Replace('\\', '/')}\"")).Why);
            Assert.Null(all.Judge(Input("Bash", $"cat \"{f.Replace('\\', '/')}\"")).Why);
        }
    }

    [Fact]
    public void The_notice_matches_the_scope_and_allowed_work_is_recorded()
    {
        var e = Engine(("claude", NightScope.Wide, []));
        Assert.Contains("허용한 일: 일반 push", e.ModeText("claude"));
        Assert.DoesNotContain("push, 배포", e.ModeText("claude"));
        Assert.Contains("강제 push", e.ModeText("claude"));
        Assert.Contains("push, 배포", e.ModeText("codex"));
        // 앱이 통과시키는 곳을 알려 주지 않으면 AI가 임시 파일 삭제와 메모리 갱신까지 스스로 보류한다
        foreach (var agent in new[] { "claude", "codex" })
        {
            Assert.Contains("임시 폴더", e.ModeText(agent));
            Assert.Contains("스스로 보류하지 말고", e.ModeText(agent));
        }
        Assert.Contains(".claude/projects", e.ModeText("claude"));
        Assert.DoesNotContain(".claude", e.ModeText("codex"));          // 다른 AI의 메모 폴더는 프로젝트 밖이다
        var notes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects", "demo", "memory", "a.md");
        Assert.Null(e.Judge(Input("Edit", args: new { file_path = notes })).Why);
        Assert.Null(e.Judge(Input("Bash", $"rm -rf \"{Temp}/out\"")).Why);
        Assert.Empty(e.Run(Input("Bash", "git push")));
        Assert.Contains("일반 push", store.ReadLogs(1).Single(l => l.Kind == "allowed").Reason);
        Assert.Empty(store.Read<PendingList>("pending.json").Items);
    }

    [Fact]
    public void Settings_survive_and_one_night_permissions_end()
    {
        using var engine = new Engine(store, () => []) { SelfPid = -1 };
        engine.SetNightScope("claude", NightScope.Custom, ["push", "deploy", "paid"]);
        engine.SetNightScope("codex", NightScope.Wide);
        engine.SetMode(Modes.Night);
        var epoch = engine.State.Epoch;
        Assert.True(store.Read<AppState>("state.json").ScopeOf("claude").Allows("deploy"));
        engine.SetNightScope("codex", NightScope.Basic);
        Assert.True(engine.State.Epoch > epoch);                            // 일하는 중이면 다시 알린다
        engine.SetMode(Modes.Normal);
        var s = store.Read<AppState>("state.json").ScopeOf("claude");
        Assert.True(s.Allows("push"));
        Assert.False(s.Allows("deploy") || s.Allows("paid"));
        Assert.False(engine.State.IsDefault);
        engine.ResetSettings();
        Assert.True(engine.State.IsDefault);
        Assert.False(store.Read<AppState>("state.json").ScopeOf("claude").Allows("push"));
    }

    [Fact]
    public void Not_a_game_is_remembered_and_returns_to_normal()
    {
        using var engine = new Engine(store, () => []) { SelfPid = -1 };
        engine.SetMode(Modes.Game);
        engine.State.GameExe = @"Q:\apps\NotAGame.exe";
        engine.NotGame();
        Assert.Equal((Modes.Normal, null, null), (engine.State.Mode, engine.State.Game, engine.State.GameExe));
        Assert.Contains("NotAGame.exe", RuleSet.Load(store).Games.Ignore);
        engine.SaveGameRule("notagame.exe", "");                            // 정한 것을 지우면 다시 자동으로 판단한다
        var mine = store.Read<RuleSet>("user-rules.json").Games;
        Assert.Empty(mine.Light.Concat(mine.Heavy).Concat(mine.Ignore));
    }
}
