using System.Diagnostics;

namespace ModeSwitcher.Core;

/// <summary>
/// 받은 폴더에서 정해진 자리로 옮겨 설치하고, 지운다.
/// 받은 폴더에서 바로 쓰면 그 폴더를 치우는 순간 AI 설정에는 없는 파일을 부르는 연결만 남기 때문이다.
/// </summary>
/// <param name="from">지금 켠 프로그램의 폴더</param>
/// <param name="to">설치할 자리</param>
public sealed class Setup(string from, string to)
{
    public const string App = "AiModeSwitcher.exe", Hook = "ams-hook.exe";
    static readonly string Rules = Path.Combine("rules", "default-rules.json");
    static readonly string[] Files = [Rules, Hook, App];      // 프로그램이 마지막이다. 중간에 멈추면 설치되지 않은 것으로 본다

    public string Home => to;
    public string Exe => Path.Combine(to, App);
    public string HookExe => Path.Combine(to, Hook);
    /// <summary>설치된 자리에서 켰다.</summary>
    public bool Here => Same(from, to);
    /// <summary>압축을 푼 폴더에서 켰다. 소스에서 빌드한 것은 규칙이 위 폴더에 있으므로 그 자리에서 그대로 쓴다.</summary>
    public bool Needed => !Here && File.Exists(Path.Combine(from, Rules)) && File.Exists(Path.Combine(from, Hook));
    /// <summary>이미 설치되어 있는 버전. 없으면 null</summary>
    public string? Older => File.Exists(Exe) ? VersionOf(Exe) : null;

    static bool Same(string a, string b) => Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    public static string VersionOf(string exe) => FileVersionInfo.GetVersionInfo(exe) is var v ? $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}" : "";

    /// <summary>설치할 자리. Codex와 Antigravity는 공백이 든 경로를 부르지 못하므로, 사용자 이름의 공백을 피할 수 없으면 드라이브 바로 아래를 쓴다.</summary>
    public static string Place(string local, string drive) =>
        Path.Combine(Win32.Plain(local).Contains(' ') ? drive : Path.Combine(local, "Programs"), "AiModeSwitcher");

    /// <summary>
    /// 파일을 옮긴다. 설정과 기록(data)은 건드리지 않는다.
    /// 일하는 AI가 훅을 쓰고 있어도 되도록, 새 파일을 다 만든 뒤 예전 것과 이름을 바꾼다.
    /// </summary>
    public void Copy()
    {
        foreach (var f in Files)
        {
            var target = Path.Combine(to, f);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var ready = target + ".new";
            using (var r = File.OpenRead(Path.Combine(from, f))) using (var w = File.Create(ready)) r.CopyTo(w);
            if (File.Exists(target)) File.Move(target, $"{target}.{Guid.NewGuid().ToString("N")[..6]}.old");
            File.Move(ready, target);
        }
        Sweep(to);
    }

    /// <summary>바꿀 때 밀어 둔 예전 파일을 지운다. 아직 쓰는 중이면 다음에 지운다.</summary>
    public static void Sweep(string dir)
    {
        try { foreach (var f in Directory.GetFiles(dir, "*.old", SearchOption.TopDirectoryOnly).Concat(Directory.Exists(Path.Combine(dir, "rules")) ? Directory.GetFiles(Path.Combine(dir, "rules"), "*.old") : [])) File.Delete(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>설치한 폴더를 통째로 지우는 명령. 자기 자신은 지울 수 없으므로, 프로그램이 끝나기를 기다렸다가 지운다.</summary>
    public ProcessStartInfo Erase()
    {
        // 폴더 이름이 다르면 사용자의 폴더일 수 있으므로 지우지 않는다
        if (!Here || !Path.GetFileName(to.TrimEnd('\\')).Equals("AiModeSwitcher", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("설치한 폴더가 아닙니다: " + to);
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /v:off /c \"for /l %i in (1,1,30) do @if exist \"{to}\" (ping -n 2 127.0.0.1 >nul & rmdir /s /q \"{to}\" 2>nul)\"")
        { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
    }
}
