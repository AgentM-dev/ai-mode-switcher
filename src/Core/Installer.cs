using System.Text.Json.Nodes;

namespace ModeSwitcher.Core;

/// <summary>AI의 전역 설정에 훅을 넣고 빼는 부분. 앱의 연결 버튼을 눌렀을 때만 실행된다.</summary>
public sealed class Installer(Store store, string userHome, string hookExe)
{
    const string Mark = "ams-hook.exe";
    public static readonly string[] Agents = ["claude", "codex", "antigravity"];
    /// <summary>무거운 작업이 차례를 기다리는 시간. 제한 시간을 넘긴 훅은 무시되어 작업이 그냥 시작되므로, 그 전에 답해야 한다.</summary>
    public const int WaitSeconds = 570, WaitLimit = 600;
    const string Wait = "wait";

    public string FileOf(string agent) => agent switch
    {
        "claude" => Path.Combine(userHome, ".claude", "settings.json"),
        "codex" => Path.Combine(userHome, ".codex", "hooks.json"),
        _ => Path.Combine(userHome, ".gemini", "config", "hooks.json"),
    };

    /// <summary>이 컴퓨터에서 쓰는 AI인가. .gemini 폴더는 Gemini CLI도 쓰므로 Antigravity가 만드는 것이 있는지 본다.</summary>
    public static bool Found(string userHome, string agent)
    {
        if (agent != "antigravity") return Directory.Exists(Path.Combine(userHome, "." + agent));
        var dir = Path.Combine(userHome, ".gemini");
        return Directory.Exists(Path.Combine(dir, "config")) || Directory.Exists(dir) && Directory.GetDirectories(dir, "antigravity*").Length > 0;
    }
    public bool Present(string agent) => Found(userHome, agent);
    /// <summary>연결이 이 프로그램을 부른다. 다른 폴더에 있는 같은 앱의 연결은 아니다.</summary>
    public bool Mine(string agent)
    {
        try { return Connected(agent) && Commands(Load(FileOf(agent)), agent).Any(c => c.Contains('|' + Command)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return false; }
    }
    // 따옴표로 시작하는 명령은 PowerShell에서 문법 오류가 난다. 따옴표 없이 쓰면 PowerShell, cmd, bash에서 모두 실행된다.
    string Command => Win32.Plain(hookExe).Replace('\\', '/');

    /// <summary>등록된 명령이 지금 앱이 쓰는 명령과 다르다. 앱이 바뀐 뒤 다시 연결하지 않은 상태다.</summary>
    public bool Outdated(string agent)
    {
        if (!Connected(agent)) return false;
        try { return !Commands(Load(FileOf(agent)), agent).SequenceEqual(Commands(AddTo([], agent), agent)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return false; }
    }

    static List<string> Commands(JsonObject root, string agent)
    {
        var found = new List<string>();
        void Walk(JsonNode? n, string evt)
        {
            if (n is JsonArray a) { foreach (var x in a) Walk(x, evt); }
            else if (n is JsonObject o)
            {
                if (o["command"] is JsonValue c && c.ToString() is var cmd && cmd.Contains(Mark)) found.Add($"{evt}|{cmd}|{string.Join(" ", (o["args"] as JsonArray ?? []).Select(x => x?.ToString()))}");
                foreach (var (_, v) in o) if (v is JsonArray or JsonObject) Walk(v, evt);
            }
        }
        if ((agent == "antigravity" ? root["ai-mode-switcher"] : root["hooks"]) is JsonObject events) foreach (var (k, v) in events) Walk(v, k);
        found.Sort(StringComparer.Ordinal);
        return found;
    }

    /// <summary>마지막으로 연결한 시각. 이보다 먼저 시작한 세션은 훅을 모를 수 있다.</summary>
    public DateTimeOffset? ConnectedAt(string agent)
    {
        if (!Connected(agent)) return null;
        if (store.Read<Dictionary<string, DateTimeOffset>>("connected.json").TryGetValue(agent, out var at)) return at;
        var dir = Path.Combine(store.Data, "backups");
        var last = Directory.Exists(dir) ? Directory.GetFiles(dir, agent + "-*.json").Select(Path.GetFileNameWithoutExtension).Max(StringComparer.Ordinal) : null;
        return last != null && DateTime.TryParseExact(last[(agent.Length + 1)..], "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.None, out var t) ? new DateTimeOffset(t) : DateTimeOffset.MinValue;
    }

    public bool Connected(string agent)
    {
        try { var f = FileOf(agent); return File.Exists(f) && File.ReadAllText(f).Contains(Mark); }
        catch (IOException) { return false; }
    }

    static JsonObject Load(string f)
    {
        if (!File.Exists(f)) return [];
        var text = File.ReadAllText(f);
        // 해석할 수 없는 설정은 절대 덮어쓰지 않는다(JsonNode.Parse가 예외를 낸다)
        return string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException(f + " 형식을 읽을 수 없습니다.");
    }

    void Backup(string agent)
    {
        var f = FileOf(agent);
        if (!File.Exists(f)) return;
        var dir = Path.Combine(store.Data, "backups");
        Directory.CreateDirectory(dir);
        File.Copy(f, Path.Combine(dir, $"{agent}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"));
    }

    static void Strip(JsonObject hooks)
    {
        foreach (var (evt, groups) in hooks.ToList())
        {
            if (groups is not JsonArray a) continue;
            var had = a.Count;
            for (var i = a.Count - 1; i >= 0; i--) if (a[i]?.ToJsonString().Contains(Mark) == true) a.RemoveAt(i);
            if (had > 0 && a.Count == 0) hooks.Remove(evt);
        }
    }

    /// <summary>한 AI에 넣을 훅 설정. 시험할 때도 같은 내용을 쓴다.</summary>
    public JsonObject AddTo(JsonObject root, string agent)
    {
        var exe = Command;
        if (agent != "claude" && exe.Contains(' ')) throw new InvalidDataException("프로그램 폴더 경로에 공백이 있으면 연결할 수 없습니다. 공백 없는 폴더로 옮기세요.");
        if (agent == "antigravity")
        {
            JsonObject H(string e) => new() { ["type"] = "command", ["command"] = $"{exe} antigravity {e}", ["timeout"] = 10 };
            JsonArray Tool(string e) => new(new JsonObject { ["matcher"] = "*", ["hooks"] = new JsonArray(H(e)) });
            root["ai-mode-switcher"] = new JsonObject
            {
                ["PreInvocation"] = new JsonArray(H("PreInvocation")),
                ["Stop"] = new JsonArray(H("Stop")),
                ["PreToolUse"] = Tool("PreToolUse"),
                ["PostToolUse"] = Tool("PostToolUse"),
            };
            return root;
        }
        if (root["hooks"] is not JsonObject hooks) root["hooks"] = hooks = [];
        Strip(hooks);
        string[] events = agent == "claude"
            ? ["SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure", "PermissionRequest", "SubagentStop", "Stop", "StopFailure", "SessionEnd"]
            : ["SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PermissionRequest", "SubagentStop", "Stop"];
        foreach (var e in events)
        {
            var wait = e == "PreToolUse";
            var limit = wait ? WaitLimit : 10;
            var hook = agent == "claude"
                ? new JsonObject { ["type"] = "command", ["command"] = exe, ["args"] = wait ? new JsonArray(agent, e, Wait) : new JsonArray(agent, e), ["timeout"] = limit }
                : new JsonObject { ["type"] = "command", ["command"] = $"{exe} {agent} {e}{(wait ? " " + Wait : "")}", ["timeout"] = limit };
            var group = new JsonObject { ["hooks"] = new JsonArray(hook) };
            if (e is "PreToolUse" or "PostToolUse" or "PostToolUseFailure" or "PermissionRequest") group["matcher"] = "*";
            if (hooks[e] is not JsonArray list) hooks[e] = list = [];
            list.Add(group);
        }
        return root;
    }

    public void Connect(string agent)
    {
        if (!File.Exists(hookExe)) throw new FileNotFoundException("훅 실행 파일이 없습니다. build.ps1을 먼저 실행하세요.", hookExe);
        var root = Load(FileOf(agent));
        Backup(agent);
        Save(agent, AddTo(root, agent));
        store.Update<Dictionary<string, DateTimeOffset>, int>("connected.json", d => { d[agent] = DateTimeOffset.Now; return 0; });
    }

    public void Disconnect(string agent)
    {
        if (!Connected(agent)) return;
        var root = Load(FileOf(agent));
        Backup(agent);
        if (agent == "antigravity") root.Remove("ai-mode-switcher");
        else if (root["hooks"] is JsonObject hooks) Strip(hooks);
        Save(agent, root);
    }

    void Save(string agent, JsonObject root)
    {
        var f = FileOf(agent);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        Store.WriteAtomic(f, root.ToJsonString(Store.Json) + "\n");
    }
}
