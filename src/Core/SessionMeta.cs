using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

/// <summary>
/// 세션 제목, 모델, 집중도를 각 AI의 기록 파일에서 읽는다(읽기만 한다).
/// 공식 형식이 아니라서 언제든 바뀔 수 있다. 읽지 못하면 빈 값을 돌려주고 화면에는 폴더 이름만 보인다.
/// </summary>
public sealed class SessionMeta(string userHome)
{
    public sealed record Info(string Title, string Model, string Effort);

    sealed class Entry
    {
        public string Path = "", Title = "", Custom = "", Model = "", Effort = "";
        public long Offset = -1;
        public DateTime NextLook;
    }
    const int FirstRead = 1024 * 1024, MaxLine = 4 * 1024 * 1024;
    readonly Dictionary<string, Entry> cache = [];
    readonly Dictionary<string, (DateTime At, Dictionary<string, string> Titles)> indexes = [];

    internal static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public Info Get(string agent, string id)
    {
        if (!Regex.IsMatch(id, @"^[A-Za-z0-9][\w-]{7,63}$")) return new("", "", "");
        if (!cache.TryGetValue(id, out var e)) cache[id] = e = new Entry();
        try
        {
            if (e.Path == "" && DateTime.Now >= e.NextLook)
            {
                e.Path = Locate(agent, id) ?? "";
                e.NextLook = DateTime.Now.AddSeconds(20);      // 아직 없으면 가끔만 다시 찾는다
            }
            if (e.Path != "") Update(agent, e);
            if (agent == "codex") e.Title = Index(Path.Combine(userHome, ".codex", "session_index.jsonl"), CodexTitles).GetValueOrDefault(id, e.Title);
            if (agent == "antigravity") e.Title = Index(Path.Combine(userHome, ".gemini", "antigravity-cli", "cache", "conversation_metadata.json"), AntigravityTitles).GetValueOrDefault(id, e.Title);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException) { }
        var title = Regex.Replace(e.Custom != "" ? e.Custom : e.Title, @"\s+", " ").Trim();
        return new(title.Length > 200 ? title[..200] : title, ModelName(e.Model), e.Effort);
    }

    string? Locate(string agent, string id)
    {
        if (agent == "antigravity")
        {
            var f = Path.Combine(userHome, ".gemini", "antigravity-cli", "brain", id, ".system_generated", "logs", "transcript_full.jsonl");
            return File.Exists(f) ? f : null;
        }
        if (agent == "claude")
        {
            var root = Path.Combine(userHome, ".claude", "projects");
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, id + ".jsonl")).FirstOrDefault(File.Exists) : null;
        }
        var sessions = Path.Combine(userHome, ".codex", "sessions");
        return agent == "codex" && Directory.Exists(sessions) ? Directory.EnumerateFiles(sessions, "rollout-*" + id + ".jsonl", SearchOption.AllDirectories).FirstOrDefault() : null;
    }

    /// <summary>처음에는 파일 끝부분만, 그다음부터는 새로 늘어난 부분만 읽는다.</summary>
    static void Update(string agent, Entry e)
    {
        using var f = new FileStream(e.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var length = f.Length;
        if (length == e.Offset) return;
        if (e.Offset > length) e.Offset = -1;
        if (e.Offset >= 0) { e.Offset = Scan(f, e.Offset, length, false, agent, e); return; }
        var from = Math.Max(0, length - FirstRead);
        e.Offset = Scan(f, from, length, from > 0, agent, e);
        // Codex는 모델을 답변 시작 때만 적는다. 긴 답변이면 끝부분에 없으므로 전체를 한 번 훑는다.
        if (e.Model == "" && from > 0) e.Offset = Scan(f, 0, length, false, agent, e);
    }

    /// <summary>from부터 줄 단위로 읽고, 마지막으로 끝까지 읽은 줄 다음 위치를 돌려준다. 지나치게 긴 줄(그림 등)은 건너뛴다.</summary>
    static long Scan(FileStream f, long from, long to, bool cut, string agent, Entry e)
    {
        f.Seek(from, SeekOrigin.Begin);
        var buf = new byte[256 * 1024];
        var line = new MemoryStream();
        long at = from, next = from;
        int n;
        while (at < to && (n = f.Read(buf, 0, (int)Math.Min(buf.Length, to - at))) > 0)
        {
            var start = 0;
            while (Array.IndexOf(buf, (byte)'\n', start, n - start) is var end and >= 0)
            {
                if (!cut && line.Length <= MaxLine)
                {
                    line.Write(buf, start, end - start);
                    var text = line.GetBuffer().AsSpan(0, (int)line.Length);
                    if (Useful(agent, text)) Apply(agent, Encoding.UTF8.GetString(text), e);
                }
                cut = false;                                   // 줄 중간에서 시작했으면 첫 줄만 버린다
                line.SetLength(0);
                start = end + 1;
                next = at + start;                             // 아직 다 쓰이지 않은 줄은 다음에 읽는다
            }
            if (line.Length <= MaxLine) line.Write(buf, start, n - start);
            at += n;
        }
        return next;
    }

    static bool Useful(string agent, ReadOnlySpan<byte> line) => agent switch
    {
        "claude" => line.IndexOf("-title\""u8) >= 0 || line.IndexOf("\"effort\":\""u8) >= 0,
        "codex" => line.IndexOf("\"turn_context\""u8) >= 0,
        _ => line.IndexOf("\"model\":\""u8) >= 0,
    };

    static void Apply(string agent, string line, Entry e)
    {
        JsonObject o;
        try { if (JsonNode.Parse(line) is not JsonObject x) return; o = x; } catch (JsonException) { return; }
        switch (agent)
        {
            case "claude" when S(o["type"]) == "ai-title": e.Title = S(o["aiTitle"]); break;
            case "claude" when S(o["type"]) == "custom-title": e.Custom = S(o["customTitle"]); break;
            case "claude" when S(o["type"]) == "assistant" && !(o["isSidechain"] is JsonValue v && v.TryGetValue<bool>(out var side) && side):
                if (S((o["message"] as JsonObject)?["model"]) is { Length: > 0 } m && m[0] != '<') { e.Model = m; e.Effort = S(o["effort"]); }
                break;
            case "codex" when S(o["type"]) == "turn_context" && o["payload"] is JsonObject p:
                e.Model = S(p["model"]); e.Effort = S(p["effort"]);
                break;
            case "antigravity" when S(o["model"]) is { Length: > 0 } g:
                var split = Regex.Match(g, "^(.+)-(minimal|low|medium|high|xhigh|max)$");
                e.Model = split.Success ? split.Groups[1].Value : g; e.Effort = split.Success ? split.Groups[2].Value : "";
                break;
        }
    }

    Dictionary<string, string> Index(string path, Func<string, Dictionary<string, string>> read)
    {
        if (!File.Exists(path)) return [];
        var at = File.GetLastWriteTimeUtc(path);
        if (indexes.TryGetValue(path, out var old) && old.At == at) return old.Titles;
        using var f = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var titles = read(f.ReadToEnd());
        indexes[path] = (at, titles);
        return titles;
    }

    static Dictionary<string, string> CodexTitles(string text)
    {
        var d = new Dictionary<string, string>();
        foreach (var l in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            try { if (JsonNode.Parse(l) is JsonObject o && S(o["id"]) is { Length: > 0 } id) d[id] = S(o["thread_name"]); } catch (JsonException) { }
        return d;
    }

    static Dictionary<string, string> AntigravityTitles(string text)
    {
        var d = new Dictionary<string, string>();
        if ((JsonNode.Parse(text) as JsonObject)?["conversations"] is JsonObject all)
            foreach (var (id, c) in all) if (S(((c as JsonObject)?["summary"] as JsonObject)?["Title"]) is { Length: > 0 } t) d[id] = t;
        return d;
    }

    /// <summary>claude-opus-5-5 → Opus 5.5, gpt-6.2-sol → GPT-6.2 Sol</summary>
    public static string ModelName(string id)
    {
        id = Regex.Replace(Regex.Replace(id, @"\[.*\]$", ""), @"-\d{8}$", "");
        if (id.StartsWith("claude-")) id = id[7..];
        id = Regex.Replace(id, @"(?<=-\d+)-(?=\d+(?:-|$))", ".");
        var words = id.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]).ToList();
        if (words.Count > 1 && words[0] == "Gpt") { words[0] = "GPT-" + words[1]; words.RemoveAt(1); }
        return string.Join(" ", words);
    }
}
