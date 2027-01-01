using ModeSwitcher.Core;
using Xunit.Abstractions;

namespace ModeSwitcher.Tests;

/// <summary>이 PC를 실제로 검색하고 규칙 초안을 하나 만들어 본다. Claude 사용량이 조금 든다. 실행: $env:AMS_SCAN=1</summary>
public sealed class ScanTests(ITestOutputHelper o)
{
    /// <summary>지금 실행 중인 AI 세션이 화면에 어떻게 나올지 확인한다. 일반 모드라 아무것도 바꾸지 않는다.</summary>
    [Fact]
    public async Task Show_running_agents()
    {
        if (Environment.GetEnvironmentVariable("AMS_AGENTS") is not { Length: > 0 } real) return;
        var home = Path.Combine(Path.GetTempPath(), "ams-agents-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, "rules")); Directory.CreateDirectory(Path.Combine(home, "data"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        File.Copy(Path.Combine(real, "data", "sessions.json"), Path.Combine(home, "data", "sessions.json"));
        var installer = new Installer(new Store(real), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.Combine(real, "dist", "ams-hook.exe"));
        foreach (var a in Installer.Agents) o.WriteLine($"{a} | 연결 {installer.ConnectedAt(a):HH:mm:ss} | 예전 명령 {installer.Outdated(a)}");
        var tabs = new OrcaTabs(OrcaTabs.Ask);
        using (var engine = new Engine(new Store(home), () => []) { ConnectedAt = installer.ConnectedAt, TabOf = tabs.Get, SelfPid = -1 })
        {
            engine.Tick(); await tabs.Reading;           // 탭 이름은 뒤에서 읽어 다음 확인부터 나온다
            foreach (var a in engine.Tick().Agents) o.WriteLine(a.ToString());
            var t = System.Diagnostics.Stopwatch.StartNew(); engine.Tick(); o.WriteLine($"두 번째 확인 | {t.ElapsedMilliseconds}ms");
        }
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Scan_and_draft()
    {
        if (Environment.GetEnvironmentVariable("AMS_SCAN") != "1") return;
        var home = Path.Combine(Path.GetTempPath(), "ams-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        var store = new Store(home);
        var found = new Inventory(store, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).Scan(RuleSet.Load(store));
        foreach (var f in found) o.WriteLine($"{f.Id} | {f.Name} | {(f.Covered ? "규칙 있음" : "기본 규칙")}");
        o.WriteLine("게임 " + GameCatalog.Load().Count);
        var (rule, message) = await Inventory.Draft(new Found { Id = "app:comfyui", Name = "HandBrake", Kind = "app" }, CancellationToken.None);
        o.WriteLine("초안: " + (rule == null ? "없음" : System.Text.Json.JsonSerializer.Serialize(rule, Store.Json)) + " " + message);
        Directory.Delete(home, true);
        Assert.NotEmpty(found);
    }
}
