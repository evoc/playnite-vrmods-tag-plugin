using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Playnite.VRMods
{
    /// <summary>
    /// Parser for the PCVR Gamer PCVR Mod Hub: a curated list of flat-to-VR mods at
    /// https://pcvrgamer.net/pcvr-mod-home/, read through the site's own WordPress REST API.
    ///
    /// WHY IT IS HERE. Measured against the plugin's other fifteen sources on 2026-12-05, its
    /// 142 listed games contribute 38 the plugin cannot reach - more than UEVR Hub contributes,
    /// from a source a fifth the size. Two things make it worth more than that count suggests:
    /// every listing is a real per-game page the user can open (not a row in someone's
    /// spreadsheet), and 56 of the 142 posts carry a Steam App ID inside the article, which
    /// turns those matches into exact ones instead of name comparisons. No other
    /// community-curated source in the plugin does that outside Steam's own endpoints.
    ///
    /// ── WHAT THIS PARSER EXPECTS TO PARSE (so a site/layout change is easy to fix) ──
    ///
    ///  1. The taxonomy, fetched once: it names the category the hub files its mod pages under,
    ///     and it gives a readable slug for every other category id a post carries. The numeric
    ///     ids are WordPress internals and are deliberately never hardcoded; the slugs are what
    ///     the site publishes:
    ///
    ///      GET https://pcvrgamer.net/wp-json/wp/v2/categories?per_page=100
    ///        [ { "id": 26, "slug": "pcvr-mods",                  "count": 142 },
    ///          { "id": 33, "slug": "official-left-handed-support", "count": 44 }, ... ]
    ///
    ///  2. The posts filed under it, one page at a time (142 posts = 2 pages today):
    ///
    ///      GET https://pcvrgamer.net/wp-json/wp/v2/posts?categories=26&amp;per_page=100&amp;page=1
    ///        [ {
    ///            "id": 5231,
    ///            "date": "2026-12-04T13:13:26",          ← site-local, NO offset, see below
    ///            "date_gmt": "2026-12-04T18:13:26",      ← UTC, also no trailing Z
    ///            "modified_gmt": "2026-12-04T18:13:27",  ← used as this entry's freshness
    ///            "slug": "gears-of-war-reloaded",
    ///            "link": "https://pcvrgamer.net/gears-of-war-reloaded/",  ← the per-game page
    ///            "title": { "rendered": "Gears Of War Reloaded" },
    ///            "excerpt": { "rendered": "[\u2026]" },
    ///            "content": { "rendered": "&lt;p&gt;...&lt;a href=\"https://store.steampowered.com/app/2523720/\"&gt;...&lt;/a&gt;..." },
    ///            "categories": [ 26, 31, 33 ]            ← NUMERIC ids, resolved through the
    ///                                                       taxonomy call above (not strings)
    ///          } ]
    ///
    ///  THE DATE TRAP, because it bit the development of this source: neither date field carries
    ///  a timezone marker. <c>date</c> is wall-clock time in the site's own zone, so treating it
    ///  as UTC silently mislabels it - which for a tool that shows "updated N days ago" means
    ///  lying by hours on every entry. This parser reads <c>date_gmt</c> /
    ///  <c>modified_gmt</c> and declares them UTC explicitly, and ignores <c>date</c>.
    ///
    ///  The Steam App ID is read out of the article body, which is the only place the hub puts
    ///  one: <c>store.steampowered.com/app/{digits}/</c>. When a post links exactly one app,
    ///  that id is taken as the game's; when it links two or more, no id is taken at all, and
    ///  the entry falls back to a name match. A hub page that mentions a modder's other projects
    ///  must not be allowed to tag a different game than the one its title names - a wrong
    ///  App ID match is exact, confident, and attaches the mod to the wrong library entry.
    ///
    ///  The hub's own extra categories ("official-left-handed-support",
    ///  "mrsurviv0r-compatible", "hall-of-fame") are one author's editorial labels. They are
    ///  reported in the entry's info line, where a user can read them, and are deliberately not
    ///  mapped onto the plugin's motion, framework or quality facets: "left-handed support" on
    ///  this site is not the same claim as the motion-controls facet PCVR Central publishes,
    ///  and inventing the equivalence would fabricate data the source never made.
    ///
    ///  This source is a catalog directory, so its category is declared in
    ///  <see cref="VrModCategories.IsCatalogCategory"/> and contributes no framework tag - the
    ///  claim is "a VR mod exists for this game", not "this game runs on injector X".
    ///
    /// ── TEMPORARY FIX (2026-12-05) — how this source is read today ──────────────────
    ///  The WordPress REST API is public and stable, but the category slug, the page size and
    ///  the fact that App IDs appear in the body are all conventions this site chose, not a
    ///  contract. If the counts go to zero or the shape stops matching, re-fetch the two URLs
    ///  above and bring this parser in line with what they return; the category id in
    ///  particular must keep being resolved by slug rather than pinned.
    ///
    ///  Also measured on 2026-12-05, and the reason the domain matters: the site's old
    ///  <c>pcvrgamer.com</c> answered this same API up to about 23:15 and then began
    ///  redirecting <c>https://pcvrgamer.com/*</c> to <c>http://www.pcvrgamer.com/*</c>, which
    ///  returns 404 for every path. Everything here is therefore addressed at
    ///  <c>pcvrgamer.net</c>, the domain the hub lives on. A source must not be pointed at a
    ///  redirect chain that ends in plain HTTP and a 404.
    /// ────────────────────────────────────────────────────────────────────────────────
    /// </summary>
    public class PcvrGamerHubParser : BaseVrModParser
    {
        /// <summary>The taxonomy lookup: it discovers the mod category and names every label.</summary>
        internal const string CategoriesUrl = "https://pcvrgamer.net/wp-json/wp/v2/categories?per_page=100";

        /// <summary>The slug of the category the mod pages are filed under.</summary>
        internal const string CategorySlug = "pcvr-mods";

        /// <summary>Post pages are read at this size; WordPress caps <c>per_page</c> at 100.</summary>
        internal const int PageSize = 100;

        /// <summary>Hard ceiling on pages, so a site that starts answering full pages forever cannot spin.</summary>
        internal const int MaxPages = 20;

        /// <summary>Category: a curated mod directory, so it contributes no framework tag.</summary>
        private const string Category = VrModCategories.PcvrGamer;

        /// <summary>
        /// A Steam store app link inside a post body.
        ///
        /// The App ID ends at a non-digit rather than at a <c>/</c>: these links arrive written
        /// by hand, so <c>.../app/430</c> and <c>.../app/430/Whatever_Name</c> are both real, and
        /// requiring the slash silently loses the first. It is a boundary rather than an optional
        /// slash so a run of digits too long to be an App ID still fails to match instead of
        /// yielding its leading ten.
        /// </summary>
        private static readonly Regex SteamAppLink = new Regex(
            @"store\.steampowered\.com/app/(\d{1,10})(?!\d)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private string? _lastContentHash;

        /// <summary>Creates a new PCVR Gamer hub parser.</summary>
        public PcvrGamerHubParser() : base("PcvrGamerHub", "PCVR Gamer", "https://pcvrgamer.net/pcvr-mod-home/")
        {
        }

        /// <inheritdoc />
        public override string? ChangeIdentifier => _lastContentHash;

        /// <inheritdoc />
        public override string? GetCanonicalName(VrModEntry entry)
        {
            return StripVrSuffixes(entry.GameName);
        }

        /// <inheritdoc />
        public override async Task<IEnumerable<VrModEntry>> FetchEntriesAsync()
        {
            var (categoryId, categorySlugs) = await LoadTaxonomyAsync();

            var posts = new List<JsonElement>();
            var fingerprint = new StringBuilder();
            for (var page = 1; page <= MaxPages; page++)
            {
                var url = $"https://pcvrgamer.net/wp-json/wp/v2/posts?categories={categoryId}&per_page={PageSize}&page={page}";
                var json = await FetchStringAsync(url);
                var onThisPage = ParseArray(json, url);
                if (onThisPage.Count == 0)
                    break;

                foreach (var post in onThisPage)
                {
                    posts.Add(post.Clone());

                    // Identity + freshness per post, so the hash changes exactly when a listing
                    // appears, disappears, or is edited - and not when WordPress reorders a feed.
                    fingerprint.Append(ReadString(post, "id")).Append('|')
                        .Append(ReadString(post, "modified_gmt")).Append('|')
                        .Append(ReadString(post, "slug")).Append('\n');
                }

                if (onThisPage.Count < PageSize)
                    break;
            }

            _lastContentHash = ComputeHash(fingerprint.ToString());

            var entries = ParsePosts(posts, categorySlugs, out var titles, out var noTitle, out var appIds, out var ambiguous);

            // Nothing usable is never "the hub has no mods today": this feed is the whole
            // catalogue, so an empty answer means the taxonomy or the shape moved, and a source
            // that returns zero entries is otherwise reported as a healthy scan.
            if (titles == 0)
            {
                throw new InvalidOperationException(posts.Count == 0
                    ? "PCVR Gamer returned no posts under the '" + CategorySlug + "' category - the hub is not empty, so its feed or its taxonomy has changed."
                    : $"PCVR Gamer returned {posts.Count} post(s) and not one of them carried a title - the shape of its feed changed, this did not become an empty source.");
            }

            LogRun($"parsed {titles} post(s) from PCVR Gamer ({CategorySlug}) → {entries.Count} game(s)"
                + $" · {appIds} with a Steam App ID"
                + (ambiguous > 0 ? $" · {ambiguous} skipped as App ID because the post links several games" : string.Empty)
                + (noTitle > 0 ? $" · {noTitle} skipped (no title)" : string.Empty));
            return entries;
        }

        /// <summary>
        /// Fetches the site's categories once: the id of <see cref="CategorySlug"/> plus the slug
        /// of every category, so a post's numeric <c>categories</c> ids can be read back as the
        /// labels the site actually wrote.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The lookup did not answer with the mod category. The hub's listings are filed under
        /// it, so this failing means the taxonomy changed - not that the site has no mods.
        /// </exception>
        private async Task<(int CategoryId, Dictionary<int, string> SlugsById)> LoadTaxonomyAsync()
        {
            var json = await FetchStringAsync(CategoriesUrl);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"PCVR Gamer returned {doc.RootElement.ValueKind} where a JSON array of categories was expected from {CategoriesUrl}.");
            }

            var slugsById = new Dictionary<int, string>();
            var modCategoryId = 0;
            foreach (var category in doc.RootElement.EnumerateArray())
            {
                if (category.ValueKind != JsonValueKind.Object)
                    continue;

                var rawId = ReadString(category, "id");
                if (!int.TryParse(rawId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
                    continue;

                slugsById[id] = ReadString(category, "slug");
                if (string.Equals(slugsById[id], CategorySlug, StringComparison.OrdinalIgnoreCase))
                    modCategoryId = id;
            }

            if (modCategoryId == 0)
            {
                throw new InvalidOperationException(
                    $"PCVR Gamer has no '{CategorySlug}' category any more - the hub either renamed its listings taxonomy or stopped publishing them.");
            }

            return (modCategoryId, slugsById);
        }

        /// <summary>
        /// Parses fetched post objects into one entry per game, deduplicated by name.
        /// </summary>
        /// <param name="posts">Raw post objects, in the order the feed served them.</param>
        /// <param name="categorySlugs">Category id to slug, from <see cref="LoadTaxonomyAsync"/>.
        /// Null, or an id missing from it, contributes no label - it is never guessed.</param>
        /// <param name="titles">Posts that carried a usable title.</param>
        /// <param name="noTitle">Posts skipped for having no usable title.</param>
        /// <param name="appIds">Entries that carry a Steam App ID.</param>
        /// <param name="ambiguous">Entries left without an App ID because their post links several.</param>
        internal static List<VrModEntry> ParsePosts(
            IEnumerable<JsonElement> posts,
            IReadOnlyDictionary<int, string>? categorySlugs,
            out int titles,
            out int noTitle,
            out int appIds,
            out int ambiguous)
        {
            titles = 0;
            noTitle = 0;
            appIds = 0;
            ambiguous = 0;

            var entries = new List<VrModEntry>();
            var seen = new Dictionary<string, VrModEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (var post in posts)
            {
                if (post.ValueKind != JsonValueKind.Object)
                    continue;

                var name = CleanTitle(ReadNestedString(post, "title", "rendered"));
                if (name.Length == 0)
                {
                    noTitle++;
                    continue;
                }
                titles++;

                var key = GroupKey(name);
                if (seen.TryGetValue(key, out var existing))
                {
                    // A second post for the same game: keep the first spelling and the first
                    // per-game page, but do not lose an App ID the other post managed to carry.
                    if (existing.SteamAppId == null)
                    {
                        var second = ReadSingleSteamAppId(post, out var alsoAmbiguous);
                        if (second != null)
                        {
                            existing.SteamAppId = second;
                            appIds++;
                        }
                        if (alsoAmbiguous)
                            ambiguous++;
                    }
                    continue;
                }

                var appId = ReadSingleSteamAppId(post, out var isAmbiguous);
                if (isAmbiguous)
                    ambiguous++;
                if (appId != null)
                    appIds++;

                var entry = new VrModEntry
                {
                    GameName = name,
                    Category = Category,
                    SourceUrl = CleanUrl(ReadString(post, "link")),
                    AdditionalInfo = BuildInfo(post, categorySlugs),
                    SteamAppId = appId,
                };

                seen[key] = entry;
                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// The single Steam App ID a post claims, or null when it claims none or claims several.
        /// </summary>
        private static string? ReadSingleSteamAppId(JsonElement post, out bool ambiguous)
        {
            ambiguous = false;

            var body = ReadNestedString(post, "content", "rendered") + " " + ReadNestedString(post, "excerpt", "rendered");
            string? found = null;
            foreach (Match match in SteamAppLink.Matches(body))
            {
                var id = match.Groups[1].Value;
                if (found == null)
                {
                    found = id;
                    continue;
                }

                if (!string.Equals(found, id, StringComparison.Ordinal))
                {
                    // Two different games linked in one post: the post's title still names one
                    // game, but nothing here proves which one the links belong to.
                    ambiguous = true;
                    return null;
                }
            }

            return found;
        }

        /// <summary>
        /// The info line shown in the review dialog: when the hub last edited the page, plus its
        /// own editorial labels, verbatim and attributed to the site.
        /// </summary>
        private static string BuildInfo(JsonElement post, IReadOnlyDictionary<int, string>? categorySlugs)
        {
            var sb = new StringBuilder();

            // modified_gmt is the only UTC field on the wire; "date" is site-local and carries no
            // offset, so it is not used (see the class summary).
            var when = ReadTimestamp(ReadString(post, "modified_gmt")) ?? ReadTimestamp(ReadString(post, "date_gmt"));
            sb.Append(when.HasValue
                ? "mod page updated " + when.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : "mod page on PCVR Gamer");

            var labels = new List<string>();
            if (categorySlugs != null
                && post.TryGetProperty("categories", out var categories)
                && categories.ValueKind == JsonValueKind.Array)
            {
                foreach (var category in categories.EnumerateArray())
                {
                    // WordPress serves these as numbers; the slug comes from the taxonomy call.
                    // TryGetInt32 rather than GetInt32: a category id is scraped material, and a
                    // value the parser cannot hold must cost this label, not every listing in the
                    // feed - GetInt32 throws on one and takes the whole source down.
                    if (!category.TryGetInt32(out var id) || id <= 0)
                        continue;

                    if (categorySlugs.TryGetValue(id, out var slug)
                        && TryGetEditorialLabel(slug, out var label))
                        labels.Add(label);
                }
            }

            if (labels.Count > 0)
                sb.Append(" · PCVR Gamer says: ").Append(string.Join(", ", labels));

            return sb.ToString();
        }

        /// <summary>
        /// The site's own labels, carried through as quotes rather than translated into the
        /// plugin's facets. Unknown slugs are ignored so a new label cannot invent a claim.
        /// </summary>
        private static bool TryGetEditorialLabel(string? slug, out string label)
        {
            label = string.Empty;
            switch (slug)
            {
                case "official-left-handed-support":
                    label = "official left-handed support";
                    return true;
                case "mrsurviv0r-compatible":
                    label = "MrSurviv0r-compatible installer";
                    return true;
                case "hall-of-fame":
                    label = "hall of fame";
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Decodes the entities WordPress puts in <c>title.rendered</c> and tidies the name.
        /// </summary>
        private static string CleanTitle(string raw)
        {
            var text = UnescapeHtml(ReplaceScanned(raw, @"<[^>]+>", string.Empty));
            return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>Name-collision key: case-folded. <see cref="CleanTitle"/> has already collapsed
        /// the whitespace and decoded the entities, so there is nothing left for this key to fold
        /// (UEVR Hub groups on a raw name and therefore collapses inside its own key).</summary>
        private static string GroupKey(string name) => name.ToLowerInvariant();

        private static string? CleanUrl(string raw)
        {
            var url = UnescapeHtml(raw).Trim();
            return url.Length > 0 ? url : null;
        }

        /// <summary>
        /// Decodes the HTML entities WordPress puts into <c>title.rendered</c>.
        ///
        /// The numeric form matters here rather than being theoretical: the live feed contains
        /// <c>Hogwart&amp;#8217;s Legacy</c>, and an undecoded <c>&amp;#8217;</c> in the middle of a
        /// name is a name no matcher will ever line up with a library entry. Named entities are
        /// listed explicitly; <c>&amp;#NNN;</c> is decoded arithmetically so no future typographic
        /// character in a title has to be added to a table first.
        /// </summary>
        private static string UnescapeHtml(string s)
        {
            s = s.Replace("&amp;", "&");
            s = s.Replace("&lt;", "<");
            s = s.Replace("&gt;", ">");
            s = s.Replace("&quot;", "\"");
            s = s.Replace("&apos;", "'");
            s = s.Replace("&nbsp;", " ");
            return NumericEntities.Replace(s, m =>
            {
                // \d{1,7} tops out below Int32.MaxValue, so this parse cannot throw on anything
                // the regex matched.
                var code = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);

                // Two kinds of number are not characters: the C0 control range, and the surrogate
                // halves (U+D800-U+DFFF) - char.ConvertFromUtf32 throws on those, so a feed that
                // serves one in a title would fail the entire source over a single listing. Left
                // as it arrived, exactly as an unknown named entity is.
                if (code < 32 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF))
                    return m.Value;

                return char.ConvertFromUtf32(code);
            });
        }

        private static readonly Regex NumericEntities = new Regex(
            @"&#(\d{1,7});",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static DateTime? ReadTimestamp(string raw)
        {
            if (raw.Length == 0)
                return null;

            // RoundtripKind alone: combining it with AssumeUniversal/AdjustToUniversal is
            // rejected at runtime by TryParse (see MyUevrParser.ReadProfiles for the same trap).
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when))
                return null;

            return when.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(when, DateTimeKind.Utc)
                : when;
        }

        private static List<JsonElement> ParseArray(string json, string url)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"PCVR Gamer returned {doc.RootElement.ValueKind} where a JSON array of posts was expected from {url}.");
            }

            var items = new List<JsonElement>();
            foreach (var item in doc.RootElement.EnumerateArray())
                items.Add(item.Clone());
            return items;
        }

        private static string ReadString(JsonElement obj, string property)
        {
            if (!obj.TryGetProperty(property, out var value))
                return string.Empty;

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.GetRawText(),
                _ => string.Empty,
            };
        }

        private static string ReadNestedString(JsonElement obj, string property, string inner)
        {
            return obj.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object
                ? ReadString(value, inner)
                : string.Empty;
        }
    }
}
