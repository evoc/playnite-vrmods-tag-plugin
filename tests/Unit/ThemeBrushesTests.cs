using NUnit.Framework;
using Playnite.VRMods;
using System.Threading;
using System.Windows.Media;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// ThemeBrushes is the plugin's one door to a colour, and its whole contract is the fallback:
    /// when Playnite's theme has nothing to say (no application at all, a theme missing the key),
    /// the caller gets the fallback rather than a null it would have to guard. A unit lane has no
    /// themed application, which is exactly the case worth pinning; the themed case is the host's
    /// resource dictionary and is covered by the live check.
    /// </summary>
    [TestFixture]
    public class ThemeBrushesTests
    {
        [Test, Apartment(ApartmentState.STA)]
        public void Find_ReturnsTheFallbackWhenTheThemeHasNoSay()
        {
            var fallback = new SolidColorBrush(Color.FromRgb(12, 34, 56));

            Assert.That(ThemeBrushes.Lookup("VrModNoSuchThemeKey"), Is.Null,
                "no application resources, so there is nothing to resolve");
            Assert.That(ThemeBrushes.Find("VrModNoSuchThemeKey", fallback), Is.SameAs(fallback),
                "the caller gets its own brush, not null");
        }
    }
}
