using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Playnite.VRMods
{
    /// <summary>
    /// Renders changelog lines the way GitHub renders a release page: section headings as bold,
    /// slightly larger text; bullets as marker, gap and text on one left edge; everything else as
    /// wrapping paragraphs. The lines arrive already classified by the checker
    /// (<see cref="VrModUpdateChecker"/>), so this renderer never parses markdown — it reacts to the
    /// shapes the filter recorded plus inline <c>**bold**</c> pairs, and emits text runs. A release
    /// body full of markup-looking characters therefore produces plain text, never formatting an
    /// attacker chose, and never a hyperlink: a URL in a note is text the user can copy, while the
    /// dialog's own "Open releases page" button is the one link the window offers.
    /// </summary>
    internal static class VrModChangelogRenderer
    {
        /// <summary>
        /// A release's version header and a section heading. Absolute sizes rather than a multiple of
        /// the theme's font size: the theme's <c>FontSize</c> is the body size, and a heading has to
        /// stand out from it by a fixed step on every theme, whatever that step is.
        /// </summary>
        private const double VersionHeadingFontSize = 14.0;
        private const double SectionHeadingFontSize = 13.0;

        /// <summary>
        /// The gap between bullets, on top of the line's own leading, as the bullet paragraph's
        /// bottom padding. The review dial: 1 read as cramped, the old 3-on-top-of-a-default-margin
        /// read as a blank line; 4 gives each item room to breathe without spending a line on it.
        /// </summary>
        private const double BulletGap = 4.0;

        /// <summary>
        /// The marker-to-text gap: non-breaking spaces — a constant width per font size, unlike
        /// ordinary spaces (which a line break could collapse) and unlike a hanging indent (which
        /// put the glyph and the wrapped lines on edges that disagreed, the uneven start a review
        /// caught). The first character's left side bearing still adds its pixel or two on top, as
        /// it does in every proportional font: that much is the font, not the layout.
        /// </summary>
        private const string MarkerGap = "\u00A0\u00A0\u00A0";

        /// <summary>
        /// Fills <paramref name="viewer"/> with <paramref name="lines"/>, one block per line, replacing
        /// whatever it showed. Called on the UI thread when a check's answer arrives.
        /// </summary>
        /// <param name="viewer">The dialog's read-only document viewer.</param>
        /// <param name="lines">The changelog lines to show; null or empty clears the viewer.</param>
        /// <exception cref="ArgumentNullException"><paramref name="viewer"/> is null.</exception>
        public static void Render(FlowDocumentScrollViewer viewer, IReadOnlyList<VrModChangelogLine>? lines)
        {
            if (viewer == null)
                throw new ArgumentNullException(nameof(viewer));

            var document = new FlowDocument
            {
                // The viewer carries the theme's foreground, font family and size (set in the dialog's
                // markup); the document itself stays background-less so the theme shows through.
                Background = null,
                PagePadding = new Thickness(0),
            };

            if (lines != null)
            {
                foreach (var line in lines)
                    document.Blocks.Add(BuildBlock(line));
            }

            viewer.Document = document;
        }

        private static Paragraph BuildBlock(VrModChangelogLine line)
        {
            switch (line.Kind)
            {
                case VrModChangelogLineKind.Heading:
                    return BuildHeading(line);
                case VrModChangelogLineKind.Bullet:
                    return BuildBullet(line);
                default:
                    return BuildParagraph(line);
            }
        }

        /// <summary>
        /// A heading: bold, and a step larger than the body — the version header (level 1) a step
        /// larger than a section heading (level 2 and deeper), the way the releases page reads.
        ///
        /// The breathing room is <see cref="Paragraph.Padding"/>, not <see cref="Paragraph.Margin"/>:
        /// the background is transparent, so the padding is spacing and nothing else.
        /// </summary>
        private static Paragraph BuildHeading(VrModChangelogLine line)
        {
            var paragraph = BuildTextBlock(line, bold: true);
            paragraph.FontSize = line.Level <= 1 ? VersionHeadingFontSize : SectionHeadingFontSize;
            paragraph.Padding = new Thickness(0, line.Level <= 1 ? 4 : 10, 0, 3);
            return paragraph;
        }

        /// <summary>
        /// A bullet: the marker, the gap, and the text as runs of one paragraph at the paragraph's
        /// left edge, wrapped lines continuing on that same edge. The margin is explicit zero: a
        /// FlowDocument paragraph's default margin is not zero (measured: it added roughly 20 px of
        /// trailing space per block — the "too much space between bullet points" a review caught),
        /// so nothing here may rely on a default.
        /// </summary>
        private static Paragraph BuildBullet(VrModChangelogLine line)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                Padding = new Thickness(0, 0, 0, BulletGap),
            };

            paragraph.Inlines.Add(new Run("•") { FontWeight = FontWeights.Normal });
            paragraph.Inlines.Add(new Run(MarkerGap) { FontWeight = FontWeights.Normal });
            AppendInlineRuns(paragraph.Inlines, line.Text, bold: false);
            return paragraph;
        }

        private static Paragraph BuildParagraph(VrModChangelogLine line)
        {
            var paragraph = BuildTextBlock(line, bold: false);
            paragraph.Margin = new Thickness(0, 0, 0, 4);
            return paragraph;
        }

        /// <summary>
        /// A paragraph carrying one line's text as runs. Inline <c>**bold**</c> pairs become bold
        /// runs; a body with an unmatched <c>**</c> keeps every character literal, because a note may
        /// say "the ** syntax" and mean exactly that.
        /// </summary>
        private static Paragraph BuildTextBlock(VrModChangelogLine line, bool bold)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            AppendInlineRuns(paragraph.Inlines, line.Text, bold);
            return paragraph;
        }

        /// <summary>The emphasis marker inline bold is written with, as a static array: CA1861 counts
        /// a constant array argument on a repeated call as an allocation this field removes.</summary>
        private static readonly string[] BoldMarker = { "**" };

        private static void AppendInlineRuns(InlineCollection inlines, string text, bool bold)
        {
            var segments = text.Split(BoldMarker, StringSplitOptions.None);

            // Bold applies to the segments between a pair of markers. An odd marker count means one
            // marker has no partner — the body is talking about the syntax, not using it — so the
            // whole line stays literal rather than half-bold.
            var balanced = (segments.Length - 1) % 2 == 0;

            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Length == 0)
                    continue;

                inlines.Add(new Run(segments[i])
                {
                    FontWeight = bold || (balanced && i % 2 == 1) ? FontWeights.Bold : FontWeights.Normal,
                });
            }
        }
    }
}