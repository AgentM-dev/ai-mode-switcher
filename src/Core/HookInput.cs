using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

/// <summary>세 AI의 서로 다른 훅 입력을 한 형태로 맞춘다.</summary>
public sealed class HookInput
{
    public string Agent = "", Event = "", Session = "", Cwd = "", Tool = "", Command = "", Note = "", LastMessage = "", Error = "", Call = "", Sub = "";
    public JsonObject Args = [];
    public List<string> Files = [];
    public bool FromSubagent;

    static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "Bash", "PowerShell", "Monitor", "run_command", "shell", "exec_command", "local_shell", "shell_command" };
    static readonly HashSet<string> Writers = new(StringComparer.OrdinalIgnoreCase) { "Edit", "Write", "MultiEdit", "NotebookEdit", "apply_patch", "write_file", "edit_file" };
    public bool IsShell => Shells.Contains(Tool);
    public bool IsWriter => Writers.Contains(Tool);

    public static HookInput Parse(string agent, string evt, string json)
    {
        var o = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? [];
        var h = new HookInput { Agent = agent, Event = evt };
        if (agent == "antigravity")
        {
            h.Session = S(o["conversationId"]);
            h.Cwd = S(o["cwd"]);
            if (h.Cwd == "" && o["workspacePaths"] is JsonArray { Count: > 0 } w) h.Cwd = S(w[0]);
            h.Tool = S(o["toolCall"]?["name"]);
            h.Args = o["toolCall"]?["args"]?.DeepClone() as JsonObject ?? [];
            if (evt == "Stop") h.LastMessage = TranscriptTail(S(o["transcriptPath"]));
            h.FromSubagent = S(o["rootConversationId"]) is { Length: > 0 } r && r != h.Session;
        }
        else
        {
            h.Session = S(o["session_id"]);
            h.Cwd = S(o["cwd"]);
            h.Tool = S(o["tool_name"]);
            h.Args = o["tool_input"]?.DeepClone() as JsonObject ?? [];
            h.LastMessage = S(o["last_assistant_message"]);
            h.Error = S(o["error"]);
            h.Sub = S(o["agent_id"]);                            // 서브 에이전트도 본 세션의 번호를 쓰므로 따로 구별한다
            h.FromSubagent = h.Sub != "";
        }
        foreach (var k in new[] { "command", "CommandLine", "cmd" })
        {
            if (S(h.Args[k]) is { Length: > 0 } c) { h.Command = c; break; }
            if (h.Args[k] is JsonArray a) { h.Command = string.Join(" ", a.Select(S)); break; }
        }
        h.Note = S(h.Args["description"]);
        h.Call = S(o["tool_use_id"]) is { Length: > 0 } id ? id : h.Tool + Store.StableHash(h.Args.ToJsonString());   // 번호를 주지 않는 AI는 내용으로 구별한다
        foreach (var k in new[] { "file_path", "notebook_path", "Path", "path" })
            if (S(h.Args[k]) is { Length: > 0 } f) h.Files.Add(f);
        if (h.Tool == "apply_patch")
            foreach (Match m in Regex.Matches(h.Command, @"^\*\*\* (?:Add|Update|Delete) File: (.+)$|^\*\*\* Move to: (.+)$", RegexOptions.Multiline))
                h.Files.Add((m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.Trim());
        return h;
    }

    /// <summary>
    /// 안티그래비티는 마지막 답변을 직접 주지 않는다. 기록 파일의 형식은 문서화되어 있지 않아
    /// 최선을 다해 찾고, 못 찾으면 빈 값을 돌려준다(그대로 멈춘다).
    /// </summary>
    static string TranscriptTail(string path)
    {
        try
        {
            if (path.StartsWith('~')) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
            if (!File.Exists(path)) return "";
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.Seek(-Math.Min(f.Length, 64 * 1024), SeekOrigin.End);
            var last = new StreamReader(f).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (last == null) return "";
            var found = "";
            void Walk(JsonNode? n, string key)
            {
                if (n is JsonObject o) { foreach (var (k, v) in o) Walk(v, k); }
                else if (n is JsonArray a) { foreach (var v in a) Walk(v, key); }
                else if (key is "text" or "content" or "message" or "response")
                {
                    var s = S(n);
                    if (s.Length > found.Length) found = s;
                }
            }
            Walk(JsonNode.Parse(last), "");
            return found;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }
}
