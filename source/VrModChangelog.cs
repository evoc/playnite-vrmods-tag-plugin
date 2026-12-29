using System;

namespace Playnite.VRMods
{
    /// <summary>
    /// How one line of a release's notes is meant to be shown. The release body arrives as markdown,
    /// but the plugin never evaluates it as markup — the checker recognises only the shapes GitHub
    /// writes (a <c>#</c> heading, a <c>-</c> bullet, prose) and records each line as one of these.
    /// Everything else about the text stays text: a body full of markup-looking characters produces
    /// plain lines, never formatting an attacker chose.
    /// </summary>
    internal enum VrModChangelogLineKind
    {
        /// <summary>A section heading (<c>#</c>…<c>######</c>); <see cref="VrModChangelogLine.Level"/> says how deep.</summary>
        Heading,

        /// <summary>A list item (<c>- </c>, <c>* </c>, <c>+ </c> or <c>1. </c>), marker removed.</summary>
        Bullet,

        /// <summary>Any other non-empty line — a sentence, in GitHub's terms a paragraph.</summary>
        Paragraph,
    }

    /// <summary>
    /// One line of a changelog, with the shape it was written in. Produced by the release filter
    /// (<see cref="VrModUpdateChecker"/>) and consumed by the dialog's renderer
    /// (<see cref="VrModChangelogRenderer"/>); the two never disagree because this class is the only
    /// form the changelog exists in between.
    /// </summary>
    internal sealed class VrModChangelogLine
    {
        /// <summary>How the line is shown: heading, bullet or plain paragraph.</summary>
        public VrModChangelogLineKind Kind { get; }

        /// <summary>
        /// The heading's depth — the number of <c>#</c> characters GitHub's markdown gave it — or 0 for
        /// a bullet or paragraph. A release's own version header is level 1, a section like
        /// "New features" is whatever depth the body filed it at.
        /// </summary>
        public int Level { get; }

        /// <summary>
        /// The text to show, with every marker this class cares about already removed (the <c>#</c>s of
        /// a heading, the <c>-</c> of a bullet) and nothing else touched. Never null, never empty: the
        /// filter drops empty lines before a line is built.
        /// </summary>
        public string Text { get; }

        /// <summary>Creates one changelog line.</summary>
        /// <param name="kind">How the line is shown.</param>
        /// <param name="level">The heading depth; 0 unless <paramref name="kind"/> is <see cref="VrModChangelogLineKind.Heading"/>.</param>
        /// <param name="text">The text to show, markers removed.</param>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="text"/> is empty, or a non-heading carries a level.</exception>
        public VrModChangelogLine(VrModChangelogLineKind kind, int level, string text)
        {
            if (text == null)
                throw new ArgumentNullException(nameof(text));
            if (text.Length == 0)
                throw new ArgumentException("A changelog line always has text to show.", nameof(text));
            if (kind != VrModChangelogLineKind.Heading && level != 0)
                throw new ArgumentException("Only a heading has a level.", nameof(level));

            Kind = kind;
            Level = level;
            Text = text;
        }

        /// <summary>The line's text on its own — what the flat projection and the length caps count.</summary>
        /// <returns><see cref="Text"/>, unchanged.</returns>
        public string ToPlainText() => Text;

        /// <summary>The same line as the flat text a log or a length check needs: the text alone.</summary>
        /// <returns>The line's text.</returns>
        public override string ToString() => Text;
    }
}