namespace GalaxyCommand.Client;

/// <summary>Tracks one session's autosave cadence using elapsed monotonic time.</summary>
internal sealed class AutosaveSchedule
{
    private readonly AutosavePreferences _preferences;
    private TimeSpan _lastAttemptOrStart;

    internal AutosaveSchedule(AutosavePreferences preferences, TimeSpan startedAt)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentOutOfRangeException.ThrowIfLessThan(startedAt, TimeSpan.Zero);
        _preferences = preferences;
        _lastAttemptOrStart = startedAt;
    }

    /// <summary>
    /// Consumes one due attempt after a healthy commit boundary while running.
    /// A paused boundary leaves the attempt due and a failed write can retry
    /// after the next configured interval.
    /// </summary>
    internal bool TryBeginAtCompletedBoundary(TimeSpan monotonicNow, bool isPaused)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(monotonicNow, _lastAttemptOrStart);
        if (!_preferences.Enabled || isPaused || monotonicNow - _lastAttemptOrStart < _preferences.Interval)
            return false;

        _lastAttemptOrStart = monotonicNow;
        return true;
    }
}
