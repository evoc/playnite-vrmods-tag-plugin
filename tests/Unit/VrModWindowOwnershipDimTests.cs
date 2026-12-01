using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// Playnite dims a window that owns a child window (its <c>HasChildWindow</c> drives Opacity 0.4)
    /// and re-evaluates that property only for its own <c>WindowBase</c> windows. Every window this
    /// plugin owns is a plain WPF <c>Window</c>, so each one has to raise the re-evaluation itself -
    /// on <c>ContentRendered</c> to dim the owner while it is open, and on <c>Closed</c> to lift the
    /// dim again.
    ///
    /// Forget the close half and you get exactly what was reported from the live app: the Add-ons
    /// window behind the plugin's window went grey and stayed grey after the plugin's window was gone.
    /// It was not blocked - it answered the mouse the whole time - it only looked dead, which in an
    /// installer's UI is the same thing to a user.
    ///
    /// This is asserted over the shipped source because nothing in C# can see the omission: an event
    /// nobody subscribed to is not a compile error, not a warning, and not a crash. It passed 1905
    /// tests on its way out.
    /// </summary>
    [TestFixture]
    public class VrModWindowOwnershipDimTests
    {
        private const string NotifyCall = "NotifyPlayniteChildOwnershipChanged";

        /// <summary>
        /// Every plugin window: a .xaml whose root element is Window, paired with its code-behind.
        /// Discovered rather than listed, so a window added tomorrow is checked without anyone
        /// remembering to add it here - which is the whole point.
        /// </summary>
        private static List<string[]> PluginWindows()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, @"source")))
            {
                dir = dir.Parent;
            }

            Assert.That(dir, Is.Not.Null,
                "could not locate a source folder above " + AppContext.BaseDirectory);

            var found = new List<string[]>();
            foreach (var xaml in Directory.EnumerateFiles(Path.Combine(dir!.FullName, "source"), "*.xaml", SearchOption.AllDirectories))
            {
                var head = string.Join(" ", File.ReadLines(xaml).Take(6));
                if (!head.Contains("<Window ") && !head.Contains("<Window>"))
                    continue;

                var codeBehind = Path.Combine(
                    Path.GetDirectoryName(xaml)!,
                    Path.GetFileName(xaml) + ".cs");

                Assert.That(File.Exists(codeBehind), Is.True,
                    Path.GetFileName(xaml) + " declares a Window but has no code-behind at " + codeBehind);

                found.Add(new[] { Path.GetFileName(xaml), File.ReadAllText(codeBehind) });
            }

            Assert.That(found.Count, Is.GreaterThanOrEqualTo(4),
                "only " + found.Count + " plugin windows were discovered; the search drifted and this "
                + "test is now checking nothing");

            return found;
        }

        [Test]
        public void EveryPluginWindow_LiftsTheOwnerDimWhenItCloses()
        {
            foreach (var window in PluginWindows())
            {
                var name = window[0];
                var code = window[1];

                // Generous distances on purpose: this checks that a handler raises the notification,
                // not how many blank lines the handler keeps.
                Assert.That(code, Does.Match(@"ContentRendered\s*\+=\s*[\s\S]{0,300}?" + NotifyCall),
                    name + ": nothing re-dims the owner while it is open, so Playnite does not know to "
                    + "shade the window the user is looking away from");

                Assert.That(code, Does.Match(@"Closed\s*\+=\s*[\s\S]{0,800}?" + NotifyCall),
                    name + ": hooks Closed but never raises " + NotifyCall + ", so a dim set while it "
                    + "was open sticks after it shuts - the window behind stays grey and looks dead "
                    + "while still taking input. This is the bug the live run caught.");
            }
        }

        [Test]
        public void TheNotificationIsRaisedForWindowsPlayniteWouldDim_AndIsSilentlyHarmlessOtherwise()
        {
            // Both halves of the contract matter. The helper must skip windows Playnite does not own
            // (it checks the owner's type first), and it must never throw: it runs from a Closed
            // handler, where an exception would surface during shutdown of the window.
            var helper = File.ReadAllText(Path.Combine(FindSourceRoot(), "VrModReviewDialog.xaml.cs"));

            Assert.That(helper, Does.Match(@"IsPlayniteWindowBase\(ownerType\)"),
                "the helper should skip owners Playnite would never dim, instead of poking at them");
            Assert.That(helper, Does.Match(@"if\s*\(\s*owner\s*==\s*null\s*\)\s*\r?\n\s*return"),
                "a null owner (the screen-centered fallback) has to be a no-op, not a throw");
        }

        private static string FindSourceRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, @"source")))
            {
                dir = dir.Parent;
            }

            Assert.That(dir, Is.Not.Null, "could not locate a source folder above " + AppContext.BaseDirectory);
            return Path.Combine(dir!.FullName, "source");
        }
    }
}
