// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Broadcast-style design system shared by every OpenGridiron screen: palette tokens, a type ramp built
/// from the engine's bundled font (weighted and slanted through <see cref="FontVariation"/>, so no
/// third-party font asset is added), and style-box factories. Presentation only; nothing here reads or
/// writes simulation state.
/// </summary>
internal static class UiTheme
{
    // ---- Palette -------------------------------------------------------------------------------------------
    /// <summary>Deepest ink, used for full-screen backdrops.</summary>
    public static readonly Color Ink = new("#05080d");
    /// <summary>Default glass surface for HUD panels.</summary>
    public static readonly Color Surface = new("#0a0f17eb");
    /// <summary>Opaque-feeling surface for modal sheets.</summary>
    public static readonly Color SurfaceSolid = new("#0b1119f7");
    /// <summary>Raised tile inside a surface (cards, rows).</summary>
    public static readonly Color SurfaceRaised = new("#141c28f2");
    public static readonly Color SurfaceHover = new("#1d2838f5");
    public static readonly Color Hairline = new("#ffffff1c");
    public static readonly Color HairlineStrong = new("#ffffff3d");
    public static readonly Color TextPrimary = new("#f4f6fa");
    public static readonly Color TextSecondary = new("#aab4c3");
    public static readonly Color TextMuted = new("#6c788b");
    public static readonly Color TextOnLight = new("#0a0f17");
    /// <summary>Signature signal color: selection, primary actions, live state.</summary>
    public static readonly Color Accent = new("#26e0bd");
    public static readonly Color AccentDeep = new("#0f6f5f");
    public static readonly Color Gold = new("#ffc84a");
    public static readonly Color Danger = new("#ff4b5c");
    public static readonly Color Warning = new("#ff9f43");
    public static readonly Color Positive = new("#5ee08b");
    public static readonly Color Info = new("#59a8ff");
    public static readonly Color Offense = new("#59a8ff");
    public static readonly Color Defense = new("#ff7a4d");

    // ---- Type ramp -----------------------------------------------------------------------------------------
    public const int SizeMicro = 10;
    public const int SizeCaption = 11;
    public const int SizeBody = 13;
    public const int SizeLabel = 14;
    public const int SizeTitle = 18;
    public const int SizeHeadline = 26;
    public const int SizeScore = 30;
    public const int SizeHero = 44;

    private static FontVariation? _display;
    private static FontVariation? _heading;
    private static FontVariation? _label;
    private static FontVariation? _body;
    private static bool _installed;

    /// <summary>Heavy, slightly slanted face for scores, clocks and hero titles.</summary>
    public static Font Display => _display ??= MakeFont(embolden: 0.9f, condense: 1f, slant: 0.14f, tracking: 0);
    /// <summary>Bold face for headers and button labels.</summary>
    public static Font Heading => _heading ??= MakeFont(embolden: 0.5f, condense: 1f, slant: 0f, tracking: 0);
    /// <summary>Tracked caps face for chips, tabs and metadata.</summary>
    public static Font Label => _label ??= MakeFont(embolden: 0.3f, condense: 1f, slant: 0f, tracking: 1);
    /// <summary>Running text.</summary>
    public static Font Body => _body ??= MakeFont(embolden: 0f, condense: 1f, slant: 0f, tracking: 0);

    /// <summary>
    /// Installs the shared theme into the engine default theme once, so every Control that does not
    /// override a property picks up the broadcast look. Idempotent and safe to call from any UI constructor.
    /// </summary>
    public static void EnsureInstalled()
    {
        if (_installed)
        {
            return;
        }

        _installed = true;
        Theme theme = ThemeDB.GetDefaultTheme();
        if (theme is null)
        {
            return;
        }

        theme.DefaultFont = Body;

        // Labels
        theme.SetColor("font_color", "Label", TextPrimary);
        theme.SetColor("font_shadow_color", "Label", new Color(0, 0, 0, 0));

        // Buttons: flat glass, white-fill focus like a broadcast selector.
        theme.SetStylebox("normal", "Button", ButtonFill(new Color("#ffffff0f")));
        theme.SetStylebox("hover", "Button", ButtonFill(new Color("#ffffff21")));
        theme.SetStylebox("pressed", "Button", ButtonFill(Accent));
        theme.SetStylebox("hover_pressed", "Button", ButtonFill(Accent.Lightened(0.1f)));
        theme.SetStylebox("disabled", "Button", ButtonFill(new Color("#ffffff08")));
        theme.SetStylebox("focus", "Button", FocusRing());
        theme.SetFont("font", "Button", Heading);
        theme.SetColor("font_color", "Button", TextPrimary);
        theme.SetColor("font_hover_color", "Button", TextPrimary);
        theme.SetColor("font_focus_color", "Button", TextPrimary);
        theme.SetColor("font_pressed_color", "Button", TextOnLight);
        theme.SetColor("font_hover_pressed_color", "Button", TextOnLight);
        theme.SetColor("font_disabled_color", "Button", TextMuted);

        // Panels
        theme.SetStylebox("panel", "PanelContainer", Panel(Hairline));
        theme.SetStylebox("panel", "Panel", Panel(Hairline));

        // Progress bars: thin broadcast meters.
        theme.SetStylebox("background", "ProgressBar", Fill(new Color("#ffffff1a"), radius: 1));
        theme.SetStylebox("fill", "ProgressBar", Fill(Accent, radius: 1));
        theme.SetFont("font", "ProgressBar", Label);

        // Sliders and toggles
        theme.SetStylebox("slider", "HSlider", Fill(new Color("#ffffff26"), radius: 2, height: 4));
        theme.SetStylebox("grabber_area", "HSlider", Fill(Accent, radius: 2, height: 4));
        theme.SetStylebox("grabber_area_highlight", "HSlider", Fill(Accent.Lightened(0.15f), radius: 2, height: 4));
        theme.SetFont("font", "CheckButton", Heading);
        theme.SetColor("font_color", "CheckButton", TextPrimary);
        theme.SetColor("font_focus_color", "CheckButton", TextPrimary);
        theme.SetColor("font_hover_color", "CheckButton", TextPrimary);
        theme.SetColor("font_pressed_color", "CheckButton", TextPrimary);
        theme.SetStylebox("focus", "CheckButton", FocusRing());
        theme.SetStylebox("normal", "CheckButton", ButtonFill(new Color("#00000000")));
        theme.SetStylebox("hover", "CheckButton", ButtonFill(new Color("#ffffff12")));
        theme.SetStylebox("pressed", "CheckButton", ButtonFill(new Color("#00000000")));
        theme.SetStylebox("hover_pressed", "CheckButton", ButtonFill(new Color("#ffffff12")));

        // Option buttons inherit Button styles; menus use the glass surface.
        theme.SetStylebox("panel", "PopupMenu", Panel(HairlineStrong));
        theme.SetFont("font", "PopupMenu", Heading);
        theme.SetStylebox("hover", "PopupMenu", ButtonFill(new Color("#ffffff21")));

        // Slim scrollbars
        theme.SetStylebox("scroll", "VScrollBar", Fill(new Color("#ffffff0a"), radius: 2, width: 4));
        theme.SetStylebox("grabber", "VScrollBar", Fill(new Color("#ffffff40"), radius: 2, width: 4));
        theme.SetStylebox("grabber_highlight", "VScrollBar", Fill(new Color("#ffffff70"), radius: 2, width: 4));
        theme.SetStylebox("grabber_pressed", "VScrollBar", Fill(Accent, radius: 2, width: 4));

        // Rich text
        theme.SetColor("default_color", "RichTextLabel", TextPrimary);
        theme.SetFont("normal_font", "RichTextLabel", Body);
        theme.SetFont("bold_font", "RichTextLabel", Heading);

        // Separators: hairlines.
        var vline = new StyleBoxLine { Color = Hairline, Vertical = true, Thickness = 1 };
        var hline = new StyleBoxLine { Color = Hairline, Vertical = false, Thickness = 1 };
        theme.SetStylebox("separator", "VSeparator", vline);
        theme.SetStylebox("separator", "HSeparator", hline);

        // Tooltips
        theme.SetStylebox("panel", "TooltipPanel", Panel(HairlineStrong));
        theme.SetColor("font_color", "TooltipLabel", TextPrimary);
    }

    // ---- Style factories ------------------------------------------------------------------------------------

    /// <summary>Glass HUD panel with sharp corners and a thin colored top rule.</summary>
    public static StyleBoxFlat Panel(Color accent, int accentWidth = 2, Color? background = null) => new()
    {
        BgColor = background ?? Surface,
        BorderColor = accent,
        BorderWidthTop = accentWidth,
        CornerRadiusTopLeft = 2,
        CornerRadiusTopRight = 2,
        CornerRadiusBottomLeft = 2,
        CornerRadiusBottomRight = 2,
        ContentMarginLeft = 16,
        ContentMarginRight = 16,
        ContentMarginTop = 12,
        ContentMarginBottom = 12,
        ShadowColor = new Color(0, 0, 0, 0.35f),
        ShadowSize = 10
    };

    /// <summary>Glass panel whose accent sits on the left edge (identity / ticker cards).</summary>
    public static StyleBoxFlat SidePanel(Color accent, int accentWidth = 3) => new()
    {
        BgColor = Surface,
        BorderColor = accent,
        BorderWidthLeft = accentWidth,
        CornerRadiusTopRight = 2,
        CornerRadiusBottomRight = 2,
        ContentMarginLeft = 12,
        ContentMarginRight = 12,
        ContentMarginTop = 8,
        ContentMarginBottom = 8,
        ShadowColor = new Color(0, 0, 0, 0.3f),
        ShadowSize = 8
    };

    /// <summary>Raised tile, e.g. play cards and stat rows.</summary>
    public static StyleBoxFlat Tile(Color background, Color border, int borderWidth = 0, int margin = 6) => new()
    {
        BgColor = background,
        BorderColor = border,
        BorderWidthLeft = borderWidth,
        BorderWidthRight = borderWidth,
        BorderWidthTop = borderWidth,
        BorderWidthBottom = borderWidth,
        CornerRadiusTopLeft = 2,
        CornerRadiusTopRight = 2,
        CornerRadiusBottomLeft = 2,
        CornerRadiusBottomRight = 2,
        ContentMarginLeft = margin,
        ContentMarginRight = margin,
        ContentMarginTop = margin,
        ContentMarginBottom = margin
    };

    /// <summary>Small solid chip for tags and type badges (RUN, PASS, KICK...).</summary>
    public static StyleBoxFlat Chip(Color background) => new()
    {
        BgColor = background,
        CornerRadiusTopLeft = 1,
        CornerRadiusTopRight = 1,
        CornerRadiusBottomLeft = 1,
        CornerRadiusBottomRight = 1,
        ContentMarginLeft = 6,
        ContentMarginRight = 6,
        ContentMarginTop = 1,
        ContentMarginBottom = 1
    };

    /// <summary>Parallelogram block used for broadcast tags (down &amp; distance, banners).</summary>
    public static StyleBoxFlat Slanted(Color background, float skew = 0.22f, int marginX = 18, int marginY = 6) => new()
    {
        BgColor = background,
        Skew = new Vector2(skew, 0),
        ContentMarginLeft = marginX,
        ContentMarginRight = marginX,
        ContentMarginTop = marginY,
        ContentMarginBottom = marginY,
        AntiAliasing = true
    };

    public static StyleBoxFlat ButtonFill(Color background) => new()
    {
        BgColor = background,
        CornerRadiusTopLeft = 2,
        CornerRadiusTopRight = 2,
        CornerRadiusBottomLeft = 2,
        CornerRadiusBottomRight = 2,
        ContentMarginLeft = 14,
        ContentMarginRight = 14,
        ContentMarginTop = 7,
        ContentMarginBottom = 7
    };

    /// <summary>Focus overlay: crisp white frame plus an accent underline.</summary>
    public static StyleBoxFlat FocusRing() => new()
    {
        DrawCenter = false,
        BorderColor = TextPrimary,
        BorderWidthLeft = 2,
        BorderWidthRight = 2,
        BorderWidthTop = 2,
        BorderWidthBottom = 2,
        CornerRadiusTopLeft = 2,
        CornerRadiusTopRight = 2,
        CornerRadiusBottomLeft = 2,
        CornerRadiusBottomRight = 2,
        ExpandMarginLeft = 1,
        ExpandMarginRight = 1,
        ExpandMarginTop = 1,
        ExpandMarginBottom = 1
    };

    public static StyleBoxFlat Fill(Color color, int radius = 0, int height = 0, int width = 0)
    {
        var box = new StyleBoxFlat
        {
            BgColor = color,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius
        };
        if (height > 0)
        {
            box.ContentMarginTop = height / 2f;
            box.ContentMarginBottom = height / 2f;
        }

        if (width > 0)
        {
            box.ContentMarginLeft = width / 2f;
            box.ContentMarginRight = width / 2f;
        }

        return box;
    }

    // ---- Text helpers ---------------------------------------------------------------------------------------

    /// <summary>Applies a font role, size and color to a label in one call.</summary>
    public static T Style<T>(T label, Font font, int size, Color color, bool uppercase = false) where T : Godot.Label
    {
        label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        if (uppercase)
        {
            label.Uppercase = true;
        }

        return label;
    }

    /// <summary>Creates a styled label.</summary>
    public static Godot.Label Text(string text, Font font, int size, Color color, bool uppercase = false) =>
        Style(new Godot.Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore }, font, size, color, uppercase);

    /// <summary>Readable text color on top of a team color block.</summary>
    public static Color ContrastOn(Color background) =>
        background.Luminance > 0.55f ? TextOnLight : TextPrimary;

    private static FontVariation MakeFont(float embolden, float condense, float slant, int tracking)
    {
        var font = new FontVariation
        {
            BaseFont = ThemeDB.FallbackFont,
            VariationEmbolden = embolden,
            VariationTransform = new Transform2D(condense, slant, 0f, 1f, 0f, 0f)
        };
        if (tracking != 0)
        {
            font.SetSpacing(TextServer.SpacingType.Glyph, tracking);
        }

        return font;
    }
}
