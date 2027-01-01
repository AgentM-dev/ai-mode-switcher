namespace ModeSwitcher.Core;

public sealed class Applied
{
    public int Pid { get; set; }
    public long Start { get; set; }
    public string Name { get; set; } = "";
    public uint Priority { get; set; }
    public bool Lowered { get; set; }
    public bool Suspended { get; set; }
    /// <summary>코어 상한을 걸기 전에 쓰던 코어. 걸지 않았으면 0.</summary>
    public ulong Cores { get; set; }
}
public sealed class AppliedList { public List<Applied> Items { get; set; } = []; public List<string> StoppedServices { get; set; } = []; }

/// <summary>
/// 우리가 바꾼 프로세스를 파일에 기록해 두고, 앱이 비정상 종료돼도 다음 실행 때 원래대로 돌린다.
/// </summary>
public sealed class ProcessControl
{
    readonly Store store;
    readonly Dictionary<int, Applied> items;
    public List<string> StoppedServices { get; }

    public ProcessControl(Store s)
    {
        store = s;
        var saved = s.Read<AppliedList>("applied.json");
        items = saved.Items.GroupBy(x => x.Pid).ToDictionary(g => g.Key, g => g.Last());
        StoppedServices = saved.StoppedServices;
    }

    public void Save() => store.Write("applied.json", new AppliedList { Items = [.. items.Values], StoppedServices = StoppedServices });

    /// <summary>코어 상한을 건 기록이 남아 있는가. 정상 종료하면 모두 지워진다.</summary>
    public bool HadCaps => items.Values.Any(a => a.Cores != 0);
    static bool Same(Applied a) => a.Start != 0 && Win32.Times(a.Pid).Start == a.Start;
    public bool IsSuspended(int pid) => items.TryGetValue(pid, out var a) && a.Suspended && Same(a);
    public IEnumerable<Applied> Suspended => items.Values.Where(a => a.Suspended && Same(a));

    Applied Entry(int pid, string name, int[]? parents = null)
    {
        var start = Win32.Times(pid).Start;
        if (items.TryGetValue(pid, out var a) && a.Start == start) return a;
        var priority = Win32.GetPriority(pid);
        // 게임 모드 중에 태어난 프로세스는 우리가 낮춘 부모의 우선순위를 물려받는다. 그 값은 원래 값이 아니므로 부모의 원래 값을 쓴다.
        if (priority is Win32.BelowNormal or Win32.Idle)
            foreach (var p in parents ?? [])
                if (p != pid && items.TryGetValue(p, out var up) && up.Lowered && Same(up) && up.Start <= start) { priority = up.Priority; break; }
        return items[pid] = new Applied { Pid = pid, Start = start, Name = name, Priority = priority };
    }

    static int Rank(uint cls) => cls switch { Win32.Idle => 0, Win32.BelowNormal => 1, Win32.Normal => 2, _ => 3 };

    /// <summary>우선순위를 낮춘다. 원래 더 낮았던 프로세스를 올리는 일은 없다.</summary>
    public bool Lower(int pid, string name, uint cls, bool eco, params int[] parents)
    {
        var a = Entry(pid, name, parents);
        if (a.Start == 0 || a.Priority == 0) { items.Remove(pid); return false; }
        var target = Rank(a.Priority) < Rank(cls) ? a.Priority : cls;
        if (a.Lowered && Win32.GetPriority(pid) == target) return false;
        if (!Win32.SetPriority(pid, target)) { if (!a.Suspended && a.Cores == 0) items.Remove(pid); return false; }
        Win32.SetEco(pid, eco);
        a.Lowered = true;
        return true;
    }

    /// <summary>쓸 수 있는 코어를 줄인다. 그 뒤에 띄우는 자식도 물려받는다.</summary>
    public bool Cap(int pid, string name, nuint cores, params int[] parents)
    {
        var a = Entry(pid, name, parents);
        var now = a.Start == 0 ? 0 : Win32.GetCores(pid);
        if (a.Cores != 0 && now == cores) return false;    // 프로그램이 스스로 코어를 다시 정했으면 아래에서 한 번 더 건다
        if (now == 0 || !Win32.SetCores(pid, cores)) { if (!a.Lowered && !a.Suspended) items.Remove(pid); return false; }
        caps.Add(cores);
        // 상한과 같은 값이면 원래 값이 아니다. 상한을 건 부모에게서 물려받았거나, 상한을 조절하기 전에 우리가 건 것이다
        if (!IsCap(now)) a.Cores = now; else if (a.Cores == 0) a.Cores = Win32.AllCores;
        return true;
    }
    readonly HashSet<nuint> caps = [];                     // 앱을 켠 뒤로 건 적이 있는 상한. 조절할 때마다 늘어난다
    public bool IsCap(nuint cores) => caps.Contains(cores);

    public bool Uncap(int pid)
    {
        if (items.TryGetValue(pid, out var a) && a.Cores != 0 && Same(a)) { Win32.SetCores(pid, (nuint)a.Cores); a.Cores = 0; return true; }
        if (IsCap(Win32.GetCores(pid))) Win32.SetCores(pid, Win32.AllCores);   // 기록은 없지만 상한을 건 부모에게서 물려받았다
        return false;
    }
    public List<int> Capped => [.. items.Values.Where(a => a.Cores != 0).Select(a => a.Pid)];

    public bool Suspend(int pid, string name)
    {
        var a = Entry(pid, name);
        if (a.Start == 0) { items.Remove(pid); return false; }
        if (a.Suspended) return false;      // 두 번 멈추면 한 번에 풀리지 않는다
        a.Suspended = true;
        Save();                              // 멈추기 전에 기록해야 복구할 수 있다
        if (Win32.Suspend(pid)) return true;
        a.Suspended = false;
        return false;
    }

    public bool Resume(int pid)
    {
        if (!items.TryGetValue(pid, out var a) || !a.Suspended) return false;
        a.Suspended = false;
        return Same(a) && Win32.Resume(pid);
    }

    public int RestoreAll()
    {
        var n = 0;
        foreach (var a in items.Values.Where(Same))
        {
            if (a.Suspended && Win32.Resume(a.Pid)) n++;
            if (a.Lowered) { Win32.SetEco(a.Pid, false); Win32.SetPriority(a.Pid, a.Priority); }
            if (a.Cores != 0) Win32.SetCores(a.Pid, (nuint)a.Cores);
        }
        items.Clear();
        Save();
        return n;
    }

    public void Forget(IReadOnlyDictionary<int, Proc> alive) { foreach (var p in items.Keys.Where(p => !alive.ContainsKey(p)).ToList()) items.Remove(p); }
}
