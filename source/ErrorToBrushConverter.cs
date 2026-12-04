using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Playnite.VRMods
{
    /// <summary>
    /// WPF value converter for status text → Brush (color).
    ///
    /// Used in the settings UI to color-code source status text (and the status dot):
    /// - "Last scan: ..." → positive/healthy green
    /// - "Error: ..." → negative/error red
    /// - "No data: ..." → mixed/attention yellow (succeeded but returned 0 entries)
    /// - Any other text → muted neutral (never scanned or unknown state)
    ///
    /// The colors resolve from Playnite's active theme (PositiveRatingBrush /
    /// NegativeRatingBrush / MixedRatingBrush / TextBrushDarker) so they stay in
    /// sync with the user's chosen theme, falling back to static brushes when the
    /// theme resources are unavailable (e.g. unit tests running without a theme).
    ///
    /// The converter is one-way (Convert only) — ConvertBack throws NotImplementedException.
    /// </summary>
    public class ErrorToBrushConverter : IValueConverter, IMultiValueConverter
    {
        /// <summary>
        /// Converts a status text string to a theme-aligned Brush for display.
        ///
        /// Checks the text prefix to determine the color:
        /// - Starts with "Error:" (case-insensitive) → negative/error red
        /// - Starts with "No data:" (case-insensitive) → mixed/attention yellow
        /// - Starts with "Last scan:" → positive/healthy green
        /// - Anything else → muted neutral
        ///
        /// This class answers both <see cref="IValueConverter"/> and <see cref="IMultiValueConverter"/>.
        /// The multi form is how the settings grid feeds in the row's selection state as well: a
        /// <c>ConverterParameter</c> is not a dependency property, so it cannot take a Binding — passing
        /// one arrives as text and says nothing — and a second bound input therefore has to arrive as a
        /// second value.
        /// </summary>
        /// <param name="value">The status text (e.g., "Last scan: 1/1/2024 12:00 PM").</param>
        /// <param name="targetType">Expected type (ignored).</param>
        /// <param name="parameter">Not used on this form; a status colour is chosen from the text alone.</param>
        /// <param name="culture">Culture info (not used).</param>
        /// <returns>A theme brush: error red, no-data yellow, healthy green, or neutral.</returns>
        public object Convert(object? value, Type? targetType, object? parameter, CultureInfo? culture)
            => BrushFor(value as string, false, ThemeBrushes.Lookup);

        /// <summary>
        /// The status text together with the row's selection state — <c>values[0]</c> is the status text,
        /// <c>values[1]</c> the row's <c>IsSelected</c>. Either can still be
        /// <see cref="DependencyProperty.UnsetValue"/> while a row is being built, which reads as "no
        /// text, not selected" and not as a fault.
        /// </summary>
        /// <remarks>
        /// Both <see cref="IMultiValueConverter"/> members are implemented explicitly, and that is not
        /// style for its own sake: a class answering both converter roles would otherwise leave a caller
        /// writing <c>Convert(null, …)</c> or <c>ConvertBack(null, …)</c> ambiguous between the two roles,
        /// and — worse — an <c>object[]</c> handed to the plain form would quietly take the single-value
        /// path. Naming the interface is what says which role is meant.
        /// </remarks>
        object IMultiValueConverter.Convert(object[] values, Type? targetType, object? parameter, CultureInfo? culture)
            => BrushFor(
                values.FirstOrDefault() as string,
                values.Length > 1 && values[1] is true,
                ThemeBrushes.Lookup);

        /// <summary>
        /// The one decision, over an injected theme lookup so it can be pinned without a WPF host.
        ///
        /// A selected row gives up its status colour, deliberately. This cell also replaces the theme's
        /// implicit cell style with its own (a column CellStyle replaces, it does not extend), so it never
        /// receives the theme's <c>IsSelected</c> trigger either, and the status word was still wearing
        /// yellow on the theme's cyan highlight when measured 2026-12-04: 1.1:1, less contrast than the
        /// bug that started this. The status is not lost — the dot beside the word keeps the green,
        /// yellow or red, and a dot needs no ink to be seen — so the row still says what state it is in,
        /// and now also says it in words he can read.
        /// </summary>
        internal static Brush BrushFor(string? text, bool selected, Func<string, object?> lookup)
        {
            if (selected)
                return SelectionInk.ForHighlight(lookup);

            if (text is not null)
            {
                if (text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
                    return lookup("NegativeRatingBrush") as Brush ?? Brushes.Red;
                if (text.StartsWith("No data:", StringComparison.OrdinalIgnoreCase))
                    return lookup("MixedRatingBrush") as Brush ?? Brushes.Orange;
                if (text.StartsWith("Last scan:", StringComparison.OrdinalIgnoreCase))
                    return lookup("PositiveRatingBrush") as Brush ?? Brushes.Green;
            }
            return lookup("TextBrushDarker") as Brush ?? Brushes.Gray;
        }

        /// <summary>
        /// Not implemented (this converter is one-way on both forms).
        /// </summary>
        object[] IMultiValueConverter.ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Not implemented (this converter is one-way only).
        /// </summary>
        public object ConvertBack(object? value, Type? targetType, object? parameter, CultureInfo? culture)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// WPF value converter: bool → Visibility, for empty-state hints and conditional visibility.
    ///
    /// By default maps true→Visible / false→Collapsed. Pass <c>ConverterParameter="Invert"</c>
    /// to invert the mapping (true→Collapsed / false→Visible), which is how an "empty state"
    /// hint text is shown only when the corresponding collection is empty.
    ///
    /// The converter is one-way (Convert only) — ConvertBack throws NotImplementedException.
    /// </summary>
    public class BoolToVisConverter : IValueConverter
    {
        /// <summary>
        /// Converts a bool to a Visibility value.
        /// </summary>
        /// <param name="value">The bool value (true/false).</param>
        /// <param name="targetType">Expected type (ignored).</param>
        /// <param name="parameter">When the string "Invert", the mapping is inverted.</param>
        /// <param name="culture">Culture info (not used).</param>
        /// <returns>Visible or Collapsed.</returns>
        public object Convert(object? value, Type? targetType, object? parameter, CultureInfo? culture)
        {
            var flag = value is bool b && b;
            if (parameter is string s && string.Equals(s, "Invert", StringComparison.OrdinalIgnoreCase))
                flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Not implemented (this converter is one-way only).
        /// </summary>
        public object ConvertBack(object? value, Type? targetType, object? parameter, CultureInfo? culture)
        {
            throw new NotImplementedException();
        }
    }
}
