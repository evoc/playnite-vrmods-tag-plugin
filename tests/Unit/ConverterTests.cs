using System;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Tests for the settings-UI value converters. Unit tests run without a WPF Application,
    /// so the theme lookups miss and the converters return their static fallback brushes —
    /// the prefix → color mapping is what is pinned here.
    /// </summary>
    [TestFixture]
    public class ErrorToBrushConverterTests
    {
        private readonly ErrorToBrushConverter _converter = new ErrorToBrushConverter();

        [TestCase("Error: fetch failed")]
        [TestCase("error: fetch failed")]
        [TestCase("ERROR: fetch failed")]
        public void ErrorText_ReturnsErrorRed(string text)
            => Assert.That(_converter.Convert(text, null, null, null), Is.EqualTo(Brushes.Red));

        [TestCase("No data: 0 entries")]
        [TestCase("no data: 0 entries")]
        public void NoDataText_ReturnsAttentionOrange(string text)
            => Assert.That(_converter.Convert(text, null, null, null), Is.EqualTo(Brushes.Orange));

        [TestCase("Last scan: 1/1/2024 12:00 PM")]
        [TestCase("last scan: 1/1/2024 12:00 PM")]
        public void LastScanText_ReturnsHealthyGreen(string text)
            => Assert.That(_converter.Convert(text, null, null, null), Is.EqualTo(Brushes.Green));

        [TestCase("Never scanned")]
        [TestCase("")]
        public void OtherText_ReturnsNeutralGray(string text)
            => Assert.That(_converter.Convert(text, null, null, null), Is.EqualTo(Brushes.Gray));

        [Test]
        public void NullOrNonString_ReturnsNeutralGray()
        {
            Assert.That(_converter.Convert(null, null, null, null), Is.EqualTo(Brushes.Gray));
            Assert.That(_converter.Convert(42, null, null, null), Is.EqualTo(Brushes.Gray));
        }

        [Test]
        public void ConvertBack_Throws()
        {
            Assert.Throws<NotImplementedException>(() => _converter.ConvertBack(Brushes.Red, null, null, null));
        }
    }

    [TestFixture]
    public class BoolToVisConverterTests
    {
        private readonly BoolToVisConverter _converter = new BoolToVisConverter();

        [Test]
        public void TrueMapsToVisible_FalseMapsToCollapsed()
        {
            Assert.That(_converter.Convert(true, null, null, null), Is.EqualTo(Visibility.Visible));
            Assert.That(_converter.Convert(false, null, null, null), Is.EqualTo(Visibility.Collapsed));
        }

        [Test]
        public void InvertParameter_InvertsMapping()
        {
            Assert.That(_converter.Convert(true, null, "Invert", null), Is.EqualTo(Visibility.Collapsed));
            Assert.That(_converter.Convert(false, null, "Invert", null), Is.EqualTo(Visibility.Visible));
        }

        [Test]
        public void NonBool_IsCollapsed()
        {
            Assert.That(_converter.Convert(null, null, null, null), Is.EqualTo(Visibility.Collapsed));
            Assert.That(_converter.Convert("true", null, null, null), Is.EqualTo(Visibility.Collapsed));
        }

        [Test]
        public void ConvertBack_Throws()
        {
            Assert.Throws<NotImplementedException>(() => _converter.ConvertBack(Visibility.Visible, null, null, null));
        }
    }

    /// <summary>
    /// The review dialog's Status cell takes its TEXT from the row status (block axis included), so its
    /// colour has to come from that same value. It used to come from the decision, which made a blocked
    /// pairing - a row reading "Blocked" - wear the green of a saved accept.
    ///
    /// The colours themselves are Playnite theme keys, so two things are pinned here: which key each state
    /// asks for (a state silently switching to a literal colour is invisible in a dark theme, where the
    /// fallbacks happen to look right), and that a theme's brush beats the fallback - while a theme that
    /// defines only some keys still gets its own answer per state.
    /// </summary>
    [TestFixture]
    public class VrModReviewRowStatusToBrushConverterTests
    {
        private readonly VrModReviewRowStatusToBrushConverter _converter =
            new VrModReviewRowStatusToBrushConverter();

        [Test]
        public void Accepted_WithoutATheme_FallsBackToGreen()
        {
            var brush = _converter.Convert(VrModReviewRowStatus.Accepted, null, null, null);
            Assert.That(brush, Is.EqualTo(Brushes.Green));
        }

        [Test]
        public void Rejected_WithoutATheme_FallsBackToOrangeRed()
        {
            var brush = _converter.Convert(VrModReviewRowStatus.Rejected, null, null, null);
            Assert.That(brush, Is.EqualTo(Brushes.OrangeRed));
        }

        [Test]
        public void BlockStates_WithoutATheme_AreMuted()
        {
            var blocked = _converter.Convert(VrModReviewRowStatus.Blocked, null, null, null);
            Assert.That(blocked, Is.EqualTo(Brushes.Gray),
                "a block is inert: it stops a listing being offered, and takes nothing back");

            var unblocked = _converter.Convert(VrModReviewRowStatus.Unblocked, null, null, null);
            Assert.That(unblocked, Is.EqualTo(Brushes.Gray));
        }

        [Test]
        public void Pending_WithoutATheme_IsMuted()
        {
            var brush = _converter.Convert(VrModReviewRowStatus.Pending, null, null, null);
            Assert.That(brush, Is.EqualTo(Brushes.Gray));
        }

        [Test]
        public void EachState_NamesTheThemeKeyItWants()
        {
            Assert.That(VrModReviewRowStatusToBrushConverter.ThemeColorFor(VrModReviewRowStatus.Accepted).Key,
                Is.EqualTo("PositiveRatingBrush"));
            Assert.That(VrModReviewRowStatusToBrushConverter.ThemeColorFor(VrModReviewRowStatus.Rejected).Key,
                Is.EqualTo("NegativeRatingBrush"));
            Assert.That(VrModReviewRowStatusToBrushConverter.ThemeColorFor(VrModReviewRowStatus.Blocked).Key,
                Is.EqualTo("TextBrushDarker"));
            Assert.That(VrModReviewRowStatusToBrushConverter.ThemeColorFor(VrModReviewRowStatus.Unblocked).Key,
                Is.EqualTo("TextBrushDarker"));
            Assert.That(VrModReviewRowStatusToBrushConverter.ThemeColorFor(VrModReviewRowStatus.Pending).Key,
                Is.EqualTo("TextBrushDarker"));
        }

        [Test]
        public void AThemedBrush_WinsOverTheFallback()
        {
            // Playnite's own default-theme values, so a test that passes by coincidence of equal colours
            // is impossible: none of these are a named WPF brush.
            var positive = new SolidColorBrush(Color.FromRgb(0x78, 0xff, 0xa0));
            var negative = new SolidColorBrush(Color.FromRgb(0xff, 0x6b, 0x6b));
            var muted = new SolidColorBrush(Color.FromRgb(0x9a, 0x9a, 0x9a));

            Func<string, object?> lookup = key => key switch
            {
                "PositiveRatingBrush" => positive,
                "NegativeRatingBrush" => negative,
                "TextBrushDarker" => muted,
                _ => null,
            };

            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Accepted, lookup),
                Is.EqualTo(positive));
            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Rejected, lookup),
                Is.EqualTo(negative));
            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Blocked, lookup),
                Is.EqualTo(muted));
        }

        [Test]
        public void AThemeDefiningOnlySomeKeys_StillAnswersEachStateItsOwn()
        {
            // A theme is not obliged to define the rating brushes. The states it cannot answer take this
            // dialog's own fallback; they must not borrow a neighbour's, which is how a status column
            // silently turns one colour.
            var negative = new SolidColorBrush(Color.FromRgb(0xff, 0x6b, 0x6b));
            Func<string, object?> lookup = key => key == "NegativeRatingBrush" ? negative : (object?)null;

            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Rejected, lookup),
                Is.EqualTo(negative));
            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Accepted, lookup),
                Is.EqualTo(Brushes.Green));
            Assert.That(VrModReviewRowStatusToBrushConverter.BrushFor(VrModReviewRowStatus.Pending, lookup),
                Is.EqualTo(Brushes.Gray));
        }
    }

    /// <summary>
    /// His theme, as measured 2026-12-04 from the pixels of his running Playnite rather than from a theme
    /// file: the selection highlight is #55CDFF (GlyphColor), the theme's own selected-cell ink is
    /// #000000 (TextBrushDark), its body text is #E6EFF4 (TextBrush), and the accent an unselected name
    /// wears is #43AED9 (GlyphBrush). These are pinned because every decision guarded here is arithmetic
    /// on exactly these numbers - a test built from invented colours would stay green while his real rows
    /// stayed unreadable.
    /// </summary>
    internal static class LiveTheme
    {
        internal static readonly Color Highlight = Color.FromRgb(0x55, 0xcd, 0xff);
        internal static readonly SolidColorBrush OnAccent = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
        internal static readonly SolidColorBrush OnBackground = new SolidColorBrush(Color.FromRgb(0xe6, 0xef, 0xf4));
        internal static readonly SolidColorBrush Accent = new SolidColorBrush(Color.FromRgb(0x43, 0xae, 0xd9));

        /// <summary>The muted figure colour, measured off his screen where the counters are drawn.</summary>
        internal static readonly SolidColorBrush Muted = new SolidColorBrush(Color.FromRgb(0xa3, 0xa3, 0xa3));

        /// <summary>The theme as his install answers it: every key the selection ink asks for.</summary>
        internal static object? Lookup(string key) => key switch
        {
            SelectionInk.HighlightColorKey => Highlight,
            SelectionInk.OnAccentKey => OnAccent,
            SelectionInk.OnBackgroundKey => OnBackground,
            SelectionInk.OnMutedKey => Muted,
            SelectedRowForegroundConverter.LinkKey => Accent,
            _ => null,
        };
    }

    /// <summary>
    /// The source name in the settings grid is a link, and a link colours itself from its own style
    /// instead of inheriting the row's - so selecting the row painted a blue name on a blue highlight and
    /// the name disappeared. (Seen live on 2026-12-04: the one row being pointed at was the one row that
    /// could not be read.) It follows the row's selection state now, and takes the ink the theme itself
    /// puts a selected cell in - which is not the colour the first fix reached for, and does not stay
    /// fixed to it either: see SelectionInkTests for why the choice is made by contrast.
    /// </summary>
    [TestFixture]
    public class SelectedRowForegroundConverterTests
    {
        private readonly SelectedRowForegroundConverter _converter = new SelectedRowForegroundConverter();

        [Test]
        public void AnUnselectedRowKeepsTheAccent()
            => Assert.That(_converter.Convert(false, null, null, null), Is.EqualTo(Brushes.Cyan),
                "the link looks exactly as it did before for every row he is not selecting");

        [Test]
        public void ASelectedRowInNoThemeAtAll_TakesTheDarkInk()
            => Assert.That(_converter.Convert(true, null, null, null), Is.EqualTo(Brushes.Black),
                "Playnite's own DataGridCell trigger reaches for its dark ink on selection, so the fallback does too");

        [TestCase(null)]
        [TestCase("true")]
        [TestCase(1)]
        public void AnythingThatIsNotASelectionState_KeepsTheAccent(object? value)
            => Assert.That(_converter.Convert(value, null, null, null), Is.EqualTo(Brushes.Cyan));

        [Test]
        public void ASelectedName_OnHisTheme_WearsTheInkTheThemePicksForASelectedCell()
            => Assert.That(SelectedRowForegroundConverter.BrushFor(true, LiveTheme.Lookup),
                Is.SameAs(LiveTheme.OnAccent));

        [Test]
        public void TheNameIsNotLeftWithTheColourThatStartedThis()
        {
            // The first fix sent the name to the theme's TextBrush. On his highlight that measured 1.6:1 -
            // still unreadable, because a light accent has no room in it for a pale ink. So what is pinned
            // here is the arithmetic, not a colour name: the answer must beat that by a wide margin.
            var chosen = (SolidColorBrush)SelectedRowForegroundConverter.BrushFor(true, LiveTheme.Lookup);
            var paleOnHighlight = SelectionInk.ContrastRatio(LiveTheme.OnBackground.Color, LiveTheme.Highlight);

            Assert.That(paleOnHighlight, Is.LessThan(2.0),
                "the accent is light: no pale ink clears it, which is the whole reason this exists");
            Assert.That(SelectionInk.ContrastRatio(chosen.Color, LiveTheme.Highlight),
                Is.GreaterThan(paleOnHighlight * 5),
                "the ink actually chosen has to be a different order of readable, not a nudge");
        }

        [Test]
        public void AThemeDefiningOnlyTheAccent_StillKeepsTheSelectedNameReadable()
        {
            var accent = new SolidColorBrush(Color.FromRgb(0x00, 0xb4, 0xe6));
            Func<string, object?> lookup = key => key == SelectedRowForegroundConverter.LinkKey
                ? accent
                : (object?)null;

            Assert.That(SelectedRowForegroundConverter.BrushFor(false, lookup), Is.EqualTo(accent));
            Assert.That(SelectedRowForegroundConverter.BrushFor(true, lookup), Is.EqualTo(Brushes.Black),
                "a silent theme may not leave a name matching its own highlight");
        }

        [Test]
        public void ACounter_MutesItselfNormallyAndTakesTheInkWhenSelected()
        {
            // The counters are secondary, so they rest muted. Measured on his highlight that muted colour
            // (#A3A3A3) sits at 1.39:1 - which is how Lists / Matched / Blocked were still invisible after
            // the name had been fixed. The role exists so they fall back to muted, not to the accent.
            Assert.That(SelectedRowForegroundConverter.BrushFor(false, LiveTheme.Lookup,
                    SelectedRowForegroundConverter.MutedParameter),
                Is.SameAs(LiveTheme.Muted));
            Assert.That(SelectedRowForegroundConverter.BrushFor(true, LiveTheme.Lookup,
                    SelectedRowForegroundConverter.MutedParameter),
                Is.SameAs(LiveTheme.OnAccent),
                "selected: a counter ends up at the same readable ink as everything else in the row");
            Assert.That(SelectionInk.ContrastRatio(LiveTheme.Muted.Color, LiveTheme.Highlight), Is.LessThan(2.0),
                "pinned so nobody 'simplifies' this back to one colour for both states");
        }

        [Test]
        public void ACounterInNoThemeAtAll_StillMutesAndStillReads()
        {
            Assert.That(SelectedRowForegroundConverter.BrushFor(false, _ => null,
                SelectedRowForegroundConverter.MutedParameter), Is.EqualTo(Brushes.Gray));
            Assert.That(SelectedRowForegroundConverter.BrushFor(true, _ => null,
                SelectedRowForegroundConverter.MutedParameter), Is.EqualTo(Brushes.Black));
        }

        [Test]
        public void ConvertBack_Throws()
            => Assert.That(() => _converter.ConvertBack(null, null, null, null), Throws.TypeOf<NotImplementedException>());
    }

    /// <summary>
    /// The ink for text sitting on Playnite's selection highlight. Playnite already decides this once -
    /// its DataGridCell answers IsSelected with TextBrushDark - so the interesting cases are the ones
    /// where trusting that key by its name would reproduce the original bug instead of fixing it.
    /// </summary>
    [TestFixture]
    public class SelectionInkTests
    {
        /// <summary>
        /// The single colour a returned brush paints with. Every assertion here is about the colour he
        /// sees, so the tests go through it; a brush that is not flat fails the test rather than passing
        /// on a technicality.
        /// </summary>
        private static Color Seen(Brush brush) => ((SolidColorBrush)brush).Color;
        [Test]
        public void ALightHighlight_TakesTheThemesSelectedCellInk()
        {
            var ink = SelectionInk.ForHighlight(LiveTheme.Lookup);

            Assert.That(ink, Is.SameAs(LiveTheme.OnAccent));
            Assert.That(SelectionInk.ContrastRatio(Seen(ink), LiveTheme.Highlight), Is.GreaterThan(10.0),
                "the pair the theme ships for a selected cell is the pair that reads on it");
        }

        [Test]
        public void AThemeWhoseHighlightIsDark_TakesItsNormalTextInkInstead()
        {
            // The same bug, inverted, prevented: TextBrushDark only means "the ink for a filled cell" for
            // as long as the fill is a light colour. On a navy accent, asking for it by name paints navy
            // on navy - so the key is read for its value and the highlight decides.
            var navy = Color.FromRgb(0x12, 0x28, 0x3a);
            Func<string, object?> lookup = key => key switch
            {
                SelectionInk.HighlightColorKey => navy,
                SelectionInk.OnAccentKey => LiveTheme.OnAccent,
                SelectionInk.OnBackgroundKey => LiveTheme.OnBackground,
                _ => null,
            };

            var ink = SelectionInk.ForHighlight(lookup);

            Assert.That(ink, Is.SameAs(LiveTheme.OnBackground));
            Assert.That(SelectionInk.ContrastRatio(Seen(ink), navy), Is.GreaterThan(10.0));
        }

        [Test]
        public void AThemeSpellingItsHighlightAsABrush_IsStillAnswered()
        {
            Func<string, object?> lookup = key => key switch
            {
                SelectionInk.HighlightBrushKey => new SolidColorBrush(LiveTheme.Highlight),
                SelectionInk.OnAccentKey => LiveTheme.OnAccent,
                SelectionInk.OnBackgroundKey => LiveTheme.OnBackground,
                _ => null,
            };

            Assert.That(SelectionInk.ForHighlight(lookup), Is.SameAs(LiveTheme.OnAccent));
        }

        [Test]
        public void NoThemeAtAll_AnswerWithThePlainsDarkInk()
            => Assert.That(SelectionInk.ForHighlight(_ => null), Is.EqualTo(Brushes.Black));

        [Test]
        public void ABrushWithoutOneColour_IsLeftAsTheThemePutIt()
        {
            // Contrast is arithmetic on a colour, and a gradient has no single one. Nothing can be judged,
            // so the theme's own selection ink has to stand - and must not throw on the way.
            Func<string, object?> lookup = key => key switch
            {
                SelectionInk.HighlightColorKey => LiveTheme.Highlight,
                SelectionInk.OnAccentKey => new LinearGradientBrush(Color.FromRgb(0, 0, 0), Color.FromRgb(0xff, 0xff, 0xff), 0),
                _ => null,
            };

            Assert.That(SelectionInk.ForHighlight(lookup), Is.TypeOf<LinearGradientBrush>());
        }

        [Test]
        public void TheContrastArithmetic_IsWcagsOwn()
        {
            Assert.That(SelectionInk.ContrastRatio(Colors.White, Colors.Black), Is.EqualTo(21.0).Within(0.01));
            Assert.That(SelectionInk.ContrastRatio(LiveTheme.Highlight, LiveTheme.Highlight), Is.EqualTo(1.0).Within(0.001));

            // The two measurements the whole change rests on, pinned so no refactor moves them quietly:
            // #E6EFF4 (the theme's own text colour) on his highlight, and black on his highlight.
            Assert.That(SelectionInk.ContrastRatio(LiveTheme.OnBackground.Color, LiveTheme.Highlight),
                Is.EqualTo(1.56).Within(0.02));
            Assert.That(SelectionInk.ContrastRatio(Colors.Black, LiveTheme.Highlight),
                Is.EqualTo(11.56).Within(0.02));
        }
    }

    /// <summary>
    /// The status word in the Last scan column - the cell invisible twice over. Its column carries its
    /// own CellStyle, and an explicit Style replaces the theme's implicit one rather than adding to it, so
    /// the theme's selected-cell trigger never reaches this cell; and its colour is set by hand, to say
    /// error / no-data / healthy. Measured on his highlight, the no-data yellow sat at 1.1:1 - less than
    /// the bug that started all this. The dot beside the word keeps its colour, and needs no ink to be
    /// seen, so the row still says which state it is in.
    /// </summary>
    [TestFixture]
    public class ErrorToBrushConverterSelectionTests
    {
        private readonly ErrorToBrushConverter _converter = new ErrorToBrushConverter();

        [Test]
        public void AnUnselectedRowKeepsItsStatusColour()
            => Assert.That(((IMultiValueConverter)_converter).Convert(new object[] { "No data: 0 entries", false }, null, null, null),
                Is.EqualTo(Brushes.Orange));

        [Test]
        public void ASelectedRowSendsTheWordToTheInkThatReads()
            => Assert.That(((IMultiValueConverter)_converter).Convert(new object[] { "No data: 0 entries", true }, null, null, null),
                Is.EqualTo(Brushes.Black));

        [Test]
        public void ARowStillBeingBuilt_IsNotTreatedAsAFault()
        {
            // MultiBinding hands over UnsetValue while a row is constructed. Reading that as a status
            // word, or throwing, would put a line in Playnite's log for every row it draws.
            var brush = ((IMultiValueConverter)_converter).Convert(
                new object[] { DependencyProperty.UnsetValue, DependencyProperty.UnsetValue }, null, null, null);

            Assert.That(brush, Is.EqualTo(Brushes.Gray));
        }

        [Test]
        public void TheDot_BindsTheSingleValueForm_AndKeepsTheStatusColour()
            => Assert.That(_converter.Convert("Error: fetch failed", null, null, null), Is.EqualTo(Brushes.Red),
                "the dot is the small end of the same converter and must stay the status colour");

        [Test]
        public void StatusColours_ComeFromTheThemeWhenTheThemeHasThem()
        {
            var attention = new SolidColorBrush(Color.FromRgb(0xff, 0xd5, 0x4f));
            Func<string, object?> lookup = key => key == "MixedRatingBrush" ? attention : (object?)null;

            Assert.That(ErrorToBrushConverter.BrushFor("No data: 0 entries", false, lookup), Is.EqualTo(attention));
            Assert.That(ErrorToBrushConverter.BrushFor("No data: 0 entries", true, lookup),
                Is.EqualTo(SelectionInk.ForHighlight(lookup)),
                "selected: the ink that reads replaces the status colour, whatever the status was");
        }
    }
}
