using System.Text.Json;
using GalaxyCommand.Client;

namespace GalaxyCommand.Client.Tests;

public sealed class AccessibilityPreferencesTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"galaxy-command-accessibility-preferences-{Guid.NewGuid():N}");

    [Fact]
    public void MissingAccessibilityCategoryKeepsTheExistingStoreAndOffersOnboarding()
    {
        var store = new DeviceLocalPreferenceStore(_directory);
        store.ResetAll();
        string path = Path.Combine(_directory, "preferences.json");
        string original = File.ReadAllText(path);

        Assert.Equal(AccessibilityPreferences.Defaults, store.Load().Accessibility);
        Assert.False(store.Load().Accessibility.OnboardingCompleted);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void SettingsAndOnboardingPersistWithoutChangingAutosaveOrOtherCategories()
    {
        var store = new DeviceLocalPreferenceStore(_directory);
        var autosave = new AutosavePreferences(enabled: false, intervalMinutes: 8, retentionCount: 3);
        store.SaveAutosave(autosave);
        store.SaveCategory("example", JsonSerializer.SerializeToElement("identity"));
        var configured = AccessibilityPreferences.Defaults.WithVisualChoices(
            AccessibilityContrast.HighContrastLight, AccessibilityColorVision.Deuteranopia, 175, 125, 120)
            .WithOnboardingCompleted();

        store.SaveAccessibility(configured);
        DeviceLocalPreferenceSnapshot loaded = store.Load();

        Assert.Equal(configured, loaded.Accessibility);
        Assert.Equal(autosave, loaded.Autosave);
        Assert.Equal("identity", loaded.OtherCategories["example"].GetString());

        store.ResetAccessibility();

        Assert.Equal(AccessibilityPreferences.Defaults, store.Load().Accessibility);
        Assert.Equal(autosave, store.Load().Autosave);
    }

    [Fact]
    public void PresetsHaveIndependentScaleAndManualChangesBecomeCustom()
    {
        AccessibilityPreferences larger = AccessibilityPreferences.FromPreset(AccessibilityPreset.LargeText);
        Assert.Equal(200, larger.TextScalePercent);
        Assert.Equal(100, larger.UiScalePercent);
        Assert.Equal(AccessibilityPreset.LargeText, larger.WithOnboardingCompleted().Preset);

        var custom = larger.WithVisualChoices(larger.Contrast, larger.ColorVision, 200, 125, 100);
        Assert.Equal(AccessibilityPreset.Custom, custom.Preset);
        Assert.Equal(200, AccessibilityPreferences.FromPreset(AccessibilityPreset.LargeText).TextScalePercent);
        Assert.Equal(100, AccessibilityPreferences.FromPreset(AccessibilityPreset.LargeText).UiScalePercent);
    }

    [Theory]
    [InlineData(99, 100, 100)]
    [InlineData(151, 100, 100)]
    [InlineData(200, 75, 100)]
    [InlineData(200, 130, 100)]
    [InlineData(200, 150, 79)]
    [InlineData(200, 150, 115)]
    public void NonContractValuesAreRejected(int textScale, int uiScale, int brightness)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AccessibilityPreferences.Defaults.WithVisualChoices(
            AccessibilityContrast.Default, AccessibilityColorVision.Default, textScale, uiScale, brightness));
    }

    [Fact]
    public void InvalidAccessibilityCategoryFallsBackWithoutOverwriting()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "preferences.json");
        const string original = """
            {
              "format":"galaxy-command-device-preferences",
              "schemaVersion":1,
              "pacing":{"pauseWhenResponseRequiredDialogueOpens":false,"eventPacingOverrides":[]},
              "accessibility":{"preset":"custom","contrast":"default","colorVision":"default",
                "textScalePercent":210,"uiScalePercent":100,"brightnessPercent":100,"onboardingCompleted":true}
            }
            """;
        File.WriteAllText(path, original);
        var store = new DeviceLocalPreferenceStore(_directory);

        Assert.Equal(AccessibilityPreferences.Defaults, store.Load().Accessibility);
        Assert.Equal(DeviceLocalPreferenceLoadFailureKind.InvalidOrUnsupported, store.LastLoadFailure?.Kind);
        Assert.Equal(original, File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
