using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The plugin cannot reference Playnite's application assembly, so every window it owns draws its
    /// own themed chrome: a WindowChrome caption, plus a title TextBlock and window buttons inside the
    /// window's own control template. Cloning that chrome carries a trap, and the update log window
    /// shipped with it sprung - the live screenshot is what found it.
    ///
    /// The title bar is a DockPanel, but DockPanel.Dock="Top" means nothing to an element whose parent
    /// is a Grid, so the bar fills the whole window instead of a strip at the top. The title is then a
    /// left-docked child of a full-height bar, which makes it a full-height column, and its
    /// VerticalAlignment="Center" paints the window title across the middle of the content it is
    /// supposed to sit above. The three dialogs that worked nest a second DockPanel inside the first;
    /// that inner level is what gives the bar a height of its own.
    ///
    /// Dropping the inner level breaks no compile, no test of any C# type, and no window open - the
    /// window appears, usable, with its title floating over the text. So the invariant is checked
    /// where it exists: the shipped XAML.
    /// </summary>
    [TestFixture]
    public class VrModWindowChromeTests
    {
        private const string TitlePlaceholderName = "PART_TextTitle";

        private static List<string> ChromeWindows()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, @"source")))
            {
                dir = dir.Parent;
            }

            Assert.That(dir, Is.Not.Null,
                "could not locate a source folder above " + AppContext.BaseDirectory);

            var found = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "source"), "*.xaml", SearchOption.AllDirectories)
                .Where(p => File.ReadAllText(p).Contains(TitlePlaceholderName))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Assert.That(found, Is.Not.Empty,
                "no themed window declares " + TitlePlaceholderName + "; the search or the name drifted");

            return found;
        }

        private static XElement Root(string path)
        {
            // These files declare a default XAML namespace, so element and attribute names are matched
            // by LocalName throughout rather than by a qualified XName.
            var root = XDocument.Load(path).Root;
            Assert.That(root, Is.Not.Null, "empty XAML: " + path);
            return root!;
        }

        private static XElement DescendantNamed(XElement root, string name)
        {
            var match = root.Descendants().SingleOrDefault(e => Named(e, name));
            Assert.That(match, Is.Not.Null, "no element named " + name + " under " + root.Name.LocalName);
            return match!;
        }

        private static XElement DescendantOfType(XElement root, string localName)
        {
            // A type lookup, not a name lookup: the pieces this checks are framework elements that the
            // templates leave unnamed.
            var matches = root.Descendants().Where(e => e.Name.LocalName == localName).ToList();
            Assert.That(matches, Has.Count.EqualTo(1),
                "expected exactly one " + localName + " under " + root.Name.LocalName + ", found " + matches.Count);
            return matches[0];
        }

        private static bool Named(XElement element, string name)
        {
            return element.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name);
        }

        private static string Attr(XElement element, string localName)
        {
            var attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName);
            return attribute?.Value ?? string.Empty;
        }

        private static int DockPanelAncestors(XElement element)
        {
            return element.Ancestors().Count(a => a.Name.LocalName == "DockPanel");
        }

        [Test]
        public void EveryThemedWindow_NestsItsTitleBarTwoDeep()
        {
            foreach (var path in ChromeWindows())
            {
                var title = DescendantNamed(Root(path), TitlePlaceholderName);

                // One DockPanel is the bar; the second is the strip the bar docks into inside the Grid.
                // With one, the bar is the Grid cell and the title lands in the middle of the window.
                Assert.That(DockPanelAncestors(title), Is.GreaterThanOrEqualTo(2),
                    Path.GetFileName(path) + ": the title needs a DockPanel inside a DockPanel - "
                    + "DockPanel.Dock is ignored by the Grid around the bar, so a single level makes the "
                    + "title bar fill the window and VerticalAlignment=\"Center\" drops the caption text "
                    + "onto the content.");
            }
        }

        [Test]
        public void EveryThemedWindow_IndentsItsContentByTheCaptionItDeclares()
        {
            foreach (var path in ChromeWindows())
            {
                var root = Root(path);

                var chrome = root.Descendants().SingleOrDefault(e => e.Name.LocalName == "WindowChrome");
                Assert.That(chrome, Is.Not.Null, Path.GetFileName(path) + ": no WindowChrome to size a caption");

                var declared = int.Parse(Attr(chrome!, "CaptionHeight"));
                var presenter = DescendantOfType(root, "ContentPresenter");
                var parts = Attr(presenter, "Margin").Split(',');
                Assert.That(parts, Has.Length.EqualTo(4),
                    Path.GetFileName(path) + ": ContentPresenter margin is not the four-value form this checks");

                var topOfContent = int.Parse(parts[1].Trim());
                Assert.That(topOfContent, Is.EqualTo(declared),
                    Path.GetFileName(path) + ": the caption is " + declared
                    + "px tall but the content starts " + topOfContent
                    + "px down, so the two either overlap or leave a gap.");
            }
        }

        [Test]
        public void EveryThemedWindow_KeepsACloseButtonInItsChrome()
        {
            foreach (var path in ChromeWindows())
            {
                var close = DescendantNamed(Root(path), "PART_ButtonClose");

                // The title bar's buttons only reach the theme if they sit inside the bar, so this is
                // the same nesting requirement as the title, seen from the button side.
                Assert.That(DockPanelAncestors(close), Is.GreaterThanOrEqualTo(2),
                    Path.GetFileName(path) + ": the close button is outside the nested title bar");
                Assert.That(Attr(close, "Style"), Does.Contain("WindowBarButton"),
                    Path.GetFileName(path) + ": a chrome button without the themed button style is not themeable");
            }
        }
    }
}
