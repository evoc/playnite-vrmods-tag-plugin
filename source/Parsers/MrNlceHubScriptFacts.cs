using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Playnite.VRMods
{
    /// <summary>
    /// The install-script side of the Mr. Nlce hub, adopted 2026-12 from the related VR Mod
    /// Tagger's design (task 224): the hub's repo ships one PowerShell installer per supported
    /// game at <c>Core/&lt;folder&gt;/&lt;folder&gt;-core.ps1</c>, and those scripts carry two
    /// things the README bullets do not - a Steam App ID and the game's window title. The
    /// README stays the catalog (one entry per listed title, see <see cref="MrNlceHubParser"/>);
    /// this helper only extracts facts from the scripts so entries can gain an App ID and take
    /// the App-ID-first matching path.
    ///
    /// ────────────────────────────────────────────────────────────────────────────────────────
    ///  WHAT THIS HELPER EXPECTS TO PARSE (so a repo change is easy to fix)
    /// ────────────────────────────────────────────────────────────────────────────────────────
    ///  1. The git tree, one request. `HEAD`, not the branch name: measured 2026-12-08,
    ///     `git/trees/main` answers 404 on this repo while `git/trees/HEAD` answers 200
    ///     (the related VR Mod Tagger's constant is HEAD for the same reason):
    ///
    ///      GET https://api.github.com/Mr-Nlce/PCVR-Mods-Installer-Hub/git/trees/HEAD?recursive=1
    ///
    ///     whose <c>tree</c> array holds one object per file with a <c>path</c>. Script paths
    ///     are matched by <see cref="ScriptPathRegex"/>: exactly <c>Core/x/x-core.ps1</c>, the
    ///     folder repeated in the file name. Everything else in the tree is ignored.
    ///
    ///  2. Each script's text, from <c>raw.githubusercontent.com</c> (no robots.txt on that
    ///     host, and the plugin's RobotsPolicy honours Crawl-delay only, so the fetches are
    ///     policy-clean). The App ID is read from the first pattern that matches, in order -
    ///     all case-insensitive, measured against the repo's 358 scripts on 2026-12-08:
    ///
    ///      $STEAM_APPID = "3035570"                 (assignment, any case: $GAME_APPID = ...)
    ///      Find-SteamGameFolder -AppId '251570'      (launcher switch form)
    ///      appmanifest_391220.acf                    (a Steam manifest the script references)
    ///
    ///     Assignment needs the <c>=</c> or <c>:</c>, and the switch form needs the dash, so a
    ///     comment like "(AppID 57300)" cannot become the ID; a bare quoted number is not
    ///     accepted at all: versions and folder numbers would false-match.
    ///  3. The game title, first pattern that matches, in order:
    ///
    ///      $GAME_NAME = "Halo 2"        -GameName 'Halo 2'        -GameTitle "Halo 2"
    ///      $WindowTitle = "Halo 2"      -Title "Halo 2"
    ///
    ///     $GAME_NAME leads because it is the name the installer itself uses for the game;
    ///     $WindowTitle leads with the installer's self-name ("... VR Mod Installer"), which
    ///     is why a trailing " Installer" - with optional " VR" and " Mod" before it - is
    ///     stripped from whatever pattern won.
    ///
    ///  Both extractions are per script and first-match-wins; a script that yields neither is
    ///  dropped by the caller. Nothing here touches the network or the entry list - the parser
    ///  does the fetching and the merge, so every function in this file is offline-testable.
    /// </summary>
    internal static class MrNlceHubScriptFacts
    {
        /// <summary>The repo's git tree, recursive: the file inventory the script list comes from.</summary>
        internal const string TreeUrl =
            "https://api.github.com/Mr-Nlce/PCVR-Mods-Installer-Hub/git/trees/HEAD?recursive=1";

        /// <summary>Prefix for raw file fetches; keeps every script read off the CDN, not the API.</summary>
        internal const string RawBase =
            "https://raw.githubusercontent.com/Mr-Nlce/PCVR-Mods-Installer-Hub/main/";

        /// <summary>
        /// The web tree page for <c>Core/</c> - the second listing route (task 225). The
        /// GitHub API's git view for this repo answers windowed false 404s (measured 2026-12-08/09:
        /// minutes-long healthy windows between multi-hour broken ones, from every client stack and
        /// an authenticated browser), while the web edge served this page 200 throughout. One request
        /// returns the whole directory as an embedded JSON island.
        /// </summary>
        internal const string WebTreeUrl =
            "https://github.com/Mr-Nlce/PCVR-Mods-Installer-Hub/tree/main/Core";

        /// <summary>
        /// Upper bound on script fetches per cold cache. The README declares a few hundred
        /// titles today; the cap only bounds a future repo that grows without bound, and the
        /// paths are taken in tree order so which scripts are read stays deterministic.
        /// </summary>
        internal const int MaxScriptFetches = 500;

        /// <summary>
        /// <c>Core/&lt;folder&gt;/&lt;folder&gt;-core.ps1</c>: the folder name repeated in the
        /// script name, which is the hub's convention for core installers.
        /// </summary>
        private static readonly Regex ScriptPathRegex = new Regex(
            @"^Core/(?<folder>[^/]+)/\k<folder>-core\.ps1$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            BaseVrModParser.ScannedRegexTimeout);

        /// <summary>
        /// App ID patterns, most specific first: assignment (needs = or :), then the launcher
        /// switch form, then Steam manifests. Case-insensitive because the repo writes
        /// <c>$STEAM_APPID</c>, <c>$GAME_APPID</c> and <c>-AppId</c> in mixed cases; compiled
        /// with the same match timeout the base parser applies to scanned text, so a hostile
        /// script cannot hang a fetch.
        /// </summary>
        private static readonly Regex[] AppIdPatterns =
        {
            new Regex(@"app_?id\s*[:=]\s*['""]?(?<id>\d{1,10})\b",
                RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                BaseVrModParser.ScannedRegexTimeout),
            new Regex(@"-AppId\s+['""]?(?<id>\d{1,10})\b",
                RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                BaseVrModParser.ScannedRegexTimeout),
            new Regex(@"appmanifest_(?<id>\d{1,10})\b",
                RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                BaseVrModParser.ScannedRegexTimeout),
        };

        /// <summary>
        /// Title patterns: the installer's own game name first, then launcher switches, each in
        /// two quote variants. A single character class ([^'"]+) truncates at an apostrophe
        /// inside a title - "Assassin's Creed Mirage" became "Assassin" - so each switch is
        /// paired with a double-quoted pattern (apostrophes allowed) and a single-quoted one
        /// that greedily takes the last quote on the line (internal apostrophes allowed).
        /// </summary>
        private static readonly Regex[] TitlePatterns = BuildTitlePatterns();

        private static Regex[] BuildTitlePatterns()
        {
            var switches = new[]
            {
                @"\$GAME_NAME\s*=\s*",
                @"-GameName\s+",
                @"-GameTitle\s+",
                @"WindowTitle\s*=\s*",
                @"-Title\s+",
            };

            var patterns = new List<Regex>();
            foreach (var sw in switches)
            {
                patterns.Add(new Regex(sw + "\"(?<t>[^\"]+)\"",
                    RegexOptions.Compiled | RegexOptions.CultureInvariant,
                    BaseVrModParser.ScannedRegexTimeout));
                // Single-quoted, internal apostrophes allowed, but the closing quote must be
                // followed by whitespace or end of line: a greedy variant swallowed the
                // switches that follow on the same line ("Arx Fatalis' -ProbeFile 'data.pak'…").
                patterns.Add(new Regex(sw + "'(?<t>(?:[^']|'(?![''\\s]))*?)'(?=\\s|$)",
                    RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline,
                    BaseVrModParser.ScannedRegexTimeout));
            }

            return patterns.ToArray();
        }

        /// <summary>
        /// A self-naming suffix: the script calls itself "… Installer", the game is not, and
        /// the window title carries the whole phrase ("7 Days to Die VR Mod Installer").
        /// </summary>
        private static readonly Regex InstallerSuffix = new Regex(
            @"\s+(?:VR\s+)?(?:Mod\s+)?Installer\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>One install script's extracted facts.</summary>
        internal sealed class Fact
        {
            /// <summary>The repo folder the script lives under (fallback title when none parses).</summary>
            public string Folder { get; set; } = string.Empty;

            /// <summary>Steam App ID, or null when the script carries none.</summary>
            public string? AppId { get; set; }

            /// <summary>Game title from the script, or null when no pattern matched.</summary>
            public string? Title { get; set; }
        }

        /// <summary>
        /// The tree response's own SHA. It identifies the repo state the scripts were read at,
        /// so the parser can fold it into the content hash and notice a repo update.
        /// </summary>
        internal static string TreeSha(string treeJson)
        {
            if (string.IsNullOrWhiteSpace(treeJson))
                return string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(treeJson);
                return doc.RootElement.TryGetProperty("sha", out var sha) && sha.ValueKind == JsonValueKind.String
                    ? sha.GetString() ?? string.Empty
                    : string.Empty;
            }
            catch (JsonException)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Script paths from a tree response, in tree order: paths matching
        /// <c>Core/x/x-core.ps1</c> and nothing else. An unparseable tree yields nothing.
        /// </summary>
        internal static List<string> ScriptPaths(string treeJson)
        {
            var paths = new List<string>();
            if (string.IsNullOrWhiteSpace(treeJson))
                return paths;
            try
            {
                using var doc = JsonDocument.Parse(treeJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("tree", out var tree) ||
                    tree.ValueKind != JsonValueKind.Array)
                {
                    return paths;
                }

                foreach (var item in tree.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("path", out var path) ||
                        path.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string p = path.GetString() ?? string.Empty;
                    if (ScriptPathRegex.IsMatch(p))
                        paths.Add(p);
                }
            }
            catch (JsonException)
            {
                // A truncated or error-shaped response reads as "no scripts"; the parser logs
                // and falls back to README-only rather than failing the whole source.
            }

            return paths;
        }

        /// <summary>
        /// The facts one install script carries: first App ID pattern that matches, first title
        /// pattern that matches with the installer suffix stripped. Null fields stay null.
        /// </summary>
        internal static Fact Extract(string folder, string scriptText)
        {
            var fact = new Fact { Folder = folder };
            if (string.IsNullOrWhiteSpace(scriptText))
                return fact;

            foreach (var pattern in AppIdPatterns)
            {
                var match = pattern.Match(scriptText);
                if (match.Success)
                {
                    fact.AppId = match.Groups["id"].Value;
                    break;
                }
            }

            foreach (var pattern in TitlePatterns)
            {
                var match = pattern.Match(scriptText);
                if (match.Success)
                {
                    string title = match.Groups["t"].Value.Trim();
                    title = InstallerSuffix.Replace(title, string.Empty).Trim();
                    if (title.Length > 0)
                        fact.Title = title;
                    break;
                }
            }

            return fact;
        }

        /// <summary>
        /// The repo's own script-naming convention: one installer per folder, named after the
        /// folder. The web island lists directories only, so the script paths are built from it;
        /// measured against the repo, the convention covers exactly the 358 scripts the API tree
        /// lists (the 47 folders that do not follow it hold no script this source reads).
        /// </summary>
        internal static List<string> ConventionPaths(IReadOnlyList<string> folders)
        {
            var paths = new List<string>(folders.Count);
            foreach (var folder in folders)
                paths.Add($"Core/{folder}/{folder}-core.ps1");
            return paths;
        }

        /// <summary>
        /// Distinct <c>Core/&lt;folder&gt;</c> directory count from a tree response - the folder
        /// side of the divergence line (folders that hold no install script under the naming
        /// convention). An empty or broken tree yields 0.
        /// </summary>
        internal static int CoreFolderCountFromTree(string treeJson)
        {
            var folders = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(treeJson))
                return 0;
            try
            {
                using var doc = JsonDocument.Parse(treeJson);
                var tree = GetPath(doc.RootElement, "tree");
                if (tree is null || tree.Value.ValueKind != JsonValueKind.Array)
                    return 0;
                foreach (var item in tree.Value.EnumerateArray())
                {
                    var path = GetPath(item, "path");
                    if (path is null || path.Value.ValueKind != JsonValueKind.String)
                        continue;
                    string p = path.Value.GetString() ?? string.Empty;
                    if (!p.StartsWith("Core/", StringComparison.Ordinal))
                        continue;
                    // char search: inherently ordinal, and net462 has no (char, int,
                    // StringComparison) overload.
                    int slash = p.IndexOf('/', "Core/".Length);
                    if (slash > "Core/".Length)
                        folders.Add(p.Substring("Core/".Length, slash - "Core/".Length));
                }
            }
            catch (JsonException)
            {
                // A truncated or error-shaped response reads as "no folders"; the divergence
                // line then simply reports what the other routes saw.
            }

            return folders.Count;
        }

        /// <summary>
        /// The directory folder names from a web tree page's embedded JSON island, in page order.
        /// Empty when the page carries no island, the island is not JSON, or the payload has no
        /// tree - every one of those is a route miss the caller logs and moves past.
        /// </summary>
        internal static List<string> FoldersFromIsland(string html)
        {
            var folders = new List<string>();
            var island = IslandRegex.Match(html ?? string.Empty);
            if (!island.Success)
                return folders;
            try
            {
                using var doc = JsonDocument.Parse(island.Groups["j"].Value);
                var tree = GetPath(doc.RootElement,
                    "payload", "codeViewTreeRoute", "tree", "items");
                if (tree is null || tree.Value.ValueKind != JsonValueKind.Array)
                    return folders;
                foreach (var item in tree.Value.EnumerateArray())
                {
                    var kind = GetPath(item, "contentType");
                    var name = GetPath(item, "name");
                    if (kind is null || name is null ||
                        kind.Value.ValueKind != JsonValueKind.String ||
                        name.Value.ValueKind != JsonValueKind.String ||
                        kind.Value.GetString() != "directory")
                    {
                        continue;
                    }

                    string folder = name.Value.GetString() ?? string.Empty;
                    if (folder.Length > 0)
                        folders.Add(folder);
                }
            }
            catch (JsonException)
            {
                // A malformed island is a route miss, not a failure: the caller falls through.
            }

            return folders;
        }

        /// <summary>
        /// The commit SHA the web island's tree was rendered at (<c>refInfo.currentOid</c>), or
        /// empty. It plays the same role as the API tree's own SHA: the change identifier's salt.
        /// </summary>
        internal static string RefShaFromIsland(string html)
        {
            var island = IslandRegex.Match(html ?? string.Empty);
            if (!island.Success)
                return string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(island.Groups["j"].Value);
                var oid = GetPath(doc.RootElement,
                    "payload", "codeViewTreeRoute", "refInfo", "currentOid");
                return oid is not null && oid.Value.ValueKind == JsonValueKind.String
                    ? oid.Value.GetString() ?? string.Empty
                    : string.Empty;
            }
            catch (JsonException)
            {
                return string.Empty;
            }
        }

        /// <summary>The page's embedded JSON island: one script tag, one JSON document.</summary>
        private static readonly Regex IslandRegex = new Regex(
            @"<script type=""application/json"" data-target=""react-app\.embeddedData"">(?<j>.*?)</script>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline,
            BaseVrModParser.ScannedRegexTimeout);

        /// <summary>Walks object properties by name; null as soon as one is missing or non-object.</summary>
        private static JsonElement? GetPath(JsonElement root, params string[] keys)
        {
            JsonElement current = root;
            foreach (var key in keys)
            {
                if (current.ValueKind != JsonValueKind.Object ||
                    !current.TryGetProperty(key, out current))
                {
                    return null;
                }
            }

            return current;
        }

        /// <summary>
        /// The merge key: lowercase alphanumerics only, with a trailing "vr" dropped, so
        /// "7 Days to Die VR" and the script's "7 Days to Die" agree. Used for both the README
        /// title and the script title or folder.
        /// </summary>
        internal static string NormalizeKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.ToLowerInvariant())
            {
                if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9')
                    sb.Append(c);
            }

            string key = sb.ToString();
            return key.EndsWith("vr", StringComparison.Ordinal) && key.Length > 2
                ? key.Substring(0, key.Length - 2)
                : key;
        }

        /// <summary>
        /// Task 230: the token list the loose pairing rules read - lowercase alphanumerics
        /// split on non-alphanumerics, trailing "vr" dropped. Unlike <see cref="NormalizeKey"/>,
        /// which fuses everything into one blob, tokens keep word boundaries, so prefix and
        /// subset rules mean something ("alba" against "alba a wildlife adventure").
        /// </summary>
        internal static List<string> Tokens(string name)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(name))
                return tokens;
            var word = new StringBuilder();
            foreach (char c in name.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    word.Append(c);
                }
                else if (word.Length > 0)
                {
                    tokens.Add(word.ToString());
                    word.Clear();
                }
            }

            if (word.Length > 0)
                tokens.Add(word.ToString());
            if (tokens.Count > 1 && tokens[tokens.Count - 1] == "vr")
                tokens.RemoveAt(tokens.Count - 1);
            return tokens;
        }

        /// <summary>
        /// Task 230: tokens for a title-less script - the folder slug split on case and digit
        /// boundaries ("Agent64VR" becomes agent, 64), trailing "vr" dropped.
        /// </summary>
        internal static List<string> SlugTokens(string slug)
        {
            var tokens = new List<string>();
            var word = new StringBuilder();
            foreach (char c in slug ?? string.Empty)
            {
                if (word.Length > 0)
                {
                    char last = word[word.Length - 1];
                    // Split on camel humps (lower then upper) and on letter<->digit borders,
                    // never between two uppercases: "VR" is one token, not "v" + "r".
                    bool hump = char.IsUpper(c) && char.IsLower(last);
                    bool letterToDigit = char.IsDigit(c) && char.IsLetter(last);
                    bool digitToLetter = char.IsLetter(c) && char.IsDigit(last);
                    if (hump || letterToDigit || digitToLetter)
                    {
                        tokens.Add(word.ToString());
                        word.Clear();
                    }
                }

                word.Append(c);
            }

            if (word.Length > 0)
                tokens.Add(word.ToString());
            if (tokens.Count > 1 && tokens[tokens.Count - 1].Equals("vr", StringComparison.OrdinalIgnoreCase))
                tokens.RemoveAt(tokens.Count - 1);
            return tokens.Select(t => t.ToLowerInvariant()).ToList();
        }

        /// <summary>
        /// Task 230: the loose pairing rules between a script's tokens and a README title's -
        /// word prefix in either direction, or subset (shorter side at least two tokens covering
        /// half the longer). The score is the shared-token ratio over the longer side; the rule
        /// name travels with every pair so the run log says why a pair was recovered.
        /// </summary>
        internal static bool IsCandidate(
            IReadOnlyList<string> scriptTokens,
            IReadOnlyList<string> readmeTokens,
            out string rule,
            out double score)
        {
            rule = string.Empty;
            score = 0;
            if (scriptTokens.Count == 0 || readmeTokens.Count == 0)
                return false;

            var s = scriptTokens;
            var r = readmeTokens;
            bool sPrefixR = s.Count <= r.Count && s.Select((t, i) => t == r[i]).All(x => x);
            bool rPrefixS = r.Count <= s.Count && r.Select((t, i) => t == s[i]).All(x => x);
            if (sPrefixR || rPrefixS)
            {
                rule = "prefix";
                score = ScoreTokens(s, r);
                return true;
            }

            var shorter = s.Count <= r.Count ? s : r;
            var longer = s.Count <= r.Count ? r : s;
            if (shorter.Count >= 2 && shorter.All(longer.Contains))
            {
                score = ScoreTokens(s, r);
                if (score >= 0.5)
                {
                    rule = "subset";
                    return true;
                }
            }

            return false;
        }

        private static double ScoreTokens(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            var shorter = a.Count <= b.Count ? a : b;
            var longer = a.Count <= b.Count ? b : a;
            if (longer.Count == 0)
                return 0;
            return (double)shorter.Intersect(longer).Count() / longer.Count;
        }
    }
}