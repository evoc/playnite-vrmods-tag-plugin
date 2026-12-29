using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The changelog renderer: the shapes the update filter records — heading, bullet, paragraph — and
    /// what each becomes on screen. The window is never constructed here (the update-dialog suite's
    /// rule); the renderer builds into a plain <see cref="FlowDocumentScrollViewer"/>, which is all the
    /// markup it needs. The security posture is asserted too: a body that looks like markup produces
    /// text, never formatting or links the author did not write.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public class VrModChangelogRendererTests
    {
        /// <summary>A viewer with no document yet — the state the dialog's box is in before a check answers.</summary>
        private static FlowDocumentScrollViewer NewViewer() => new FlowDocumentScrollViewer();

        private static FlowDocument Rendered(params VrModChangelogLine[] lines)
        {
            var viewer = NewViewer();
            VrModChangelogRenderer.Render(viewer, lines);
            return viewer.Document;
        }

        /// <summary>The document's paragraphs as a list — BlockCollection is enumerable, not indexable.</summary>
        private static List<Paragraph> Paragraphs(FlowDocument document) =>
            document.Blocks.Cast<Block>().Cast<Paragraph>().ToList();

        /// <summary>A paragraph's runs as a list, for assertions about text and weight in order.</summary>
        private static List<Run> Runs(Paragraph paragraph) => paragraph.Inlines.Cast<Inline>().OfType<Run>().ToList();

        [Test]
        public void Render_HeadingsBecomeBoldParagraphs_SizedByTheirDepth()
        {
            // A release's version header (level 1) stands a step above a section heading (level 2+),
            // and both stand above the body — bold, and in fixed sizes so every theme reads them.
            var document = Rendered(
                new VrModChangelogLine(VrModChangelogLineKind.Heading, 1, "1.9.0 — 2026-12-29"),
                new VrModChangelogLine(VrModChangelogLineKind.Heading, 3, "New features"));

            var paragraphs = Paragraphs(document);
            var version = paragraphs[0];
            var section = paragraphs[1];

            Assert.Multiple(() =>
            {
                Assert.That(Runs(version).All(r => r.FontWeight == FontWeights.Bold), Is.True);
                Assert.That(version.FontSize, Is.EqualTo(14.0));
                Assert.That(section.FontSize, Is.EqualTo(13.0), "a section heading is a step below the version header");
                Assert.That(Runs(version).Single().Text, Is.EqualTo("1.9.0 — 2026-12-29"));
            });
        }

        [Test]
        public void Render_BulletsCarryMarker_FixedGapAndText_OnOneLeftEdge()
        {
            // The marker-to-text gap is non-breaking spaces: a constant width per font size, unlike
            // ordinary spaces (a line break could collapse them) and unlike a hanging indent (which
            // put the glyph and the wrapped lines on edges that disagreed — the uneven start a
            // review caught). And the margin is explicit zero: a FlowDocument paragraph's default
            // margin is not zero, and it added roughly 20 px of trailing space per block — the
            // "too much space between bullets".
            var document = Rendered(
                new VrModChangelogLine(VrModChangelogLineKind.Bullet, 0, "added the scan timer"),
                new VrModChangelogLine(VrModChangelogLineKind.Bullet, 0, "fixed the tagger"));

            var bullets = Paragraphs(document);
            Assert.Multiple(() =>
            {
                Assert.That(bullets.Count, Is.EqualTo(2), "one paragraph per bullet, on the document's block list");
                var first = bullets[0];
                var runs = Runs(first);
                Assert.That(runs.Count, Is.EqualTo(3), "marker, gap and text — three runs, in that order");
                Assert.That(runs[0].Text, Is.EqualTo("•"), "the marker alone");
                Assert.That(runs[1].Text, Is.EqualTo("\u00A0\u00A0\u00A0"), "the gap is non-breaking spaces: it cannot collapse");
                Assert.That(runs[2].Text, Is.EqualTo("added the scan timer"));
                Assert.That(first.Margin, Is.EqualTo(new Thickness(0)), "the default paragraph margin is not zero; nothing relies on it");
                Assert.That(first.Padding.Bottom, Is.EqualTo(4.0), "the gap between bullets: room to breathe, not a wasted line");
                Assert.That(first.TextIndent, Is.EqualTo(0), "no first-line indent to disagree with the wrapped lines");
            });
        }

        [Test]
        public void Render_AHeadingBetweenBullets_KeepsTheOrderOfBlocks()
        {
            var document = Rendered(
                new VrModChangelogLine(VrModChangelogLineKind.Bullet, 0, "one"),
                new VrModChangelogLine(VrModChangelogLineKind.Heading, 2, "Fixes"),
                new VrModChangelogLine(VrModChangelogLineKind.Bullet, 0, "two"));

            var texts = Paragraphs(document)
                .Select(p => string.Concat(p.Inlines.Cast<Inline>().OfType<Run>().Select(r => r.Text)))
                .ToList();

            Assert.Multiple(() =>
            {
                Assert.That(texts.Count, Is.EqualTo(3), "one block per line, in order");
                Assert.That(texts[1], Does.Contain("Fixes"), "the heading sits between the two lists, in order");
            });
        }

        [Test]
        public void Render_ParagraphsCarryTheirTextWithoutAGlyph()
        {
            var document = Rendered(new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, "We rebuilt the matching engine."));
            var paragraph = Paragraphs(document).Single();

            Assert.Multiple(() =>
            {
                Assert.That(Runs(paragraph).Single().Text, Is.EqualTo("We rebuilt the matching engine."));
            });
        }

        [Test]
        public void Render_InlineBoldPairsBecomeBoldRuns_AndAnUnmatchedMarkerStaysLiteral()
        {
            // "**bold**" is how a hand-written note emphasises; a note that says "the ** syntax" means
            // the characters, so an odd count leaves the last segment as it is.
            var document = Rendered(
                new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, "the **bold** part"),
                new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, "the ** syntax"));

            var paragraphs = Paragraphs(document);
            var paired = Runs(paragraphs[0]);
            var unmatched = Runs(paragraphs[1]);

            Assert.Multiple(() =>
            {
                Assert.That(paired.Select(r => r.Text), Is.EqualTo(new[] { "the ", "bold", " part" }));
                Assert.That(paired.Select(r => r.FontWeight),
                    Is.EqualTo(new[] { FontWeights.Normal, FontWeights.Bold, FontWeights.Normal }));
                Assert.That(unmatched.Select(r => r.Text), Is.EqualTo(new[] { "the ", " syntax" }));
                Assert.That(unmatched.All(r => r.FontWeight == FontWeights.Normal), Is.True);
            });
        }

        [Test]
        public void Render_NeverProducesALink_FromATextThatLooksLikeOne()
        {
            // The dialog's own "Open releases page" button is the one link the window offers; a URL
            // inside a note is text the user can copy, never a clickable the release body chose.
            var document = Rendered(new VrModChangelogLine(
                VrModChangelogLineKind.Paragraph, 0, "see https://evil.example.com/take-over"));

            var paragraph = Paragraphs(document).Single();

            Assert.Multiple(() =>
            {
                Assert.That(paragraph.Inlines.Cast<Inline>().OfType<Hyperlink>(), Is.Empty);
                Assert.That(Runs(paragraph).Single().Text, Does.Contain("https://evil.example.com/take-over"));
            });
        }

        [Test]
        public void Render_ReplacesWhatTheViewerShowed_AndToleratesNoLines()
        {
            var viewer = NewViewer();
            VrModChangelogRenderer.Render(viewer, new[]
            {
                new VrModChangelogLine(VrModChangelogLineKind.Heading, 1, "1.9.0"),
            });
            Assert.That(viewer.Document.Blocks.Count, Is.EqualTo(1));

            VrModChangelogRenderer.Render(viewer, Array.Empty<VrModChangelogLine>());
            Assert.That(viewer.Document.Blocks.Count, Is.EqualTo(0), "an empty answer clears the box, not the previous release's");

            VrModChangelogRenderer.Render(viewer, null!);
            Assert.That(viewer.Document.Blocks.Count, Is.EqualTo(0));
        }

        [Test]
        public void Render_RefusesToFillNothing()
        {
            Assert.That(() => VrModChangelogRenderer.Render(null!, Array.Empty<VrModChangelogLine>()),
                Throws.TypeOf<ArgumentNullException>());
        }
    }
}