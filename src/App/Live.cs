using System.Diagnostics;
using System.IO;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>화면이 쓰는 앱별 기억. 접은 묶음은 예전부터 쓰던 ui.json에 따로 둔다.</summary>
sealed class Memory { public string Shade { get; set; } = "system"; public bool Toured { get; set; } public DateTimeOffset Approved { get; set; } }

/// <summary>실제 컴퓨터를 보고 바꾼다. 오래 걸릴 수 있는 일은 화면이 멈추지 않게 뒤에서 한다.</summary>
sealed class Live : Host
{
    readonly Engine engine;
    readonly Store store;
    readonly Installer installer;
    readonly Inventory inventory;
    readonly Shell shell;
    readonly Memory memory;
    readonly Action quit;

    public Live(Engine engine, Store store, Installer installer, Inventory inventory, Shell shell, Action quit) : base(new View(engine.State, new(0, 0), new(0, 0), new(0, 0), [], [], 0, 0, 0))
    {
        (this.engine, this.store, this.installer, this.inventory, this.shell, this.quit) = (engine, store, installer, inventory, shell, quit);
        memory = store.Read<Memory>("view.json");
        Folded = [.. store.Read<List<string>>("ui.json")];
        Tools = null;
        ReadLinks();
        ReadGames();
    }

    /// <summary>바꾼 것은 바로 화면에 보이고, 컴퓨터 상태는 이어서 다시 읽는다.</summary>
    protected override async Task Update(Action change) { await Task.Run(change); await Done(); await Refresh(); }
    public override async Task Refresh()
    {
        View = await Task.Run(engine.Tick);
        if (Unapproved && await Task.Run(Approved)) Unapproved = false;
        if (!Toured) { ReadLinks(); foreach (var a in Agents.Except(Heard).ToList()) if (LinkOf(a) == Link.On && await Task.Run(() => a == "codex" ? Approved() : Signal(a))) Heard.Add(a); }
        await Done();
    }
    public override void Fold(string agent) { base.Fold(agent); store.Write("ui.json", Folded.ToList()); }

    // ---------- 모드 ----------
    public override Task SetMode(string mode) => Update(() => engine.SetMode(mode));
    public override Task SetAuto(bool on) => Update(() => engine.SetAuto(on));
    public override Task SetGuard(bool on)
    {
        var rest = Agents.Where(a => LinkOf(a) != Link.On).ToList();
        if (on && rest.Count > 0) Say($"{string.Join(", ", rest.Select(Name))}도 순서를 기다리게 하려면 연결해야 합니다.", "연결", async () => { foreach (var a in rest) await SetLink(a, true); });
        return Update(() => engine.SetGuard(on));
    }
    int cores;
    public override async Task SetCores(int n) { cores = n; await Task.Run(() => engine.SetGuardCores(cores)); await Done(); }     // 빠르게 옮겨도 마지막 값이 남게 실행할 때 읽는다
    public override async Task SetTier(string tier)
    {
        if (tier != "ignore") { await Update(() => engine.SetTier(tier)); return; }
        var exe = Path.GetFileName(S.GameExe ?? "");
        var was = Rule(exe);
        await Update(engine.NotGame);
        ReadGames();
        Say("게임이 아닌 것으로 기억하고 일반 모드로 돌아왔습니다.", "되돌리기", async () =>
        {
            await Update(() => { engine.SaveGameRule(exe, was); if (!S.Auto) engine.SetMode(Modes.Game); });    // 자동 감지가 켜져 있으면 스스로 다시 알아본다
            ReadGames();
            await Done();
        });
    }
    public override Task SetOff(bool on, int minutes) => Update(() => engine.SetShutdown(on, minutes));
    public override Task SetPreset(int i, int minutes) => Update(() => engine.SetOffPreset(i, minutes));
    public override Task SetScopes(Dictionary<string, NightScope> scopes) => Update(() =>
    {
        foreach (var a in S.NightScopes.Keys.Except(scopes.Keys).ToList()) engine.SetNightScope(a, NightScope.Basic);
        foreach (var (a, x) in scopes) if (S.ScopeOf(a) is var old && (old.Level != x.Level || !old.Allow.ToHashSet().SetEquals(x.Allow))) engine.SetNightScope(a, x.Level, x.Allow);
    });
    public override Task Reset()
    {
        var (n, presets, scopes) = (S.GuardCores, S.OffPresets, S.NightScopes);
        Say("처음 값으로 되돌렸습니다.", "되돌리기", async () =>
        {
            await Update(() => { engine.SetGuardCores(n); for (var i = 0; i < presets.Length; i++) engine.SetOffPreset(i, presets[i]); });
            await SetScopes(scopes);
        });
        return Update(engine.ResetSettings);
    }

    // ---------- 작업 ----------
    public override async Task Clean() { Say(await Task.Run(engine.CleanNow)); await Refresh(); }
    public override async Task End(AgentRow a)
    {
        Say(await Task.Run(() => engine.EndSession(a.Pid)) ? "세션을 종료했습니다. 대화는 AI의 재개 기능으로 다시 열 수 있습니다." : "종료하지 못했습니다.");
        await Refresh();
    }
    public override async Task Do(TaskRow t)
    {
        switch (t.Action)
        {
            case TaskAction.ResumeProcess:
                await Task.Run(() => engine.ResumeProcess(int.Parse(t.Key)));
                Say("다시 시작했습니다.");
                break;
            case TaskAction.RunNow:
                await Task.Run(() => engine.RunNow(t.Key));
                Say("기다리지 않고 바로 시작합니다. CPU 상한은 그대로입니다.");
                break;
            case TaskAction.ContinueDeferred:
                var items = OpenDeferred(t.Key);
                Mark(items, "resumed");
                await Tell(items, "게임이 끝났습니다. 게임 때문에 미뤄 둔 작업을 이어서 진행하세요.");
                break;
            case TaskAction.DropDeferred:
                var gone = OpenDeferred(t.Key);
                Mark(gone, "dismissed");
                Say("목록에서 지웠습니다. AI에게는 알리지 않습니다.", "되돌리기", () => { Mark(gone, "open"); _ = Refresh(); });
                break;
        }
        await Refresh();
    }

    List<Pending> OpenDeferred(string session) => store.Read<PendingList>("pending.json").Items.Where(x => x.Status == "open" && x.Kind == "deferred" && x.Session == session).ToList();
    void Mark(List<Pending> items, string status)
    {
        var ids = items.Select(x => x.Id).ToHashSet();
        store.Update<PendingList, int>("pending.json", l => { foreach (var x in l.Items.Where(x => ids.Contains(x.Id))) x.Status = status; return 0; });
    }

    /// <summary>담당 세션의 Orca 터미널에 알린다. 명령 내용은 넣지 않고 파일 위치만 전한다.</summary>
    async Task Tell(List<Pending> items, string text)
    {
        text += $" 대상은 {store.PathOf("pending.json").Replace('\\', '/')} 파일에서 id가 {string.Join(", ", items.Select(x => x.Id))}인 항목입니다.";
        var terminal = items.Count > 0 ? store.Read<SessionList>("sessions.json").TerminalOf(items[0]) : null;
        if (!string.IsNullOrEmpty(terminal) && await OrcaTabs.Run("terminal", "send", "--terminal", terminal, "--text", text, "--enter", "--json") != null) { Say("담당 AI에게 전달했습니다."); return; }
        try { System.Windows.Clipboard.SetText(text); Say("세션에 바로 전달하지 못해 안내 문구를 복사했습니다. 담당 AI에 붙여넣으세요."); }
        catch (System.Runtime.InteropServices.COMException) { Say("세션에 전달하지 못했습니다. 담당 AI에게 직접 이어서 진행하라고 알려주세요."); }
    }

    // ---------- 게임 목록 ----------
    GameRules Mine => store.Read<RuleSet>("user-rules.json").Games;
    string Rule(string exe) { var m = Mine; bool In(List<string> l) => l.Contains(exe, StringComparer.OrdinalIgnoreCase); return In(m.Light) ? Tiers.Light : In(m.Heavy) ? Tiers.Heavy : In(m.Ignore) ? "ignore" : ""; }
    void ReadGames()
    {
        var m = Mine;
        Games = [.. m.Light.Select(x => (x, Tiers.Light)).Concat(m.Heavy.Select(x => (x, Tiers.Heavy))).Concat(m.Ignore.Select(x => (x, "ignore"))).OrderBy(x => x.x)];
        // 지금 하는 게임은 정하지 않았어도 맨 위에 보여 바로 바꿀 수 있게 한다
        if (S.GameExe is { } cur && Path.GetFileName(cur) is var exe && Games.All(g => !g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))) Games = [(exe, S.Tier), .. Games];
    }
    public override async Task SetGame(string exe, string kind)
    {
        // 지금 하는 게임이면 기억만 하지 않고 바로 적용한다
        if (exe.Equals(Path.GetFileName(S.GameExe), StringComparison.OrdinalIgnoreCase) && kind != "") await SetTier(kind); else await Task.Run(() => engine.SaveGameRule(exe, kind));
        ReadGames();
        await Refresh();
    }
    public override Task<List<(string Exe, string Title)>> Running() => Task.Run(() =>
    {
        var vram = GpuMemory.ByPid();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        // 이미 목록에 있는 것과 게임이 아닌 것으로 아는 것(실행기, 배경 화면 등)은 뺀다
        var m = Mine;
        var skip = m.Light.Concat(m.Heavy).Concat(engine.Rules.Games.Ignore).Concat(engine.Rules.Agents.SelectMany(a => a.Processes)).Append("AiModeSwitcher.exe").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Win32.PidsWithWindows().Select(pid => (Vram: vram.GetValueOrDefault(pid), Path: Win32.PathOf(pid)))
            .Where(x => x.Path != "" && !x.Path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) && !skip.Contains(Path.GetFileName(x.Path)))
            .OrderByDescending(x => x.Vram).Select(x => (Path.GetFileName(x.Path), GameCatalog.Title(x.Path))).DistinctBy(x => x.Item1.ToLowerInvariant()).Take(8).ToList();
    });
    public override string? Browse()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "게임 실행 파일 고르기", Filter = "실행 파일|*.exe" };
        return d.ShowDialog() == true ? Path.GetFileName(d.FileName) : null;
    }

    // ---------- AI와 도구 ----------
    void ReadLinks()
    {
        Agents = [.. Installer.Agents.Where(installer.Present)];
        links = Agents.ToDictionary(a => a, a => installer.Outdated(a) ? Link.Old : installer.Connected(a) ? Link.On : Link.Off);
        Unapproved = LinkOf("codex") == Link.On && !Approved();
    }
    /// <summary>승인하기 전에는 신호가 오지 않으므로, 연결한 뒤에 켠 Codex에서 신호가 왔으면 승인한 것이다. 다시 연결할 때까지 기억한다.</summary>
    bool Approved()
    {
        if (installer.ConnectedAt("codex") is not { } at || memory.Approved >= at) return true;
        if (!Signal("codex")) return false;
        Keep(m => m.Approved = at);
        return true;
    }
    /// <summary>연결한 뒤에 신호가 왔는가. Codex는 예전에 승인한 세션이 계속 신호를 보내므로, 연결한 뒤에 켠 것만 본다.</summary>
    bool Signal(string agent) => installer.ConnectedAt(agent) is { } at && store.Read<SessionList>("sessions.json").Items.Values
        .Any(s => s.Agent == agent && s.LastSeen > at && (agent != "codex" || DateTimeOffset.FromFileTime(Win32.Times(s.AgentPid).Start) > at));
    public override async Task SetLink(string agent, bool on)
    {
        try
        {
            if (on) installer.Connect(agent); else installer.Disconnect(agent);
            Say(!on ? $"{Name(agent)} 연결을 해제했습니다." : agent == "codex" ? "Codex 연결을 마쳤습니다. Codex에서 /hooks를 열어 새 훅을 승인하세요." : $"{Name(agent)} 연결을 마쳤습니다. 열려 있던 세션은 닫고 다시 여세요.");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { Say("설정을 바꾸지 못했습니다: " + x.Message); }
        ReadLinks();
        await Done();
        await Refresh();
    }

    List<Found>? found;
    readonly Dictionary<string, (ToolRule? Rule, string Message)> drafts = [];
    readonly HashSet<string> drafting = [];
    bool scanning;
    public override async Task Reread()
    {
        ReadLinks(); ReadGames();
        await Done();
        if (scanning) return;
        scanning = true;
        try { found = await Task.Run(() => inventory.Scan(engine.Rules)); } finally { scanning = false; }
        await ListTools();
    }
    Task ListTools()
    {
        Tools = [.. inventory.Compare(found ?? []).OrderBy(c => c.What).ThenBy(c => c.Item.Covered).ThenBy(c => c.Item.Name).Select(c =>
        {
            var f = c.Item;
            var d = drafts.GetValueOrDefault(f.Id);
            var note = c.What == "removed" ? "더는 설치되어 있지 않아 규칙을 끕니다." : f.Covered ? "전용 규칙이 있습니다." : d.Rule != null ? $"새 규칙({d.Rule.Class}): {d.Message}" : d.Message ?? "기본 규칙으로 처리합니다. 사용량과 창 표시 여부를 봅니다.";
            return new News(f, c.What == "added", note, d.Rule != null, drafting.Contains(f.Id));
        })];
        CanUndoTools = inventory.CanUndo;
        return Done();
    }
    public override async Task ApplyTools()
    {
        if (found == null) return;
        var n = Tools?.Count ?? 0;
        inventory.Apply(found, drafts.Values.Where(x => x.Rule != null).Select(x => x.Rule!).ToList());
        engine.ReloadRules();
        drafts.Clear();
        await ListTools();
        Say($"도구 {n}개를 규칙에 반영했습니다.", "되돌리기", () => _ = UndoTools());
    }
    public override async Task UndoTools() { inventory.Undo(); engine.ReloadRules(); await ListTools(); Say("이전 규칙으로 되돌렸습니다."); }
    public override async Task Draft(News n)
    {
        if (n.Drafted) { drafts.Remove(n.Item.Id); await ListTools(); return; }
        drafting.Add(n.Item.Id);
        await ListTools();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        drafts[n.Item.Id] = await Inventory.Draft(n.Item, limit.Token);
        drafting.Remove(n.Item.Id);
        await ListTools();
    }

    // ---------- 프로그램 ----------
    void Keep(Action<Memory> change) { change(memory); store.Write("view.json", memory); }
    public override string Shade { get => memory.Shade; set => Keep(m => m.Shade = value); }
    public override bool Toured { get => memory.Toured; set => Keep(m => m.Toured = value); }
    public override bool AutoStart { get => shell.AutoStart; set => Try(() => shell.AutoStart = value, value ? "다음 로그인부터 자동으로 시작합니다." : "자동 실행을 껐습니다."); }
    public override bool Shortcut { get => shell.HasShortcut; set => Try(() => { if (value) shell.CreateShortcut(); else shell.RemoveShortcut(); }, value ? "바탕화면에 바로가기를 만들었습니다." : "바로가기를 지웠습니다."); }
    public override bool? Pinned { get => shell.Pinned; set => Try(() => shell.Pinned = value, value == true ? "작업 표시줄에 로봇을 꺼냈습니다." : "로봇을 숨겨진 아이콘으로 옮겼습니다."); }
    void Try(Action a, string? done = null)
    {
        try { a(); if (done != null) Say(done); }
        catch (Exception x) when (x is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException or System.Reflection.TargetInvocationException) { Say("바꾸지 못했습니다: " + (x.InnerException ?? x).Message); }
    }
    public override void Quit() => quit();
    public override bool Removable => Places.Setup.Here;
    /// <summary>묻고 지우는 일은 따로 켠 프로그램이 한다. Windows 설정에서 제거할 때와 같은 길이다.</summary>
    public override void Uninstall() => Try(() => Process.Start(new ProcessStartInfo(Places.Setup.Exe, "--uninstall") { UseShellExecute = false })?.Dispose());

    // ---------- 기록 ----------
    /// <summary>야간에 AI가 스스로 정한 일은 빼고 보여 준다. 그 내용은 각 AI의 마지막 답변에 있다.</summary>
    public override List<LogEntry> Logs(int days) => store.ReadLogs(days).Where(x => x.Kind is "process" or "defer" or "deferred" or "mode" or "error" or "allowed").Take(300).ToList();
    public override void OpenLogs()
    {
        var d = Path.Combine(store.Data, "logs"); Directory.CreateDirectory(d);
        Process.Start(new ProcessStartInfo("explorer.exe", d) { UseShellExecute = true });
    }

    // ---------- 버그 제보 ----------
    public override string Details() => Reporter.Facts(this, store.ReadLogs(7));
    public override void SendReport(string what, string details) => Reporter.Open(this, what, details);
    public override void CopyReport(string what, string details) => Reporter.Copy(this, what, details);
}
