namespace DevTools.Tests.Shared;

/// <summary>A clock the test sets: fixed "now" and a chosen local time zone (to test day roll-over across zones).</summary>
// DEV NOTE: TimeProvider is .NET's injectable clock (Go code usually passes a `now func() time.Time`). Overriding
// GetUtcNow and LocalTimeZone is all TrackerService and TrackerDays read.
public sealed class FakeClock(DateTimeOffset utcNow, TimeZoneInfo? zone = null) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;

    public TimeZoneInfo Zone { get; set; } = zone ?? TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public void Advance(TimeSpan by) => UtcNow += by;
}
