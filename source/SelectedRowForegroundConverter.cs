using System;
using System.Globalization;

using System.Windows.Data;
using System.Windows.Media;

namespace Playnite.VRMods
{
    /// <summary>
    /// WPF value converter: a <see cref="System.Windows.Controls.DataGridRow"/>'s selection state →
    /// the Brush a link inside that row should be drawn with.
    ///
    /// Why this exists: the source names in the settings grid are links, and a link takes its colour
    /// from its own style — it never inherits the row's. Playnite paints a selected row with a
    /// highlight close to the theme's accent, so selecting a row made its own name disappear into the
    /// background: the one row he is pointing at was the one row he could not read. Every other cell in
    /// that row switched to the theme's selected-cell ink; only the link stayed put.
    ///
    /// Measured live 2026-12-04, on his theme, over the pixels of the name cell: the highlight is
    /// #55CDFF; the unselected name is #43AED9, which is 1.4:1 against it — a first fix tried the
    /// theme's <c>TextBrush</c> (#E6EFF4) and reached 1.6:1, which is still not legible, because the
    /// accent is simply too light for any pale ink to clear it (white, the best pale ink possible, only
    /// manages 1.8:1). The number that works is 11.6:1, and it is already in the theme: Playnite's
    /// DataGridCell answers <c>IsSelected</c> with <c>TextBrushDark</c>. So this returns what the theme
    /// already puts the rest of the row's text in — see <see cref="SelectionInk"/> for why that choice
    /// is made by luminance and not by the key's name.
    ///
    /// Not selected: the theme's accent (<c>GlyphBrush</c>) — exactly the look it had before, so
    /// nothing else moves.
    /// Selected: the ink the theme's own selected cells wear, chosen so it survives the highlight.
    ///
    /// Both colours come from the active Playnite theme; the static fallbacks only apply where no theme
    /// resources exist (a unit test with no host).
    /// </summary>
    public class SelectedRowForegroundConverter : IValueConverter
    {
        /// <summary>The theme key for a link in an unselected row.</summary>
        internal const string LinkKey = "GlyphBrush";

        /// <summary>
        /// The <c>ConverterParameter</c> that says this text is secondary — a counter, not a name. A
        /// counter rests on the theme's muted text colour instead of the accent; only the selected state
        /// is shared, because on the highlight every role has to end up at the same readable ink.
        /// </summary>
        internal const string MutedParameter = "Muted";

        /// <param name="value">The row's <c>IsSelected</c>.</param>
        /// <param name="parameter"><see cref="MutedParameter"/> for secondary text; anything else, or
        /// nothing, for a link.</param>
        /// <returns>The row's resting ink, or the selected-row ink once it is selected.</returns>
        public object Convert(object? value, Type? targetType, object? parameter, CultureInfo? culture)
            => BrushFor(value is bool selected && selected, ThemeBrushes.Lookup, parameter as string);

        /// <summary>
        /// The brush itself, over an injected lookup — the shape every other themed converter in this
        /// plugin uses, so the theme's keys and the fallbacks can both be pinned without a WPF host.
        /// </summary>
        internal static Brush BrushFor(bool selected, Func<string, object?> lookup)
            => BrushFor(selected, lookup, null);

        /// <summary>The same decision with the text's role named: a link rests on the accent, a counter on
        /// the theme's muted text, and both take the selection ink when the row is selected.</summary>
        internal static Brush BrushFor(bool selected, Func<string, object?> lookup, string? role)
        {
            if (selected)
                return SelectionInk.ForHighlight(lookup);

            if (role == MutedParameter)
                return lookup(SelectionInk.OnMutedKey) as Brush ?? Brushes.Gray;

            return lookup(LinkKey) as Brush ?? Brushes.Cyan;
        }

        /// <summary>One-way only.</summary>
        public object ConvertBack(object? value, Type? targetType, object? parameter, CultureInfo? culture)
        {
            throw new NotImplementedException();
        }
    }
}
