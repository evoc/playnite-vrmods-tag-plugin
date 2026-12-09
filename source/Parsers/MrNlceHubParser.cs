using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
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
    ///
    ///  A SECOND route enriches those entries (task 224, adopted 2026-12 from the related VR
    ///  Mod Tagger): the repo's git tree (one request to <c>api.github.com</c>, recursive)
    ///  lists the per-game install scripts at <c>Core/&lt;folder&gt;/&lt;folder&gt;-core.ps1</c>,
    ///  and each script carries a Steam App ID and a game title that the README bullets lack.
    ///  The scripts are fetched one by one from <c>raw.githubusercontent.com</c> (bounded by
    ///  <see cref="MrNlceHubScriptFacts.MaxScriptFetches"/>) and merged by normalised title,
    ///  so entries gain <c>SteamAppId</c> and take the App-ID-first matching path. Every
    ///  failure on this route - tree unavailable, script unreadable, title unmatched - is
    ///  logged and leaves the README-only entries untouched; the source never fails because
    ///  of the enrichment. The tree's own SHA folds into the content hash, so a repo update
    ///  with an unchanged README still registers as a change.
    ///
    ///  The LISTING itself has two routes in a fixed order (task 225): the API tree first,
    ///  because it is complete and live whenever GitHub's read view has this repo; then the
    ///  web tree page's embedded JSON island, because that surface served the page 200
    ///  through every broken window measured (the API's git view answers windowed false 404s
    ///  for this repo - minutes-long healthy windows between multi-hour broken ones, from
    ///  every client stack and an authenticated browser); README-only when neither answers.
    ///  The island lists <c>Core/</c>'s directories and the repo's own naming convention
    ///  builds the script paths from them. The run log names the route that ran and, when a
    ///  route missed, why: "route=api-tree", "route=web-tree-island", or the two miss
    ///  reasons side by side.
    /// </summary>
    public class MrNlceHubParser : BaseVrModParser
    {
        /// <summary>
        /// User-Agent for the git-tree request only. The plugin sends no User-Agent anywhere
        /// else (RobotsPolicy: with none, only <c>User-agent: *</c> records apply to it), but
        /// GitHub's API refuses requests without one - HTTP 403 "administrative rules", measured
        /// 2026-12-08 - so this one host and request carry a descriptive value. The per-script
        /// raw fetches need nothing: raw.githubusercontent.com serves the README fine with no UA.
        /// </summary>
        private const string TreeUserAgent =
            "VRMod-Tags-plugin (Playnite add-on; GitHub API requires a User-Agent header)";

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
            var entries = ParseSupportedGames(content);

            // Task 224: the README bullets carry no Steam App IDs, so this source matched by
            // name alone while App-ID-first is the strongest matching path. The repo's install
            // scripts do carry them (see MrNlceHubScriptFacts), so after the catalog is read,
            // one tree request plus one raw fetch per script enrich the entries. Any failure
            // here leaves the README-only entries exactly as they were - this source degrades
            // to its old behaviour, it never fails because of the enrichment.
            var listing = await FetchListingAsync();
            string treeSha = listing.Sha;
            if (listing.Paths is null)
            {
                LogRun($"Install-script listing unavailable ({listing.Notes}); " +
                    "entries are README-only this run");
            }
            else
            {
                var paths = listing.Paths;
                if (paths.Count > MrNlceHubScriptFacts.MaxScriptFetches)
                {
                    LogRun($"Install-script listing ({listing.Route}) has {paths.Count} scripts, " +
                        $"reading the first {MrNlceHubScriptFacts.MaxScriptFetches}");
                    paths = paths.GetRange(0, MrNlceHubScriptFacts.MaxScriptFetches);
                }

                var facts = new List<MrNlceHubScriptFacts.Fact>();
                var misses = 0;
                var failed = 0;
                foreach (var path in paths)
                {
                    var script = await FetchScriptAsync(path);
                    if (script.Text is null)
                    {
                        if (script.Miss)
                            misses++;
                        else
                            failed++;
                        continue;
                    }

                    var folder = ScriptPathRegexFolder(path);
                    facts.Add(MrNlceHubScriptFacts.Extract(folder, script.Text));
                }

                var (matchedCount, lostAppId, noIdMatches, paired, audited) = MergeScriptFacts(entries, facts);
                LogRun($"Install scripts: route={listing.Route}, {facts.Count} parsed, " +
                    $"{misses} convention misses, {failed} unreadable, " +
                    $"{matchedCount} entries gained a Steam App ID");

                // The two lists disagree sometimes: scripts whose title matches no README bullet
                // (their App ID then lands nowhere), and folders holding no script under the
                // naming convention. Both directions are counted here and, above this line,
                // every unmatched script is logged by name - enough to judge whether the
                // matching is off or the repo genuinely drifts.
                LogRun($"Divergence: {matchedCount}/{entries.Count} listed titles carry an App ID; " +
                    $"{entries.Count - matchedCount} titles have no matched install script; " +
                    $"{lostAppId} install scripts carry an App ID but matched no listed title; " +
                    $"{noIdMatches} scripts matched a listed title but carry no App ID; " +
                    $"{listing.FolderCount - facts.Count} repo folders hold no install script under the convention; " +
                    $"{paired} loose pairs attached via corroboration; " +
                    $"{audited} loose pairs audited (contested or uncorroborated)");
            }

            // The tree SHA folds into the change identifier: a repo update with an unchanged
            // README still has to look like a change, or a refreshed App ID never arrives.
            _lastContentHash = ComputeHash(content + "\n" + treeSha);
            return entries;
        }

        /// <summary>
        /// Task 230 corroboration oracle, injected by the plugin once the service exists:
        /// App ID -> the names the in-scan union (library games plus fetched source entries)
        /// gives that id. Null in an unwired plugin: every forced pair then fails corroboration
        /// and goes to the audit list instead of attaching - the conservative direction by design.
        /// </summary>
        internal Func<string, IReadOnlyList<string>>? CorroborationLookup { get; set; }

        /// <summary>The outcome of trying both listing routes, in order.</summary>
        private readonly struct ListingResult
        {
            internal ListingResult(
                List<string>? paths, string sha, string route, string notes, int folderCount)
            {
                Paths = paths;
                Sha = sha;
                Route = route;
                Notes = notes;
                FolderCount = folderCount;
            }

            /// <summary>Script paths, or null when no route answered.</summary>
            internal List<string>? Paths { get; }

            /// <summary>Commit SHA from whichever route answered; empty when none did.</summary>
            internal string Sha { get; }

            /// <summary>The route that answered ("api-tree", "web-tree-island") or "none".</summary>
            internal string Route { get; }

            /// <summary>Why each route missed, for the run log.</summary>
            internal string Notes { get; }

            /// <summary>
            /// <c>Core/</c> folders the listing saw (tree directories or island items); the
            /// folder side of the divergence line. 0 when no route answered.
            /// </summary>
            internal int FolderCount { get; }
        }

        /// <summary>
        /// The listing routes in the order task 225 fixes: the API tree first (complete and live
        /// whenever GitHub's read view has this repo), the web tree island second (the web edge
        /// served that page 200 through every broken window measured), and README-only when
        /// neither answers. Every miss keeps its reason so the run log says which route ran and
        /// why the others did not.
        /// </summary>
        private async Task<ListingResult> FetchListingAsync()
        {
            string apiNote = string.Empty;
            try
            {
                var treeJson = await FetchStringAsync(MrNlceHubScriptFacts.TreeUrl, TreeUserAgent);
                var paths = MrNlceHubScriptFacts.ScriptPaths(treeJson);
                if (paths.Count > 0)
                    return new ListingResult(paths, MrNlceHubScriptFacts.TreeSha(treeJson),
                        "api-tree", string.Empty,
                        MrNlceHubScriptFacts.CoreFolderCountFromTree(treeJson));
                apiNote = "response carried no script paths";
            }
            catch (HttpRequestException ex)
            {
                apiNote = ex.Message;
            }
            catch (TaskCanceledException ex)
            {
                apiNote = $"timed out: {ex.Message}";
            }
            catch (ObjectDisposedException ex)
            {
                apiNote = $"shutdown dispose race: {ex.Message}";
            }

            string webNote = string.Empty;
            try
            {
                var html = await FetchStringAsync(MrNlceHubScriptFacts.WebTreeUrl);
                var folders = MrNlceHubScriptFacts.FoldersFromIsland(html);
                if (folders.Count > 0)
                {
                    return new ListingResult(
                        MrNlceHubScriptFacts.ConventionPaths(folders),
                        MrNlceHubScriptFacts.RefShaFromIsland(html),
                        "web-tree-island", string.Empty,
                        folders.Count);
                }

                webNote = "island carried no tree items";
            }
            catch (HttpRequestException ex)
            {
                webNote = ex.Message;
            }
            catch (TaskCanceledException ex)
            {
                webNote = $"timed out: {ex.Message}";
            }
            catch (ObjectDisposedException ex)
            {
                webNote = $"shutdown dispose race: {ex.Message}";
            }

            return new ListingResult(null, string.Empty, "none",
                $"api-tree: {apiNote}; web-tree-island: {webNote}", 0);
        }

        /// <summary>
        /// One install script, or null when the request plumbing fails: an HTTP error after
        /// retries, a timeout, or the shutdown dispose race. A 404 at a convention path is a
        /// "convention miss" - the folder holds no script under the repo's naming convention -
        /// and is counted rather than logged per script; every other failure is logged with the
        /// script path so the run log shows which scripts a cold cache could not read.
        /// </summary>
        private async Task<(string? Text, bool Miss)> FetchScriptAsync(string path)
        {
            try
            {
                return (await FetchStringAsync(MrNlceHubScriptFacts.RawBase + path), false);
            }
            catch (HttpRequestException ex) when (
                ex.Message.IndexOf("HTTP 404", StringComparison.Ordinal) >= 0)
            {
                return (null, true);
            }
            catch (HttpRequestException ex)
            {
                LogRun($"Install script unreadable ({Snip(path)}): {ex.Message}");
                return (null, false);
            }
            catch (TaskCanceledException ex)
            {
                LogRun($"Install script timed out ({Snip(path)}): {ex.Message}");
                return (null, false);
            }
            catch (ObjectDisposedException ex)
            {
                LogRun($"Install script fetch failed, shutdown dispose race ({Snip(path)}): {ex.Message}");
                return (null, false);
            }
        }

        /// <summary>The folder segment of a <c>Core/x/x-core.ps1</c> path.</summary>
        private static string ScriptPathRegexFolder(string path)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                path, @"^Core/(?<folder>[^/]+)/", RegexOptions.None, ScannedRegexTimeout);
            return match.Success ? match.Groups["folder"].Value : string.Empty;
        }

        /// <summary>
        /// Attaches each script's App ID to the README entry whose title (or, when the script
        /// carries no title, its folder) normalises to the same key. Entries keep their App ID
        /// only when they had none; scripts that match nothing are logged, which is how repo
        /// drift (a title renamed upstream) shows up instead of passing unnoticed.
        /// </summary>
        internal (int Matched, int LostAppId, int NoIdMatches, int Paired, int Audited) MergeScriptFacts(
            List<VrModEntry> entries,
            IReadOnlyList<MrNlceHubScriptFacts.Fact> facts)
        {
            if (facts.Count == 0)
                return (0, 0, 0, 0, 0);

            var byKey = new Dictionary<string, VrModEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                string key = MrNlceHubScriptFacts.NormalizeKey(entry.GameName);
                if (key.Length > 0 && !byKey.ContainsKey(key))
                    byKey[key] = entry;
            }

            int matched = 0;
            int lostAppId = 0;
            int noIdMatches = 0;
            var resolved = new HashSet<int>();
            for (int fi = 0; fi < facts.Count; fi++)
            {
                var fact = facts[fi];
                // Pattern matching, not IsNullOrWhiteSpace: on this project's net462 target
                // the attribute that lets the compiler narrow after IsNullOrWhiteSpace is
                // absent from the reference assemblies, so only language-level narrowing
                // (is-not-null plus an explicit trim) is honoured here.
                string? title = fact.Title;
                string label = fact.Folder;
                if (title is not null && title.Trim().Length > 0)
                    label = title;
                string key = MrNlceHubScriptFacts.NormalizeKey(label);
                if (key.Length > 0 && byKey.TryGetValue(key, out var entry))
                {
                    resolved.Add(fi);
                    if (string.IsNullOrEmpty(entry.SteamAppId) &&
                        !string.IsNullOrEmpty(fact.AppId))
                    {
                        entry.SteamAppId = fact.AppId;
                        matched++;
                        continue;
                    }

                    // The title DID match a listed title, but there is nothing to attach: the
                    // script carries no App ID, or the entry already carries one. Counted, never
                    // logged as unmatched - owner report 2026-12-09: "A Kingdom for Keflings VR"
                    // matched "A Kingdom for Keflings" and was still named as a divergence.
                    noIdMatches++;
                    continue;
                }

                // Truly unmatched: every one by name, App ID included - the run log is where the
                // owner judges whether the matching is off or the repo genuinely drifts, and
                // the log now carries up to 10000 lines, so the names cost nothing.
                if (!string.IsNullOrEmpty(fact.AppId))
                    lostAppId++;
                LogRun($"Install script matched no listed title: {Snip(label)}" +
                    (string.IsNullOrEmpty(fact.AppId)
                        ? string.Empty
                        : $" (carries App ID {fact.AppId})"));
            }

            // Task 230 gates 2 and 3, over the scripts gate 1 did not resolve.
            var entryTokens = entries.Select(e => MrNlceHubScriptFacts.Tokens(e.GameName)).ToList();
            var scriptTokens = new List<List<string>>(facts.Count);
            var scriptLabels = new List<string>(facts.Count);
            for (int fi = 0; fi < facts.Count; fi++)
            {
                var fact = facts[fi];
                string? title = fact.Title;
                string label = fact.Folder;
                if (title is not null && title.Trim().Length > 0)
                    label = title;
                scriptLabels.Add(label);
                scriptTokens.Add(string.IsNullOrWhiteSpace(title)
                    ? MrNlceHubScriptFacts.SlugTokens(fact.Folder)
                    : MrNlceHubScriptFacts.Tokens(title!));
            }

            var candidates = new List<(int Fact, int Entry, string Rule, double Score)>();
            for (int fi = 0; fi < facts.Count; fi++)
            {
                if (resolved.Contains(fi))
                    continue;
                for (int ei = 0; ei < entries.Count; ei++)
                {
                    if (MrNlceHubScriptFacts.IsCandidate(scriptTokens[fi], entryTokens[ei], out string rule, out double score))
                        candidates.Add((fi, ei, rule, score));
                }
            }

            var scriptCand = candidates.GroupBy(c => c.Fact).ToDictionary(g => g.Key, g => g.Count());
            var entryCand = candidates.GroupBy(c => c.Entry).ToDictionary(g => g.Key, g => g.Count());

            int paired = 0;
            int audited = 0;
            var usedScript = new HashSet<int>();
            var usedEntry = new HashSet<int>();
            foreach (var c in candidates
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.Fact)
                .ThenBy(c => c.Entry))
            {
                if (usedScript.Contains(c.Fact) || usedEntry.Contains(c.Entry))
                    continue;
                usedScript.Add(c.Fact);
                usedEntry.Add(c.Entry);

                var fact = facts[c.Fact];
                string scriptLabel = scriptLabels[c.Fact];
                string entryName = entries[c.Entry].GameName;

                // Gate 3 first: a pair with more than one candidate on either side is contested -
                // named, never attached. The tie-break problem is real: "Blood West" has two
                // script candidates and a greedy tie-break can take the wrong one.
                if (scriptCand[c.Fact] != 1 || entryCand[c.Entry] != 1)
                {
                    audited++;
                    LogRun($"Pairing audited (contested): {Snip(entryName)} <-> {Snip(scriptLabel)} " +
                        $"[{c.Rule} {c.Score:0.00}] - more than one candidate on a side");
                    continue;
                }

                // A forced pair with no App ID has nothing to attach and nothing to contest.
                // Local, not the property: the compiler does not narrow property accesses.
                string appId = fact.AppId ?? string.Empty;
                if (appId.Length == 0)
                    continue;

                var names = CorroborationLookup?.Invoke(appId);
                bool corroborated = names != null && names.Any(n =>
                    MrNlceHubScriptFacts.IsCandidate(entryTokens[c.Entry], MrNlceHubScriptFacts.Tokens(n), out _, out _));
                if (!corroborated)
                {
                    audited++;
                    LogRun($"Pairing audited (uncorroborated): {Snip(entryName)} <-> {Snip(scriptLabel)} " +
                        $"[app id {appId}] - no in-scan name for that id pairs with the title");
                    continue;
                }

                if (!string.IsNullOrEmpty(entries[c.Entry].SteamAppId))
                {
                    audited++;
                    LogRun($"Pairing audited (entry already carries an id): {Snip(entryName)} <-> {Snip(scriptLabel)}");
                    continue;
                }

                entries[c.Entry].SteamAppId = fact.AppId;
                paired++;
                LogRun($"Pairing attached: {Snip(entryName)} <-> {Snip(scriptLabel)} " +
                    $"[{c.Rule} {c.Score:0.00}] via app id {appId} corroborated in-scan");
            }

            return (matched, lostAppId, noIdMatches, paired, audited);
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
