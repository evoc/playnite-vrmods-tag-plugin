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
    /// that row switched to the theme's text colour on selection; only the link stayed put.
    ///
    /// Not selected: the theme's accent (<c>GlyphBrush</c>) — exactly the look it had before, so
    /// nothing else moves.
    /// Selected: the theme's primary text colour (<c>TextBrush</c>), which is what the row's other
    /// readable cells use against the highlight.
    ///
    /// Both colours come from the active Playnite theme; the static fallbacks only apply where no theme
    /// resources exist (a unit test with no host).
    /// </summary>
    public class SelectedRowForegroundConverter : IValueConverter
    {
        /// <summary>The theme key for a link in an unselected row.</summary>
        internal const string LinkKey = "GlyphBrush";

        /// <summary>The theme key for text sitting on the row-selection highlight.</summary>
        internal const string SelectedKey = "TextBrush";

        /// <param name="value">The row's <c>IsSelected</c>.</param>
        /// <returns>The accent brush, or the selected-row text brush when the row is selected.</returns>
        public object Convert(object? value, Type? targetType, object? parameter, CultureInfo? culture)
            => BrushFor(value is bool selected && selected, ThemeBrushes.Lookup);

        /// <summary>
        /// The brush itself, over an injected lookup — the shape every other themed converter in this
        /// plugin uses, so the theme's keys and the fallbacks can both be pinned without a WPF host.
        /// </summary>
        internal static Brush BrushFor(bool selected, Func<string, object?> lookup)
        {
            if (selected)
                return lookup(SelectedKey) as Brush ?? Brushes.White;

            return lookup(LinkKey) as Brush ?? Brushes.Cyan;
        }

        /// <summary>One-way only.</summary>
        public object ConvertBack(object? value, Type? targetType, object? parameter, CultureInfo? culture)
        {
            throw new NotImplementedException();
        }
    }
}
