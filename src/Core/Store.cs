using System.Text.Encodings.Web;
using System.Text.Json;

namespace ModeSwitcher.Core;

/// <summary>모든 파일은 프로그램 폴더 안(rules, data)에만 둔다.</summary>
public sealed class Store
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        TypeInfoResolver = JsonSerializer.IsReflectionEnabledByDefault ? new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() : HookJson.Default,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
    static readonly JsonSerializerOptions Line = new(Json) { WriteIndented = false };

    public string Home { get; }
    public string Data { get; }
    public Store(string home) { Home = home; Data = Path.Combine(home, "data"); Directory.CreateDirectory(Data); }

    public static Store Open() => Find() is { } home ? new Store(home) : throw new DirectoryNotFoundException("rules/default-rules.json을 찾을 수 없습니다.");
    /// <summary>규칙이 있는 폴더. 압축을 풀지 않고 프로그램만 꺼내 켰으면 없다.</summary>
    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("AMS_HOME");
        if (!string.IsNullOrEmpty(env)) return env;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "rules", "default-rules.json"))) return d.FullName;
        return null;
    }

    public string PathOf(string name) => Path.Combine(Data, name);

    public T Read<T>(string name) where T : new() => ReadFile<T>(PathOf(name));

    public static T ReadFile<T>(string path) where T : new()
    {
        for (var i = 0; i < 4; i++)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T() : new T(); }
            catch (IOException) { Thread.Sleep(15); }
            catch (JsonException) { return new T(); }
        }
        return new T();
    }

    public void Write<T>(string name, T value)
    {
        var path = PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomic(path, JsonSerializer.Serialize(value, Json));
    }

    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + "." + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        File.WriteAllText(tmp, text);
        for (var i = 0; ; i++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (Exception e) when (i < 8 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(15); }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
    }

    /// <summary>여러 훅 프로세스가 같은 파일을 동시에 고쳐도 안전하게 한다.</summary>
    public TResult Update<T, TResult>(string name, Func<T, TResult> change) where T : new()
    {
        using var m = new Mutex(false, "Local\\ams-" + Math.Abs(StableHash(PathOf(name).ToLowerInvariant())));
        var held = false;
        try
        {
            try { held = m.WaitOne(3000); } catch (AbandonedMutexException) { held = true; }
            var v = Read<T>(name);
            var r = change(v);
            Write(name, v);
            return r;
        }
        finally { if (held) m.ReleaseMutex(); }
    }

    public static int StableHash(string s) { unchecked { var h = 17; foreach (var c in s) h = h * 31 + c; return h == int.MinValue ? 0 : h; } }

    public void Log(LogEntry e)
    {
        var dir = Path.Combine(Data, "logs");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, e.At.ToLocalTime().ToString("yyyy-MM-dd") + ".jsonl");
        var text = JsonSerializer.Serialize(e, Line) + "\n";
        for (var i = 0; i < 8; i++)
        {
            try
            {
                using var f = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
                f.Write(System.Text.Encoding.UTF8.GetBytes(text));
                return;
            }
            catch (IOException) { Thread.Sleep(15); }
        }
    }

    public List<LogEntry> ReadLogs(int days)
    {
        var list = new List<LogEntry>();
        for (var d = 0; d < days; d++)
        {
            var file = Path.Combine(Data, "logs", DateTime.Now.AddDays(-d).ToString("yyyy-MM-dd") + ".jsonl");
            if (!File.Exists(file)) continue;
            try
            {
                using var f = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                while (f.ReadLine() is { } l)
                    try { if (JsonSerializer.Deserialize<LogEntry>(l, Json) is { } e) list.Add(e); } catch (JsonException) { }
            }
            catch (IOException) { }
        }
        return list.OrderByDescending(x => x.At).ToList();
    }
}
