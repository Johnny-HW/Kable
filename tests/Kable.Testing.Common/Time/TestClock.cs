using Microsoft.Extensions.Time.Testing;

namespace Common.Testing.Time;

/// <summary>
/// Factory and extension helpers for deterministic <see cref="FakeTimeProvider"/> test clocks.
/// </summary>
public static class TestClock
{
    /// <summary>Default deterministic UTC start time (<c>2026-01-01T00:00:00Z</c>).</summary>
    public static readonly DateTimeOffset DefaultUtcStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Creates a <see cref="FakeTimeProvider"/> initialized at <see cref="DefaultUtcStart"/>.</summary>
    public static FakeTimeProvider Create() => new(DefaultUtcStart);

    /// <summary>Creates a <see cref="FakeTimeProvider"/> initialized at <paramref name="startUtc"/>.</summary>
    public static FakeTimeProvider Create(DateTimeOffset startUtc) => new(startUtc);

    /// <summary>Creates a <see cref="FakeTimeProvider"/> with an explicit auto-advance step.</summary>
    public static FakeTimeProvider Create(DateTimeOffset startUtc, TimeSpan autoAdvance)
    {
        return new FakeTimeProvider(startUtc)
        {
            AutoAdvanceAmount = autoAdvance
        };
    }

    /// <summary>Advances <paramref name="clock"/> by <paramref name="delta"/> and returns the updated UTC time.</summary>
    public static DateTimeOffset AdvanceAndGetUtcNow(this FakeTimeProvider clock, TimeSpan delta)
    {
        ArgumentNullException.ThrowIfNull(clock);
        clock.Advance(delta);
        return clock.GetUtcNow();
    }
}
