using GalaxyCommand.Client;
using Godot;

namespace GalaxyCommand.GodotClient;

/// <summary>Applies contrast, color-vision remapping, and in-game brightness to semantic surface and ink colors.</summary>
internal sealed class AccessibilityPalette(AccessibilityPreferences preferences)
{
    private readonly bool _highContrast = preferences.Contrast != AccessibilityContrast.Default;
    private readonly bool _light = preferences.Contrast == AccessibilityContrast.HighContrastLight;
    private readonly AccessibilityColorVision _colorVision = preferences.ColorVision;
    private readonly float _brightness = preferences.BrightnessPercent / 100f;

    internal Color MapBackground { get; } = new("071521");

    /// <summary>Preserves surface hierarchy while moving high-contrast surfaces into a bounded dark or light range.</summary>
    internal Color Surface(Color source)
    {
        if (source.A == 0) return source;
        if (_highContrast)
        {
            float level = Luminance(source);
            float shade = _light ? 1f - level * 0.18f : level * 0.24f;
            source = new Color(shade, shade, shade, source.A);
        }

        return ApplyBrightness(RemapHue(source));
    }

    /// <summary>Keeps important foregrounds legible after remapping and brightness, including on map overlays.</summary>
    internal Color Ink(Color source, Color displayedBackground, bool inactive = false)
    {
        if (source.A == 0) return source;
        float minimumContrast = _highContrast ? 7f : inactive ? 3f : 4.5f;
        if (_highContrast)
        {
            var limit = _light ? Colors.Black : Colors.White;
            source = source.Lerp(limit, 0.68f);
        }

        Color remapped = ApplyBrightness(RemapHue(source));
        return KeepContrast(new Color(remapped.R, remapped.G, remapped.B), displayedBackground, minimumContrast);
    }

    internal Color UiInk(Color source, bool inactive = false) =>
        Ink(source, ApplyBrightness(_light ? new Color("e6e6e6") : new Color("41464b")), inactive);

    internal Color Focus(Color background) => KeepContrast(_light ? Colors.Black : Colors.White, background, 3f);

    private Color RemapHue(Color color)
    {
        if (_colorVision == AccessibilityColorVision.Default || color.S < 0.15f) return color;

        // Move accents into separated hue ranges while preserving the existing shapes and text cues.
        float hue = color.H;
        bool warm = hue < 0.16f || hue > 0.84f;
        bool green = hue >= 0.16f && hue < 0.49f;
        float remapped = _colorVision switch
        {
            AccessibilityColorVision.Protanopia => warm ? 0.11f : green ? 0.55f : 0.69f,
            AccessibilityColorVision.Deuteranopia => warm ? 0.07f : green ? 0.50f : 0.61f,
            AccessibilityColorVision.Tritanopia => warm ? 0.03f : green ? 0.88f : 0.48f,
            _ => hue,
        };
        return Color.FromHsv(remapped, color.S, color.V, color.A);
    }

    private Color ApplyBrightness(Color color) => new(Math.Min(1f, color.R * _brightness),
        Math.Min(1f, color.G * _brightness), Math.Min(1f, color.B * _brightness), color.A);

    /// <summary>Adjusts toward the nearer usable luminance without discarding the selected accent unnecessarily.</summary>
    private static Color KeepContrast(Color foreground, Color background, float minimum)
    {
        float backgroundLuminance = Luminance(background);
        if (Ratio(Luminance(foreground), backgroundLuminance) >= minimum) return foreground;

        Color endpoint = Ratio(1f, backgroundLuminance) >= Ratio(0f, backgroundLuminance)
            ? Colors.White : Colors.Black;
        float low = 0f;
        float high = 1f;
        for (int step = 0; step < 12; step++)
        {
            float candidate = (low + high) / 2f;
            if (Ratio(Luminance(foreground.Lerp(endpoint, candidate)), backgroundLuminance) < minimum)
                low = candidate;
            else
                high = candidate;
        }

        return foreground.Lerp(endpoint, high);
    }

    private static float Ratio(float first, float second) =>
        (Math.Max(first, second) + 0.05f) / (Math.Min(first, second) + 0.05f);

    private static float Luminance(Color color) =>
        Linear(color.R) * 0.2126f + Linear(color.G) * 0.7152f + Linear(color.B) * 0.0722f;

    private static float Linear(float value) =>
        value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
}
