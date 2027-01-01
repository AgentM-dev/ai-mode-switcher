using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModeSwitcher.Core;

/// <summary>Windows 게임 기록, Steam, Riot, Epic 설치 위치로 게임 실행 파일을 알아본다.</summary>
public sealed class GameCatalog
{
    readonly HashSet<string> exes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> folders = [];
    public int Count => exes.Count;

    public static GameCatalog Load()
    {
        var c = new GameCatalog();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (var n in k?.GetSubKeyNames() ?? [])
                if (k!.OpenSubKey(n)?.GetValue("MatchedExeFullPath") is string p) c.exes.Add(p);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            {
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                var libs = File.Exists(vdf) ? Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")) : [steam];
                foreach (var l in libs) c.folders.Add(Path.Combine(l.Replace('/', '\\'), "steamapps", "common") + "\\");
            }
            var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (Directory.Exists(epic))
                foreach (var f in Directory.GetFiles(epic, "*.item"))
                    if ((string?)JsonNode.Parse(File.ReadAllText(f))?["InstallLocation"] is { Length: > 3 } d && (string?)JsonNode.Parse(File.ReadAllText(f))?["LaunchExecutable"] is { Length: > 0 } x)
                        c.exes.Add(Path.GetFullPath(Path.Combine(d, x)));
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException) { }
        foreach (var d in new[] { "C", "D" })
        {
            c.folders.Add($@"{d}:\Riot Games\League of Legends\Game\");
            c.folders.Add($@"{d}:\Riot Games\VALORANT\live\ShooterGame\");
            c.folders.Add($@"{d}:\Riot Games\Teamfight Tactics\");
        }
        return c;
    }

    readonly Dictionary<string, bool> engines = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>목록에 없는 새 게임을 엔진의 흔적으로 알아본다. 언리얼은 실행 파일 이름, 유니티는 옆에 있는 UnityPlayer.dll.</summary>
    bool MadeWithGameEngine(string path)
    {
        if (engines.TryGetValue(path, out var known)) return known;
        var yes = Regex.IsMatch(path, @"-(Win64|WinGDK)-Shipping\.exe$", RegexOptions.IgnoreCase) || File.Exists(Path.Combine(Path.GetDirectoryName(path) ?? "", "UnityPlayer.dll"));
        return engines[path] = yes;
    }

    /// <param name="projects">AI가 작업하는 폴더. 여기서 실행한 것은 만들고 있는 게임일 수 있어 엔진만 보고 판단하지 않는다.</param>
    public bool IsGame(string path, GameRules r, IReadOnlyCollection<string>? projects = null)
    {
        if (path == "") return false;
        var name = Path.GetFileName(path);
        bool In(List<string> l) => l.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (In(r.Ignore)) return false;
        return In(r.Light) || In(r.Heavy) || In(r.Extra) || exes.Contains(path) || folders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase))
            || (MadeWithGameEngine(path) && !(projects ?? []).Any(d => d.Length > 3 && path.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["League of Legends.exe"] = "리그 오브 레전드", ["MonsterHunterWilds.exe"] = "몬스터 헌터 와일즈", ["SB-Win64-Shipping.exe"] = "스텔라 블레이드",
        ["TslGame.exe"] = "배틀그라운드", ["MapleStory.exe"] = "메이플스토리", ["DNF.exe"] = "던전앤파이터", ["VALORANT-Win64-Shipping.exe"] = "발로란트",
        ["LOP-Win64-Shipping.exe"] = "P의 거짓", ["re9.exe"] = "바이오하자드 레퀴엠",
        ["SilverPalaceClient-Win64-Shipping.exe"] = "실버 팰리스",
    };

    public static string Title(string path)
    {
        var file = Path.GetFileName(path);
        if (Names.TryGetValue(file, out var n)) return n;
        var m = Regex.Match(path, @"\\steamapps\\common\\([^\\]+)\\", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : Regex.Replace(Path.GetFileNameWithoutExtension(file), @"-Win64-Shipping$", "", RegexOptions.IgnoreCase);
    }
}
