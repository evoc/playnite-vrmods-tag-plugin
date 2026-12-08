using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Playnite.VRMods
{
    /// <summary>
    /// Parser for the UEVR Hub profile repository: the index the site at
    /// https://uevr-profiles.github.io/ loads from
    /// <c>GET https://raw.githubusercontent.com/uevr-profiles/repo/main/repo.json</c>.
    ///
    /// The file is one entry per published profile (not per game): 726 profiles across 421
    /// games at measurement. This parser folds them to one entry per game, because the plugin
    /// tags games, not files.
    ///
    /// WHY IT IS HERE WHEN MYUEVR ALREADY COVERS UEVR: measured against the plugin's other
    /// sources it adds only ~19 games that MyUEVR does not already have, so it is not a reach
    /// source. It is the fallback for the plugin's largest UEVR source - 205 of its 230 profile
    /// authors also appear in MyUEVR, so it is the same corpus arriving by a second route - and
    /// that route is the cheapest and most stable access in the whole plugin: an ordinary
    /// versioned file on raw.githubusercontent.com, no auth, no JS, no key scraping, nothing
    /// Cloudflare in front of it. If MyUEVR's API ever goes the way of the Firestore endpoint
    /// it replaced, this keeps the UEVR coverage alive.
    ///
    /// ── WHAT THIS PARSER EXPECTS TO PARSE (so a site/layout change is easy to fix) ──
    ///
    ///  A JSON array, one object per profile:
    ///
    ///    {
    ///      "ID": "4b96fbe6-917b-9167-7cf6-8d7ea0e56df8",
    ///      "exeName": "P1348-Win64-Shipping",       ← the process UEVR injects
    ///      "gameName": "1348 Ex Voto",              ← groups profiles into a game
    ///      "authorName": "madmatt1983",
    ///      "createdDate": "2026-03-13T05:25:19Z",   ← ISO 8601 UTC
    ///      "downloadDate": "2026-03-18T00:15:47Z",
    ///      "sourceName": "discord.gg/flat2vr",
    ///      "sourceUrl": "https://discord.com/channels/...",
    ///      "zipHash": "...", "downloadUrl": "...", "description": "..."
    ///    }
    ///
    ///  Nothing here is a Steam App ID, so every entry this source contributes is matched by
    ///  name - which is exactly why it is a fallback and not a replacement for MyUEVR.
    ///  Entries are grouped on the game name compared case-insensitively with runs of
    ///  whitespace collapsed; that deliberately does NOT use NormalizeForMatch, because that
    ///  helper also strips trailing "VR", and a game and its "Game VR" listing are not proven
    ///  to be the same thing.
    ///
    ///  The Discord links are not written as the game's source link. They are a citation for a
    ///  profile, they need a logged-in Discord to open, and Playnite shows them to a user as a
    ///  link about their game.
    ///
    /// ── TEMPORARY FIX (2026-12-05) — how this source is read today ──────────────────
    ///  An undocumented index file of a community repository; the schema can change on any push.
    ///  The block above states what is expected, so the fix is to read the live file again and
    ///  bring this parser in line with it. Nothing here waits on the site for an API.
    /// ────────────────────────────────────────────────────────────────────────────────
    /// </summary>
    public class UevrHubParser : BaseVrModParser
    {
        /// <summary>The repository index the site itself reads.</summary>
        internal const string RepoUrl = "https://raw.githubusercontent.com/uevr-profiles/repo/main/repo.json";

        /// <summary>Framework category: the claim is "a community UEVR profile exists".</summary>
        private const string Category = VrModCategories.UeVr;

        private string? _lastContentHash;

        /// <summary>Creates a new UEVR Hub parser.</summary>
        public UevrHubParser() : base("UevrHub", "UEVR Hub", "https://uevr-profiles.github.io/")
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
            var json = await FetchStringAsync(RepoUrl);
            _lastContentHash = ComputeHash(json);

            var entries = ParseRepo(json, out var profiles, out var noName);
            LogRun($"parsed {profiles} profile(s) from UEVR Hub → {entries.Count} game(s)"
                + (noName > 0 ? $" · {noName} profile(s) skipped (no game name)" : string.Empty));
            return entries;
        }

        /// <summary>
        /// Parses the profile index into one entry per game.
        /// </summary>
        /// <param name="json">The raw JSON array.</param>
        /// <param name="profiles">Profile records seen.</param>
        /// <param name="noName">Profiles skipped for having no usable game name.</param>
        /// <exception cref="InvalidOperationException">
        /// The file is empty, is not a JSON array, or has profiles but not one usable game
        /// name. Each of those is the index changing shape, not the repository going quiet.
        /// </exception>
        internal static List<VrModEntry> ParseRepo(string? json, out int profiles, out int noName)
        {
            profiles = 0;
            noName = 0;

            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("UEVR Hub returned an empty repo.json.");

            using var doc = JsonDocument.Parse(json!);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"UEVR Hub returned {doc.RootElement.ValueKind} where a JSON array of profiles was expected.");
            }

            var games = new Dictionary<string, GameBucket>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();

            foreach (var profile in doc.RootElement.EnumerateArray())
            {
                profiles++;

                if (profile.ValueKind != JsonValueKind.Object)
                    continue;

                var name = ReadString(profile, "gameName").Trim();
                if (name.Length == 0)
                {
                    noName++;
                    continue;
                }

                var key = GroupKey(name);
                if (!games.TryGetValue(key, out var bucket))
                {
                    bucket = new GameBucket(name);
                    games[key] = bucket;
                    order.Add(key);
                }
                bucket.Add(ReadString(profile, "authorName").Trim(), ReadDate(profile, "createdDate"));
            }

            // Nothing usable is never "the repository went quiet": this file is the whole index.
            // An empty array, or one where every profile lost its game name, is the source being
            // broken, and it has to be reported as an error rather than as a source that found
            // nothing - a silent zero lets the scan call this source healthy.
            if (games.Count == 0)
            {
                throw new InvalidOperationException(profiles == 0
                    ? "UEVR Hub returned an empty repo.json - this file is the whole index, so an empty answer means it is broken."
                    : $"UEVR Hub returned {profiles} profile(s) and not one of them carried a game name - the index shape changed, this did not become an empty source.");
            }

            var entries = new List<VrModEntry>(order.Count);
            foreach (var key in order)
            {
                var bucket = games[key];
                entries.Add(new VrModEntry
                {
                    GameName = bucket.DisplayName,
                    Categories = new List<string> { Category },
                    AdditionalInfo = bucket.BuildInfo(),
                });
            }

            return entries;
        }

        /// <summary>
        /// Case-folded, whitespace-collapsed grouping key. Deliberately not
        /// <see cref="BaseVrModParser.NormalizeForMatch"/>, which also strips trailing "VR":
        /// "Foo" and "Foo VR" are not proven to be the same game, and merging them would make a
        /// profile disappear from one of the two names.
        /// </summary>
        private static string GroupKey(string name)
        {
            return string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        private static string ReadString(JsonElement obj, string property)
        {
            return obj.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? (value.GetString() ?? string.Empty)
                : string.Empty;
        }

        private static DateTime? ReadDate(JsonElement obj, string property)
        {
            var raw = ReadString(obj, property);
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

        /// <summary>Per-game roll-up of the profiles that named it.</summary>
        private sealed class GameBucket
        {
            private readonly HashSet<string> _authors = new(StringComparer.OrdinalIgnoreCase);
            private DateTime? _newest;

            public GameBucket(string displayName)
            {
                DisplayName = displayName;
            }

            public string DisplayName { get; }

            public int ProfileCount { get; private set; }

            public void Add(string author, DateTime? created)
            {
                ProfileCount++;
                if (author.Length > 0)
                    _authors.Add(author);
                if (created.HasValue && (!_newest.HasValue || created.Value > _newest.Value))
                    _newest = created;
            }

            public string BuildInfo()
            {
                var sb = new StringBuilder();
                sb.Append(ProfileCount).Append(ProfileCount == 1 ? " UEVR profile" : " UEVR profiles");
                if (_authors.Count > 0)
                    sb.Append(" by ").Append(_authors.Count).Append(_authors.Count == 1 ? " author" : " authors");
                if (_newest.HasValue)
                    sb.Append(", newest ").Append(_newest.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
