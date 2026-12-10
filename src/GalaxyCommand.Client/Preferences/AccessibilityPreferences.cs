namespace GalaxyCommand.Client;

internal enum AccessibilityPreset { Default, HighContrastDark, HighContrastLight, LargeText, Custom }
internal enum AccessibilityContrast { Default, HighContrastDark, HighContrastLight }
internal enum AccessibilityColorVision { Default, Protanopia, Deuteranopia, Tritanopia }

/// <summary>Validates the visual choices and onboarding flag stored on this device.</summary>
internal sealed record AccessibilityPreferences
{
    internal static AccessibilityPreferences Defaults { get; } = FromPreset(AccessibilityPreset.Default);

    internal AccessibilityPreset Preset { get; }
    internal AccessibilityContrast Contrast { get; }
    internal AccessibilityColorVision ColorVision { get; }
    internal int TextScalePercent { get; }
    internal int UiScalePercent { get; }
    internal int BrightnessPercent { get; }
    internal bool OnboardingCompleted { get; }

    internal AccessibilityPreferences(AccessibilityPreset preset, AccessibilityContrast contrast,
        AccessibilityColorVision colorVision, int textScalePercent, int uiScalePercent, int brightnessPercent,
        bool onboardingCompleted)
    {
        if (!Enum.IsDefined(preset)) throw new ArgumentOutOfRangeException(nameof(preset));
        if (!Enum.IsDefined(contrast)) throw new ArgumentOutOfRangeException(nameof(contrast));
        if (!Enum.IsDefined(colorVision)) throw new ArgumentOutOfRangeException(nameof(colorVision));
        if (textScalePercent is not (100 or 125 or 150 or 175 or 200))
            throw new ArgumentOutOfRangeException(nameof(textScalePercent));
        if (uiScalePercent is not (100 or 125 or 150))
            throw new ArgumentOutOfRangeException(nameof(uiScalePercent));
        if (brightnessPercent is not (80 or 90 or 100 or 110 or 120))
            throw new ArgumentOutOfRangeException(nameof(brightnessPercent));
        if (preset != AccessibilityPreset.Custom
            && (PresetVisuals(preset) != (contrast, textScalePercent) || uiScalePercent != 100 || brightnessPercent != 100))
            throw new ArgumentException("A named preset requires its original visual settings.", nameof(preset));

        Preset = preset;
        Contrast = contrast;
        ColorVision = colorVision;
        TextScalePercent = textScalePercent;
        UiScalePercent = uiScalePercent;
        BrightnessPercent = brightnessPercent;
        OnboardingCompleted = onboardingCompleted;
    }

    /// <summary>Applies a named preset while allowing the independent color-vision choice to remain selected.</summary>
    internal static AccessibilityPreferences FromPreset(AccessibilityPreset preset, bool onboardingCompleted = false,
        AccessibilityColorVision colorVision = AccessibilityColorVision.Default)
    {
        (AccessibilityContrast contrast, int textScale) = PresetVisuals(preset);
        return new AccessibilityPreferences(preset, contrast, colorVision, textScale, 100, 100, onboardingCompleted);
    }

    /// <summary>Preserves an unchanged preset and marks manually edited visual choices as custom.</summary>
    internal AccessibilityPreferences WithVisualChoices(AccessibilityContrast contrast, AccessibilityColorVision colorVision,
        int textScalePercent, int uiScalePercent, int brightnessPercent)
    {
        if (Contrast == contrast && ColorVision == colorVision && TextScalePercent == textScalePercent
            && UiScalePercent == uiScalePercent && BrightnessPercent == brightnessPercent)
            return this;

        return new AccessibilityPreferences(AccessibilityPreset.Custom, contrast, colorVision,
            textScalePercent, uiScalePercent, brightnessPercent, OnboardingCompleted);
    }

    /// <summary>Dismisses first-launch onboarding while retaining the current visual choices and preset.</summary>
    internal AccessibilityPreferences WithOnboardingCompleted() => new(Preset, Contrast, ColorVision,
        TextScalePercent, UiScalePercent, BrightnessPercent, onboardingCompleted: true);

    private static (AccessibilityContrast Contrast, int TextScalePercent) PresetVisuals(AccessibilityPreset preset) => preset switch
    {
        AccessibilityPreset.Default => (AccessibilityContrast.Default, 100),
        AccessibilityPreset.HighContrastDark => (AccessibilityContrast.HighContrastDark, 100),
        AccessibilityPreset.HighContrastLight => (AccessibilityContrast.HighContrastLight, 100),
        AccessibilityPreset.LargeText => (AccessibilityContrast.Default, 200),
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };
}
