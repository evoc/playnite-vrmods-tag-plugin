using System;
using System.Windows.Media;

namespace Playnite.VRMods
{
    /// <summary>
    /// The ink for text that has to sit on Playnite's row-selection highlight.
    ///
    /// Playnite already answers this once, in its own theme: the DataGridCell style replies to
    /// <c>IsSelected</c> with <c>TextBrushDark</c>, and that pair is what the theme author chose
    /// together. Measured live 2026-12-04 on his theme: the highlight is <c>GlyphColor</c> #55CDFF and
    /// <c>TextBrushDark</c> is #000000 — 11.6:1, comfortable. Two places in this plugin's grids step
    /// outside that trigger, and he reported exactly one of them: a <c>Hyperlink</c> colours itself from
    /// its own style and never inherits the cell's, so a selected source name wore the accent on the
    /// accent (1.4:1 — not faint, absent); and the status column colours itself on purpose, because
    /// error red and no-data yellow say something a cell's foreground cannot.
    ///
    /// Asking for <c>TextBrushDark</c> by name fixes both on this theme and breaks them on another. The
    /// key only means "the ink for a dark-filled cell" for as long as the highlight is a light colour,
    /// and no theme is obliged to be: on a theme whose accent is a deep navy, <c>TextBrushDark</c> is
    /// navy-on-navy — the same bug, inverted. So the theme's keys are read for their <em>values</em> and
    /// the highlight's luminance decides between them. The theme still picks the colours; it is only not
    /// allowed to be wrong about which of its own two inks survives its own highlight.
    /// </summary>
    internal static class SelectionInk
    {
        /// <summary>
        /// Theme key of the ink Playnite gives a selected cell (its DataGridCell <c>IsSelected</c>
        /// trigger), and the ink every other cell in the row is already wearing.
        /// </summary>
        internal const string OnAccentKey = "TextBrushDark";

        /// <summary>Theme key of the ink for text on the ordinary background.</summary>
        internal const string OnBackgroundKey = "TextBrush";

        /// <summary>
        /// Theme key of the ink for secondary text — a figure the eye should pass over. Named here so the
        /// one place that spells the theme's text roles out has all three in it.
        /// </summary>
        internal const string OnMutedKey = "TextBrushDarker";

        /// <summary>
        /// Theme key of the colour a selected row is painted with. The row template animates its cell
        /// border to exactly this, so asking for it is asking what the text will really sit on.
        /// </summary>
        internal const string HighlightColorKey = "GlyphColor";

        /// <summary>Fallback for the highlight, for a theme that spells it as a brush rather than a colour.</summary>
        internal const string HighlightBrushKey = "GlyphBrush";

        /// <summary>
        /// The ink when the theme says nothing at all — a unit test with no theme, or a theme missing the
        /// key. Black, because Playnite's own trigger reaches for its dark ink on selection.
        /// </summary>
        internal static readonly Brush Fallback = Brushes.Black;

        /// <summary>
        /// The brush to draw with on the highlight of whatever theme <paramref name="lookup"/> resolves:
        /// the theme's own selected-cell ink when that is the readable one, its normal text colour when
        /// the theme highlights in a dark colour instead.
        /// </summary>
        /// <param name="lookup">A single theme-resource lookup, injected so the decision is testable
        /// without a WPF host — the shape <see cref="ThemeBrushes"/> exists to allow.</param>
        internal static Brush ForHighlight(Func<string, object?> lookup)
        {
            var accentInk = lookup(OnAccentKey) as Brush ?? Fallback;
            var textInk = lookup(OnBackgroundKey) as Brush ?? Brushes.White;

            if (Highlight(lookup) is not Color highlight)
                return accentInk;

            if (ColorOf(accentInk) is not Color accentColor || ColorOf(textInk) is not Color textColor)
                return accentInk;

            return ContrastRatio(accentColor, highlight) >= ContrastRatio(textColor, highlight)
                ? accentInk
                : textInk;
        }

        /// <summary>
        /// What the theme paints a selected row with, as a colour: <c>GlyphColor</c> if it is spelled as
        /// one, otherwise the colour inside <c>GlyphBrush</c>.
        /// </summary>
        internal static Color? Highlight(Func<string, object?> lookup)
        {
            if (lookup(HighlightColorKey) is Color color)
                return color;
            return ColorOf(lookup(HighlightBrushKey) as Brush);
        }

        /// <summary>
        /// The one flat colour a brush paints with, or null when it paints with more than one. Contrast
        /// is arithmetic on a colour, so a gradient, a drawing, or a translucent brush has nothing to
        /// compare, and the theme's own choice stands unchallenged.
        /// </summary>
        internal static Color? ColorOf(Brush? brush)
            => (brush as SolidColorBrush)?.Color;

        /// <summary>
        /// WCAG 2.x contrast ratio between two colours: 1:1 for identical colours, 21:1 for white on
        /// black. 4.5:1 is its bar for ordinary body text; anything under 3:1 is not a colour, it is a
        /// smear.
        /// </summary>
        internal static double ContrastRatio(Color a, Color b)
        {
            var first = RelativeLuminance(a);
            var second = RelativeLuminance(b);
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }

        /// <summary>
        /// WCAG's relative luminance: the sRGB channels linearised and weighted for how much each one
        /// contributes to perceived brightness. Alpha is ignored — a themed brush is expected to be
        /// opaque, and a translucent one would composite against the row before it reached the eye.
        /// </summary>
        internal static double RelativeLuminance(Color color)
        {
            static double Linear(byte channel)
            {
                var value = channel / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }
    }
}
