using System.IO;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>
/// 이 앱이 읽고 쓰는 자리. 시험용 폴더를 정하면(AMS_USER, 또는 AMS_HOME의 user 폴더) 그 폴더를 사용자 폴더로 여겨서,
/// 실제 앱, 실제 AI 설정, 실제 Windows 설정과 섞이지 않고 컴퓨터도 끄지 않는다.
/// </summary>
static class Places
{
    static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
    static readonly string fake = Env("AMS_USER") is { Length: > 0 } u ? u : Env("AMS_HOME") is { Length: > 0 } h ? Path.Combine(h, "user") : "";
    static string Of(Environment.SpecialFolder real, string test) => Test ? Path.Combine(fake, test) : Environment.GetFolderPath(real);

    public static bool Test => fake != "";
    /// <summary>한 번에 하나만 켜지게 하는 이름</summary>
    public static string Id => Test ? @"Local\AiModeSwitcherTest" : @"Local\AiModeSwitcher";
    public static string User => Of(Environment.SpecialFolder.UserProfile, "");
    public static string Menu => Of(Environment.SpecialFolder.Programs, "Menu");
    public static string Here => AppContext.BaseDirectory;

    public static Setup Setup => new(Here, Setup.Place(Of(Environment.SpecialFolder.LocalApplicationData, @"AppData\Local"), Test ? fake : Path.GetPathRoot(Environment.SystemDirectory)!));
    public static Shell Shell(string exe) => Test
        ? new(exe, Path.Combine(fake, "Desktop"), @"Software\AiModeSwitcherTest", @"Software\AiModeSwitcherTest\Icons")
        : new(exe, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    /// <summary>켜져 있는 앱에게 알려 스스로 끝나게 하고 기다린다. 멈춰 둔 작업은 그 앱이 되돌리고 끝난다.</summary>
    public static void StopRunning()
    {
        if (!EventWaitHandle.TryOpenExisting(Id + "Quit", out var quit)) return;
        using (quit) quit.Set();
        using var running = new Mutex(false, Id);
        try
        {
            if (!running.WaitOne(15000)) throw new IOException("켜져 있는 프로그램이 끝나지 않습니다. 작업 표시줄의 로봇에서 종료한 뒤 다시 누르세요.");
            running.ReleaseMutex();
        }
        catch (AbandonedMutexException) { }      // 앱이 끝나면서 놓은 것이다
    }
}
