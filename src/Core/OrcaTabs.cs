using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModeSwitcher.Core;

/// <param name="Auto">Orca의 자동 실행이 연 탭</param>
public sealed record OrcaTab(string Title, bool Auto);

/// <summary>
/// 세션이 열려 있는 Orca 탭의 이름과, 자동 실행이 연 탭인지를 Orca에 물어본다(읽기만 한다).
/// 화면이 기다리지 않게 뒤에서 읽는다. 아직 모르면 null이다.
/// </summary>
public sealed class OrcaTabs(Func<string[], Task<string?>> ask)
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\orca\resources\bin\orca.exe");

    readonly HashSet<string> asked = [], autos = [];
    volatile Dictionary<string, OrcaTab> tabs = [];
    DateTime next;
    /// <summary>뒤에서 읽는 중인 일. 시험에서 끝나기를 기다릴 때도 쓴다.</summary>
    public Task Reading { get; private set; } = Task.CompletedTask;

    /// <param name="terminal">훅이 적어 둔 ORCA_TERMINAL_HANDLE</param>
    public OrcaTab? Get(string? terminal)
    {
        if (string.IsNullOrEmpty(terminal)) return null;
        // 처음 보는 터미널은 바로, 그다음부터는 가끔 다시 읽는다
        if (Reading.IsCompleted && (asked.Add(terminal) || DateTime.Now >= next)) { next = DateTime.Now + Every; Reading = Task.Run(Read); }
        return tabs.GetValueOrDefault(terminal);
    }

    async Task Read()
    {
        try
        {
            // 답이 없으면(Orca가 꺼져 있음) 지난 값을 그대로 쓴다
            if (Rows(await ask(["terminal", "list", "--json"]), "terminals") is not { } all) return;
            // 탭이 닫히거나 기록이 밀려나면 실행 기록에서 탭 번호가 사라지므로, 한 번 확인한 탭은 기억해 둔다
            foreach (var r in Rows(await ask(["automations", "runs", "--limit", "50", "--json"]), "runs") ?? [])
                if (SessionMeta.S(r["terminalPaneKey"]) is { Length: > 0 } pane) autos.Add(pane);
            var now = new Dictionary<string, OrcaTab>();
            foreach (var t in all) now[SessionMeta.S(t["handle"])] = new(SessionMeta.S(t["title"]).Trim(), autos.Contains(SessionMeta.S(t["tabId"]) + ":" + SessionMeta.S(t["leafId"])));
            tabs = now;
        }
        catch (JsonException) { }                    // 공식 형식이 아니라서 바뀔 수 있다. 그러면 탭 이름 없이 보여준다
    }

    static List<JsonObject>? Rows(string? json, string name) =>
        json != null && ((JsonNode.Parse(json) as JsonObject)?["result"] as JsonObject)?[name] is JsonArray a ? [.. a.OfType<JsonObject>()] : null;

    /// <summary>Orca가 켜져 있을 때만 묻는다.</summary>
    public static async Task<string?> Ask(string[] args)
    {
        var on = Process.GetProcessesByName("Orca");
        foreach (var p in on) p.Dispose();
        return on.Length > 0 ? await Run(args) : null;
    }

    /// <summary>Orca 명령을 실행하고 출력을 돌려준다. 실패했거나 15초 안에 끝나지 않으면 null.</summary>
    public static async Task<string?> Run(params string[] args)
    {
        if (!File.Exists(Exe)) return null;
        var i = new ProcessStartInfo(Exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) i.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(i)!;
            var text = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { p.Kill(); return null; }
            return p.ExitCode == 0 ? await text : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
