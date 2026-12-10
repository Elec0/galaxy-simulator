namespace GalaxyCommand.Client;

/// <summary>Validated device-local autosave settings shared by the scheduler and settings surface.</summary>
internal sealed record AutosavePreferences
{
    internal const int MinimumIntervalMinutes = 1;
    internal const int MaximumIntervalMinutes = 60;
    internal const int MinimumRetentionCount = 1;
    internal const int MaximumRetentionCount = 20;

    internal static AutosavePreferences Defaults { get; } = new(enabled: true, intervalMinutes: 5, retentionCount: 5);

    internal AutosavePreferences(bool enabled, int intervalMinutes, int retentionCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(intervalMinutes, MinimumIntervalMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(intervalMinutes, MaximumIntervalMinutes);
        ArgumentOutOfRangeException.ThrowIfLessThan(retentionCount, MinimumRetentionCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(retentionCount, MaximumRetentionCount);
        Enabled = enabled;
        IntervalMinutes = intervalMinutes;
        RetentionCount = retentionCount;
    }

    internal bool Enabled { get; }
    internal int IntervalMinutes { get; }
    internal int RetentionCount { get; }
    internal TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);
}
