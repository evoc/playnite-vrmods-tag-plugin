using System;
using System.IO;
using NUnit.Framework;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// Playnite's FullscreenApp starts plugins the way its desktop app does - it raises the application
    /// and library events and fills its menus from the menu providers - but it renders none of what this
    /// plugin produces. Tags do not appear in the fullscreen UI at all. So a session started there spent
    /// its startup scanning, scheduled a timer, offered "Scan..." and would open a mouse-built review
    /// dialog on a controller-driven screen, all to produce nothing the user could read.
    ///
    /// Playnite offers no manifest-level way to say "desktop only". <c>PluginProperties</c> has exactly one
    /// field, <c>HasSettings</c>; themes are split into <c>ThemeDesktop</c> and <c>ThemeFullscreen</c> and
    /// filtered by mode, plugins get no such type, and the extension loader does no mode filtering. The
    /// refusal has to live in the plugin, at every entry point fullscreen reaches - which is what this
    /// pins, because forgetting one is silent: no compile error, no warning, no test failure, just a menu
    /// item that starts work in an app that cannot show its result.
    ///
    /// The four guarded entry points are counted from Playnite's own source, not guessed:
    /// OnApplicationStarted and OnLibraryUpdated are raised in the shared core (so both apps raise them),
    /// and GetMainMenuItems and GetGameMenuItems are both called by Playnite.FullscreenApp.
    /// </summary>
    [TestFixture]
    public class VrModFullscreenGuardTests
    {
        private const string Predicate = "IsFullscreenMode";

        /// <summary>Entry points fullscreen can reach, each of which must decline.</summary>
        private static readonly string[] GuardedSignatures =
        {
            "OnApplicationStarted(OnApplicationStartedEventArgs args)",
            "OnLibraryUpdated(OnLibraryUpdatedEventArgs args)",
            "GetMainMenuItems(GetMainMenuItemsArgs args)",
            "GetGameMenuItems(GetGameMenuItemsArgs args)",
        };

        /// <summary>
        /// Entry points that must NOT carry a guard, because Playnite can only reach them from the desktop
        /// app: GetSettingsView is opened from DesktopAppViewModel, and GetMetadataProvider is called by
        /// MetadataDownloader, whose only callers are DesktopAppViewModel and DesktopApplication. A guard
        /// here would be dead code that reads as if the call were reachable - and if that ever changes
        /// upstream, this test is the thing that makes someone go and check rather than assume.
        /// </summary>
        private static readonly string[] DesktopOnlySignatures =
        {
            "GetSettingsView(bool firstRunView)",
            "GetMetadataProvider(MetadataRequestOptions options)",
        };

        private static string PluginSource()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "source", "VrModTagPlugin.cs")))
            {
                dir = dir.Parent;
            }

            Assert.That(dir, Is.Not.Null,
                "could not locate source/VrModTagPlugin.cs above " + AppContext.BaseDirectory);

            return File.ReadAllText(Path.Combine(dir!.FullName, "source", "VrModTagPlugin.cs"));
        }

        /// <summary>
        /// The body of the method whose signature contains <paramref name="signature"/>, taken by matching
        /// braces from its opening one. Fails loudly if the signature is gone, so a rename cannot turn this
        /// fixture into a test that quietly checks nothing.
        /// </summary>
        private static string MethodBody(string code, string signature)
        {
            var at = code.IndexOf(signature, StringComparison.Ordinal);
            Assert.That(at, Is.GreaterThan(0),
                "could not find " + signature + " in VrModTagPlugin.cs - it was renamed or removed, and "
                + "this fixture has stopped checking what it claims to");

            var open = code.IndexOf('{', at);
            Assert.That(open, Is.GreaterThan(at), "no body found after " + signature);

            var depth = 0;
            for (var i = open; i < code.Length; i++)
            {
                if (code[i] == '{')
                {
                    depth++;
                }
                else if (code[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                        return code.Substring(open + 1, i - open - 1);
                }
            }

            Assert.Fail("unbalanced braces in the body of " + signature);
            return string.Empty;
        }

        [Test]
        public void ThePluginAsksPlayniteWhichModeItIsRunningIn()
        {
            var code = PluginSource();

            Assert.That(code, Does.Match(@"bool\s+" + Predicate + @"[\s\S]{0,120}?ApplicationInfo\.Mode\s*==\s*ApplicationMode\.Fullscreen"),
                "there should be one predicate reading Playnite's own mode, so every entry point asks the "
                + "same question the same way instead of each inventing its own");
        }

        [Test]
        public void EveryEntry_PointFullscreenCanReach_Declines()
        {
            var code = PluginSource();

            foreach (var signature in GuardedSignatures)
            {
                var body = MethodBody(code, signature);

                // Leading comments are allowed; the guard has to come before the work. A guard buried
                // after the scan has already started is the same bug with better intentions.
                Assert.That(body, Does.Match(@"^(\s|//.*)*if\s*\(\s*" + Predicate + @"\s*\)"),
                    signature + " is reachable from Playnite's FullscreenApp but does not decline at the "
                    + "top of its body, so fullscreen starts work whose result it cannot show");
            }
        }

        [Test]
        public void TheMainMenuOffersNothingInFullscreen()
        {
            // Checked separately from the guard's position: this method yields, so a guard that sits after
            // the first yield return would still hand fullscreen a "Scan..." item before declining.
            var body = MethodBody(PluginSource(), "GetMainMenuItems(GetMainMenuItemsArgs args)");

            // Located with the same strict pattern the guard test uses, on purpose: an earlier version
            // searched for the bare predicate name, and stayed green against a neutralised guard
            // (`if (IsFullscreenMode && ...)`) that this fixture is supposed to catch.
            var guardMatch = System.Text.RegularExpressions.Regex.Match(
                body, @"if\s*\(\s*" + Predicate + @"\s*\)");
            Assert.That(guardMatch.Success, Is.True,
                "the main menu must decline fullscreen outright");

            var guard = guardMatch.Index;
            var firstYield = body.IndexOf("yield return", StringComparison.Ordinal);
            Assert.That(firstYield, Is.GreaterThanOrEqualTo(0), "the main menu should still yield its items in the desktop app");
            Assert.That(guard, Is.LessThan(firstYield),
                "the fullscreen check must precede the first yielded item, or fullscreen still gets a "
                + "menu entry that starts work it cannot display");
        }

        [Test]
        public void DesktopOnlyEntry_PointsStayUnguarded()
        {
            var code = PluginSource();

            foreach (var signature in DesktopOnlySignatures)
            {
                var body = MethodBody(code, signature);

                Assert.That(body, Does.Not.Contain(Predicate),
                    signature + " cannot be reached from FullscreenApp (its only callers are "
                    + "DesktopAppViewModel / MetadataDownloader). If it really has become reachable, do not "
                    + "just add the guard here - re-check Playnite's call sites and the list in "
                    + nameof(VrModFullscreenGuardTests) + " first.");
            }
        }
    }
}
