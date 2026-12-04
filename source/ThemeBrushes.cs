using System.Windows;
using System.Windows.Media;

namespace Playnite.VRMods
{
    /// <summary>
    /// The one way this plugin asks for a colour.
    ///
    /// Everything the plugin draws is supposed to come from Playnite's active theme: the XAML uses
    /// <c>{DynamicResource TextBrush}</c> and friends, and the handful of places that colour a value
    /// XAML cannot express (a status word, an error line) resolve the same theme keys through here.
    ///
    /// A literal <see cref="Brushes.Green"/> is not a harmless default. The dark theme writes near-white
    /// text, so a colour chosen to be "muted" against it lands as unreadable beige on a light theme's
    /// white — and only the user knows which theme is running. Theme colours also carry meaning Playnite
    /// itself uses (its ratings and status lines wear the same three keys), so tracking them keeps this
    /// plugin's vocabulary the same as the app it lives inside.
    ///
    /// The keys are Playnite's own, defined in each theme's <c>Constants.xaml</c>:
    /// <c>TextBrush</c> and <c>TextBrushDarker</c> (both chained to the theme's <c>TextColor</c>, so they
    /// follow light and dark on their own), <c>PositiveRatingBrush</c>, <c>NegativeRatingBrush</c> and
    /// <c>MixedRatingBrush</c>.
    ///
    /// Resolution happens per call rather than once at construction. Playnite can change theme while a
    /// window is open; a brush captured at construction would hold the previous theme's colour until the
    /// window is rebuilt. Worth stating precisely: a converter's binding does not re-run on a theme change
    /// by itself, so the parts bound straight to a <c>DynamicResource</c> repaint and a converted value
    /// catches up on the next refresh of its data.
    /// </summary>
    internal static class ThemeBrushes
    {
        /// <summary>
        /// The brush Playnite's active theme attaches to <paramref name="key"/>, or
        /// <paramref name="fallback"/> when the key cannot be resolved: no application (a unit test
        /// running without a theme), or a theme that does not define that key at all.
        /// </summary>
        /// <param name="key">The theme resource key, e.g. <c>"PositiveRatingBrush"</c>.</param>
        /// <param name="fallback">Brush to use when the theme has nothing to say.</param>
        public static Brush Find(string key, Brush fallback)
            => Lookup(key) as Brush ?? fallback;

        /// <summary>
        /// One lookup in Playnite's application resources, walked from the application down the way
        /// <c>DynamicResource</c> walks it. Exposed as a function so a caller choosing between several
        /// keys can take the lookup as an argument and stay testable without a WPF application.
        /// </summary>
        public static object? Lookup(string key) => Application.Current?.TryFindResource(key);
    }
}
