using System.Diagnostics;
using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>실제 프로세스로 확인한다. 시험용으로 직접 띄운 ping만 건드린다.</summary>
public sealed class ProcessTests : IDisposable
{
    readonly string home = Path.Combine(Path.GetTempPath(), "ams-proc-" + Guid.NewGuid().ToString("N"));
    readonly Process child = Process.Start(new ProcessStartInfo("ping", "-n 600 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
    public ProcessTests() => Win32.SetPriority(child.Id, Win32.Normal);   // 게임 모드 중에 시험해도 같은 조건이 되게 한다
    public void Dispose() { try { child.Kill(); } catch { } child.Dispose(); if (Directory.Exists(home)) Directory.Delete(home, true); }

    bool Frozen()
    {
        child.Refresh();
        return child.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
    }

    [Fact]
    public void Lowers_suspends_and_restores()
    {
        var c = new ProcessControl(new Store(home));
        Assert.True(c.Lower(child.Id, "ping", Win32.Idle, true));
        Assert.Equal(Win32.Idle, Win32.GetPriority(child.Id));
        Assert.True(c.Suspend(child.Id, "ping"));
        Assert.False(c.Suspend(child.Id, "ping"));
        Assert.True(Frozen());
        Assert.Equal(1, c.RestoreAll());
        Thread.Sleep(50);
        Assert.False(Frozen());
        Assert.Equal(Win32.Normal, Win32.GetPriority(child.Id));
    }

    [Fact]
    public void Recovers_after_crash()
    {
        var store = new Store(home);
        var c = new ProcessControl(store);
        c.Lower(child.Id, "ping", Win32.BelowNormal, true);
        c.Suspend(child.Id, "ping");
        // 앱이 죽었다고 보고 파일만으로 복구한다
        Assert.Equal(1, new ProcessControl(store).RestoreAll());
        Thread.Sleep(50);
        Assert.False(Frozen());
        Assert.Equal(Win32.Normal, Win32.GetPriority(child.Id));
    }

    [Fact]
    public void Inherited_priority_is_not_mistaken_for_original()
    {
        using var late = Process.Start(new ProcessStartInfo("ping", "-n 600 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            var c = new ProcessControl(new Store(home));
            c.Lower(child.Id, "ping", Win32.BelowNormal, false);
            Win32.SetPriority(late.Id, Win32.BelowNormal);          // 낮춰진 부모에게서 물려받은 상태
            c.Lower(late.Id, "ping", Win32.BelowNormal, true, child.Id);
            c.RestoreAll();
            Assert.Equal(Win32.Normal, Win32.GetPriority(late.Id));
        }
        finally { late.Kill(); }
    }

    [Fact]
    public void Never_raises_priority()
    {
        Win32.SetPriority(child.Id, Win32.Idle);
        var c = new ProcessControl(new Store(home));
        c.Lower(child.Id, "ping", Win32.BelowNormal, true);
        Assert.Equal(Win32.Idle, Win32.GetPriority(child.Id));
    }

    [Fact]
    public void Kill_checks_start_time()
    {
        var start = Win32.Times(child.Id).Start;
        Assert.False(Win32.Kill(child.Id, start + 1));
        Assert.False(child.HasExited);
        Assert.True(Win32.Kill(child.Id, start));
        Assert.True(child.WaitForExit(3000));
    }

    [Fact]
    public void Knows_games_from_this_pc()
    {
        var g = GameCatalog.Load();
        var r = new GameRules { Ignore = ["wallpaper64.exe"], Extra = ["MyGame.exe"] };
        Assert.True(g.IsGame(@"C:\Riot Games\League of Legends\Game\League of Legends.exe", r));
        Assert.True(g.IsGame(@"E:\any\MyGame.exe", r));
        Assert.False(g.IsGame(@"D:\SteamLibrary\steamapps\common\wallpaper_engine\wallpaper64.exe", r));
        Assert.False(g.IsGame(@"C:\Windows\explorer.exe", r));
        // 목록에 없는 새 게임도 엔진의 흔적으로 알아본다
        const string silver = @"D:\SilverPalaceLauncherGlobal\SilverPalaceLauncherGlobal\Silver Palace\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe";
        Assert.True(g.IsGame(silver, r));
        Assert.Equal("실버 팰리스", GameCatalog.Title(silver));
        Assert.False(g.IsGame(@"D:\SilverPalaceLauncherGlobal\SilverPalaceLauncherGlobal\1.2.8.2345\SilverPalaceLauncherGlobal.exe", r));
        Assert.False(g.IsGame(@"D:\Orca\MyGame\Build\MyGame-Win64-Shipping.exe", r, [@"D:\Orca\MyGame"]));
        Assert.True(g.IsGame(@"D:\Orca\MyGame2\MyGame-Win64-Shipping.exe", r, [@"D:\Orca\MyGame"]));
        var unity = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ams-unity-" + Guid.NewGuid().ToString("N"))).FullName;
        Assert.False(g.IsGame(Path.Combine(unity, "Other.exe"), r));
        File.WriteAllText(Path.Combine(unity, "UnityPlayer.dll"), "");
        Assert.True(g.IsGame(Path.Combine(unity, "NewGame.exe"), r));
        Directory.Delete(unity, true);
        Assert.Equal("Palworld", GameCatalog.Title(@"D:\SteamLibrary\steamapps\common\Palworld\Pal\Binaries\Win64\Palworld-Win64-Shipping.exe"));
    }

    [Fact]
    public void Inventory_detects_changes_and_undoes()
    {
        Directory.CreateDirectory(Path.Combine(home, "rules"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules", "default-rules.json"), Path.Combine(home, "rules", "default-rules.json"));
        var store = new Store(home);
        var inv = new Inventory(store, Path.Combine(home, "nobody"));
        Found F(string id) => new() { Id = "app:" + id, Name = id, Kind = "app" };
        inv.Apply([F("a"), F("b")], []);
        var c = inv.Compare([F("b"), F("c")]);
        Assert.Contains(c, x => x.Item.Name == "c" && x.What == "added");
        Assert.Contains(c, x => x.Item.Name == "a" && x.What == "removed");
        inv.Apply([F("b"), F("c")], [new ToolRule { Id = "c-rule", Name = "c", Class = "gpu", Processes = ["c.exe"] }]);
        Assert.Contains(RuleSet.Load(store).Tools, t => t.Id == "c-rule");
        Assert.True(inv.Undo());
        Assert.DoesNotContain(RuleSet.Load(store).Tools, t => t.Id == "c-rule");
        Assert.Equal(2, store.Read<InventoryFile>("inventory.json").Items.Count);
    }
}
