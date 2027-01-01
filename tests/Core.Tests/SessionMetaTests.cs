using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

public sealed class SessionMetaTests : IDisposable
{
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-meta-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(home)) Directory.Delete(home, true); }
    string Put(string path, string text) { var f = Path.Combine(home, path); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); return f; }

    [Theory]
    [InlineData("claude-opus-5-5", "Opus 5.5")]
    [InlineData("claude-haiku-5-5-20261001", "Haiku 5.5")]
    [InlineData("claude-opus-5-5[1m]", "Opus 5.5")]
    [InlineData("gpt-6.2-sol", "GPT-6.2 Sol")]
    [InlineData("gemini-4-hydrogen", "Gemini 4 Hydrogen")]
    [InlineData("", "")]
    public void Model_names(string id, string name) => Assert.Equal(name, SessionMeta.ModelName(id));

    [Fact]
    public void Claude_reads_latest_and_follows_growth()
    {
        const string id = "aaaaaaaa-1111-2222-3333-444444444444";
        var f = Put($".claude/projects/x/{id}.jsonl", """
            {"type":"ai-title","aiTitle":"첫 제목"}
            {"type":"assistant","effort":"medium","message":{"model":"claude-opus-5-5"}}
            {"type":"assistant","isSidechain":true,"effort":"low","message":{"model":"claude-haiku-5-5"}}
            {"type":"assistant","effort":"medium","message":{"model":"<synthetic>"}}

            """);
        var m = new SessionMeta(home);
        Assert.Equal(new("첫 제목", "Opus 5.5", "medium"), m.Get("claude", id));
        File.AppendAllText(f, "{\"type\":\"ai-title\",\"aiTitle\":\"새 제");         // 쓰는 중인 줄
        Assert.Equal("첫 제목", m.Get("claude", id).Title);
        File.AppendAllText(f, "목\"}\n{\"type\":\"assistant\",\"effort\":\"high\",\"message\":{\"model\":\"claude-sonnet-5-5\"}}\n");
        Assert.Equal(new("새 제목", "Sonnet 5.5", "high"), m.Get("claude", id));
    }

    [Fact]
    public void Codex_and_antigravity()
    {
        Put(".codex/sessions/2026/12/18/rollout-2026-12-18T21-10-18-01a2890f-6b53.jsonl", "{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6.2-sol\",\"effort\":\"low\"}}\n");
        Put(".codex/session_index.jsonl", "{\"id\":\"01a2890f-6b53\",\"thread_name\":\"옛 제목\"}\n{\"id\":\"01a2890f-6b53\",\"thread_name\":\"ls 실행\"}\n");
        Put(".gemini/antigravity-cli/brain/488687c3-e16a/.system_generated/logs/transcript_full.jsonl", "{\"type\":\"PLANNER_RESPONSE\",\"model\":\"gemini-4-hydrogen-medium\"}\n");
        Put(".gemini/antigravity-cli/cache/conversation_metadata.json", "{\"conversations\":{\"488687c3-e16a\":{\"summary\":{\"Title\":\"웹사이트\"}}}}");
        var m = new SessionMeta(home);
        Assert.Equal(new("ls 실행", "GPT-6.2 Sol", "low"), m.Get("codex", "01a2890f-6b53"));
        Assert.Equal(new("웹사이트", "Gemini 4 Hydrogen", "medium"), m.Get("antigravity", "488687c3-e16a"));
        Assert.Equal(new("", "", ""), m.Get("claude", "../../etc/passwd"));
        Assert.Equal(new("", "", ""), m.Get("codex", "no-such-session"));
    }

    [Fact]
    public void Codex_model_far_from_the_end_is_found()
    {
        const string id = "01a2892d-4bab";
        static string Turn(string model) => "{\"type\":\"turn_context\",\"payload\":{\"model\":\"" + model + "\",\"effort\":\"xhigh\"}}\n";
        static string Image(int mb) => "{\"type\":\"response_item\",\"payload\":\"" + new string('A', mb * 1024 * 1024) + "\"}\n";
        var f = Put($".codex/sessions/2026/12/18/rollout-x-{id}.jsonl", Turn("gpt-6.3-astra") + Image(6) + Image(2));
        var m = new SessionMeta(home);
        Assert.Equal(new("", "GPT-6.3 Astra", "xhigh"), m.Get("codex", id));
        File.AppendAllText(f, Turn("gpt-6.2-sol") + Image(6));             // 한 번에 많이 늘어나도 놓치지 않는다
        Assert.Equal("GPT-6.2 Sol", m.Get("codex", id).Model);
    }

    [Theory]
    [InlineData("claude", ".claude/settings.json")]
    [InlineData("codex", ".codex/hooks.json")]
    [InlineData("antigravity", ".gemini/config/hooks.json")]
    public void Old_hook_commands_are_noticed(string agent, string file)
    {
        var exe = Put("app/ams-hook.exe", "");
        var i = new Installer(new Store(home), home, exe);
        Assert.Null(i.ConnectedAt(agent));
        i.Connect(agent);
        Assert.False(i.Outdated(agent));
        Assert.True(DateTimeOffset.Now - i.ConnectedAt(agent)!.Value < TimeSpan.FromMinutes(1));
        var f = Path.Combine(home, file);
        File.WriteAllText(f, File.ReadAllText(f).Replace("/app/ams-hook.exe", "/old/ams-hook.exe"));
        Assert.True(i.Outdated(agent));
        i.Connect(agent);
        Assert.False(i.Outdated(agent));
        Assert.DoesNotContain("/old/", File.ReadAllText(f));
    }
}
