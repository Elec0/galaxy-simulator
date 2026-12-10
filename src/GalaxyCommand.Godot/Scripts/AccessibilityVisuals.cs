using System.Runtime.CompilerServices;
using GalaxyCommand.Client;
using Godot;

namespace GalaxyCommand.GodotClient;

/// <summary>Updates native control themes and canvas ink from the same device-local settings.</summary>
internal static class AccessibilityVisuals
{
    private static readonly ConditionalWeakTable<Control, ControlBaseline> Baselines = new();
    private static readonly Side[] Sides = [Side.Left, Side.Top, Side.Right, Side.Bottom];

    /// <summary>Applies one preview or confirmed choice immediately, including controls created since the last application.</summary>
    internal static void Apply(Window root, Node scene, AccessibilityPreferences preferences)
    {
        var palette = new AccessibilityPalette(preferences);
        float textScale = preferences.TextScalePercent / 100f;
        float uiScale = preferences.UiScalePercent / 100f;
        Theme theme = CreateTheme(palette, textScale, uiScale);

        RenderingServer.SetDefaultClearColor(palette.Surface(new Color("04050a")));
        root.Theme = theme;
        ApplyNode(scene, theme, palette, textScale, uiScale);
    }

    /// <summary>Keeps size, text scaling, and palette changes inside the running game.</summary>
    private static void ApplyNode(Node node, Theme theme, AccessibilityPalette palette, float textScale, float uiScale)
    {
        switch (node)
        {
            case Window window:
                window.Theme = theme;
                break;
            case Control control:
                ControlBaseline original = Baselines.GetValue(control, static item => new ControlBaseline(item));
                control.Theme = theme;
                control.CustomMinimumSize = original.MinimumSize * uiScale;
                foreach ((string key, int size) in original.FontSizes)
                    control.AddThemeFontSizeOverride(key, Scale(size, textScale));
                foreach ((string key, int value) in original.Constants)
                    control.AddThemeConstantOverride(key, Scale(value, uiScale));
                foreach ((string key, Color color) in original.Colors)
                    control.AddThemeColorOverride(key, ThemeColor(palette, key, color));
                foreach ((string key, StyleBox style) in original.Styles)
                    control.AddThemeStyleboxOverride(key, TransformStyle(style, key, palette, uiScale));

                if (control is GalaxyMap map) map.ApplyAccessibilityPalette(palette, textScale);
                break;
        }

        foreach (Node child in node.GetChildren()) ApplyNode(child, theme, palette, textScale, uiScale);
    }

    /// <summary>Styles the native theme once per applied settings snapshot and reuses it on every surface.</summary>
    private static Theme CreateTheme(AccessibilityPalette palette, float textScale, float uiScale)
    {
        Theme baseline = ThemeDB.GetDefaultTheme();
        var theme = (Theme)baseline.Duplicate();
        theme.DefaultFontSize = Scale(ThemeDB.FallbackFontSize, textScale);
        foreach (string type in baseline.GetTypeList())
        {
            foreach (string name in baseline.GetFontSizeList(type))
                theme.SetFontSize(name, type, Scale(baseline.GetFontSize(name, type), textScale));
            foreach (string name in baseline.GetColorList(type))
                theme.SetColor(name, type, ThemeColor(palette, name, baseline.GetColor(name, type)));
            foreach (string name in baseline.GetStyleboxList(type))
                theme.SetStylebox(name, type, TransformStyle(baseline.GetStylebox(name, type), name, palette, uiScale));
            foreach (string name in baseline.GetConstantList(type).Where(IsLayoutMetric))
                theme.SetConstant(name, type, Scale(baseline.GetConstant(name, type), uiScale));
        }

        return theme;
    }

    private static Color ThemeColor(AccessibilityPalette palette, string name, Color color) =>
        name is "selection_color" or "table_odd_row_bg" or "table_even_row_bg"
            || name.Contains("outline", StringComparison.Ordinal) || name.Contains("shadow", StringComparison.Ordinal)
            ? palette.Surface(color)
            : palette.UiInk(color, name.Contains("disabled", StringComparison.Ordinal)
                || name.Contains("uneditable", StringComparison.Ordinal));

    /// <summary>Scales chrome independently of fonts and uses an explicit focus outline in both contrast directions.</summary>
    private static StyleBox TransformStyle(StyleBox original, string name, AccessibilityPalette palette, float uiScale)
    {
        StyleBox style = (StyleBox)original.Duplicate();
        if (name is "focus" or "cursor")
        {
            style = new StyleBoxFlat { DrawCenter = false, BorderColor = palette.Focus(palette.Surface(new Color("343434"))) };
            ((StyleBoxFlat)style).SetBorderWidthAll(Scale(2, uiScale));
        }
        else if (style is StyleBoxFlat flat)
        {
            bool foreground = name.Contains("grabber", StringComparison.Ordinal) || name == "separator";
            flat.BgColor = foreground ? palette.UiInk(flat.BgColor) : palette.Surface(flat.BgColor);
            flat.BorderColor = palette.Surface(flat.BorderColor);
            flat.ShadowColor = palette.Surface(flat.ShadowColor);
        }

        foreach (Side side in Sides) style.SetContentMargin(side, original.GetMargin(side) * uiScale);
        return style;
    }

    private static int Scale(int value, float scale) => Mathf.RoundToInt(value * scale);

    private static bool IsLayoutMetric(string name) =>
        name.Contains("margin", StringComparison.Ordinal) || name.Contains("padding", StringComparison.Ordinal)
            || name.EndsWith("separation", StringComparison.Ordinal)
            || name is "buttons_width" or "title_height" or "scrollbar_width";

    /// <summary>Remembers author-supplied overrides before applying the first preview so Revert does not compound them.</summary>
    private sealed class ControlBaseline
    {
        internal Vector2 MinimumSize { get; }
        internal Dictionary<string, int> FontSizes { get; } = [];
        internal Dictionary<string, Color> Colors { get; } = [];
        internal Dictionary<string, int> Constants { get; } = [];
        internal Dictionary<string, StyleBox> Styles { get; } = [];

        internal ControlBaseline(Control control)
        {
            MinimumSize = control.CustomMinimumSize;
            foreach (Godot.Collections.Dictionary property in control.GetPropertyList())
            {
                string path = property["name"].AsString();
                if (!path.StartsWith("theme_override_", StringComparison.Ordinal)) continue;
                int separator = path.IndexOf('/', StringComparison.Ordinal);
                if (separator < 0) continue;

                string name = path[(separator + 1)..];
                switch (path[..separator])
                {
                    case "theme_override_font_sizes" when control.HasThemeFontSizeOverride(name):
                        FontSizes.Add(name, control.GetThemeFontSize(name));
                        break;
                    case "theme_override_colors" when control.HasThemeColorOverride(name):
                        Colors.Add(name, control.GetThemeColor(name));
                        break;
                    case "theme_override_constants" when control.HasThemeConstantOverride(name) && IsLayoutMetric(name):
                        Constants.Add(name, control.GetThemeConstant(name));
                        break;
                    case "theme_override_styles" when control.HasThemeStyleboxOverride(name):
                        Styles.Add(name, control.GetThemeStylebox(name));
                        break;
                }
            }
        }
    }
}
