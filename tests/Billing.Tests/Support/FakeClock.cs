namespace Billing.Tests.Support;

/// <summary>Керований годинник: тести не залежать від поточного часу і часової зони.</summary>
public sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    public static readonly DateTimeOffset DefaultStart = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private DateTimeOffset _now = start;

    public FakeClock() : this(DefaultStart) { }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now = _now.Add(by);

    public DateTime UtcNow => _now.UtcDateTime;
}
