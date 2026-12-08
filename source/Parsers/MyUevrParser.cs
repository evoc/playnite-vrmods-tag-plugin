using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Playnite.VRMods
{
    /// <summary>
    /// Parser for the MyUEVR games database (https://myuevr.pages.dev/), read through the
    /// JSON endpoint the site's own client uses:
    /// <c>GET https://myuevr-api.utopland.net/api/games</c>.
    ///
    /// MyUEVR is the largest UEVR source available: one record per Unreal Engine game, each
    /// carrying the community profiles people have published for it. Against the plugin's
    /// other twelve sources it contributes 573 games nobody else lists, and it contains 472
    /// of the 483 Steam App IDs the older UeVR Profiles source publishes plus 520 more games
    /// with profiles - which is why it is the natural successor to that source (its removal
    /// is deliberately a separate decision, see external-references.md).
    ///
    /// WHAT IT ADDS THAT THE OTHER UEVR SOURCES DO NOT: a Steam App ID on 4195 of 4606
    /// records (exact matching instead of name matching), a per-game compatibility verdict,
    /// and a 6DOF / camera perspective on most records.
    ///
    /// ── WHAT THIS PARSER EXPECTS TO PARSE (so a site/layout change is easy to fix) ──
    ///
    ///  A JSON array, one object per game:
    ///
    ///    {
    ///      "appID": 1059220,                          ← number, 0 or absent when unresolved
    ///      "gameName": "'83",                         ← the display name
    ///      "tags": ["Works Well", "6DOF Motion Controls", "Profile"],
    ///      "perspectives": ["First-Person (FPS)"],    ← or "Third-Person"; both are possible
    ///      "profiles": [                              ← the community profiles; empty/absent
    ///        { "author": "pande4360",                    when this game has none
    ///          "creationDate": "2026-06-04T23:58:11Z",  ← ISO 8601 UTC
    ///          "likes": 0 }, ...
    ///      ]
    ///    }
    ///
    ///  The list is emitted only for games that HAVE at least one profile: a record without a
    ///  profile is MyUEVR saying "this is an Unreal game", not "a VR mod exists", and the
    ///  plugin's whole premise is the second claim. 4606 records → 1096 entries. If the
    ///  payload arrives with records but not one profile in them, that is the shape changing
    ///  under us, and it throws rather than reporting a source that found nothing.
    ///
    ///  Facets, mapped only where the claim is unambiguous:
    ///    - tag "6DOF Motion Controls"      → <see cref="VrModEntry.Is6DOF"/>
    ///    - perspective "First-Person (FPS)" → <see cref="VrModEntry.IsFirstPerson"/>
    ///    - perspective "Third-Person"       → <see cref="VrModEntry.IsThirdPerson"/>
    ///  The verdict tags ("Works Perfectly" / "Works Well" / "Works Okay" / "Works Poorly" /
    ///  "Not Working") are deliberately NOT mapped onto the plugin's Quality facet. That facet
    ///  is PCVR Central's grading scale (Native-like / Excellent / Playable / Experimental);
    ///  "Works Well" on a Discord-derived list is a different claim in different words, and
    ///  quietly translating one site's grade into another's is how a user ends up trusting a
    ///  quality label no human ever wrote. The verdict is carried in
    ///  <see cref="VrModEntry.AdditionalInfo"/> instead, in the source's own words.
    ///
    /// ── TEMPORARY FIX (2026-12-05) — how this source is read today ──────────────────
    ///  This is an undocumented endpoint of a community site with no published contract; any
    ///  field can move on a redeploy. The block above states exactly what is expected, so the
    ///  fix is local: read the live payload again and bring this parser in line with what it
    ///  emits now. Nothing here waits on the site for an API.
    /// ────────────────────────────────────────────────────────────────────────────────
    /// </summary>
    public class MyUevrParser : BaseVrModParser
    {
        /// <summary>The single endpoint that returns every game record.</summary>
        internal const string GamesUrl = "https://myuevr-api.utopland.net/api/games";

        /// <summary>
        /// Framework category (drives the "VRMod UEVR" tag). Not a new catalog category: the
        /// claim this source makes is "a community UEVR profile exists for this game", which is
        /// the same claim the existing UEVR tag carries. Minting a second tag for it would
        /// split one fact across two names in the library.
        /// </summary>
        private const string Category = VrModCategories.UeVr;

        /// <summary>
        /// The site's verdict tags, strongest first. Emitted verbatim in
        /// <see cref="VrModEntry.AdditionalInfo"/>; never mapped onto the Quality facet.
        /// </summary>
        private static readonly string[] VerdictTags =
        {
            "Works Perfectly", "Works Well", "Works Okay", "Works OK", "Works Poorly", "Not Working",
        };

        private const string SixDofTag = "6DOF Motion Controls";
        private const string AntiCheatTag = "Anti-Cheat";
        private const string FirstPersonValue = "First-Person (FPS)";
        private const string ThirdPersonValue = "Third-Person";

        private string? _lastContentHash;

        /// <summary>Creates a new MyUEVR parser.</summary>
        public MyUevrParser() : base("MyUevr", "MyUEVR", "https://myuevr.pages.dev/")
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
            var json = await FetchStringAsync(GamesUrl);
            _lastContentHash = ComputeHash(json);

            var entries = ParseGames(json, out var total, out var profiled, out var noName);
            LogRun($"parsed {total} record(s) from MyUEVR · {profiled} with a community profile → emitted {entries.Count}"
                + (noName > 0 ? $" · {noName} skipped (no game name)" : string.Empty));
            return entries;
        }

        /// <summary>
        /// Parses the games payload into one entry per game that has a community profile.
        /// </summary>
        /// <param name="json">The raw JSON array.</param>
        /// <param name="total">Records seen.</param>
        /// <param name="profiled">Records that carried at least one profile.</param>
        /// <param name="noName">Records skipped for having no usable game name.</param>
        /// <returns>The parsed entries, in payload order, deduplicated.</returns>
        /// <exception cref="InvalidOperationException">
        /// The payload is empty, is not a JSON array, or has records but no profile on any of
        /// them - all three are a shape change, and each is reported as a broken source rather
        /// than as "this source found nothing".
        /// </exception>
        internal static List<VrModEntry> ParseGames(string? json, out int total, out int profiled, out int noName)
        {
            total = 0;
            profiled = 0;
            noName = 0;

            var entries = new List<VrModEntry>();
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("MyUEVR returned an empty response.");

            using var doc = JsonDocument.Parse(json!);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"MyUEVR returned {doc.RootElement.ValueKind} where a JSON array of games was expected.");
            }

            var seenAppIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in doc.RootElement.EnumerateArray())
            {
                total++;

                var name = ReadString(game, "gameName").Trim();
                if (name.Length == 0)
                {
                    noName++;
                    continue;
                }

                if (!ReadProfiles(game, out var profileCount, out var newestProfile))
                    continue;
                profiled++;

                var appId = ReadNumber(game, "appID");
                if (appId.Length > 0 && !seenAppIds.Add(appId))
                    continue;
                // Trimmed and case-insensitive: this guard exists to stop one game arriving twice
                // because the site spelled its name with a stray space or a different case, and
                // comparing the raw strings is exactly the case it would miss.
                if (appId.Length == 0 && !seenNames.Add(name))
                    continue;

                var tags = ReadStringList(game, "tags");
                var perspectives = ReadStringList(game, "perspectives");

                entries.Add(new VrModEntry
                {
                    GameName = name,
                    Categories = new List<string> { Category },
                    SteamAppId = appId.Length > 0 ? appId : null,
                    Is6DOF = HasTag(tags, SixDofTag) ? (bool?)true : null,
                    IsFirstPerson = HasTag(perspectives, FirstPersonValue, StringComparer.OrdinalIgnoreCase) ? (bool?)true : null,
                    IsThirdPerson = HasTag(perspectives, ThirdPersonValue, StringComparer.OrdinalIgnoreCase) ? (bool?)true : null,
                    AdditionalInfo = BuildInfo(tags, profileCount, newestProfile),
                });
            }

            // Nothing emitted is never "this source found nothing" for an endpoint that returns
            // the whole catalogue in one call: either it served no records at all, or every record
            // lost the profiles field. Both are the source being broken, and an error row is the
            // honest report of that - a silent zero would let the scan call this source healthy.
            if (profiled == 0)
            {
                throw new InvalidOperationException(total == 0
                    ? "MyUEVR returned no records at all - this endpoint serves the whole catalogue, so an empty answer means it is broken."
                    : $"MyUEVR returned {total} record(s) and not one of them carried a profile - the payload shape changed, this did not become an empty source.");
            }

            return entries;
        }

        /// <summary>
        /// Reads one game's profiles: how many, and the newest creation date among them.
        /// </summary>
        /// <returns>False when the game has no profile at all (then it is not emitted).</returns>
        private static bool ReadProfiles(JsonElement game, out int count, out string? newest)
        {
            count = 0;
            newest = null;
            if (!game.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
                return false;

            DateTime newestAt = DateTime.MinValue;
            foreach (var profile in profiles.EnumerateArray())
            {
                if (profile.ValueKind != JsonValueKind.Object)
                    continue;
                count++;

                // ISO 8601 UTC on the wire. A date that will not parse is not a reason to drop
                // the profile: it only costs the date in the info line.
                //
                // RoundtripKind alone. It cannot be combined with AssumeUniversal /
                // AdjustToUniversal - TryParse rejects that mix with ArgumentException at runtime,
                // and every record here carries a Z-suffixed date, so the combination would have
                // failed the whole source on every live scan while still compiling. RoundtripKind
                // keeps a trailing Z as DateTimeKind.Utc; a value with no offset is unspecified,
                // and the source publishes UTC, so it is labelled as such to keep the "newest"
                // comparison on one timeline.
                var raw = ReadString(profile, "creationDate");
                if (raw.Length == 0)
                    continue;
                if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when))
                {
                    if (when.Kind == DateTimeKind.Unspecified)
                        when = DateTime.SpecifyKind(when, DateTimeKind.Utc);
                    if (when > newestAt)
                    {
                        newestAt = when;
                        newest = when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
            }

            return count > 0;
        }

        /// <summary>
        /// Builds the info line the review dialog shows: the source's own verdict, the profile
        /// count, the newest profile date, and an anti-cheat warning when the game has one -
        /// an online game with anti-cheat is a reason not to inject a profile, and the source
        /// says so, so the user gets told.
        /// </summary>
        private static string? BuildInfo(IReadOnlyList<string> tags, int profileCount, string? newestProfile)
        {
            var sb = new StringBuilder();
            foreach (var verdict in VerdictTags)
            {
                if (HasTag(tags, verdict, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append(verdict);
                    break;
                }
            }

            if (sb.Length > 0) sb.Append(" · ");
            sb.Append(profileCount).Append(profileCount == 1 ? " UEVR profile" : " UEVR profiles");
            if (!string.IsNullOrEmpty(newestProfile))
                sb.Append(", newest ").Append(newestProfile);
            if (HasTag(tags, AntiCheatTag, StringComparer.OrdinalIgnoreCase))
                sb.Append(" · anti-cheat");

            return sb.ToString();
        }

        /// <summary>
        /// Membership test over a source's string list. Written out rather than using
        /// <c>Enumerable.Contains</c>: the Playnite SDK brings a <c>ListExtensions.Contains</c>
        /// overload for "sequence contains sequence" into scope here, which wins the overload
        /// resolution and fails to compile (or, worse, means something else).
        /// </summary>
        private static bool HasTag(IReadOnlyList<string> values, string wanted, StringComparer? comparer = null)
        {
            var cmp = comparer ?? StringComparer.Ordinal;
            for (var i = 0; i < values.Count; i++)
                if (cmp.Equals(values[i], wanted))
                    return true;
            return false;
        }

        private static string ReadString(JsonElement obj, string property)
        {
            return obj.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? (value.GetString() ?? string.Empty)
                : string.Empty;
        }

        /// <summary>
        /// Reads a numeric id as a decimal string. A number that arrives as a JSON string is
        /// still accepted, because that is the difference between matching an App ID and
        /// silently falling back to name matching.
        /// </summary>
        private static string ReadNumber(JsonElement obj, string property)
        {
            if (!obj.TryGetProperty(property, out var value))
                return string.Empty;

            switch (value.ValueKind)
            {
                case JsonValueKind.Number:
                    return value.TryGetInt64(out var n) && n > 0
                        ? n.ToString(CultureInfo.InvariantCulture)
                        : string.Empty;
                case JsonValueKind.String:
                    var s = (value.GetString() ?? string.Empty).Trim();
                    return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                        ? parsed.ToString(CultureInfo.InvariantCulture)
                        : string.Empty;
                default:
                    return string.Empty;
            }
        }

        private static List<string> ReadStringList(JsonElement obj, string property)
        {
            var values = new List<string>();
            if (!obj.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array)
                return values;

            foreach (var item in arr.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) values.Add(s!);
                }

            return values;
        }
    }
}
