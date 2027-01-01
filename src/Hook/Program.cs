using System.Text;
using ModeSwitcher.Core;

// 사용법
//   ams-hook <claude|codex|antigravity> <이벤트> [wait]   (입력은 stdin, 훅이 호출. wait면 무거운 작업의 차례를 오래 기다린다)
//   ams-hook note "질문 | 선택 | 이유 | 되돌리는 방법"
//   ams-hook keep|release <PID>
// 어떤 오류가 나도 종료 코드 0과 빈 결과를 내서 AI 작업을 막지 않는다.
var utf8 = new UTF8Encoding(false);
Console.OutputEncoding = utf8;
Store? store = null;
try
{
    store = Store.Open();
    if (args.Length == 0) { Console.Write("{}"); return 0; }
    switch (args[0])
    {
        case "note":
            var p = string.Join(" ", args.Skip(1)).Split('|', StringSplitOptions.TrimEntries);
            if (p[0] == "") { Console.WriteLine("기록할 내용이 없습니다."); return 0; }
            store.Log(new LogEntry
            {
                Kind = "note", Project = Workspace.Name(Environment.CurrentDirectory), Title = p[0],
                Choice = p.ElementAtOrDefault(1) ?? "", Reason = p.ElementAtOrDefault(2) ?? "", Undo = string.Join(" | ", p.Skip(3)),
            });
            Console.WriteLine("기록했습니다.");
            return 0;
        case "keep" or "release" when args.Length > 1 && int.TryParse(args[1], out var pid):
            // 앱이 물어본 프로세스에 대한 답만 받는다. 임의의 PID는 종료할 수 없다.
            var ok = store.Update<AskList, bool>("asks.json", l =>
            {
                if (l.Items.FirstOrDefault(x => x.Pid == pid) is not { } a) return false;
                a.Answer = args[0];
                return true;
            });
            Console.WriteLine(ok ? "전달했습니다." : "확인을 요청한 프로세스가 아닙니다.");
            return 0;
    }
    if (args.Length < 2) { Console.Write("{}"); return 0; }

    var input = new StreamReader(Console.OpenStandardInput(), utf8).ReadToEnd();
    var rules = RuleSet.Load(store);
    var hook = HookInput.Parse(args[0], args[1], input);
    var exe = Path.Combine(AppContext.BaseDirectory, "ams-hook.exe");
    var result = new HookEngine(store, rules, store.Read<AppState>("state.json"), exe, DateTimeOffset.Now) { Wait = TimeSpan.FromSeconds(args.Contains("wait") ? Installer.WaitSeconds : 5) }
        .Run(hook, FindAgent(args[0], rules), Environment.GetEnvironmentVariable("ORCA_TERMINAL_HANDLE"));
    Console.Write(result.ToJsonString(new() { TypeInfoResolver = HookJson.Default, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}
catch (Exception e)
{
    try { store?.Log(new LogEntry { Kind = "error", Agent = args.FirstOrDefault() ?? "", Title = "훅 처리 실패", Reason = e.GetType().Name + ": " + e.Message }); } catch { }
    Console.Write("{}");
}
return 0;

static int FindAgent(string agent, RuleSet rules)
{
    var names = rules.Agents.FirstOrDefault(a => a.Id == agent)?.Processes ?? [];
    var all = Win32.Snapshot();
    var pid = Environment.ProcessId;
    for (var i = 0; i < 12 && all.TryGetValue(pid, out var p); i++, pid = p.Parent)
        if (names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) return p.Pid;
    return 0;
}
