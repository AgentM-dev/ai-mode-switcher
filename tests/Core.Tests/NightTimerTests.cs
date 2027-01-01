using ModeSwitcher.Core;

namespace ModeSwitcher.Tests;

/// <summary>야간 자동 종료의 시간 재기. 2초마다 확인하는 앱을 흉내 낸다.</summary>
public sealed class NightTimerTests
{
    static readonly DateTimeOffset Start = new(2026, 12, 31, 4, 12, 44, TimeSpan.FromHours(9));      // 마지막 AI가 끝난 때
    static readonly TimeSpan Delay = TimeSpan.FromMinutes(15);

    /// <summary>꺼지는 때까지 걸린 시간(분). 열두 시간 안에 꺼지지 않으면 null.</summary>
    static double? Off(Func<TimeSpan, bool> strange, Func<TimeSpan, bool>? busy = null, TimeSpan? delay = null)
    {
        var timer = new NightTimer();
        for (var t = TimeSpan.Zero; t < TimeSpan.FromHours(12); t += TimeSpan.FromSeconds(2))
            if (timer.Check(Start + t, busy?.Invoke(t) ?? false, strange(t), Start, delay ?? Delay) is { } at && Start + t >= at) return t.TotalMinutes;
        return null;
    }
    static bool Between(TimeSpan t, double from, double to) => t.TotalMinutes >= from && t.TotalMinutes < to;

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    public void Usage_checks_every_15_minutes_do_not_keep_the_pc_on(int minutes)
    {
        // 2026-12-31 새벽 그대로: 끝난 지 12분 1초 뒤부터 15분마다 5초씩 뜬다. 어느 때에 떠도 1분 남짓만 늦어진다
        for (var first = 0.0; first < 15; first += 0.5)
        {
            var off = Off(t => (t.TotalMinutes - first + 15) % 15 < 5 / 60.0, delay: TimeSpan.FromMinutes(minutes));
            Assert.InRange(off ?? double.MaxValue, minutes, minutes + 1.2);
        }
        Assert.InRange(Off(t => (t.TotalMinutes - 12 - 1 / 60.0 + 15) % 15 < 5 / 60.0) ?? double.MaxValue, 15, 15.1);
    }

    [Fact]
    public void Never_turns_off_while_a_strange_ai_is_there()
    {
        Assert.Null(Off(_ => true));                                             // 상태를 알 수 없는 세션이 계속 떠 있다
        Assert.InRange(Off(t => Between(t, 14.9, 15.4))!.Value, 16.3, 16.5);      // 끄려는 때에 잠깐 떠 있으면 사라지고 1분 뒤
        Assert.InRange(Off(t => Between(t, 5, 8))!.Value, 22.9, 23.1);            // 1분 넘게 있었으면 사라진 때부터 다시 잰다
    }

    [Fact]
    public void Short_runs_in_a_row_count_as_work()
    {
        // 시장 리서치 수집: claude -p를 30초씩, 5초 쉬며 6분 동안 이어서 부른다
        var off = Off(t => Between(t, 12, 18) && t.TotalSeconds % 35 < 30);
        Assert.InRange(off!.Value, 32, 33.1);
    }

    [Fact]
    public void Working_ai_and_waking_up_start_over()
    {
        Assert.InRange(Off(_ => false)!.Value, 15, 15.1);
        Assert.InRange(Off(_ => false, t => Between(t, 10, 11))!.Value, 25.9, 26.1);
        var timer = new NightTimer();
        timer.Check(Start, false, false, Start, Delay);
        var woke = Start.AddHours(3);                                            // 절전에서 깨어남
        Assert.Equal(woke + Delay, timer.Check(woke, false, false, Start, Delay));
    }
}
