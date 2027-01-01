namespace ModeSwitcher.Core;

public static class Modes { public const string Normal = "normal", Game = "game", Night = "night"; }
public static class Tiers { public const string Light = "light", Heavy = "heavy"; }

public sealed class AppState
{
    public string Mode { get; set; } = Modes.Normal;
    public string Tier { get; set; } = Tiers.Light;
    public string? Game { get; set; }
    public string? GameExe { get; set; }
    public long Epoch { get; set; }
    public bool Auto { get; set; } = true;
    public bool StartedByAuto { get; set; }
    public DateTimeOffset Heartbeat { get; set; }
    public double CpuPercent { get; set; }
    public int FreeRamMb { get; set; }
    public int FreeVramMb { get; set; }
    /// <summary>야간 모드에서 모든 AI가 끝나면 컴퓨터를 끈다.</summary>
    public bool ShutdownWhenDone { get; set; }
    public int ShutdownMinutes { get; set; } = 60;
    /// <summary>과부하 방지. 일반과 야간 모드에서 켜고 끈다. 게임 모드에서는 이 값과 상관없이 항상 적용한다.</summary>
    public bool Guard { get; set; }
    /// <summary>과부하 방지 중에 AI가 실행한 프로그램이 쓸 코어 수. 0이면 기본값(저전력 코어 전부)이다.</summary>
    public int GuardCores { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int ChosenCores => GuardCores > 0 ? Math.Min(GuardCores, Win32.CoreCount) : Win32.SaverCount;
    /// <summary>실제로 쓰는 코어 수. 게임 모드에서는 슬라이더를 올려 두었어도 고성능 코어를 게임에 남긴다.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Cores => Mode == Modes.Game ? Math.Min(ChosenCores, Win32.SaverCount) : ChosenCores;
    /// <summary>끝까지 올리면 코어는 줄이지 않고 순서만 지킨다.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Limited => Cores < Win32.CoreCount;
    /// <summary>야간 자동 종료의 빠른 선택 버튼(분).</summary>
    public int[] OffPresets { get; set; } = [.. DefaultPresets];
    public static readonly int[] DefaultPresets = [60, 120];
    /// <summary>AI별 야간 허용 범위. 없는 AI는 기본(모두 보류)이다. 앱이 이 파일을 2초마다 다시 쓰므로 밖에서 고쳐도 남지 않는다.</summary>
    public Dictionary<string, NightScope> NightScopes { get; set; } = [];
    public NightScope ScopeOf(string agent) => NightScopes.GetValueOrDefault(agent) ?? new();
    [System.Text.Json.Serialization.JsonIgnore] public bool IsDefault => ChosenCores == Win32.SaverCount && OffPresets.SequenceEqual(DefaultPresets) && NightScopes.Values.All(x => x.Level == NightScope.Basic);

    /// <summary>줄을 세우고 CPU 상한을 거는 중인가. 끝난 작업의 자리는 앱이 비우므로, 앱이 꺼졌으면 기다리지 않는다.</summary>
    public bool Guarding(DateTimeOffset now) => (Guard || Mode == Modes.Game) && now - Heartbeat < TimeSpan.FromMinutes(1);

    /// <summary>앱이 죽어도 모드가 영원히 남지 않게 한다. 게임은 1분, 야간은 12시간 뒤 일반으로 본다.</summary>
    public string Effective(DateTimeOffset now) => Mode switch
    {
        Modes.Game when now - Heartbeat < TimeSpan.FromMinutes(1) => Modes.Game,
        Modes.Night when now - Heartbeat < TimeSpan.FromHours(12) => Modes.Night,
        _ => Modes.Normal,
    };
}

public sealed class LogEntry
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Kind { get; set; } = "";      // decision, continue, note, held, allowed, defer, rewrite, process, mode, error
    public string Agent { get; set; } = "";
    public string Session { get; set; } = "";
    public string Project { get; set; } = "";
    public string Title { get; set; } = "";
    public string Choice { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Undo { get; set; } = "";
}

/// <summary>야간에 보류했거나 게임 때문에 미룬 일.</summary>
public sealed class Pending
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Kind { get; set; } = "held";   // held(야간 보류) | deferred(게임 대기)
    public string Agent { get; set; } = "";
    public string Session { get; set; } = "";
    public string Project { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string? Terminal { get; set; }
    public string Note { get; set; } = "";       // AI가 명령에 붙인 짧은 설명. 없을 수 있다
    public string What { get; set; } = "";
    public string Why { get; set; } = "";
    public string Status { get; set; } = "open"; // open | resumed | dismissed(사용자가 지움)
}
public sealed class PendingList { public List<Pending> Items { get; set; } = []; }

public sealed class SessionInfo
{
    public string Id { get; set; } = "";
    public string Agent { get; set; } = "";
    public int AgentPid { get; set; }
    public string Cwd { get; set; } = "";
    public string Project { get; set; } = "";
    public string? Terminal { get; set; }
    public string State { get; set; } = "working"; // working | idle | limited(사용 한도) | ended
    public DateTimeOffset LastSeen { get; set; }
    public long ToldEpoch { get; set; }
    /// <summary>같은 세션 번호를 쓰는 서브 에이전트가 각각 어느 모드까지 알고 있는지.</summary>
    public Dictionary<string, long> SubTold { get; set; } = [];
    public int NightContinues { get; set; }
    public List<int> AskedPids { get; set; } = [];
}
public sealed class SessionList
{
    public Dictionary<string, SessionInfo> Items { get; set; } = [];

    /// <summary>미룬 일을 이어서 하라고 알릴 터미널. 세션을 다른 터미널에서 다시 열었으면 미룬 때가 아니라 지금의 터미널이고, 끝난 세션이면 없다.</summary>
    public string? TerminalOf(Pending p) => !Items.TryGetValue(p.Session, out var s) ? p.Terminal : s.State == "ended" ? null : s.Terminal ?? p.Terminal;
}

/// <summary>
/// 한 번에 하나만 도는 무거운 작업. 줄은 훅이 서고, 정말 끝났는지는 앱이 실제 프로세스를 보고 정한다.
/// 훅만으로는 백그라운드로 돌린 작업이 끝났는지 알 수 없다.
/// </summary>
public sealed class Job
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Call { get; set; } = "";       // 같은 명령의 시작 신호와 끝 신호를 잇는 값
    public string Name { get; set; } = "";       // 규칙의 도구 이름
    public string Agent { get; set; } = "";
    public string Session { get; set; } = "";
    public string Project { get; set; } = "";
    public int AgentPid { get; set; }
    public bool Shell { get; set; }              // 명령 실행. 아니면 이미 떠 있는 도구(MCP)가 하는 작업이다
    public DateTimeOffset At { get; set; }       // 줄을 선 시각
    public DateTimeOffset Seen { get; set; }     // 기다리는 훅이 마지막으로 살아 있던 시각
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? Returned { get; set; } // AI가 명령의 결과를 받은 시각. 백그라운드 작업은 이때부터 시작이다
    public bool Go { get; set; }                 // 사용자가 바로 실행을 눌렀다
}
public sealed class JobList { public List<Job> Items { get; set; } = []; }

/// <summary>게임 모드에서 동시에 도는 서브 에이전트 수를 세는 자리표.</summary>
public sealed class Slot { public string Kind { get; set; } = ""; public string Session { get; set; } = ""; public DateTimeOffset At { get; set; } }
public sealed class SlotList { public List<Slot> Items { get; set; } = []; }

/// <summary>앱이 세션에게 "이 프로세스 아직 필요한가"를 묻고 받는 답.</summary>
public sealed class ProcessAsk
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public string Session { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string Answer { get; set; } = "";     // "" | keep | release
}
public sealed class AskList { public List<ProcessAsk> Items { get; set; } = []; }
