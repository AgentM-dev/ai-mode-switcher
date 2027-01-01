namespace ModeSwitcher.Core;

/// <summary>야간 모드에서 모든 AI가 쉬기 시작한 뒤 정한 시간이 지났는지 잰다.</summary>
public sealed class NightTimer
{
    /// <summary>끄기 직전에 취소할 수 있게 창을 띄우는 시간</summary>
    public const int WarnSeconds = 60;
    static readonly TimeSpan Gap = TimeSpan.FromMinutes(1);
    DateTimeOffset quiet, last, strangeFrom, strangeAt;

    public void Restart() => quiet = last = strangeFrom = strangeAt = default;

    /// <summary>끌 시각. 아직 일하는 AI가 있으면 null.</summary>
    /// <param name="strange">
    /// 상태를 알 수 없는 AI가 떠 있는가. Orca는 남은 사용량을 읽으려고 15분마다 agy.exe를 몇 초씩 띄운다. 이것까지 일로 보면
    /// 시간이 계속 되돌아가 밤새 꺼지지 않으므로, 1분 넘게 이어질 때만 일로 본다(1분 안에 다시 뜨면 이어진 것으로 친다).
    /// </param>
    /// <param name="seen">AI가 마지막으로 움직인 시각</param>
    public DateTimeOffset? Check(DateTimeOffset now, bool busy, bool strange, DateTimeOffset seen, TimeSpan delay)
    {
        // 오래 비었으면 방금 켰거나 PC가 절전에서 깨어난 것이다. 깨어나자마자 꺼지지 않게 처음부터 다시 잰다
        if (now - last > Gap) quiet = now;
        last = now;
        if (strange)
        {
            if (now - strangeAt > Gap) strangeFrom = now;
            strangeAt = now;
            busy |= now - strangeFrom >= Gap;
        }
        if (busy) quiet = now;
        if (seen > quiet) quiet = seen;
        if (busy) return null;
        var (at, clear) = (quiet + delay, strangeAt + Gap);      // 떠 있는 동안과 사라진 뒤 1분은 끄지 않는다
        return at > clear ? at : clear;
    }

    public static string Span(TimeSpan t)
    {
        if (t < TimeSpan.FromMinutes(1)) return $"{Math.Max(0, (int)Math.Ceiling(t.TotalSeconds))}초";
        var m = (int)Math.Ceiling(t.TotalMinutes);
        return m < 60 ? $"{m}분" : m % 60 == 0 ? $"{m / 60}시간" : $"{m / 60}시간 {m % 60}분";
    }
}
