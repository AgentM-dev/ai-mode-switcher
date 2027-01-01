using System.Runtime.InteropServices;
using System.Text;

namespace ModeSwitcher.Core;

public readonly record struct Proc(int Pid, int Parent, string Name);

public static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID; public nint th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32", SetLastError = true)] static extern nint CreateToolhelp32Snapshot(uint f, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(nint h, ref PROCESSENTRY32 e);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32NextW(nint h, ref PROCESSENTRY32 e);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, uint f, StringBuilder s, ref int n);
    [DllImport("kernel32")] static extern bool GetProcessTimes(nint h, out long create, out long exit, out long kernel, out long user);
    [DllImport("kernel32")] static extern uint GetPriorityClass(nint h);
    [DllImport("kernel32")] static extern bool SetPriorityClass(nint h, uint c);
    [DllImport("kernel32")] static extern bool TerminateProcess(nint h, uint code);
    [DllImport("ntdll")] static extern int NtSuspendProcess(nint h);
    [DllImport("ntdll")] static extern int NtResumeProcess(nint h);
    [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32")] static extern bool SetProcessInformation(nint h, int cls, ref Throttle t, int size);
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)] struct MemStatus { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, a, b, c, d, e; }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [StructLayout(LayoutKind.Sequential)] struct MemCounters { public uint cb, faults; public nuint peakWs, ws, a, b, c, d, pagefile, peakPagefile; }
    [DllImport("kernel32", EntryPoint = "K32GetProcessMemoryInfo")] static extern bool GetProcessMemoryInfo(nint h, out MemCounters c, uint cb);

    const uint QUERY = 0x1000, SET = 0x0200, TERMINATE = 1, SUSPEND = 0x0800;
    public const uint Normal = 0x20, BelowNormal = 0x4000, Idle = 0x40;

    public static Dictionary<int, Proc> Snapshot()
    {
        var d = new Dictionary<int, Proc>();
        var h = CreateToolhelp32Snapshot(2, 0);
        if (h == -1) return d;
        var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
        for (var ok = Process32FirstW(h, ref e); ok; ok = Process32NextW(h, ref e))
            d[(int)e.th32ProcessID] = new Proc((int)e.th32ProcessID, (int)e.th32ParentProcessID, e.szExeFile);
        CloseHandle(h);
        return d;
    }

    static T With<T>(int pid, uint access, T fail, Func<nint, T> f)
    {
        var h = OpenProcess(access, false, pid);
        if (h == 0) return fail;
        try { return f(h); } finally { CloseHandle(h); }
    }

    public static string PathOf(int pid) => With(pid, QUERY, "", h => { var s = new StringBuilder(1024); var n = s.Capacity; return QueryFullProcessImageNameW(h, 0, s, ref n) ? s.ToString() : ""; });

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetShortPathNameW(string path, StringBuilder s, int n);
    /// <summary>AI 설정에 적을 수 있는, 공백 없는 표기. 폴더에 공백이 있으면 Windows의 짧은 이름을 쓴다. 짧은 이름이 없는 드라이브면 그대로 돌려준다.</summary>
    public static string Plain(string path)
    {
        if (!path.Contains(' ')) return path;
        // 파일 이름은 그대로 둔다. 연결했는지를 파일 이름으로 알아보기 때문이다
        var (dir, file) = Directory.Exists(path) ? (path, "") : (Path.GetDirectoryName(path) ?? "", Path.GetFileName(path));
        var s = new StringBuilder(1024);
        var n = GetShortPathNameW(dir, s, s.Capacity);
        return n > 0 && n < s.Capacity ? Path.Combine(s.ToString(), file) : path;
    }

    /// <summary>시작 시각과 누적 CPU 시간(100ns). PID가 재사용되었는지 확인하는 데 쓴다.</summary>
    public static (long Start, long Cpu) Times(int pid) => With(pid, QUERY, (0L, 0L), h => GetProcessTimes(h, out var c, out _, out var k, out var u) ? (c, k + u) : (0L, 0L));

    public static long WorkingSet(int pid) => With(pid, QUERY, 0L, h => GetProcessMemoryInfo(h, out var c, (uint)sizeof(MemCounters)) ? (long)c.ws : 0L);

    public static uint GetPriority(int pid) => With(pid, QUERY, 0u, GetPriorityClass);
    [DllImport("kernel32")] static extern bool ProcessIdToSessionId(uint pid, out uint session);
    /// <summary>Windows 서비스는 사용자 화면과 분리된 0번 세션에서 돈다.</summary>
    public static bool IsService(int pid) => ProcessIdToSessionId((uint)pid, out var s) && s == 0;

    public static bool SetPriority(int pid, uint cls) => With(pid, SET, false, h => SetPriorityClass(h, cls));
    public static bool SetEco(int pid, bool on) => With(pid, SET, false, h =>
    {
        // 끌 때는 ControlMask를 0으로 두어 Windows의 기본 판단에 맡긴다
        var t = new Throttle { Version = 1, ControlMask = on ? 1u : 0u, StateMask = on ? 1u : 0u };
        return SetProcessInformation(h, 4, ref t, sizeof(Throttle));
    });
    // ---------- 쓸 수 있는 코어 ----------
    [DllImport("kernel32")] static extern bool GetProcessAffinityMask(nint h, out nuint own, out nuint all);
    [DllImport("kernel32")] static extern bool SetProcessAffinityMask(nint h, nuint mask);
    [DllImport("kernel32")] static extern bool GetSystemCpuSetInformation(byte* buffer, int length, out int needed, nint process, uint flags);

    /// <summary>이 프로세스가 쓸 수 있는 코어(비트 하나가 코어 하나). 읽을 수 없으면 0.</summary>
    public static nuint GetCores(int pid) => With(pid, QUERY, (nuint)0, h => GetProcessAffinityMask(h, out var own, out _) ? own : 0);
    public static bool SetCores(int pid, nuint mask) => With(pid, SET, false, h => SetProcessAffinityMask(h, mask));
    public static readonly nuint AllCores = With(Environment.ProcessId, QUERY, (nuint)0, h => GetProcessAffinityMask(h, out _, out var all) ? all : 0);

    static readonly List<(int, int)> Cpus = CpuClasses();
    /// <summary>PC의 전체 코어 수. Environment.ProcessorCount는 상한이 걸린 셸에서 실행되면 줄어든 수를 돌려준다.</summary>
    public static readonly int CoreCount = Cpus.Count;
    /// <summary>과부하 방지의 기본 코어. 저전력 코어만 쓰면 같은 작업의 CPU 전력이 절반 아래로 줄었다(README의 측정 결과).</summary>
    public static readonly nuint SaverCores = PickCores(Cpus);
    public static readonly int SaverCount = System.Numerics.BitOperations.PopCount(SaverCores);
    /// <summary>코어를 count개 쓸 때 고를 코어. 전부면 AllCores와 같다.</summary>
    public static nuint CoreMask(int count) => PickCores(Cpus, count);

    /// <summary>저전력 코어부터, 그다음은 뒤쪽 코어부터 고른다. 개수를 정하지 않으면 저전력 코어 전부이고, 따로 없는 CPU면 전체의 3분의 1이다.</summary>
    public static nuint PickCores(IReadOnlyList<(int Cpu, int Class)> cpus, int count = 0)
    {
        var low = cpus.Count(c => c.Class == cpus.Min(x => x.Class));
        if (count <= 0) count = low < cpus.Count ? low : Math.Max(1, low / 3);
        return cpus.OrderBy(c => c.Class).ThenByDescending(c => c.Cpu).Take(count).Aggregate((nuint)0, (m, c) => m | (nuint)1 << c.Cpu);
    }

    static List<(int, int)> CpuClasses()
    {
        var list = new List<(int, int)>();
        GetSystemCpuSetInformation(null, 0, out var size, 0, 0);
        var data = new byte[size];
        fixed (byte* p = data)
            if (GetSystemCpuSetInformation(p, size, out _, 0, 0))
                for (var o = 0; o < size; o += *(int*)(p + o))       // SYSTEM_CPU_SET_INFORMATION: 14번째 바이트가 코어 번호, 18번째가 성능 등급(낮을수록 저전력)
                    list.Add((p[o + 14], p[o + 18]));
        return list.Count > 0 ? list : [.. Enumerable.Range(0, Environment.ProcessorCount).Select(i => (i, 0))];
    }

    public static bool Suspend(int pid) => With(pid, SUSPEND, false, h => NtSuspendProcess(h) >= 0);
    public static bool Resume(int pid) => With(pid, SUSPEND, false, h => NtResumeProcess(h) >= 0);
    public static bool Kill(int pid, long start) => start != 0 && With(pid, TERMINATE | QUERY, false, h => GetProcessTimes(h, out var c, out _, out _, out _) && c == start && TerminateProcess(h, 1));

    static long lastIdle, lastTotal;
    public static double CpuPercent()
    {
        GetSystemTimes(out var i, out var k, out var u);
        long di = i - lastIdle, dt = k + u - lastTotal;
        var first = lastTotal == 0;
        lastIdle = i; lastTotal = k + u;
        return first || dt <= 0 ? 0 : Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    public static (long Total, long Free) Ram()
    {
        var m = new MemStatus { dwLength = (uint)sizeof(MemStatus) };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.ullTotalPhys, (long)m.ullAvailPhys) : (1, 1);
    }

    // ---------- NVIDIA ----------
    [StructLayout(LayoutKind.Sequential)] struct NvMem { public ulong total, free, used; }
    [DllImport("nvml", EntryPoint = "nvmlInit_v2")] static extern int NvInit();
    [DllImport("nvml", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int NvHandle(uint i, out nint h);
    [DllImport("nvml", EntryPoint = "nvmlDeviceGetMemoryInfo")] static extern int NvMemory(nint h, out NvMem m);
    static nint gpu; static bool gpuTried;
    public static (long Total, long Free) Vram()
    {
        try
        {
            if (!gpuTried) { gpuTried = true; if (NvInit() == 0) NvHandle(0, out gpu); }
            return gpu != 0 && NvMemory(gpu, out var m) == 0 ? ((long)m.total, (long)m.free) : (0, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return (0, 0); }
    }

    // ---------- 창 ----------
    public delegate void WinEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time);
    delegate bool EnumProc(nint h, nint l);
    [DllImport("user32")] public static extern nint SetWinEventHook(uint min, uint max, nint mod, WinEvent cb, uint pid, uint tid, uint flags);
    [DllImport("user32")] public static extern bool UnhookWinEvent(nint h);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] public static extern bool ShowWindowAsync(nint h, int cmd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextLengthW(nint h);

    public static int PidOf(nint hwnd) { GetWindowThreadProcessId(hwnd, out var p); return p; }
    public static HashSet<int> PidsWithWindows()
    {
        var s = new HashSet<int>();
        EnumWindows((h, _) => { if (IsWindowVisible(h) && GetWindowTextLengthW(h) > 0) s.Add(PidOf(h)); return true; }, 0);
        return s;
    }
}
