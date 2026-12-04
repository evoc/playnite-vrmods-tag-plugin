using System;
using System.Windows;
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
    /// The source name in the settings grid is a link, and a link colours itself from its own style
    /// instead of inheriting the row's - so selecting the row painted a blue name on a blue highlight and
    /// the name disappeared. It follows the row's selection state now. (Seen live on 2026-12-04: the one
    /// row being pointed at was the one row that could not be read.)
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
        public void ASelectedRowUsesTheTextColour()
            => Assert.That(_converter.Convert(true, null, null, null), Is.EqualTo(Brushes.White),
                "on the highlight the name takes the colour the row's other readable cells use");

        [TestCase(null)]
        [TestCase("true")]
        [TestCase(1)]
        public void AnythingThatIsNotASelectionState_KeepsTheAccent(object? value)
            => Assert.That(_converter.Convert(value, null, null, null), Is.EqualTo(Brushes.Cyan));

        [Test]
        public void AThemedBrush_WinsOverTheFallback()
        {
            // Playnite-ish values, neither of them a named WPF brush, so passing by coincidence is
            // impossible: this pins that the theme's accent and the theme's text colour are the two
            // answers, and which is which.
            var accent = new SolidColorBrush(Color.FromRgb(0x00, 0xb4, 0xe6));
            var onHighlight = new SolidColorBrush(Color.FromRgb(0xf5, 0xf5, 0xf5));
            Func<string, object?> lookup = key => key switch
            {
                SelectedRowForegroundConverter.LinkKey => accent,
                SelectedRowForegroundConverter.SelectedKey => onHighlight,
                _ => null,
            };

            Assert.That(SelectedRowForegroundConverter.BrushFor(false, lookup), Is.EqualTo(accent));
            Assert.That(SelectedRowForegroundConverter.BrushFor(true, lookup), Is.EqualTo(onHighlight));
        }

        [Test]
        public void AThemeDefiningOnlyTheAccent_StillKeepsTheSelectedNameReadable()
        {
            var accent = new SolidColorBrush(Color.FromRgb(0x00, 0xb4, 0xe6));
            Func<string, object?> lookup = key => key == SelectedRowForegroundConverter.LinkKey
                ? accent
                : (object?)null;

            Assert.That(SelectedRowForegroundConverter.BrushFor(false, lookup), Is.EqualTo(accent));
            Assert.That(SelectedRowForegroundConverter.BrushFor(true, lookup), Is.EqualTo(Brushes.White),
                "a silent theme may not leave a name matching its own highlight");
        }

        [Test]
        public void ConvertBack_Throws()
            => Assert.That(() => _converter.ConvertBack(null, null, null, null), Throws.TypeOf<NotImplementedException>());
    }
}
