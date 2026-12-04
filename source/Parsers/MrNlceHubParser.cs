using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Playnite.VRMods
{
    /// <summary>
    /// Parser for the Mr. Nlce "PCVR Mods Installer Hub" (https://github.com/Mr-Nlce/PCVR-Mods-Installer-Hub).
    ///
    /// The repo's root <c>README.md</c> contains a hand-maintained "Supported games" list:
    /// a single collapsible (&lt;details&gt;) block with one Markdown bullet per supported title.
    /// That list is the complete, single-request catalog, so this source is CATALOG-LEVEL
    /// coverage: one entry per listed title, each carrying the single category "PCVR Mods Hub"
    /// (the "VRMod PCVR Mods Hub" tag).
    ///
    /// The bullet text is the title plus optional annotations such as "(motion controls)",
    /// "[WIP]" or a trailing " VR". Those annotations are stripped so the resulting name is
    /// close to the canonical game name and matches the user's library well. A bullet that is
    /// wholly parenthesised (e.g. "(Dolphin VR + Redux)") is a tool or modlist, not a title,
    /// and is dropped - but one that merely starts with a parenthesis, "(Super) Mario Kart 64
    /// VR", is a title and is kept.
    ///
    /// ────────────────────────────────────────────────────────────────────────────────────────
    ///  WHAT THIS PARSER EXPECTS TO PARSE (so a site/layout change is easy to fix)
    /// ────────────────────────────────────────────────────────────────────────────────────────
    ///  A SINGLE request returns the whole list: the repo's root <c>README.md</c> (raw, main
    ///  branch). The catalog is the bullet list inside the collapsible block that follows the
    ///  "Supported games" heading:
    ///
    ///      GET https://raw.githubusercontent.com/Mr-Nlce/PCVR-Mods-Installer-Hub/main/README.md
    ///
    ///      ## 🎮 Supported games
    ///
    ///      &lt;details&gt;
    ///      &lt;summary&gt;Show supported games (375)&lt;/summary&gt;
    ///
    ///      * 7 Days to Die VR (motion controls)   ← "(motion controls)" note is stripped
    ///      * Among the Sleep [WIP]                ← bracketed tag is stripped
    ///      * Alba VR                              ← trailing " VR" is stripped
    ///      * (Super) Mario Kart 64 VR             ← starts with "(" but is a title: KEPT
    ///      * (Dolphin VR + Redux)                 ← wholly parenthesised: DROPPED (a modlist)
    ///
    ///      &lt;/details&gt;
    ///
    ///  The list starts at the block's &lt;summary&gt; line and ends at the matching
    ///  &lt;/details&gt; (or EOF). The summary is the anchor because it says what it counts, and
    ///  it has survived every other edit this README has had: it read "Show all currently
    ///  listed titles (N)" until 2026-12 and "Show supported games (N)" after the restructure
    ///  that renamed the headings and added emoji, so either phrase anchors here. The number
    ///  inside it is cross-checked against the bullets actually read, and a mismatch is logged
    ///  - that is how a silently truncated or extended list shows up in the run log instead of
    ///  passing unnoticed. If a future layout drops the collapsible element, the
    ///  "Supported games" heading anchors instead and the list runs to the next heading.
    ///  Only bullet lines count ("*", "-", "+", or "1." / "1)"), so prose between a heading and
    ///  its list cannot become a game name.
    /// </summary>
    public class MrNlceHubParser : BaseVrModParser
    {
        /// <summary>The repo's root README (the single-request catalog of supported titles).</summary>
        private const string ReadmeUrl =
            "https://raw.githubusercontent.com/Mr-Nlce/PCVR-Mods-Installer-Hub/main/README.md";

        /// <summary>Category applied to every entry (drives the "VRMod PCVR Mods Hub" tag).</summary>
        private const string Category = VrModCategories.MrNlceHub;

        /// <summary>
        /// The markers this list has used: the unordered three, plus an ordered list in case a
        /// future restructure numbers the titles. Requires whitespace after the marker, so a
        /// title that merely starts with a digit ("140", "3 out of ...") is not mistaken for one.
        /// </summary>
        private static readonly Regex BulletMarker = new Regex(
            @"^\s*(?:[-*+]|\d+[.)])\s+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>A Markdown ATX heading, used to end a list that has no &lt;/details&gt;.</summary>
        private static readonly Regex HeadingLine = new Regex(
            @"^\s*#{1,6}\s",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The count the &lt;summary&gt; declares, as in "Show supported games (375)".</summary>
        private static readonly Regex DeclaredCount = new Regex(
            @"\(\s*(\d+)\s*\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private string? _lastContentHash;

        /// <summary>Creates a new MrNlceHubParser instance.</summary>
        public MrNlceHubParser() : base("MrNlceHub", "PCVR Mods Installer Hub", "https://github.com/Mr-Nlce/PCVR-Mods-Installer-Hub")
        {
        }

        /// <inheritdoc />
        public override string? ChangeIdentifier => _lastContentHash;

        /// <inheritdoc />
        public override string? GetCanonicalName(VrModEntry entry)
        {
            return entry.GameName;
        }

        /// <inheritdoc />
        public override async Task<IEnumerable<VrModEntry>> FetchEntriesAsync()
        {
            var content = await FetchStringAsync(ReadmeUrl);
            _lastContentHash = ComputeHash(content);
            return ParseSupportedGames(content);
        }

        /// <summary>
        /// Parses the root README's "Supported games" block into one entry per listed title,
        /// deduplicated by cleaned name.
        /// </summary>
        /// <param name="readme">The full root <c>README.md</c> content.</param>
        /// <returns>One entry per unique supported title; empty for blank/missing list.</returns>
        public List<VrModEntry> ParseSupportedGames(string? readme)
        {
            var entries = new List<VrModEntry>();
            if (string.IsNullOrWhiteSpace(readme))
                return entries;

            var lines = readme!.Split('\n');

            // Primary anchor: the collapsible block's summary, which names the list it counts.
            // Both wordings this README has used are accepted (see the class remarks).
            int start = -1;
            int declared = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.IndexOf("<summary", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (line.IndexOf("supported games", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("listed titles", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    start = i;
                    var count = DeclaredCount.Match(line);
                    if (count.Success)
                        int.TryParse(count.Groups[1].Value, NumberStyles.None,
                            CultureInfo.InvariantCulture, out declared);
                    break;
                }
            }

            // Fallback anchor: the heading. Kept so a restructure that drops <details> entirely
            // still yields titles; its list then runs to the next heading instead.
            bool anchoredOnHeading = false;
            if (start < 0)
            {
                start = Array.FindIndex(lines, l =>
                    HeadingLine.IsMatch(l) &&
                    l.IndexOf("supported games", StringComparison.OrdinalIgnoreCase) >= 0);
                if (start < 0)
                {
                    LogRun("No supported-games list in the README - the repo layout may have changed");
                    return entries;
                }
                anchoredOnHeading = true;
            }

            int end = lines.Length;
            for (int i = start + 1; i < lines.Length; i++)
            {
                if (lines[i].IndexOf("</details>", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (anchoredOnHeading && HeadingLine.IsMatch(lines[i])))
                {
                    end = i;
                    break;
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int bullets = 0;
            int skipped = 0;
            for (int i = start + 1; i < end; i++)
            {
                if (!BulletMarker.IsMatch(lines[i]))
                    continue;
                bullets++;

                string raw = BulletMarker.Replace(lines[i], string.Empty).Trim();
                if (IsSubEntry(raw))
                {
                    skipped++;
                    LogRun($"Bullet skipped (tool or modlist, not a title): {Snip(raw)}");
                    continue;
                }

                string name = CleanName(raw);
                if (string.IsNullOrWhiteSpace(name))
                {
                    skipped++;
                    LogRun($"Bullet skipped (empty after cleaning): {Snip(raw)}");
                    continue;
                }
                if (!seen.Add(name))
                    continue;

                entries.Add(new VrModEntry
                {
                    GameName = name,
                    Category = Category
                });
            }

            if (declared >= 0 && declared != bullets)
            {
                LogRun($"Supported-games list: the README declares {declared} titles, " +
                    $"{bullets} bullets were read");
            }

            LogRun($"Parsed {entries.Count} supported titles ({skipped} bullets skipped)");
            return entries;
        }

        /// <summary>
        /// A bullet that is one parenthesised group and nothing else is not a title: in this
        /// list those are the tools and modlists the hub also ships (e.g.
        /// "(Dolphin VR + Redux)"). A title that merely starts with one -
        /// "(Super) Mario Kart 64 VR" - has text after the closing parenthesis and is kept.
        /// </summary>
        private static bool IsSubEntry(string raw)
        {
            return raw.StartsWith("(", StringComparison.Ordinal) &&
                raw.EndsWith(")", StringComparison.Ordinal);
        }

        /// <summary>
        /// Strips source annotations from a title: any "(motion controls)" note, any
        /// bracketed tag such as "[WIP]", and a trailing " VR". Whitespace is trimmed
        /// and internal runs of spaces are collapsed.
        /// </summary>
        private static string CleanName(string raw)
        {
            string s = ReplaceScanned(raw, @"\s*\((motion controls)\)\s*", " ", RegexOptions.IgnoreCase);
            s = ReplaceScanned(s, @"\[[^\]]*\]", " ");
            s = ReplaceScanned(s, @"\s+VR\s*$", "");
            s = ReplaceScanned(s, @"\s{2,}", " ", RegexOptions.IgnoreCase);
            return s.Trim();
        }
    }
}
