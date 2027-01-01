using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using ModeSwitcher.Core;
using Forms = System.Windows.Forms;

namespace ModeSwitcher.App;

/// <summary>버그 제보를 내보낸다. 이 앱이 직접 보내지 않고, 사람이 브라우저에서 확인하고 올리거나 복사해서 전한다.</summary>
static class Reporter
{
    /// <summary>원인을 찾는 데 필요한 것만 모은다. 작업 제목, 폴더, 게임 이름은 넣지 않는다.</summary>
    public static string Facts(Host app, IEnumerable<LogEntry> logs)
    {
        var (s, v, os, screen) = (app.S, app.View, Environment.OSVersion.Version, Forms.Screen.PrimaryScreen!.Bounds);
        string On(bool on) => on ? "켬" : "끔";
        string Used(Meter m) => $"{m.Ai + m.Other:0}%";
        var ais = app.Agents.Select(a => $"{Host.Name(a)} {app.LinkOf(a) switch { Link.Off => "연결 안 함", Link.Old => "다시 연결 필요", _ => a == "codex" && app.Unapproved ? "승인 필요" : "연결됨" }}");
        var mode = s.Mode switch { Modes.Game => $"게임({(s.StartedByAuto ? "자동" : "직접")}, {(s.Tier == Tiers.Heavy ? "고사양" : "가벼움")})", Modes.Night => "야간", _ => "일반" };
        List<string> lines =
        [
            $"앱 {Host.Version}{(app.Target != null ? ", 설치 전" : app.Removable ? "" : ", 소스에서 빌드")}",
            $"Windows {(os.Build >= 22000 ? 11 : 10)} ({os.Build})",
            $"화면 {screen.Width}x{screen.Height}, 배율 {100 * screen.Width / SystemParameters.PrimaryScreenWidth:0}%",
            $"그래픽카드 {string.Join(", ", Gpus().DefaultIfEmpty("알 수 없음"))}",
            $"AI {string.Join(", ", ais.DefaultIfEmpty("없음"))}",
        ];
        if (app.Target == null)
        {
            lines.Add($"모드 {mode}, 게임 자동 감지 {On(s.Auto)}, 과부하 방지 {On(s.Guard)}");
            if (v.Ram.Ai + v.Ram.Other > 0)             // 켠 직후에는 아직 재지 못했다
                lines.Add($"사용량 CPU {Used(v.Cpu)}, 메모리 {Used(v.Ram)}, 그래픽 메모리 {(v.Vram.Ai + v.Vram.Other > 0 ? Used(v.Vram) : "알 수 없음")}");
        }
        string[] names = [Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), Environment.MachineName];
        var errors = Report.Errors(logs, names);
        return string.Join("\n", errors.Count == 0 ? lines : [.. lines, "", "최근 오류", .. errors]);
    }

    static List<string> Gpus()
    {
        try
        {
            using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            return [.. (all?.GetSubKeyNames() ?? []).Where(n => n.Length == 4 && n.All(char.IsDigit)).Select(n => { using var k = all!.OpenSubKey(n); return k?.GetValue("DriverDesc") as string ?? ""; }).Where(n => n != "").Distinct()];
        }
        catch (Exception x) when (x is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    public static void Open(Host app, string what, string details)
    {
        var body = Report.Body(what, details);
        var (url, whole) = Report.Link(what, body);
        if (!whole && !Put(body)) { app.Say("내용을 복사하지 못했습니다. 잠시 뒤 다시 눌러 주세요."); return; }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { app.Say("브라우저를 열지 못했습니다. 내용을 복사해서 보내 주세요."); return; }
        app.Say(whole ? "열린 화면에서 확인하고 올려 주세요." : "내용이 길어 복사해 두었습니다. 열린 화면에 붙여 넣어 주세요.");
    }
    public static void Copy(Host app, string what, string details) =>
        app.Say(Put(Report.Body(what, details)) ? "복사했습니다. 메신저나 메일에 붙여 넣어 보내 주세요." : "복사하지 못했습니다. 잠시 뒤 다시 눌러 주세요.");

    static bool Put(string text)
    {
        try { System.Windows.Clipboard.SetDataObject(text, true); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; }       // 다른 프로그램이 클립보드를 잡고 있다
    }
}
