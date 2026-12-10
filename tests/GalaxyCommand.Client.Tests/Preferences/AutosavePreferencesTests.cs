using System.Text.Json;
using GalaxyCommand.Client;

namespace GalaxyCommand.Client.Tests;

public sealed class AutosavePreferencesTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"galaxy-command-autosave-preferences-{Guid.NewGuid():N}");

    [Fact]
    public void ExistingStoreWithoutAutosaveUsesDefaultsWithoutRewriting()
    {
        var store = new DeviceLocalPreferenceStore(_directory);
        store.ResetAll();
        string path = Path.Combine(_directory, "preferences.json");
        string original = File.ReadAllText(path);

        AutosavePreferences autosave = store.Load().Autosave;

        Assert.True(autosave.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(5), autosave.Interval);
        Assert.Equal(5, autosave.RetentionCount);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void AutosaveUpdatesAndResetsIndependentlyOfOtherPreferences()
    {
        var store = new DeviceLocalPreferenceStore(_directory);
        store.SaveCategory("presentation", JsonSerializer.SerializeToElement("galaxy"));
        store.SavePacing(new PacingPreferenceSnapshot(false, new Dictionary<ApplicationPacingEventCategoryId, ApplicationEventPacingAction>()));
        var configured = new AutosavePreferences(enabled: false, intervalMinutes: 60, retentionCount: 20);

        store.SaveAutosave(configured);

        DeviceLocalPreferenceSnapshot loaded = store.Load();
        Assert.Equal(configured, loaded.Autosave);
        Assert.False(loaded.Pacing.PauseWhenResponseRequiredDialogueOpens);
        Assert.Equal("galaxy", loaded.OtherCategories["presentation"].GetString());

        store.ResetAutosave();

        DeviceLocalPreferenceSnapshot reset = store.Load();
        Assert.Equal(AutosavePreferences.Defaults, reset.Autosave);
        Assert.False(reset.Pacing.PauseWhenResponseRequiredDialogueOpens);
        Assert.Equal("galaxy", reset.OtherCategories["presentation"].GetString());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(61, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 21)]
    public void AutosaveRejectsUnapprovedIntervalOrRetention(int intervalMinutes, int retentionCount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new AutosavePreferences(enabled: true, intervalMinutes, retentionCount));
    }

    [Theory]
    [InlineData("""{"enabled":true,"intervalMinutes":0,"retentionCount":1}""")]
    [InlineData("""{"enabled":true,"intervalMinutes":1,"retentionCount":21}""")]
    [InlineData("""{"intervalMinutes":1,"retentionCount":1}""")]
    [InlineData("""{"enabled":"true","intervalMinutes":1,"retentionCount":1}""")]
    public void InvalidAutosaveCategoryKeepsTheOriginalFileAndUsesDefaults(string autosave)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "preferences.json");
        string original = $$"""
            {
              "format": "galaxy-command-device-preferences",
              "schemaVersion": 1,
              "pacing": {"pauseWhenResponseRequiredDialogueOpens": false, "eventPacingOverrides": []},
              "autosave": {{autosave}}
            }
            """;
        File.WriteAllText(path, original);
        var store = new DeviceLocalPreferenceStore(_directory);

        DeviceLocalPreferenceSnapshot loaded = store.Load();

        Assert.Equal(AutosavePreferences.Defaults, loaded.Autosave);
        Assert.True(loaded.Pacing.PauseWhenResponseRequiredDialogueOpens);
        Assert.Equal(DeviceLocalPreferenceLoadFailureKind.InvalidOrUnsupported, store.LastLoadFailure?.Kind);
        Assert.Equal(original, File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
