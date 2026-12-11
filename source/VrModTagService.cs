using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace Playnite.VRMods
{
    /// <summary>
    /// Core service that orchestrates VR mod tag application across the Playnite library.
    ///
    /// This is the central business logic class of the plugin. It:
    /// 1. Fetches and caches VR mod data from external sources (RototRobot, Flat2VR, UeVR)
    /// 2. Builds indexed lookups for fast game name matching
    /// 3. Matches VR mod entries against the user's Playnite library using Steam IDs and fuzzy name matching
    /// 4. Applies or removes VRMod tags based on match results and user decisions
    /// 5. Manages a decision system (Accepted/Rejected/Pending) for persistent match preferences
    /// 6. Removes stale tags from games that no longer match any VR mod source
    ///
    /// The service is created once during plugin initialization and lives for the duration
    /// of the Playnite session. It implements IDisposable to clean up its cache on shutdown.
    ///
    /// Matching pipeline (for each VR mod entry from each source):
    ///   1. Check Steam App ID match (exact, preferred)
    ///   2. Check normalized name match (Levenshtein similarity >= threshold)
    ///   3. Check user's decision: Accepted -> apply, Rejected -> skip, Pending -> hold for the review
    ///     dialog; a scan without a dialog holds it too, so nothing is ever written unasked
    ///   4. Apply category tag and umbrella "VRMod" tag to matched games
    ///
    /// Caching:
    ///   - Source entries are cached per-source by fetch timestamp (configurable duration)
    ///   - Game index (name/Steam/normalized) is rebuilt each scan for consistency
    ///   - Tags are cached per-scan to avoid redundant database lookups
    /// </summary>
    public class VrModTagService : IDisposable
    {
        private readonly IPlayniteAPI _api;
        private readonly VrModTagSettings _settings;
        private readonly ILogger _logger;
        private readonly VrModSourceRegistry _registry;

        /// <summary>
        /// Hard wall-clock budget for one scan run: all sources, all per-request retries, all
        /// pagination pages. One source can already spend <c>MaxHttpAttempts</c> x the 30 s client
        /// timeout, and the Steam Curator source walks up to <c>MaxCuratorPages</c> pages of one
        /// host, so a slow or hostile set of sources can otherwise hold a scan open for many minutes
        /// with no way out. When the budget fires the run is cancelled, and every source it cancelled
        /// counts as failed so no stale-tag cleanup runs on the strength of a partial scan.
        /// </summary>
        public static readonly TimeSpan DefaultScanWallClockBudget = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Wall-clock budget applied to this service's scan runs (see
        /// <see cref="DefaultScanWallClockBudget"/>). Internal setter is the unit-test seam: the
        /// 10-minute production default cannot be observed in a test, a 300 ms one can.
        /// </summary>
        internal TimeSpan ScanWallClockBudget { get; set; } = DefaultScanWallClockBudget;

        /// <summary>
        /// Cancellation source of the scan currently fetching sources (its own budget plus any caller
        /// token), or null when no scan is fetching. Written/cleared only by
        /// <see cref="FetchAllEnabledSourcesAsync"/>; read by <see cref="CancelCurrentScan"/>.
        /// </summary>
        private System.Threading.CancellationTokenSource? _activeScanCts;

        private const int HashBucketChars = 3;

        /// <summary>
        /// Candidate budget for one listing's suggestion search. A word carried by more games than this
        /// is not a candidate set, it is the library, so that word is not walked: a full scan runs over
        /// a few thousand listings, and a common word ("game", "vr") would otherwise turn the search
        /// into a cross product. Words over the budget are skipped and the listing's next rarest word
        /// is tried, so one listing walks at most (its own words) x (this budget) games. Measured
        /// against the live catalog and this library: 0 of 1 122 listings reach it, so in practice it is
        /// only the guard.
        /// </summary>
        internal const int SuggestionPostingCap = 40;

        private readonly ConcurrentDictionary<string, (DateTime Fetched, List<VrModEntry> Entries)> _sourceCache = new();
        private bool _isDisposed;


        // Normalized name -> EVERY game whose normalized name is that. One normalized name can
        // belong to several Game rows when the same title is imported from multiple stores
        // (e.g. one Epic + one Steam "Alien: Isolation"); matching must return all of them so
        // each store duplicate is independently matched, tagged, and decided (by game Id).
        private ConcurrentDictionary<string, List<Game>>? _gameNameCache;
        private Dictionary<Guid, Game>? _gameIdCache;
        /// <summary>
        /// Steam App ID -> EVERY game that claims it. One App ID can be claimed by several Game rows
        /// (the same title imported twice, a base game and its GOTY re-import): 55 App IDs in one real
        /// library belong to more than one row. A single game per id made all the others unreachable by
        /// App ID while the name index below deliberately returns them all.
        /// </summary>
        private ConcurrentDictionary<string, List<Game>>? _steamCache;
        /// <summary>
        /// Game Id -> the Steam App IDs that game claims. The reverse map above can answer "which game
        /// has this id" but not "which ids does THIS game claim", and refusing a match because the two
        /// sides name different Steam products needs the second question.
        /// </summary>
        private Dictionary<Guid, List<string>>? _gameSteamAppIds;
        private ConcurrentDictionary<string, string>? _normalizedGameCache;
        /// <summary>
        /// Normalized source-catalog entry names, rebuilt per scan. A catalog entry name is one of a
        /// few thousand strings that is compared against every game in the batch, so normalizing it
        /// once per scan instead of once per (entry, game) pair is the difference between a few
        /// milliseconds and a few seconds per scan.
        ///
        /// Concurrent: the memoized key is read from the game-driven paths too, and one of them
        /// (<see cref="VrModMetadataProvider"/>) runs on Playnite's metadata thread, so it can be hit
        /// while a scan is filling this cache. A duplicate compute costs one normalization; a torn
        /// plain Dictionary costs a scan.
        /// </summary>
        private ConcurrentDictionary<string, string>? _normalizedEntryCache;
        private Dictionary<string, Tag>? _tagCache;
        private Dictionary<Guid, Tag>? _tagIdCache;
        private List<(string SourceName, string EntryName)>? _lastUnmatchedEntries;

        /// <summary>
        /// Normalized WORD -> every game whose name carries it, rebuilt per
        /// <see cref="BuildGameIndex"/>.
        ///
        /// The name index buckets by the first <see cref="HashBucketChars"/> normalized characters and
        /// only scores inside a bucket, so two names that agree everywhere except at the front never
        /// meet: "morrowind" sits in bucket <c>mor</c>, "the elder scrolls iii: morrowind goty
        /// edition" in bucket <c>the</c>. Measured on the live catalog against this library, 17 of the
        /// 108 name-containment candidates are unreachable under that rule whatever the score says.
        /// This index is the recall fix, and it feeds suggestions only (see
        /// <see cref="FindSuggestedGames"/>): the auto-apply path still scores inside the buckets.
        /// </summary>
        private ConcurrentDictionary<string, List<Game>>? _gameTokenIndex;

        /// <summary>
        /// <c>"sourceId||listing identity"</c> -> the games a person has confirmed as that listing,
        /// built per <see cref="BuildGameIndex"/> from the saved decisions. Read by
        /// <see cref="FindGamesByIndex"/> so a mapping somebody confirmed once stays a match whatever
        /// the listing is called next, including a pairing the name rules would never produce.
        /// </summary>
        private Dictionary<string, List<(Guid GameId, string DecisionKey)>>? _decidedListingGames;

        /// <summary>
        /// Suggestions the last review pass found (source name, listing name, game name, reason).
        /// Never applied — no tag, no link, no decision. Kept so the run summary can say what a scan
        /// that matched nothing still found worth a look, instead of only listing what it failed on.
        /// </summary>
        private List<(string SourceName, string EntryName, string GameName, string Reason)>? _lastSuggestions;

        /// <summary>
        /// The candidates the last review pass found for listings the matching rules could not assert,
        /// or null when no review pass has run. Pairings for a person to decide, not matches: nothing
        /// here has been applied to the library. Surfaced for the last-run summary and for tests.
        /// </summary>
        public IReadOnlyList<(string SourceName, string EntryName, string GameName, string Reason)>? LastSuggestions => _lastSuggestions;

        // Display names (lowercased) carried by more than one Game row this scan. A row whose
        // name is in this set is a store duplicate; the review grid disambiguates those rows
        // with a " (Store)" suffix. Rebuilt each BuildGameIndex.
        private HashSet<string> _duplicateGameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Playnite game SourceId -> store display name (GameSource.Name, e.g. "Steam"/"Epic"),
        // for the review grid's duplicate disambiguation. Rebuilt each BuildGameIndex.
        private Dictionary<Guid, string> _sourceDisplayName = new Dictionary<Guid, string>();

        // Count of already-accepted matches whose source tags changed since the last accept,
        // computed during RunFullScanAsync. Surfaced to the plugin so the auto-scan notification
        // can tell the user their accepted matches picked up tag changes (6DOF added/removed, etc.).
        private int _changedAcceptedCount;

        // 0 = idle, 1 = a tag-mutating scan (RunFullScanAsync / ScanGameAsync) is in progress.
        // Scans mutate shared state (the tag/index caches) and the non-concurrent SourceStatuses
        // dictionary, so they must never overlap. A coinciding trigger (e.g. the timer/startup
        // scan vs. a manual one) is skipped, not queued — scans are idempotent, so the in-flight
        // one yields the correct state and the next trigger (timer/manual) catches up.
        private int _scanInFlight;

        // New-game detection (OnLibraryUpdated): the set of game Ids known at seed time
        // (SeedKnownGames, called from OnApplicationStarted) plus everything seen since. A game
        // added to the library after seeding is "new" and must be scanned for VR mod tags without
        // waiting for the next full scan. Guarded by _newGameLock (touched from the Playnite
        // OnLibraryUpdated thread and from scan-completion threads).
        //
        // LOCK ORDER: _newGameLock is a LEAF. It is held only for HashSet/queue work on
        // this class's own fields - never while calling Playnite (Database.*), the UI dispatcher, a
        // Timer.Change, network, or logging. Anything Playnite owns is read OUTSIDE the lock and the
        // result merged in afterwards, so a wait inside Playnite's code can never turn into a wait on
        // this lock from another thread. The single-scan gate (_scanInFlight) is an Interlocked flag,
        // not a lock, and is never acquired while _newGameLock is held. The only UI hops in this class
        // (RunOnUiThread) are made from scan threads that hold neither.
        //
        // Take this lock with `using (NewGameLock())`, never `lock (_newGameLock)`: NewGameLock()
        // records the hold per thread, and EnsureUiHopIsSafe - the guard that stops a lock holder
        // from waiting on Playnite's UI thread - only sees holds made through it.
        private readonly object _newGameLock = new object();

        /// <summary>
        /// How many times the current thread holds <c>_newGameLock</c> (0 = not held). ThreadStatic
        /// because the question a UI hop has to answer is per-thread: "is the thread about to wait
        /// on Playnite's dispatcher already holding this lock?". Maintained only by
        /// <see cref="NewGameLock"/> and its release.
        /// </summary>
        [ThreadStatic] private static int _newGameLockDepth;
        private HashSet<Guid>? _knownGameIds;
        // New game Ids awaiting a batch scan. Populated by NotifyLibraryUpdated; drained (and
        // scanned) by TryDrainNewGames, which also runs after EVERY scan completes — so a new game
        // detected while a scan held the single-scan gate is still scanned, never skipped.
        private readonly HashSet<Guid> _pendingNewGameIds = new HashSet<Guid>();

        // Playnite's per-game add/remove events. OnLibraryUpdated is a poor new-game trigger:
        // in Playnite 10 it is raised from exactly one call site (MainViewModelBase.UpdateEmulation
        // Library, the emulator/ROM import), so a game added through "Add game → Manually…", a store
        // integration, the "from installed" wizard or an edit never reaches NotifyLibraryUpdated.
        // Database.Games.ItemCollectionChanged IS raised for every added game, whoever added it,
        // which is what actually finds newly imported moddable games.
        private bool _libraryEventsSubscribed;

        // One add operation can raise the event several times (a wizard import adds dozens of games,
        // Playnite then updates sorting names and metadata per game). Pending Ids are batched, so the
        // burst costs ONE source fetch + ONE scan instead of one per game.
        internal const int DefaultNewGameDebounceMs = 5000;
        private readonly int _newGameDebounceMs;
        private Timer? _newGameDebounceTimer;

        /// <summary>
        /// Above this many games in one debounced batch, handle the batch with ONE entry-driven
        /// full library scan instead of one per-game scan. The per-game path walks the entire source
        /// catalog once per game; the full scan walks it once for the whole library.
        ///
        /// This is a SCOPE threshold, not a performance calibration (task 223, owner decision
        /// 2026-12-08, option c). The offline measurement that first picked 20 used a fabricated
        /// catalog; re-measured on the real one (4029 snapshot entries over the dev library,
        /// ScanRouteBench) the entry-driven scan only becomes the cheaper route from about 250-350
        /// renamed games, so batches of 21..~250 pay roughly 330% more wall-clock for the same
        /// batch. The constant stays because what it buys is scope: a full scan refreshes the whole
        /// library, so a bulk rename also fixes stale tags elsewhere, while the per-game route
        /// touches only the batch. Wall-clock is the accepted price of that refresh. The crossover
        /// scales with catalog size, so no static constant tracks it; if wall-clock ever matters
        /// more than that refresh, compute the cutoff from the entry count at drain time.
        /// </summary>
        internal const int MaxPerGameScanBatch = 20;

        /// <summary>
        /// Acquires the single-scan gate; returns a lease that releases it on disposal, or null if
        /// a scan is already in progress (the caller should then skip). See <see cref="_scanInFlight"/>.
        /// </summary>
        private ScanGateLease? TryBeginScan()
        {
            if (Interlocked.Exchange(ref _scanInFlight, 1) == 1)
            {
                _logger.Warn("VRMod Tag Service: a scan is already in progress; skipping this one (concurrent scans are serialized to protect the shared tag/index state). ");
                return null;
            }
            ScanStateChanged?.Invoke(this, EventArgs.Empty);
            return new ScanGateLease(this);
        }

        /// <summary>
        /// True while the single-scan gate is held, by any trigger - settings, menu, startup,
        /// scheduled. The settings view model binds to it, so a background scan is visible in the
        /// UI and a second scan is refused while one runs.
        /// </summary>
        public bool IsScanRunning => Volatile.Read(ref _scanInFlight) == 1;

        /// <summary>
        /// Raised when the single-scan gate is taken or released, on the thread that held it.
        /// The plugin forwards it to the settings view model, which marshals to the UI thread
        /// (indicator, command gating, row refresh); nothing here assumes a UI.
        /// </summary>
        public event EventHandler? ScanStateChanged;

        /// <summary>
        /// Test seam: flips the gate and raises the same event the real paths raise, so the
        /// view-model wiring can be tested without a library, a network or a scan.
        /// </summary>
        internal void SetScanInFlightForTests(bool value)
        {
            Volatile.Write(ref _scanInFlight, value ? 1 : 0);
            ScanStateChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Task 230 corroboration oracle: the in-scan union of App ID to names - the library's
        /// games (via their Steam links) plus the entries every fetched source carries. An App ID
        /// absent from both is uncorroborated by design: the pairing gate then audits instead of
        /// attaching. No new network call - a scan already holds both halves.
        /// </summary>
        internal IReadOnlyList<string> AppidToNames(string appId)
        {
            if (string.IsNullOrEmpty(appId))
                return Array.Empty<string>();

            var names = new List<string>();
            var gameIds = _gameSteamAppIds;
            var gameIdCache = _gameIdCache;
            if (gameIds != null && gameIdCache != null)
            {
                foreach (var kv in gameIds)
                {
                    if (kv.Value.Contains(appId) &&
                        gameIdCache.TryGetValue(kv.Key, out var game) &&
                        game.Name is not null)
                    {
                        names.Add(game.Name);
                    }
                }
            }

            var sourceCache = _sourceCache;
            if (sourceCache != null)
            {
                foreach (var kv in sourceCache)
                {
                    foreach (var entry in kv.Value.Entries)
                    {
                        if (string.Equals(entry.SteamAppId, appId, StringComparison.Ordinal) &&
                            entry.GameName is not null)
                        {
                            names.Add(entry.GameName);
                        }
                    }
                }
            }

            return names;
        }

        private void ReleaseScanGate()
        {
            Interlocked.Exchange(ref _scanInFlight, 0);
            ScanStateChanged?.Invoke(this, EventArgs.Empty);
            // New games may have been detected while this scan held the gate (their batch scan was
            // gate-skipped, or OnLibraryUpdated fired mid-scan). They must still be scanned, so
            // drain after the gate frees. No-op when nothing is pending.
            TryDrainNewGames();
        }

        /// <summary>Releases the single-scan gate exactly once, even on a throwing scan.</summary>
        private sealed class ScanGateLease : IDisposable
        {
            private readonly VrModTagService _owner;
            private bool _released;
            public ScanGateLease(VrModTagService owner) => _owner = owner;
            public void Dispose()
            {
                if (_released) return;
                _released = true;
                _owner.ReleaseScanGate();
            }
        }

        public VrModTagService(IPlayniteAPI api, VrModTagSettings settings, ILogger logger, VrModSourceRegistry registry,
            int newGameDebounceMs = DefaultNewGameDebounceMs)
        {
            _api = api;
            _settings = settings;
            _logger = logger;
            _registry = registry;
            _newGameDebounceMs = newGameDebounceMs > 0 ? newGameDebounceMs : DefaultNewGameDebounceMs;
        }

        public VrModTagSettings Settings => _settings;

        /// <summary>
        /// The registered data sources (read-only). Exposed so the metadata provider can look up a
        /// source's display name for the source links it offers.
        /// </summary>
        public VrModSourceRegistry SourceRegistry => _registry;

        /// <summary>
        /// The number of already-accepted matches whose source tags changed since the last accept,
        /// from the most recent full scan. The auto-scan notification uses this to tell the user
        /// their accepted matches picked up tag changes (e.g. 6DOF added or removed).
        /// </summary>
        public int ChangedAcceptedCount => _changedAcceptedCount;
        private TimeSpan CacheDuration => TimeSpan.FromMinutes(_settings.CacheDurationMinutes);

        private string SafeLogText(string text)
        {
            var safe = text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
            return safe;
        }



        /// <returns>The entries, plus a flag reporting whether a network fetch happened
        /// (false = served from the in-memory cache, so no politeness delay is needed).</returns>
        private async Task<(List<VrModEntry> Entries, bool Fetched)> GetEntriesAsync(IVrModSource source)
        {
            var cacheKey = source.SourceId;
            if (_sourceCache.TryGetValue(cacheKey, out var cached) &&
                (DateTime.UtcNow - cached.Fetched) < CacheDuration)
            {
                _logger.Info($"VRMod Tag Service: Cache hit for {source.DisplayName}.");
                return (cached.Entries, false);
            }

            _logger.Info($"VRMod Tag Service: Cache miss or expired. Fetching from {source.DisplayName}...");
            var entries = await source.FetchEntriesAsync();
            var entryList = entries.ToList();
            // Uniform guarantee for EVERY source: one entry per game, union of features
            // (BaseVrModParser.MergeDuplicateGames). A source that lists the same game more
            // than once (e.g. once per category — the RototRobot site does) would otherwise
            // yield duplicate entries sharing one per-mapping decision key, whose changed-tag
            // baseline ping-pongs between their tag sets (spurious "Changed" rows). Parsers
            // may already merge (RototRobot does, so its parse output is already one entry
            // per game); for an already-merged list this is a no-op.
            var mergedList = BaseVrModParser.MergeDuplicateGames(entryList);
            if (mergedList.Count < entryList.Count)
            {
                var mergedCount = entryList.Count - mergedList.Count;
                entryList = mergedList;
                var line = $"Merged {mergedCount} duplicate game listing(s) (same game listed more than once) into one entry per game (union of features)";
                if (source.RunLog is { } runLog && runLog.Count < BaseVrModParser.MaxRunLogLines)
                    runLog.Add(line);
            }
            // Entries are the only place scraped category/quality/motion text gets turned into tag
            // names, so the vocabulary check happens once, here, before anything downstream can use it.
            DropUnknownFeatureValues(entryList, source);
            _sourceCache[cacheKey] = (DateTime.UtcNow, entryList);
            InvalidateEntryIndex();
            _logger.Info($"VRMod Tag Service: {source.DisplayName} returned {entryList.Count} entries (cached).");
            return (entryList, true);
        }

        /// <summary>
        /// Drops category / quality / motion values that are not in the plugin's tag vocabulary (see
        /// <see cref="VrModCategories.IsKnownTagValue"/>), and records what was dropped in the source's
        /// run log.
        ///
        /// Those three lists are what tag names are built from ("VRMod {value}"), and they are filled
        /// from text a website wrote. Every parser today maps that text onto a known value before
        /// returning it, so this changes nothing about the current sources — it is the guard that keeps
        /// the next parser, or a source that renames a category on its site, from writing that text into
        /// the user's library as a tag. It runs here, at the one place every source's entries enter the
        /// service, rather than in each of the places that later builds a tag name. Dropped values are
        /// reported instead of skipped quietly: a source renaming its categories on its site would
        /// otherwise look like games quietly losing their category tags.
        /// </summary>
        private void DropUnknownFeatureValues(List<VrModEntry> entries, IVrModSource source)
        {
            var dropped = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
                foreach (var value in VrModCategories.UnknownTagValues(entry))
                    dropped.Add(value);
            if (dropped.Count == 0)
                return;

            foreach (var entry in entries)
            {
                entry.Categories.RemoveAll(v => !VrModCategories.IsKnownTagValue(v));
                entry.Qualities.RemoveAll(v => !VrModCategories.IsKnownTagValue(v));
                entry.Motions.RemoveAll(v => !VrModCategories.IsKnownTagValue(v));
                entry.Statuses.RemoveAll(v => !VrModCategories.IsKnownTagValue(v));
            }

            // The dropped text is untrusted page content, so it is logged the way every other scraped
            // string is: control characters escaped, and only a sample of it.
            var sample = string.Join(", ", dropped.Take(8).Select(SafeLogText));
            var more = dropped.Count > 8 ? $" (+{dropped.Count - 8} more)" : "";
            var line = $"Ignored {dropped.Count} value(s) outside the tag vocabulary: {sample}{more}";
            _logger.Warn($"VRMod Tag Service: {line} (source '{source.DisplayName}').");
            if (source.RunLog is { } runLog && runLog.Count < BaseVrModParser.MaxRunLogLines)
                runLog.Add(line);
        }

        /// <summary>
        /// Fetches entries from all enabled sources in parallel with per-source isolation: a source
        /// that throws (network error, timeout, parse failure) is marked red in the source
        /// statuses and contributes nothing; the other sources proceed.
        ///
        /// Returns the combined entries and how many sources failed. The failure count is the
        /// callers' gate for stale-tag removal: while any source failed this scan, we cannot tell
        /// whether a game is genuinely no longer listed or was simply covered by a source that
        /// failed, so removing tags would be data loss. Callers must skip stale removal whenever
        /// the failure count is non-zero.
        /// </summary>
        /// <summary>
        /// The non-catalog category tag names an entry yields (e.g. "VRMod UEVR"), joined for a
        /// scan log. A multi-category entry lists all of its category tags.
        /// </summary>
        private static string EntryCategoryTags(VrModEntry entry)
            => string.Join(", ", entry.Categories.Where(c => !VrModCategories.IsCatalogCategory(c)).Select(VrModCategories.TagNameFor));

        /// <summary>
        /// Cancels the scan that is currently fetching sources: its in-flight requests, its retries
        /// and its pagination stop at the next opportunity. No-op when no scan is fetching.
        /// Wired to the progress window's Cancel button (Playnite's
        /// <c>GlobalProgressActionArgs.CancelToken</c>) and available to tests.
        /// </summary>
        public void CancelCurrentScan()
        {
            _activeScanCts?.Cancel();
        }

        /// <summary>
        /// Fetches every enabled source concurrently.
        /// <paramref name="cancellationToken"/> is caller cancellation for this run (the manual scan
        /// passes the progress window's Cancel token). It is combined with
        /// <see cref="ScanWallClockBudget"/>: whichever fires first cancels the run, and every
        /// source's <c>ScanToken</c> is set to the combined token so its own request retries and
        /// pagination loops stop too.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "One source failing - including a bug inside that source's parser - is recorded against that source and must not end the scan.")]
        private async Task<(ConcurrentDictionary<string, ConcurrentBag<VrModEntry>> Entries, int FailedSources, System.Collections.Concurrent.ConcurrentBag<string> SucceededSourceIds)> FetchAllEnabledSourcesAsync(string trigger, System.Threading.CancellationToken cancellationToken = default)
        {
            var allEntries = new ConcurrentDictionary<string, ConcurrentBag<VrModEntry>>();
            var failedSources = 0;
            var succeededSourceIds = new System.Collections.Concurrent.ConcurrentBag<string>();
            var sourcesList = _registry.GetEnabledSources().ToList();

            // Cancellable + bounded scan run: caller token (progress-window Cancel) combined with the
            // wall-clock budget, handed to every source so their retries/pagination stop as well.
            using var scanCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            scanCts.CancelAfter(ScanWallClockBudget);
            _activeScanCts = scanCts;
            foreach (var source in sourcesList)
                source.ScanToken = scanCts.Token;

            // One fresh in-memory debug log per source for this run (the settings "Last run"
            // view). The parsers append every web request they make (URL, HTTP status code,
            // body size, elapsed time) and every per-game extraction problem; the service
            // appends the run's milestones. UpdateSourceStatus copies the list into
            // SourceStatus.LastRunLog when the run completes.
            var runLogs = new Dictionary<string, List<string>>();
            foreach (var source in sourcesList)
            {
                var log = new List<string> { $"Run started ({trigger})" };
                runLogs[source.SourceId] = log;
                source.RunLog = log;
            }

            var fetchTasks = sourcesList.Select(async source =>
            {
                var runLog = runLogs[source.SourceId];
                try
                {
                    var needFetch = HasSourceChanged(source);
                    if (needFetch)
                    {
                        _logger.Info($"VRMod Tag Service: Fetching from {source.DisplayName} (source changed).");
                    }
                    else
                    {
                        _logger.Info($"VRMod Tag Service: Source {source.DisplayName} unchanged. Using cached data.");
                    }

                    var (sourceEntries, fetched) = await GetEntriesAsync(source);
                    runLog.Add(fetched
                        ? $"Fetched {sourceEntries.Count} entries"
                        : "Cache hit - entries served from the in-memory cache (no fetch this run)");
                    // Found counts (the "Last run" view): what this run's entries carry, independent
                    // of matching/review/apply — an entry with at least one applicable tag, and an
                    // entry with a source deep link.
                    int tagsFound = 0;
                    int linksFound = 0;
                    foreach (var entry in sourceEntries)
                    {
                        entry.SourceId = source.SourceId;
                        if (entry.AppliedTagNames.Count > 0)
                            tagsFound++;
                        if (!string.IsNullOrWhiteSpace(entry.SourceUrl))
                            linksFound++;
                        var bag = allEntries.GetOrAdd(source.SourceId, _ => new ConcurrentBag<VrModEntry>());
                        bag.Add(entry);
                    }
                    succeededSourceIds.Add(source.SourceId);
                    UpdateSourceStatus(source, true, null, sourceEntries.Count, runLog, tagsFound, linksFound);
                    // Politeness pause only when this source actually hit the network; a
                    // cache hit did no I/O and must not add latency to the scan.
                    if (fetched)
                        await Task.Delay(500);
                }
                catch (System.OperationCanceledException ex)
                {
                    // Cancelled with the scan (user Cancel or the wall-clock budget). Counted as a
                    // failed source ON PURPOSE: the caller then skips stale-tag removal and link
                    // reconciliation rather than acting on a half-finished scan.
                    System.Threading.Interlocked.Increment(ref failedSources);
                    bool cancelledScan = scanCts.IsCancellationRequested;
                    runLog.Add(cancelledScan ? "CANCELLED: scan was cancelled" : $"FAILED: {ex.Message}");
                    _logger.Info($"VRMod Tag Service: {source.DisplayName} {(cancelledScan ? "cancelled with the scan" : "failed")}: {ex.Message}");
                    UpdateSourceStatus(source, false, cancelledScan ? "Scan cancelled." : ex.Message, 0, runLog);
                }
                catch (Exception ex)
                {
                    System.Threading.Interlocked.Increment(ref failedSources);
                    runLog.Add($"FAILED: {ex.Message}");
                    _logger.Error($"VRMod Tag Service: Error fetching from {source.DisplayName}: {ex.Message}");
                    UpdateSourceStatus(source, false, ex.Message, 0, runLog);
                }
            });

            try
            {
                await Task.WhenAll(fetchTasks);
            }
            finally
            {
                // The token belongs to this run only: a source keeps no reference to a disposed
                // cancellation source between scans (its ScanToken goes back to "no cancellation").
                foreach (var source in sourcesList)
                    source.ScanToken = System.Threading.CancellationToken.None;
                _activeScanCts = null;
            }

            return (allEntries, failedSources, succeededSourceIds);
        }

        public void RefreshCache()
        {
            _sourceCache.Clear();
            InvalidateEntryIndex();
            _logger.Info("VRMod Tag Service: Cache cleared.");
        }

        public void ClearSourceCache(string sourceId)
        {
            _sourceCache.TryRemove(sourceId, out _);
            InvalidateEntryIndex();
            _logger.Info($"VRMod Tag Service: Cache cleared for source '{sourceId}'.");
        }

        public bool HasSourceChanged(IVrModSource source)
        {
            var currentId = source.ChangeIdentifier;
            if (string.IsNullOrEmpty(currentId))
                return true;

            if (_settings.SourceStatuses == null)
                return true;

            _settings.SourceStatuses.TryGetValue(source.SourceId.ToLowerInvariant(), out var status);
            var storedId = status?.LastChangeId;
            return currentId != storedId;
        }

        public void UpdateSourceStatus(IVrModSource source, bool success, string? error = null, int entryCount = 0, List<string>? runLog = null, int tagsFound = 0, int linksFound = 0)
        {
            if (_settings.SourceStatuses == null)
                _settings.SourceStatuses = new Dictionary<string, SourceStatus>();

            var key = source.SourceId.ToLowerInvariant();
            if (!_settings.SourceStatuses.ContainsKey(key))
                _settings.SourceStatuses[key] = new SourceStatus { DisplayName = source.DisplayName };

            var status = _settings.SourceStatuses[key];
            status.LastScanTime = DateTime.UtcNow;
            status.LastResult = success;
            status.LastError = error;
            status.LastEntryCount = entryCount;
            status.LastChangeId = source.ChangeIdentifier;
            // The found counts (what this run's entries carry: at least one applicable tag / a
            // source deep link). A failed or empty scan reports 0 for both.
            status.LastTagCount = tagsFound;
            status.LastLinkCount = linksFound;
            // Keep the run's debug log (the settings "Last run" view). The service passes the
            // run's list; a null (e.g. a direct test call) leaves the previous log untouched.
            if (runLog != null)
                status.LastRunLog = new List<string>(runLog);
        }

        /// <summary>
        /// Appends the apply-phase milestone line to a source's run log (the "Last run" view)
        /// and records the applied counts for the dialog's "found (applied)" boxes. Called
        /// once per successfully-fetched source - also with 0/0, so a run that applied
        /// nothing (e.g. every match still pending review) says so explicitly instead of the
        /// line being absent. Sources that failed the fetch have no line - the FAILED line is
        /// their terminal line. No-op when the source has no status (defensive; a failed fetch
        /// never reaches here).
        /// </summary>
        private void RecordSourceRunCounts(string sourceId, int tagCount, int linkCount)
        {
            if (_settings.SourceStatuses == null)
                return;
            var key = sourceId.ToLowerInvariant();
            if (_settings.SourceStatuses.TryGetValue(key, out var status))
            {
                status.LastTagCountApplied = tagCount;
                status.LastLinkCountApplied = linkCount;
                status.LastRunLog.Add($"Apply: {tagCount} tag(s) applied, {linkCount} source link(s) ensured");
            }
        }

        /// <summary>
        /// Per-source tag/link counts accumulated during one scan's apply-loop, for the "last
        /// run log" dialog. <see cref="Tags"/> is the category/facet tags applied;
        /// <see cref="AcceptedGames"/> is the set of games with a saved-accepted match (the
        /// source-link candidates, deduped by game so a source listing a game twice counts once).
        /// </summary>
        private sealed class SourceRunStats
        {
            public int Tags;
            public readonly HashSet<Guid> AcceptedGames = new HashSet<Guid>();
        }

        private void BuildGameIndex()
        {
            _gameNameCache = new ConcurrentDictionary<string, List<Game>>();
            _gameIdCache = new Dictionary<Guid, Game>();
            _steamCache = new ConcurrentDictionary<string, List<Game>>(StringComparer.Ordinal);
            _gameSteamAppIds = new Dictionary<Guid, List<string>>();
            _normalizedGameCache = new ConcurrentDictionary<string, string>();
            _normalizedEntryCache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            _tagCache = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
            _tagIdCache = new Dictionary<Guid, Tag>();
            _gameTokenIndex = new ConcurrentDictionary<string, List<Game>>(StringComparer.Ordinal);
            _duplicateGameNames = BuildDuplicateGameNames();
            _sourceDisplayName = BuildSourceDisplayNameMap();

            foreach (var game in _api.Database.Games)
            {
                var normalizedName = NormalizeForMatchFast(game.Name);
                var list = _gameNameCache.GetOrAdd(normalizedName, _ => new List<Game>());
                list.Add(game);
                _gameIdCache[game.Id] = game;
                _normalizedGameCache.TryAdd(game.Id.ToString(), normalizedName);

                // Filed a second time under the name a catalog uses for the same product, when its own
                // name ends in re-release wording: 'Tomb Raider: Game of the Year Edition' is also filed
                // under 'tomb raider'. A listing that writes the short name then reaches every store copy
                // of the product it names, and a listing that writes the long name still finds it by that.
                var editionTail = EditionTailVariant(normalizedName);
                if (editionTail != null)
                    _gameNameCache.GetOrAdd(editionTail, _ => new List<Game>()).Add(game);

                // What this game IS in Steam terms, computed once per game: its store links, plus the
                // provider id the Steam library integration wrote when it imported the game. Both sides
                // are canonical digits, so they compare against each other and against a source entry's
                // App ID without either side guessing about slashes, slugs, tracking parameters or
                // leading zeros.
                var gameAppIds = ComputeGameSteamAppIds(game);
                if (gameAppIds.Count > 0)
                {
                    _gameSteamAppIds[game.Id] = gameAppIds;
                    foreach (var appId in gameAppIds)
                        _steamCache.GetOrAdd(appId, _ => new List<Game>()).Add(game);
                }

                // Word -> game. A name can carry the same word twice ("Warling Warling"); the posting
                // list holds the game once so a candidate is never classified twice.
                foreach (var token in VrModNameMatcher.TokenizeForMatch(game.Name).Distinct())
                {
                    var posting = _gameTokenIndex.GetOrAdd(token, _ => new List<Game>());
                    if (!posting.Contains(game))
                        posting.Add(game);
                }
            }

            _decidedListingGames = BuildDecidedListingIndex();
        }

        /// <summary>
        /// The saved decisions indexed by LISTING instead of by game: <c>"sourceId||identity"</c> ->
        /// the games somebody confirmed as that listing. The settings store a decision under a key
        /// that already carries both halves (<see cref="VrModNameMatcher.MakeDecisionKey"/>: source id,
        /// the listing's identity component, the game id), so this is that key cut at its last
        /// separator, and the game id is what the game-id cache resolves it back to.
        ///
        /// Accepted decisions only. A Rejected mapping is a refusal to match and a Pending one is a
        /// question, neither of which is evidence that a game is a listing. Rebuilt per index build
        /// because a decision made in the review dialog has to reach the next scan's matching.
        /// </summary>
        private Dictionary<string, List<(Guid GameId, string DecisionKey)>> BuildDecidedListingIndex()
        {
            var index = new Dictionary<string, List<(Guid GameId, string DecisionKey)>>(StringComparer.Ordinal);
            foreach (var stored in _settings.SnapshotMatchDecisions())
            {
                if (!Enum.TryParse(stored.Value, out MatchDecision decision) || decision != MatchDecision.Accepted)
                    continue;

                var cut = stored.Key.LastIndexOf("||", StringComparison.Ordinal);
                if (cut <= 0 || cut + 2 >= stored.Key.Length)
                    continue;
                var listingPart = stored.Key.Substring(0, cut);
                if (!Guid.TryParse(stored.Key.Substring(cut + 2).Trim('{', '}'), out var gameId))
                    continue;

                if (!index.TryGetValue(listingPart, out var games))
                    index[listingPart] = games = new List<(Guid, string)>();
                games.Add((gameId, stored.Key));
            }
            return index;
        }

        /// <summary>
        /// Every identity component this listing could have been filed under, current shape first:
        /// its stable identity component (what this plugin writes today), its page (what it wrote before
        /// a source started publishing a Steam App ID for it, which is what sits in the settings file of
        /// anybody whose listings gained ids at the last upgrade), and its raw display name (what it
        /// wrote before keys carried any identity at all).
        ///
        /// A saved decision is only worth having if the scan can FIND it, and the scan does not get to
        /// choose which version wrote the file. Both readers of "did somebody already decide about this
        /// listing" - the decision lookup and the decided-mapping index - go through this one list, so a
        /// shape one of them knows is not a shape the other silently misses: a missed shape is an
        /// accepted mapping back in review, and a game losing the tags and the deep link that Accept
        /// bought.
        /// </summary>
        private static List<string> ListingIdentitiesFiledUnder(VrModEntry entry)
        {
            var current = entry.DecisionKeyComponent;
            var identities = new List<string>(3) { current };

            var urlComponent = entry.UrlDecisionComponent;
            if (!string.IsNullOrEmpty(urlComponent)
                && !string.Equals(urlComponent, current, StringComparison.Ordinal))
                identities.Add(urlComponent!);

            var name = entry.GameName ?? string.Empty;
            if (!string.IsNullOrEmpty(name)
                && !string.Equals(name, current, StringComparison.Ordinal))
                identities.Add(name);

            return identities;
        }

        private static List<string> StoredListingKeys(VrModEntry entry)
        {
            var sourceId = entry.SourceId ?? string.Empty;
            var keys = new List<string>(3);
            foreach (var identity in ListingIdentitiesFiledUnder(entry))
                keys.Add($"{sourceId}||{identity}");
            return keys;
        }

        /// <summary>
        /// Whether somebody already decided this exact listing/game pair, under either key shape (see
        /// <see cref="StoredListingKeys"/>). Used to keep a decided pair out of the suggestion list:
        /// an Accepted pair is already a row through the restored mapping, a Rejected one is not
        /// asked about again.
        /// </summary>
        private bool HasStoredDecision(VrModEntry entry, Guid gameId)
        {
            foreach (var listingKey in StoredListingKeys(entry))
            {
                if (_settings.TryGetDecisionByKey($"{listingKey}||{gameId:D}", out _))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The display names (lowercased) carried by more than one Game row this scan — i.e.
        /// store duplicates of the same title. The review grid disambiguates a row whose name is
        /// in this set with a " (Store)" suffix; unique names stay plain.
        /// </summary>
        private HashSet<string> BuildDuplicateGameNames()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in _api.Database.Games)
            {
                var name = game.Name ?? string.Empty;
                counts.TryGetValue(name, out var count);
                counts[name] = count + 1;
            }
            var dupes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in counts)
                if (kv.Value > 1)
                    dupes.Add(kv.Key);
            return dupes;
        }

        /// <summary>
        /// Maps each Playnite game SourceId to its store display name (GameSource.Name, e.g.
        /// "Steam"/"Epic") for the review grid's duplicate disambiguation. Empty when the
        /// database exposes no sources.
        /// </summary>
        private Dictionary<Guid, string> BuildSourceDisplayNameMap()
        {
            var map = new Dictionary<Guid, string>();
            var sources = _api.Database.Sources;
            if (sources == null)
                return map;
            foreach (var source in sources)
            {
                if (source != null)
                    map[source.Id] = source.Name ?? string.Empty;
            }
            return map;
        }

        /// <summary>
        /// The display text for a game in the review grid: the name as-is, with the store
        /// source in brackets ("Alien: Isolation (Steam)") only when the same name is shared by
        /// more than one game (a multi-store duplicate). A unique name is shown unchanged.
        /// </summary>
        private string GetGameDisplayName(Game game)
        {
            if (game == null)
                return string.Empty;
            if (!_duplicateGameNames.Contains(game.Name))
                return game.Name;
            if (game.SourceId != Guid.Empty && _sourceDisplayName.TryGetValue(game.SourceId, out var sourceName) && !string.IsNullOrEmpty(sourceName))
                return $"{game.Name} ({sourceName})";
            return game.Name;
        }

        /// <summary>
        /// Fast single-pass name normalization: strip VR suffixes, lowercase, map '-'/'_'
        /// to ' ', drop '.', collapse space runs, trim - then fold accents and rewrite series
        /// ordinals. Produces the SAME output as
        /// <see cref="VrModNameMatcher.Normalize"/> — locked by the
        /// <c>NormalizeForMatchFast_MatchesCanonicalNormalize</c> differential test, which is run
        /// over names carrying accents, ordinals and doubled spaces, not only plain ASCII.
        /// Deliberately a single StringBuilder pass (no intermediate string allocations)
        /// because it runs in hot loops (per game in BuildGameIndex, per entry in
        /// FindGameByIndex). Do NOT delegate to <see cref="VrModNameMatcher.Normalize"/>
        /// (adds allocations to the hot path) or replace with it (changes the hot path's
        /// per-char lowercasing). The differential test is the intended "consolidation":
        /// it locks the two to agreement without a perf/behaviour regression.
        ///
        /// The two steps that cannot be done in one pass are gated so the hot path stays
        /// allocation-free for an ordinary name: folding runs only when a character above ASCII
        /// was seen, and ordinal rewriting runs only when a token of roman letters exists
        /// (<see cref="VrModNameMatcher.CanonicalizeOrdinals"/> returns its argument unchanged
        /// otherwise, without splitting).
        /// </summary>
        internal static string NormalizeForMatchFast(string name)
        {
            name = VrModNameMatcher.StripVrSuffixes(name);
            var sb = new StringBuilder(name.Length);
            var sawNonAscii = false;
            foreach (var ch in name)
            {
                if (ch == '-' || ch == '_')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                        sb.Append(' ');
                }
                else if (ch == '.')
                {
                    // Deleted, not spaced: the dotted-initial titles (Q.U.B.E., S.T.A.L.K.E.R.)
                    // only reach their own name this way - see VrModNameMatcher.Normalize.
                }
                else if (ch == ' ')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                        sb.Append(' ');
                }
                else
                {
                    if (ch > '\u007f')
                        sawNonAscii = true;
                    sb.Append(char.ToLowerInvariant(ch));
                }
            }

            var key = sb.ToString().Trim();
            if (sawNonAscii)
            {
                // The fold cannot happen inside the pass, so it has to redo what it can un-separate: a
                // combining mark standing between two spaces is dropped by the fold and leaves exactly
                // the hole CollapseSpaces exists to close. Re-collapsing keeps this path equal to
                // Normalize for accented names; an ASCII name never comes here at all.
                key = VrModNameMatcher.CollapseSpaces(VrModNameMatcher.FoldDiacritics(key));
            }

            return VrModNameMatcher.CanonicalizeOrdinals(key);
        }

        /// <summary>
        /// The EXTRA key a name is also compared by when it ends in re-release wording - see
        /// <see cref="VrModNameMatcher.StripEditionTail"/> for the word list, why it is a tail and not a
        /// word-level strip, and the pairs it was measured against. Library names are the side that
        /// carries this wording: 150 of 2 520 real library names, against 5 of 695 real catalog headings
        /// (an out-of-repo A/B harness, run over this library and the live catalog headings).
        ///
        /// null when the name has no such tail - 94 % of the library names measured here - which is how
        /// the extra comparison stays free where there is nothing to gain.
        ///
        /// The stripped key is ADDITIONAL, never a replacement: every name is still compared by the
        /// wording it actually wrote, so this rule can only add pairs and cannot lose one. That matters
        /// because the words a name wrote are what its comparison tolerates - 'DOOM 3 BFG Edition'
        /// against the misspelled 'DOOM 3 BFG Editon' is one edit apart (similarity 0.944), while the
        /// same name with 'Edition' taken off scores 0.588 and the substring tier refuses it too, because
        /// 'doom 3 bfg' is a proper substring of the longer name and that rule exists so 'doom' never
        /// matches 'DOOM Eternal'.
        /// </summary>
        private static string? EditionTailVariant(string normalizedKey)
        {
            var stripped = VrModNameMatcher.StripEditionTail(normalizedKey);
            return stripped == normalizedKey ? null : stripped;
        }

        /// <summary>
        /// The library game's own matching key, memoized for the current scan: the name as written. A
        /// re-release tail is an extra key beside it (<see cref="EditionTailVariant"/>), never a rewrite
        /// of it, and a name a person reads is never rewritten at all - the review dialog, the tags and
        /// the log lines that quote a game still show its title.
        /// </summary>
        private string GetNormalizedGameName(Game game)
        {
            if (_normalizedGameCache != null && _normalizedGameCache.TryGetValue(game.Id.ToString(), out var cached))
                return cached;
            var normalized = NormalizeForMatchFast(game.Name);
            _normalizedGameCache?.TryAdd(game.Id.ToString(), normalized);
            return normalized;
        }

        /// <summary>
        /// Normalized catalog entry name, memoized for the current scan (see
        /// <see cref="_normalizedEntryCache">_normalizedEntryCache</see>). Falls back to normalizing
        /// directly when no scan is in progress.
        /// </summary>
        private string GetNormalizedEntryName(string entryName)
        {
            var cache = _normalizedEntryCache;
            if (cache == null) return NormalizeForMatchFast(entryName);
            if (!cache.TryGetValue(entryName, out var normalized))
            {
                normalized = NormalizeForMatchFast(entryName);
                cache[entryName] = normalized;
            }
            return normalized;
        }

        /// <summary>
        /// The entry's category tags as they read in a log line. Only called where a match is
        /// actually logged: building this joins LINQ allocations per entry, and a scan walks every
        /// entry of every source for every game, most of which are pruned without ever being logged.
        /// </summary>
        private static string CategoryTagSummary(VrModEntry entry)
        {
            var tags = EntryCategoryTags(entry);
            return tags.Length == 0 ? "no category tags on this entry" : tags;
        }

        /// <summary>
        /// Playnite's built-in Steam library integration. A game it imports carries its Steam App ID in
        /// <c>Game.GameId</c> as well as in a store link, and that provider id is written by the host:
        /// it survives any edit to the game's Links, which are something other extensions and the user
        /// both touch.
        ///
        /// The id is written out here rather than looked up: the SDK ships the <c>BuiltinExtension</c>
        /// enum but not the table that maps these ids, and that table sits in Playnite's own assembly,
        /// which an extension must not reference.
        /// </summary>
        internal static readonly Guid SteamLibraryPluginId = Guid.Parse("CB91DFC9-B977-43BF-8E70-55F46E410FAB");

        /// <summary>
        /// Longest digit run that can still be a Steam App ID. Every id issued so far fits, and both
        /// sides of the comparison publish nothing longer, so a longer run is only ever noise.
        /// </summary>
        private const int MaxSteamAppIdDigits = 10;

        private static bool IsSteamStoreHost(Uri uri)
        {
            var host = uri.Host ?? string.Empty;
            return string.Equals(host, "steampowered.com", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The Steam App ID a store link points at, canonicalised.
        ///
        /// This replaces "starts with https://store.steampowered.com/app/, then take the rest of the
        /// string", and the rest of the string was the problem. Measured on one real library, 171 of its
        /// 1 208 Steam links carried something after the id - the store's own slug
        /// (<c>/app/434120/Resident_Evil_4</c>), a tracking parameter (<c>/app/2443190/Pine_Creek_The_Book_of_Judith?beta=1</c>) -
        /// or omitted the prefix this rule insisted on (<c>https://steampowered.com/app/1160220/Paradise_Killer</c>).
        /// A key like <c>434120/Resident_Evil_4</c> can never equal the <c>434120</c> a parser scraped,
        /// so those games were only ever matchable by name.
        ///
        /// What is read instead: an absolute http(s) URL on a steampowered.com host, whose PATH has an
        /// <c>app</c> segment followed by digits. Slug, query, fragment, an <c>agecheck</c> hop, a missing
        /// <c>store.</c> and a trailing slash are all noise to be ignored.
        /// </summary>
        internal static bool TryGetSteamAppIdFromLink(string? url, out string? appId)
        {
            appId = null;
            var raw = (url ?? string.Empty).Trim();
            if (raw.Length == 0)
                return false;

            Uri? parsed = null;
            if (Uri.TryCreate(raw, UriKind.Absolute, out var asWritten) && IsSteamStoreHost(asWritten))
                parsed = asWritten;
            else if (Uri.TryCreate("https://" + raw, UriKind.Absolute, out var withScheme) && IsSteamStoreHost(withScheme))
                parsed = withScheme;
            if (parsed == null)
                return false;

            var segments = (parsed.AbsolutePath ?? string.Empty).Split('/');
            for (var i = 0; i + 1 < segments.Length; i++)
            {
                if (!string.Equals(segments[i], "app", StringComparison.OrdinalIgnoreCase))
                    continue;
                return TryCanonicalizeAppId(segments[i + 1], out appId);
            }
            return false;
        }

        /// <summary>
        /// The provider id Playnite's Steam import recorded for a game (<c>Game.GameId</c>), when it is
        /// one. No link parsing involved - this is the copy the host wrote itself.
        /// </summary>
        internal static bool TryGetSteamAppIdFromProviderId(string? gameId, out string? appId)
            => TryCanonicalizeAppId((gameId ?? string.Empty).Trim(), out appId);

        /// <summary>
        /// Digits only, no leading zeros, no longer than a real App ID can be. Anything else never
        /// becomes a key: a key that cannot be a Steam App ID is a key that can only ever be missed.
        /// </summary>
        private static bool TryCanonicalizeAppId(string value, out string? appId)
        {
            appId = null;
            if (value.Length == 0 || value.Length > MaxSteamAppIdDigits)
                return false;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9')
                    return false;
            }

            var canonical = value.TrimStart('0');
            if (canonical.Length == 0)
                return false;           // App ID 0 is not a product
            appId = canonical;
            return true;
        }

        /// <summary>
        /// Every Steam App ID one game claims: its store links, plus the provider id when the Steam
        /// library integration imported it. Deduped, in first-seen order.
        /// </summary>
        private static List<string> ComputeGameSteamAppIds(Game game)
        {
            var ids = new List<string>(2);
            var links = game.Links;
            if (links != null)
            {
                foreach (var link in links)
                {
                    if (link == null || !TryGetSteamAppIdFromLink(link.Url, out var appId) || appId == null)
                        continue;
                    if (!ids.Contains(appId))
                        ids.Add(appId);
                }
            }

            if (game.PluginId == SteamLibraryPluginId
                && TryGetSteamAppIdFromProviderId(game.GameId, out var providerId)
                && providerId != null && !ids.Contains(providerId))
            {
                ids.Add(providerId);
            }

            return ids;
        }

        /// <summary>
        /// The score a pairing carries into a decision or a review row: a shared Steam App ID scores as
        /// itself, everything else is a name score. Every place that judges a pairing must use this, or
        /// the two rules contradict each other in the middle of a scan: <see cref="FindGamesByIndex"/>
        /// finds a pairing on App ID, and a branch that then re-scores it by name alone drops the exact
        /// pairing the App ID found (a "Trageous Hallows" listing against the library's "Outlast 2" -
        /// names that share nothing, product identifiers that share everything).
        /// </summary>
        private float MatchScoreFor(VrModEntry entry, Game game)
        {
            var appId = entry.SteamAppIdForMatch;
            if (appId != null && SteamIdsMatch(appId, GetGameSteamAppIds(game)))
                return 1.0f;
            return NameScoreFor(entry, game);
        }

        /// <summary>
        /// The name-only score of a pairing — the one score the plugin may act on without asking.
        /// Kept apart from <see cref="MatchScoreFor"/> on purpose: a shared App ID scores the pairing
        /// as itself (it is not a fuzzy guess, and it ranks and reviews as 1.00), but it is a claim
        /// about the product, not about whether this listing is a mod the user wants applied. Every
        /// pairing that exists only because of an App ID stays Pending, so new matches are seen and
        /// decided instead of appearing in the library on their own.
        /// </summary>
        private float NameScoreFor(VrModEntry entry, Game game)
        {
            var score = VrModNameMatcher.GetMatchScore(entry.GameName, game.Name, _settings.FuzzyMatchThreshold);

            // The library record's other name - the one without its re-release tail. The rule that calls
            // 'Tomb Raider: Game of the Year Edition' the same product as 'Tomb Raider' is an assertion,
            // not a near miss, so it has to read as 1.00 here too or the review dialog would ask about a
            // pairing the matching rules already settled.
            var tailKey = EditionTailVariant(VrModNameMatcher.Normalize(game.Name));
            if (tailKey == null)
                return score;
            var tailScore = VrModNameMatcher.GetMatchScoreNormalized(
                VrModNameMatcher.Normalize(entry.GameName), tailKey, _settings.FuzzyMatchThreshold);
            return tailScore > score ? tailScore : score;
        }

        /// <summary>
        /// The App IDs one game claims, from the index built for this scan, recomputed when that index
        /// does not know the game (one added after the index was built).
        /// </summary>
        private List<string> GetGameSteamAppIds(Game game)
        {
            var map = _gameSteamAppIds;
            if (map != null && map.TryGetValue(game.Id, out var known))
                return known;
            return ComputeGameSteamAppIds(game);
        }

        /// <summary>
        /// Whether a listing and a game claim the same Steam product.
        /// </summary>
        private static bool SteamIdsMatch(string? entryAppId, List<string> gameAppIds)
            => entryAppId != null && gameAppIds.Contains(entryAppId);

        /// <summary>
        /// Whether a listing and a game name DIFFERENT Steam products. Decidable only when both sides
        /// know an App ID: a listing from a name-only source, or a game with no Steam link and no Steam
        /// import, has nothing to disagree with, and refusing on silence would switch off every match
        /// those sources make today.
        /// </summary>
        private static bool SteamIdsConflict(string? entryAppId, List<string> gameAppIds)
            => entryAppId != null && gameAppIds.Count > 0 && !gameAppIds.Contains(entryAppId);

        private void LogSteamIdRefusal(VrModEntry entry, Game game, List<string> gameAppIds)
        {
            _logger.Debug($"VRMod Tag Service: Refused a name match between listing '{SafeLogText(entry.GameName)}' (Steam App ID {SafeLogText(entry.SteamAppIdForMatch ?? "none")}) and game '{SafeLogText(game.Name)}' (its App IDs: {(gameAppIds.Count == 0 ? "none" : string.Join(", ", gameAppIds))}). Each names a Steam product and they are not the same one.");
        }

        /// <summary>
        /// The one answer to "is this listing this game": a Steam App ID both of them claim, or a name
        /// score that reaches the threshold with no App ID disagreement between them. The game-driven
        /// paths ask this directly; the entry-driven paths reach the same rules through
        /// <see cref="FindGamesByIndex"/>. The index is not a free pass: it attaches the
        /// best-name-family rule (a listing resolves to one name family), so the entry-driven route
        /// is narrower than the game-driven one - architecture.md, "Why the two routes can tag
        /// different games", names the divergence and which side the user rule sits on.
        /// </summary>
        /// <summary>
        /// Length bound over both keys a game offers: its own name, and its name without a re-release tail
        /// when it has one.
        /// </summary>
        private static bool NameCanReachThreshold(string entryKey, string gameKey, string? gameKeyTail, float threshold)
            => VrModNameMatcher.CanReachSimilarity(entryKey, gameKey, threshold)
               || (gameKeyTail != null && VrModNameMatcher.CanReachSimilarity(entryKey, gameKeyTail, threshold));

        /// <summary>
        /// The better of the two name scores one library record offers. Both strings are names the user's
        /// own record goes by, so the stronger one is the pairing that record supports. A record with no
        /// re-release tail offers one score, which is 94 % of the library measured here.
        /// </summary>
        private float BestNameScore(string entryKey, string gameKey, string? gameKeyTail)
        {
            var threshold = _settings.FuzzyMatchThreshold;
            var score = VrModNameMatcher.GetMatchScoreNormalized(entryKey, gameKey, threshold);
            if (gameKeyTail == null)
                return score;
            var tailScore = VrModNameMatcher.GetMatchScoreNormalized(entryKey, gameKeyTail, threshold);
            return tailScore > score ? tailScore : score;
        }

        private bool EntryMatchesGame(VrModEntry entry, string normalizedGame, string? normalizedGameTail, List<string> gameAppIds, float threshold)
        {
            var entryAppId = entry.SteamAppIdForMatch;
            if (SteamIdsMatch(entryAppId, gameAppIds))
                return true;
            if (SteamIdsConflict(entryAppId, gameAppIds))
                return false;
            // The memoized key, not a fresh normalization per (game, entry) pair: this runs over the
            // whole catalog for every game in the library, and the key is the same string every time.
            return BestNameScore(GetNormalizedEntryName(entry.GameName), normalizedGame, normalizedGameTail) >= threshold;
        }

        /// <summary>
        /// Returns EVERY Playnite game this source entry matches, or an empty list when none.
        ///
        /// A source entry matches a game when they are the same game: identical normalized name
        /// (exact, or the best fuzzy name) OR the same Steam App ID. When several Game rows share
        /// that (best) normalized name — i.e. the same title imported from multiple stores, e.g.
        /// one Epic + one Steam "Alien: Isolation" — ALL of them are returned, so each store
        /// duplicate is independently matched, tagged, and decided (by game Id). Only identical
        /// normalized names are grouped; a different title is never pulled in.
        /// </summary>
        internal List<Game> FindGamesByIndex(VrModEntry entry)
        {
            var results = new List<Game>();

            // A mapping somebody confirmed is a match, whatever the listing is called next. This is
            // what a review is FOR: after one Accept the tags and the deep link survive a rename on
            // the site, and a pairing the name rules would never produce (a listing named "Morrowind"
            // against "The Elder Scrolls III: Morrowind GOTY Edition") becomes a match on every scan.
            // Read from the index the previous BuildGameIndex froze, so a decision made during this
            // scan's review dialog takes effect at the next scan.
            foreach (var listingKey in StoredListingKeys(entry))
            {
                if (_decidedListingGames == null || !_decidedListingGames.TryGetValue(listingKey, out var confirmed))
                    continue;
                foreach (var (gameId, _) in confirmed)
                {
                    if (_gameIdCache != null && _gameIdCache.TryGetValue(gameId, out var decidedGame))
                        AddUnique(results, decidedGame);
                }
            }

            var entryAppId = entry.SteamAppIdForMatch;

            // Steam App ID match: every game that claims this App ID (see _steamCache - a store
            // duplicate claims the same id as the game it duplicates, and all of them are candidates,
            // exactly as the name paths below return every game sharing a name).
            if (_steamCache != null && entryAppId != null
                && _steamCache.TryGetValue(entryAppId, out var steamGames))
            {
                foreach (var g in steamGames)
                    AddUnique(results, g);
            }

            var normalizedEntry = GetNormalizedEntryName(entry.GameName);
            if (string.IsNullOrEmpty(normalizedEntry) || _gameNameCache == null)
                return results;

            // Exact normalized name: every game sharing it (store duplicates), except one the App IDs
            // say is a different product.
            if (_gameNameCache.TryGetValue(normalizedEntry, out var exactGames))
            {
                foreach (var g in exactGames)
                {
                    var gameAppIds = GetGameSteamAppIds(g);
                    if (SteamIdsConflict(entryAppId, gameAppIds))
                    {
                        LogSteamIdRefusal(entry, g, gameAppIds);
                        continue;
                    }
                    AddUnique(results, g);
                }
                return results;
            }

            // No exact name: fuzzy. Take the best-scoring normalized name and return every game
            // sharing THAT name (the user rule: list all games with the best name when the name
            // occurs multiple times). Different names are never grouped.
            var entryBucket = normalizedEntry.Substring(0, Math.Min(HashBucketChars, normalizedEntry.Length));
            string? bestKey = null;
            var bestScore = 0.0f;
            foreach (var kvp in _gameNameCache)
            {
                var gameBucket = kvp.Key.Substring(0, Math.Min(HashBucketChars, kvp.Key.Length));
                if (entryBucket != gameBucket)
                    continue;

                var score = VrModNameMatcher.GetMatchScore(normalizedEntry, kvp.Key, _settings.FuzzyMatchThreshold);
                if (score < 0)
                    continue;

                var isBetter = score > bestScore
                    || (bestKey != null && score == bestScore && string.CompareOrdinal(kvp.Key, bestKey) < 0);
                if (isBetter)
                {
                    bestKey = kvp.Key;
                    bestScore = score;
                }

                if (score < _settings.FuzzyMatchThreshold)
                {
                    foreach (var g in kvp.Value)
                        _logger.Debug($"VRMod Tag Service: No match for '{SafeLogText(entry.GameName)}' against '{SafeLogText(g.Name)}' (score: {score:F2})");
                }
            }

            if (bestKey != null && bestScore >= _settings.FuzzyMatchThreshold && _gameNameCache.TryGetValue(bestKey, out var bestGames))
            {
                foreach (var g in bestGames)
                {
                    var gameAppIds = GetGameSteamAppIds(g);
                    if (SteamIdsConflict(entryAppId, gameAppIds))
                    {
                        LogSteamIdRefusal(entry, g, gameAppIds);
                        continue;
                    }
                    AddUnique(results, g);
                }
                if (results.Count > 0)
                    _logger.Debug($"VRMod Tag Service: matched '{SafeLogText(entry.GameName)}' to {results.Count} game(s) sharing normalized name '{bestKey}' (score: {bestScore:F2})");
            }

            return results;
        }

        /// <summary>
        /// Listings this library has a game for that the matching rules cannot ASSERT: the name rules
        /// say the two names are the same product family, or say something interesting and stop there.
        ///
        /// Suggestions are the answer to the question whole-string similarity cannot answer. A listing
        /// "Morrowind" against "The Elder Scrolls III: Morrowind GOTY Edition" is 0.20 similar — the
        /// substring rule refuses it outright, and the buckets never even compare it. What is true
        /// about that pair is a fact about words, not about a ratio: every word of the listing name
        /// appears in the game name, in order, and the words left over are one series prefix plus
        /// "GOTY Edition". <see cref="VrModNameMatcher.CompareTokenRuns"/> reads those facts and this
        /// method turns the verdicts into rows for a person to decide, with the leftover words named.
        ///
        /// What is deliberately NOT a suggestion:
        /// <list type="number">
        ///   <item><description>a pair the ordinary path already produces — a suggestion is only
        ///   interesting when it is new, and callers only ask for entries with no match at all;</description></item>
        ///   <item><description>a pair whose leftovers are a series ordinal the other name does not
        ///   carry — <see cref="TokenRunKind.DifferentProduct"/> is a refusal, and it is the same
        ///   judgement the substring rule was written to make ("doom" is not "DOOM 3"), now arrived at
        ///   with a reason attached instead of a -1;</description></item>
        ///   <item><description>a pair that merely shares a stretch of words — one name's words have
        ///   to be the whole of the other's run. On the live catalog this filter is the difference
        ///   between 127 review rows and 496, and what it drops is "Assassin's Creed Valhalla" against
        ///   "Valhalla Hills": two games that happen to share a word;</description></item>
        ///   <item><description>a pair somebody already rejected — they said no to it, and it is not
        ///   brought back to ask again.</description></item>
        /// </list>
        ///
        /// The search walks the listing's words by posting count, rarest first and in GROUPS: a word
        /// carried by the same number of library games as another word of the same listing is equally
        /// good evidence about this listing, so every word of one rarity is searched before the next
        /// rarity is tried, and no group ends the walk. Candidates gathered from several words are then
        /// ranked by App-ID agreement, then verdict, then how much of both names their shared run
        /// explains — never by which word reached them, because a posting count is a fact about the
        /// library and not about the pair.
        ///
        /// Nothing here is applied: no tag, no link, no decision. A suggestion becomes a match only
        /// through a saved decision, which the first block of <see cref="FindGamesByIndex"/> then
        /// carries on every later scan.
        /// </summary>
        /// <param name="entry">A catalog listing that found no match by name or App ID.</param>
        /// <returns>Every candidate the gates admit, ranked strongest first. The list is not cut to a
        /// fixed number (see the walk below): a candidate the rules suspect is a question a person sees.
        /// Empty when the library has nothing to say.</returns>
        /// <summary>
        /// Above-threshold pairings a listing has outside the name family <see cref="FindGamesByIndex"/>
        /// resolved it to (task 222, option A). The per-game route has always offered these - it scores
        /// every listing against the game being scanned - while the entry-driven route withheld them,
        /// which is the divergence task 197 measured. Offering them here makes the two routes agree on
        /// the pair set and gives the user every candidate at once: save the ones that fit, reject the
        /// rest, block the listing when there are too many, instead of discovering the next candidate on
        /// the scan after rejecting this one.
        ///
        /// The filters mirror the per-game route's, so the sets converge: a pair whose App IDs disagree
        /// is refused exactly where the automatic path refuses it. An Accepted pairing never appears
        /// here - it reaches the row set through <see cref="FindGamesByIndex"/>'s decision block - and a
        /// Rejected one is returned so review-all can show it as a Rejected row, which is what keeps the
        /// two routes' review sets equal without offering it again.
        /// </summary>
        internal List<(Game Game, float Score, MatchDecision Decision)> FindNonFamilyCandidates(
            VrModEntry entry, IReadOnlyCollection<Game> family)
        {
            var result = new List<(Game Game, float Score, MatchDecision Decision)>();
            var cache = _gameNameCache;
            var entryKey = GetNormalizedEntryName(entry.GameName);
            if (cache == null || string.IsNullOrEmpty(entryKey))
                return result;

            var familyIds = new HashSet<Guid>();
            foreach (var g in family)
                familyIds.Add(g.Id);

            var entryAppId = entry.SteamAppIdForMatch;
            foreach (var kvp in cache)
            {
                var tail = EditionTailVariant(kvp.Key);
                if (!VrModNameMatcher.CanReachSimilarity(entryKey, kvp.Key, _settings.FuzzyMatchThreshold)
                    && !(tail != null && VrModNameMatcher.CanReachSimilarity(entryKey, tail, _settings.FuzzyMatchThreshold)))
                    continue;

                foreach (var game in kvp.Value)
                {
                    if (familyIds.Contains(game.Id))
                        continue;

                    var hasDecision = TryGetEntryDecision(entry.SourceId!, entry, game.Id, out var storedDecision);
                    if (!hasDecision)
                        storedDecision = MatchDecision.Pending;
                    if (storedDecision == MatchDecision.Accepted)
                        continue;

                    var gameAppIds = GetGameSteamAppIds(game);
                    if (SteamIdsConflict(entryAppId, gameAppIds))
                        continue;

                    var score = NameScoreFor(entry, game);
                    if (score < _settings.FuzzyMatchThreshold)
                        continue;

                    result.Add((game, score,
                        storedDecision == MatchDecision.Rejected ? MatchDecision.Rejected : MatchDecision.Pending));
                }
            }

            result = result
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.Game.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            return result;
        }

        internal List<VrModMatchSuggestion> FindSuggestedGames(VrModEntry entry)
        {
            var suggestions = new List<VrModMatchSuggestion>();
            var index = _gameTokenIndex;
            if (index == null)
                return suggestions;   // no BuildGameIndex has run yet: nothing to search

            var entryTokens = VrModNameMatcher.TokenizeForMatch(entry.GameName);
            if (entryTokens.Count == 0)
                return suggestions;

            // A word the library does not have at all is skipped rather than treated as "rarest with
            // zero postings": it proves only that the listing says something the library does not, and
            // the pair the feature exists to surface is exactly the one whose extra word is new here —
            // 'Brothers: A Tale of Two Sons Remake' against the library's 'Brothers: A Tale of Two
            // Sons'. Measured over 1 122 live listing names against this 3 045-game library: 638 of them
            // carry at least one word the library lacks, and taking the rarest PRESENT word instead of
            // the bare rarest raises the review rows the rules can justify from 127 to 145.
            //
            // The words are put in rarest-first ORDER and then tried one at a time, rather than one
            // word being picked outright, because the rarest word is not always the word that names a
            // product. A word that labels how a product was reached posts to few games and so wins a
            // rarest-first choice while every game carrying it is some other product: 'Yooka-Laylee Mod
            // VookaRaylee by Eusth' reaches the library through 'mod' (5 games carry it, and all five
            // are unrelated products the token rules refuse) instead of through 'yooka' (6 games, three
            // of them the product the listing names), and under a single pick the listing was offered
            // nothing at all. Posting counts are a property of the whole library, so this is not a
            // quirk of one listing: measured on 1 348 listing names against this library, 6 pairings
            // disappeared when a normalizer change moved one word's posting count by one.
            //
            // So every word under the cap is walked, rarest first, and a rarer word that names nothing
            // does not end it. Nothing is suggested only when the library shares not one word with the
            // listing, or every shared word it has is too common to be a candidate set.
            //
            // The walk still moves in GROUPS of equal posting count, because a posting count is a fact
            // about the whole library: two words of one listing carried by the same number of games are
            // equally good evidence about this listing, so the order the listing happened to write them
            // in must not decide which candidates it is offered, or what their rank says. 44 of the
            // 1 348 live listing names tie for their rarest library-present word; searching the whole
            // group costs 57 extra CompareTokenRuns calls out of 7 569 (+0.8%) and adds one candidate.
            //
            // What used to end the walk was a group whose postings survived the gates and named
            // something: the first candidates found were assumed to be the whole answer. Measured in
            // tools/Stats202 against this library (1 348 listings x 226 games), stopping at the first
            // group that named anything cost 7 626 CompareTokenRuns and admitted 152 candidates;
            // walking every shared word under the cap costs 8 888 (+16.6%) and admits 156. The stop hid
            // those four — word coincidences, 'The Walking Dead: Onslaught VR' against 'Dead by
            // Daylight' — and it hid what the 919 of 1 348 listings that stopped inside their first
            // group would have been shown: 'Morrowind GOTY Edition' reached TES3: Morrowind fourth,
            // behind three Elder Scrolls records, and that pairing was never offered to anybody.
            // Everything the gates admit is now a row, ranked, with its rank reported on it, because a
            // suspect candidate is cheaper for a person to read and dismiss than a decision that comes
            // back next scan once the pair the rules stopped at has been dismissed.
            var searchableTokens = new List<(string Token, int Posting)>();
            string? rarestToken = null;
            var rarestPosting = int.MaxValue;
            foreach (var token in entryTokens.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!index.TryGetValue(token, out var posting) || posting.Count == 0)
                    continue;
                if (posting.Count < rarestPosting)
                {
                    rarestPosting = posting.Count;
                    rarestToken = token;
                }
                if (posting.Count > SuggestionPostingCap)
                    continue;
                searchableTokens.Add((token, posting.Count));
            }
            if (rarestToken == null)
                return suggestions;   // the library shares no word at all with this listing
            if (searchableTokens.Count == 0)
            {
                _logger.Debug($"VRMod Tag Service: suggestion search skipped for '{SafeLogText(entry.GameName)}' "
                    + $"(every shared word is carried by more than {SuggestionPostingCap} games; the rarest is "
                    + $"'{rarestToken}' at {rarestPosting}).");
                return suggestions;
            }

            // Rarest first. Ties keep the order the listing wrote its words in (OrderBy is a stable sort).
            var orderedTokens = searchableTokens.OrderBy(t => t.Posting).ToList();

            var candidates = new List<VrModMatchSuggestion>();
            // A game can be reached through several words of one group; keep one row per game, holding
            // the reading that explains the most of both names.
            var candidateIndexByGame = new Dictionary<Guid, int>();
            var decidedCount = 0;
            var entryAppId = entry.SteamAppIdForMatch;
            // A pair the ordinary matching path already produces is not a suggestion: it is already a
            // row, and the same game twice in one dialog reads as two facts about it. Callers only
            // ask for entries with no match at all, so in a scan this set is empty — the filter is
            // here so the rule is a property of the method rather than of how it happens to be called.
            var alreadyMatched = new HashSet<Guid>(FindGamesByIndex(entry).Select(g => g.Id));
            string? lastSearchedToken = null;
            // Rarest group first, and every group is searched (GroupBy yields groups in the order their
            // rarity first appears, and orderedTokens is sorted by posting count).
            foreach (var rarityGroup in orderedTokens.GroupBy(t => t.Posting))
            {
                foreach (var tokenGroup in rarityGroup)
                {
                    lastSearchedToken = tokenGroup.Token;
                    foreach (var game in index[tokenGroup.Token])
                    {
                        if (alreadyMatched.Contains(game.Id))
                            continue;

                        var run = VrModNameMatcher.CompareTokenRuns(entry.GameName, game.Name);
                        if (run.Kind != TokenRunKind.SameProduct && run.Kind != TokenRunKind.NeedsALook)
                            continue;
                        if (!run.SourceIsCarriedByGame && !run.GameIsCarriedBySource)
                            continue;

                        if (HasStoredDecision(entry, game.Id))
                        {
                            // Somebody already answered this question. A Rejected pair is not asked again; an
                            // Accepted pair is already a row of its own (the saved decision restores it as a
                            // match), and listing it twice — once Accepted, once Pending — would read as two
                            // facts about the same game.
                            decidedCount++;
                            continue;
                        }

                        var reason = DescribeTokenRun(run);
                        var gameAppIds = GetGameSteamAppIds(game);
                        var idsDisagree = SteamIdsConflict(entryAppId, gameAppIds);
                        if (idsDisagree)
                        {
                            // The names say one product, the store ids say two. The automatic path refuses
                            // this pairing outright (see FindGamesByIndex); here it is shown instead of
                            // silently dropped, with both ids named, because "my library's Steam copy is not
                            // the product that listing says" is a fact a person can settle and this plugin
                            // cannot.
                            reason = $"{reason}; their Steam App IDs disagree (the listing says {entryAppId}, this game says {string.Join(", ", gameAppIds)})";
                        }

                        var candidate = new VrModMatchSuggestion(game, entry.GameName, reason,
                            run.Kind, VrModNameMatcher.ComputeSimilarity(VrModNameMatcher.Normalize(entry.GameName),
                                VrModNameMatcher.Normalize(game.Name)), idsDisagree,
                            run.SharedTokenCount, run.ExtraSourceTokens.Count + run.ExtraGameTokens.Count);
                        if (candidateIndexByGame.TryGetValue(game.Id, out var held))
                        {
                            if (ExplainsMore(candidates[held], candidate))
                                candidates[held] = candidate;
                            continue;
                        }

                        candidateIndexByGame[game.Id] = candidates.Count;
                        candidates.Add(candidate);
                    }
                }

            }

            if (candidates.Count == 0)
            {
                _logger.Debug($"VRMod Tag Service: '{SafeLogText(entry.GameName)}' searched {orderedTokens.Count} shared "
                    + $"word(s) (rarest '{orderedTokens[0].Token}' at {orderedTokens[0].Posting}, last tried "
                    + $"'{lastSearchedToken}') and no game carrying any of them named the kind of product this is.");
                return suggestions;
            }

            // A pair the App IDs refuse goes last: a suggestion is a recommendation-shaped row, and
            // the plugin must not recommend what its own rules reject. Re-release wording first: that
            // is the tier where the rules are closest to certain, and it is the one a person can
            // accept without reading. Then how much of BOTH names the shared words explain — the
            // longer run and the fewer leftover words, because several words of one rarity group can
            // now feed this list and the whole-name similarity is display only: "Morrowind" against
            // "The Elder Scrolls III: Morrowind GOTY Edition" scores 0.20 and is the certain pair,
            // while a one-word coincidence against a similar-length name scores higher. Last the
            // display score, which separates candidates the coverage facts leave level.
            var ranked = candidates
                .OrderBy(c => c.SteamIdsDisagree ? 1 : 0)
                .ThenBy(c => c.Kind == TokenRunKind.SameProduct ? 0 : 1)
                .ThenByDescending(c => c.SharedTokenCount)
                .ThenBy(c => c.LeftoverTokenCount)
                .ThenByDescending(c => c.DisplayScore)
                .ThenBy(c => c.Game.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (ranked.Count > 1)
            {
                _logger.Debug($"VRMod Tag Service: '{SafeLogText(entry.GameName)}' has {ranked.Count} candidate "
                    + "game(s); every one is a review row, ranked strongest first.");
            }
            if (decidedCount > 0)
            {
                _logger.Debug($"VRMod Tag Service: '{SafeLogText(entry.GameName)}' skipped {decidedCount} candidate(s) "
                    + "somebody already decided.");
            }

            suggestions.AddRange(ranked);
            return suggestions;
        }

        /// <summary>
        /// Whether one candidate says more about the pair than another already held for the same game:
        /// more of both names inside the shared run, then fewer words left over outside it.
        /// </summary>
        private static bool ExplainsMore(VrModMatchSuggestion held, VrModMatchSuggestion candidate)
        {
            if (candidate.SharedTokenCount != held.SharedTokenCount)
                return candidate.SharedTokenCount > held.SharedTokenCount;
            return candidate.LeftoverTokenCount < held.LeftoverTokenCount;
        }

        /// <summary>
        /// One line, in plain words, saying what the token rules saw about a pair and naming the
        /// words that are left over. Written to be read in a tooltip under a 90-pixel status column,
        /// so it states the agreement first and the disagreement second.
        ///
        /// English wording, composed here rather than localized: it is generated from the pair's own
        /// tokens, and the review dialog's own action labels ("Show all", "Bulk Accept") are English
        /// in the same window.
        /// </summary>
        private static string DescribeTokenRun(TokenRunResult run)
        {
            // Number-and-verb agreement, because this sentence is read in a tooltip by a person
            // deciding whether to accept a pairing: "every words ... appears" reads like a machine
            // error rather than a finding.
            var shared = run.SharedTokenCount == 1 ? "every word" : $"all {run.SharedTokenCount} words";
            var verb = run.SharedTokenCount == 1 ? "appears" : "appear";
            var parts = run.SourceIsCarriedByGame
                ? new List<string> { $"{shared} of the listing name {verb} in the game name, in order" }
                : new List<string> { $"{shared} of the game name {verb} in the listing name, in order" };

            var gameAdds = DescribeTokens(run.ExtraGameTokens);
            var listingAdds = DescribeTokens(run.ExtraSourceTokens);
            if (gameAdds.Length > 0)
                parts.Add($"the game name adds {gameAdds}");
            if (listingAdds.Length > 0)
                parts.Add($"the listing adds {listingAdds}");

            parts.Add(run.Kind == TokenRunKind.SameProduct
                ? "what is added is re-release or packaging wording, not another title"
                : "what is added is title wording the name rules cannot judge");
            return string.Join("; ", parts);
        }

        /// <summary>Up to six leftover words, then a count of the rest.</summary>
        private static string DescribeTokens(IReadOnlyList<string> tokens)
        {
            if (tokens.Count == 0)
                return string.Empty;
            var shown = string.Join(" ", tokens.Take(6));
            return tokens.Count <= 6 ? $"'{shown}'" : $"'{shown}' (+{tokens.Count - 6} more)";
        }

        private static void AddUnique(List<Game> list, Game game)
        {
            foreach (var g in list)
                if (g.Id == game.Id)
                    return;
            list.Add(game);
        }

        /// <summary>
        /// Entry-driven scan: walk every enabled source catalog ONCE and match it against the whole
        /// library. Cheaper per game than scanning game by game (see <see cref="ScanGamesAsync"/>),
        /// which is why a large queued batch is routed here.
        /// </summary>
        /// <param name="reviewCallback">Receives the pending matches; null auto-applies them.</param>
        /// <param name="reviewAll">Also collect already-decided matches (the Scan &amp; Review dialog).</param>
        /// <param name="cancellationToken">Cancel before any library write.</param>
        /// <returns>True when the scan ran; false when another scan holds the single-scan gate or no source is enabled. Callers that must not lose the work retry on false.</returns>
        public async Task<bool> RunFullScanAsync(System.Action<List<VrModReviewMatchEntry>>? reviewCallback = null, bool reviewAll = false, System.Threading.CancellationToken cancellationToken = default)
        {
            // Never run two tag-mutating scans at once (see TryBeginScan): a coinciding trigger
            // returns here without touching state. The lease releases the gate on disposal
            // (finally) — on every return path, including a throwing scan.
            using var _ = TryBeginScan();
            if (_ == null) return false;

            _logger.Info("VRMod Tag Service: Starting full library scan.");
            // Reset per-scan diagnostics so counts don't accumulate across scans in the same process.
            _lastUnmatchedEntries = null;
            _lastSuggestions = null;
            _changedAcceptedCount = 0;
            BuildGameIndex();

            var enabledSources = _registry.GetEnabledSources().ToList();
            if (enabledSources.Count == 0)
            {
                _logger.Warn("VRMod Tag Service: No sources enabled. Skipping scan.");
                return false;
            }

            var (allEntries, failedSources, succeededSourceIds) = await FetchAllEnabledSourcesAsync("full scan", cancellationToken);

            // A cancelled scan stops here instead of going on to rewrite library entries: the fetch
            // set is incomplete, and tags/links written from half a scan are what a user cannot
            // easily undo. Whatever earlier scans applied stays applied.
            cancellationToken.ThrowIfCancellationRequested();

            var currentMatchedGames = new HashSet<Guid>();
            var pendingMatches = new List<VrModReviewMatchEntry>();
            // Accepted matches whose source tags changed since the last accept are collected here
            // (auto-scan only) so the review the notification opens can show them beside the pending
            // rows — a changed tag is news the user can act on, like a new match. Kept out of
            // pendingMatches on purpose: that list's count is the scan summary's "pending review"
            // number, and changed accepted matches are not pending.
            var changedMatches = new List<VrModReviewMatchEntry>();
            // In reviewAll mode (the "Scan & Review VR Mods" button) this also collects the already-decided
            // matches (accepted + rejected) so the dialog shows every matched game, not just the
            // pending ones. Tag application and stale-removal below are unchanged.
            var reviewMatches = new List<VrModReviewMatchEntry>();
            var statsBySource = new ConcurrentDictionary<string, (int TotalEntries, int Matches, int Rejected)>();
            // Per-source last-run tag/link counts for the "last run log" dialog:
            // tags actually applied this scan + the accepted matches that drive source links.
            var runStatsBySource = new Dictionary<string, SourceRunStats>();
            using var buffer = _api.Database.BufferedUpdate();

            // The exact VR tags each auto-applied game should end up with this scan (category +
            // facets + umbrella). Tracked so the post-loop reconcile can remove facets/categories
            // a still-matched game no longer has (a full scan must not just accumulate tags).
            var expectedTagsByGame = new Dictionary<Guid, HashSet<Guid>>();
            void AddExpectedTags(Guid gameId, IEnumerable<Guid> tagIds)
            {
                if (!expectedTagsByGame.TryGetValue(gameId, out var set))
                    set = expectedTagsByGame[gameId] = new HashSet<Guid>();
                foreach (var tagId in tagIds)
                    set.Add(tagId);
            }

            void BumpRunStats(string srcId, int tags, Guid gameId, bool accepted)
            {
                if (!runStatsBySource.TryGetValue(srcId, out var st))
                    runStatsBySource[srcId] = st = new SourceRunStats();
                st.Tags += tags;
                if (accepted)
                    st.AcceptedGames.Add(gameId);
            }

            // A blocked listing usually produces no row of its own (its fuzzy offers are silenced), so
            // its row has to be built - and built from a real entry, or the grid would show a block with
            // no mod name against it. The first entry seen for a blocked key is representative: every
            // entry of one listing shares that listing's identity.
            var blockedRepresentatives = new Dictionary<string, VrModEntry>(StringComparer.Ordinal);
            // Snapshot, not the live map: a review dialog open on the UI thread can block or unblock a
            // listing while this loop runs, and enumerating a map being swapped throws.
            var blockedKeys = new HashSet<string>(_settings.GetBlockedKeySnapshot(), StringComparer.Ordinal);
            // Which of those blocked listings this scan actually saw offered. Collected in the loop
            // below, where the key is built for the match test anyway - a second walk over every entry
            // of every source, just to answer the expiry question, would double the cost of a scan's
            // cheapest step.
            var blockedKeysStillOffered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kvp in allEntries)
            {
                var sourceId = kvp.Key;

                foreach (var entry in kvp.Value)
                {
                    // A blocked listing still runs through matching, and that is the whole design of
                    // blocking: its accepted pairings have to keep resolving, because they are what
                    // justifies the game's tags this scan (a game that stops matching entirely is stale,
                    // and a stale game has its tags stripped and its decisions cleared).
                    var blockKey = entry.MakeBlockKey(sourceId);
                    var blockedListing = blockedKeys.Contains(blockKey);
                    if (blockedListing)
                    {
                        blockedKeysStillOffered.Add(blockKey);
                        if (!blockedRepresentatives.ContainsKey(blockKey))
                            blockedRepresentatives[blockKey] = entry;
                    }
                    var tagName = EntryCategoryTags(entry);
                    var games = FindGamesByIndex(entry);
                    if (games.Count == 0)
                    {
                        var stats = statsBySource.GetOrAdd(entry.SourceId!, s => (0, 0, 0));
                        stats.TotalEntries++;
                        statsBySource[entry.SourceId!] = stats;
                        // A blocked listing is not "an entry that matched nothing" - it is an entry the
                        // user told the plugin to stop offering, and it would otherwise turn the scan
                        // summary's "did not match any game" list into a recurring report of decisions he
                        // already made. Counted in the source's total; not named.
                        if (!blockedListing)
                        {
                            _lastUnmatchedEntries ??= new List<(string SourceName, string EntryName)>();
                            _lastUnmatchedEntries.Add((entry.SourceId ?? "unknown", entry.GameName));
                        }
                        _logger.Debug($"VRMod Tag Service: No match found for '{SafeLogText(entry.GameName)}' (source: {entry.SourceId ?? "unknown"})");

                        // No match — but the name rules may still have something to report. Always
                        // collected: LogScanSummary tells a user who never opens a dialog that these
                        // pairings exist. Only the review-everything pass turns them into rows, since
                        // the pending-match dialog is a dialog about matches and its Bulk buttons act
                        // on every row it is showing — a row the rules merely suspect does not belong
                        // under a button that means "this is the game". Rank/total are carried on the
                        // row so a listing with several candidates says which pairing the evidence puts
                        // first (the search's order is not visible in a sorted grid).
                        var candidateRows = FindSuggestedGames(entry);
                        for (var candidateIndex = 0; candidateIndex < candidateRows.Count; candidateIndex++)
                        {
                            var suggestion = candidateRows[candidateIndex];
                            // Blocked: only a pairing the evidence puts at 1.00 survives. Everything
                            // else FindSuggestedGames reports is exactly the fuzzy offer the block was
                            // placed to stop - and it stops here, so the pairing reaches neither the
                            // grid nor the bell nor the scan summary's suggestion list.
                            if (blockedListing && !HasExactPairingEvidence(suggestion.DisplayScore, false))
                                continue;
                            _lastSuggestions ??= new List<(string SourceName, string EntryName, string GameName, string Reason)>();
                            _lastSuggestions.Add((entry.SourceId ?? "unknown", entry.GameName,
                                suggestion.Game.Name, suggestion.Reason));
                            if (reviewAll)
                            {
                                var row = MakeReviewMatch(sourceId, entry, suggestion.Game,
                                    suggestion.DisplayScore, MatchDecision.Pending, suggestion.Reason);
                                row.CandidateRank = candidateIndex + 1;
                                row.CandidateTotal = candidateRows.Count;
                                reviewMatches.Add(row);
                            }
                        }
                        continue;
                    }

                    var entryStats = statsBySource.GetOrAdd(sourceId, s => (0, 0, 0));
                    entryStats.TotalEntries++;

                    // A source entry can match every store duplicate of the same game (e.g. one
                    // Epic + one Steam "Alien: Isolation"). Handle each matched game so every
                    // store instance is tagged, counted, and decided (by game Id) independently.
                    foreach (var game in games)
                    {
                        var decision = GetEntryDecision(sourceId, entry, game.Id);

                        switch (decision)
                        {
                            case MatchDecision.Accepted:
                                var appliedAccepted = ApplyEntryTags(game, entry);
                                AddExpectedTags(game.Id, appliedAccepted);
                                BumpRunStats(sourceId, appliedAccepted.Count, game.Id, true);
                                currentMatchedGames.Add(game.Id);
                                entryStats.Matches++;
                                statsBySource[sourceId] = entryStats;
                                _logger.Debug($"VRMod Tag Service: Auto-applied (accepted) '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}'");
                                // Count an already-accepted match whose source tags changed since the last
                                // accept (independent of reviewAll). In the auto-scan the changed row also
                                // joins changedMatches, so the review the notification opens carries it
                                // beside the pending rows; reviewAll already collects every accepted row.
                                bool acceptedTagsChanged = CountChangedAcceptedMatch(sourceId, entry, game);
                                if (reviewAll)
                                    reviewMatches.Add(MakeReviewMatch(sourceId, entry, game, VrModNameMatcher.GetMatchScore(entry.GameName, game.Name, _settings.FuzzyMatchThreshold), MatchDecision.Accepted));
                                else if (acceptedTagsChanged)
                                    changedMatches.Add(MakeReviewMatch(sourceId, entry, game, VrModNameMatcher.GetMatchScore(entry.GameName, game.Name, _settings.FuzzyMatchThreshold), MatchDecision.Accepted));
                                break;
                            case MatchDecision.Rejected:
                                entryStats.Rejected++;
                                statsBySource[sourceId] = entryStats;
                                _logger.Debug($"VRMod Tag Service: Auto-skipped (rejected) '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}'");
                                if (reviewAll)
                                    reviewMatches.Add(MakeReviewMatch(sourceId, entry, game, VrModNameMatcher.GetMatchScore(entry.GameName, game.Name, _settings.FuzzyMatchThreshold), MatchDecision.Rejected));
                                break;
                            case MatchDecision.Pending:
                                var score = MatchScoreFor(entry, game);
                                var nameScore = NameScoreFor(entry, game);
                                // A blocked listing offers this pairing on exact evidence only - a
                                // shared Steam App ID, or names that are the same. A fuzzy score is
                                // precisely what the user said he does not want to see again, and an
                                // accepted pairing never reaches this branch, which is why blocking a
                                // listing can never take a tag off a game.
                                if (blockedListing && !HasExactPairingEvidence(score, nameScore >= 1.0f))
                                    break;
                                if (score >= _settings.FuzzyMatchThreshold)
                                {
                                    // Whatever the name rules score, an entry with no stored decision is one
                                    // the user has never been asked about, and "very likely the same product"
                                    // is not consent to write a claim into his library. Nothing is applied
                                    // here in either mode: the pairing is held, counted, and put in front of
                                    // him - as dialog rows when a dialog is open, as the scan summary's
                                    // pending count when it is not. He decides by the mod name in the review
                                    // grid, which the name matching cannot show him.
                                    if (reviewCallback == null)
                                    {
                                        pendingMatches.Add(MakeReviewMatch(sourceId, entry, game, score, MatchDecision.Pending));
                                        entryStats.Matches++;
                                        statsBySource[sourceId] = entryStats;
                                        // The App-ID pairing is the one worth naming: the two names look
                                        // unrelated, so a user reading the pending count cannot guess from
                                        // them that both records publish the same Steam product.
                                        if (score >= 1.0f && nameScore < 1.0f)
                                        {
                                            _lastSuggestions ??= new List<(string SourceName, string EntryName, string GameName, string Reason)>();
                                            _lastSuggestions.Add((sourceId, entry.GameName, game.Name,
                                                "shared Steam App ID; held for review until you accept it"));
                                            _logger.Debug($"VRMod Tag Service: App-ID match held for review (not applied): '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}'");
                                        }
                                    }
                                    else
                                    {
                                        var status = nameScore >= 1.0f ? MatchDecision.Accepted : MatchDecision.Pending;
                                        var match = MakeReviewMatch(sourceId, entry, game, score, status);
                                        pendingMatches.Add(match);
                                        if (reviewAll)
                                            reviewMatches.Add(match);
                                        entryStats.Matches++;
                                        statsBySource[sourceId] = entryStats;
                                    }
                                }
                                else
                                {
                                    _logger.Debug($"VRMod Tag Service: Skipped Pending match for '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}' (score: {score:F2} < threshold: {_settings.FuzzyMatchThreshold:F2})");
                                }
                                break;
                        }
                    }

                    // Option A (task 222): the per-game route offers every above-threshold pairing
                    // against the game; offer the rest here too, ranked after the family rows, so one
                    // scan shows every candidate and the user decides by saving, rejecting or blocking -
                    // not by discovering the next one on the scan after rejecting this one. A candidate
                    // is never applied and never tagged: it is a question, not a claim.
                    var nonFamily = FindNonFamilyCandidates(entry, games);
                    var pendingTotal = 0;
                    foreach (var item in nonFamily)
                        if (item.Decision == MatchDecision.Pending)
                            pendingTotal++;

                    var pendingIndex = 0;
                    foreach (var (candidateGame, candidateScore, candidateDecision) in nonFamily)
                    {
                        if (candidateDecision == MatchDecision.Pending)
                        {
                            // A blocked listing silences fuzzy offers exactly where the per-game route
                            // silences them: only exact evidence survives a block.
                            if (blockedListing)
                                continue;

                            pendingIndex++;
                            _lastSuggestions ??= new List<(string SourceName, string EntryName, string GameName, string Reason)>();
                            _lastSuggestions.Add((sourceId, entry.GameName, candidateGame.Name,
                                "above the threshold outside the best-name family"));

                            var row = MakeReviewMatch(sourceId, entry, candidateGame, candidateScore, MatchDecision.Pending);
                            row.CandidateRank = pendingIndex;
                            row.CandidateTotal = pendingTotal;
                            pendingMatches.Add(row);
                            if (reviewAll)
                                reviewMatches.Add(row);
                        }
                        else if (reviewAll)
                        {
                            // A rejected pairing outside the family is not offered again, but review-all
                            // shows every decided pairing - so it surfaces here as a Rejected row,
                            // which is what keeps the two routes' review sets equal.
                            reviewMatches.Add(MakeReviewMatch(sourceId, entry, candidateGame, candidateScore, MatchDecision.Rejected));
                        }
                    }
                }
            }

            ExpireBlocksForListingsNoLongerOffered(blockedKeys, succeededSourceIds, allEntries, blockedKeysStillOffered);

            if (currentMatchedGames.Count > 0)
            {
                var umbrellaTag = EnsureTag(VrModCategories.TagUmbrella);
                foreach (var gameId in currentMatchedGames)
                {
                    // O(1) via the per-scan game-id index (a database scan would be O(games)).
                    if (_gameIdCache != null && _gameIdCache.TryGetValue(gameId, out var game))
                        AddTagToGame(game, umbrellaTag);
                    if (expectedTagsByGame.TryGetValue(gameId, out var expectedSet))
                        expectedSet.Add(umbrellaTag.Id);
                }
            }

            // Keep VRMod tags on games that still have a pending (review) match as
            // well as the auto-accepted ones; only games with no current match
            // (stale) or rejected matches should lose their tags. In review mode
            // currentMatchedGames holds only auto-accepted games while the pending
            // matches are collected separately in pendingMatches, so passing
            // currentMatchedGames alone would strip every pending game's tags — a
            // data loss if the user then cancels the review dialog.
            var keepGameIds = new HashSet<Guid>(currentMatchedGames);
            foreach (var m in pendingMatches)
            {
                // A pending row always names a game (a block row is never a pending match), but the
                // game is nullable now and a game missing from the keep set means its tags get stripped
                // and its decisions cleared - so the test is written, not assumed away.
                if (m.PlayniteGame is { } pendingGame)
                    keepGameIds.Add(pendingGame.Id);
            }
            if (failedSources > 0)
            {
                _logger.Warn($"VRMod Tag Service: {failedSources} source(s) failed this scan; skipping stale tag removal (previously applied tags are preserved).");
            }
            else
            {
                RemoveStaleTags(keepGameIds);
                // A full scan must also clean up facets/categories a still-matched game no
                // longer has (e.g. 6DOF dropped from a source entry) — RemoveStaleTags only
                // handles games that dropped out of every match entirely.
                ReconcileMatchedGameTags(expectedTagsByGame);

                // Maintain source links for every currently matched game: add links for
                // saved accepted matches, remove plugin links that are no longer desired.
                foreach (var gameId in keepGameIds)
                {
                    if (_gameIdCache == null || !_gameIdCache.TryGetValue(gameId, out var game))
                        continue;
                    if (ReconcileSourceLinksCore(game))
                        _api.Database.Games.Update(game);
                }

                // …and the games this loop cannot see: ones we wrote a link for that no longer match
                // anything, so they hold no tag, carry no decision, and appear in no current-match set.
                ReconcileLedgeredGames(keepGameIds);
            }

            // Vocabulary rename (see MigrateLegacyTagNames). Deliberately outside the failed-source guard:
            // a rename preserves the claim a tag carries and reads no source data, so a source being
            // unreachable is no reason to leave a game holding the retired spelling.
            MigrateLegacyTagNames();

            // In reviewAll mode the callback gets every match (accepted + rejected + pending) so
            // the review dialog shows all matched games; otherwise the pending ones plus any
            // accepted matches whose tags changed — the news the auto-scan notification reports,
            // so the review it opens can act on both without falling back to the full review.
            var matchesForReview = reviewAll ? reviewMatches : pendingMatches.Concat(changedMatches).ToList();

            // Blocked listings get a row each, so the block list is readable and undoable in the grid.
            // Added INSIDE the count check on purpose: rows that only report what is suppressed must not
            // open a dialog by themselves, because a scan that found nothing new should stay silent
            // however many listings the user blocked. A dialog he opened deliberately shows them.
            if (reviewCallback != null && matchesForReview.Count != 0)
            {
                MarkRowsOfBlockedListings(matchesForReview, blockedKeys);
                matchesForReview.AddRange(BuildBlockRows(blockedKeys, blockedRepresentatives));
                _logger.Debug($"VRMod Tag Service: Full scan: invoking reviewCallback with {matchesForReview.Count} match(es) (reviewAll={reviewAll}), thread={System.Environment.CurrentManagedThreadId}");
                reviewCallback(matchesForReview);
                _logger.Debug("VRMod Tag Service: Full scan: reviewCallback returned");
            }

            // Record each successfully-fetched source's apply counts as its run-log line (the
            // "Last run" view) - also 0/0, so a run that applied nothing says so explicitly.
            // Links are only counted when no source failed (the link reconcile is skipped then)
            // and links are on.
            foreach (var sourceId in succeededSourceIds)
            {
                int tags = runStatsBySource.TryGetValue(sourceId, out var st) ? st.Tags : 0;
                int links = failedSources == 0 && _settings.IsSourceLinksEnabled(sourceId) && st != null
                    ? st.AcceptedGames.Count
                    : 0;
                RecordSourceRunCounts(sourceId, tags, links);
            }

            LogScanSummary(statsBySource, currentMatchedGames, pendingMatches);

            _logger.Info($"VRMod Tag Service: Full scan complete. {currentMatchedGames.Count} game(s) tagged, {pendingMatches.Count} pending review.");

            // The scan is the main writer to the ledger, and nothing else will persist what it decided.
            FlushLedgerChanges();
            return true;
        }

        /// <summary>
        /// Builds the full review-match list (accepted + rejected + pending) purely from the
        /// in-memory source cache — NO network fetch, NO tag application, NO stale-tag removal
        /// and NO link reconciliation. This is the "Review VR Mods" path: present the review
        /// dialog from what is already known, without running a scan.
        ///
        /// Rows follow the same collection rules as a full scan with <c>reviewAll</c>
        /// (see <see cref="ReviewRowStatus"/>): accepted and rejected mappings become rows with
        /// their decision; a pending mapping becomes a row only when its score is at or above
        /// the threshold (an exact 1.00 match as Accepted). Decisions are read from the same
        /// store a scan reads, so the rows show exactly what a scan would present.
        ///
        /// Returns <see langword="null"/> when no enabled source has cached data (e.g. a cold
        /// start before the startup scan populated the cache), so the caller can fall back to a
        /// real scan; an empty list means data is cached but nothing matches.
        /// </summary>
        public List<VrModReviewMatchEntry>? BuildReviewMatchesFromCache()
        {
            BuildGameIndex();

            var enabledSources = _registry.GetEnabledSources().ToList();
            if (enabledSources.Count == 0)
            {
                _logger.Info("VRMod Tag Service: Review from cache: no enabled sources; nothing to show.");
                return null;
            }

            var matches = new List<VrModReviewMatchEntry>();
            var haveData = false;
            // Snapshot, not the live map: this loop is long, and a dialog open on the UI thread can
            // block or unblock a listing while it runs.
            var blockedKeys = new HashSet<string>(_settings.GetBlockedKeySnapshot(), StringComparer.Ordinal);
            var blockedRepresentatives = new Dictionary<string, VrModEntry>(StringComparer.Ordinal);

            foreach (var source in enabledSources)
            {
                // Whatever the cache holds (fresh or expired): this is the last known data.
                // Freshness only gates whether a scan RE-fetches — the dialog shows what is
                // known now; Full Scan is the refresh action.
                if (!_sourceCache.TryGetValue(source.SourceId, out var cached))
                    continue;
                haveData = true;
                var sourceId = source.SourceId;

                foreach (var entry in cached.Entries)
                {
                    // Same rule as the scan: the accepted pairings of a blocked listing have to keep
                    // resolving here too, or the dialog would show a game the scan still tags.
                    var blockKey = entry.MakeBlockKey(sourceId);
                    var blockedListing = blockedKeys.Contains(blockKey);
                    if (blockedListing && !blockedRepresentatives.ContainsKey(blockKey))
                        blockedRepresentatives[blockKey] = entry;
                    var games = FindGamesByIndex(entry);
                    if (games.Count == 0)
                    {
                        // The same candidates a full scan would report: this dialog is where a
                        // suggestion is meant to be read and decided. Ranked, and the rank is carried
                        // on the row (see the scan path for why).
                        var candidateRows = FindSuggestedGames(entry);
                        for (var candidateIndex = 0; candidateIndex < candidateRows.Count; candidateIndex++)
                        {
                            var suggestion = candidateRows[candidateIndex];
                            // Blocked: exact evidence only, exactly as in the scan path - the two paths
                            // must agree, or the same library shows a different grid depending on
                            // whether a fetch happened.
                            if (blockedListing && !HasExactPairingEvidence(suggestion.DisplayScore, false))
                                continue;
                            _lastSuggestions ??= new List<(string SourceName, string EntryName, string GameName, string Reason)>();
                            _lastSuggestions.Add((sourceId, entry.GameName, suggestion.Game.Name, suggestion.Reason));
                            var row = MakeReviewMatch(sourceId, entry, suggestion.Game,
                                suggestion.DisplayScore, MatchDecision.Pending, suggestion.Reason);
                            row.CandidateRank = candidateIndex + 1;
                            row.CandidateTotal = candidateRows.Count;
                            matches.Add(row);
                        }
                        continue;
                    }

                    foreach (var game in games)
                    {
                        var score = MatchScoreFor(entry, game);
                        var nameScore = NameScoreFor(entry, game);
                        var status = ReviewRowStatus(GetEntryDecision(sourceId, entry, game.Id), score,
                            nameScore >= 1.0f, _settings.FuzzyMatchThreshold, blockedListing);
                        if (status == null)
                            continue;
                        matches.Add(MakeReviewMatch(sourceId, entry, game, score, status.Value));
                    }
                }
            }

            if (!haveData)
            {
                _logger.Info("VRMod Tag Service: Review from cache: no cached source data (cold start). Caller should run a scan.");
                return null;
            }

            // This path is a dialog the user opened, so the blocked listings are shown even when
            // nothing else is in the list - otherwise "Review" would say "nothing to do" to a user who
            // came to unblock something.
            MarkRowsOfBlockedListings(matches, blockedKeys);
            matches.AddRange(BuildBlockRows(blockedKeys, blockedRepresentatives));

            _logger.Info($"VRMod Tag Service: Review from cache: built {matches.Count} review match(es) from the in-memory source cache (no scan).");
            return matches;
        }

        /// <summary>
        /// Whether one pairing carries evidence that it IS the same product, as opposed to evidence
        /// that it resembles one. Two ways for that, and only these two, count: the names are the same
        /// (<paramref name="exactNameMatch"/>, what the plugin may act on with no decision), or the
        /// pairing is worth 1.00 - which today only a shared Steam App ID achieves, on names that can
        /// look completely unrelated ("BONEWORKS" and "Boneworks - VR" are different keys).
        ///
        /// This is what a blocked listing is still allowed to offer. A block says "I do
        /// not own this"; a pairing with exact evidence says "you do", and new information outranks an
        /// old guess - so it stays in front of the user, who can reject it pair by pair. A fuzzy score
        /// is not information, it is the same offer he refused, so it is silenced.
        /// </summary>
        /// <param name="score">What the pairing is worth as a match (0-1).</param>
        /// <param name="exactNameMatch">Whether the names are the same.</param>
        /// <returns>True when the pairing shows exact evidence.</returns>
        internal static bool HasExactPairingEvidence(float score, bool exactNameMatch)
            => exactNameMatch || score >= 1.0f;

        /// <summary>
        /// One row per blocked listing, so the block list is readable and undoable in the grid.
        /// A block row names no game - that IS the assertion the user made - and carries
        /// no decision key, which is why the accept/reject path skips it and its only transition is
        /// Unblock.
        ///
        /// It gets that row even when the listing still has a pairing in the grid, which puts the listing's
        /// <b>Blocked</b> line beside the pairing's own line. The two states are different facts - "stop
        /// offering this listing" and "this pairing is accepted" - and one status cell can only speak one
        /// of them: collapsed onto the pairing, the block was neither visible nor reachable to lift.
        ///
        /// Where the listing is known (it was in this run's entries, cached or fetched) the row shows
        /// the listing's own name, link and tag set, so a person can tell WHICH mod he blocked and
        /// recognise what he is unblocking. Where the source has not been read at all (disabled, or never
        /// fetched in this process) the row falls back to the stored identity - a Steam App ID or a page
        /// path - which is honest: it is all the settings hold, and it still names the source.
        /// </summary>
        /// <param name="blockedKeys">The block keys as this run snapshotted them.</param>
        /// <param name="representatives">First entry seen per blocked key, when one was seen.</param>
        /// <returns>One row per well-formed block key.</returns>
        private List<VrModReviewMatchEntry> BuildBlockRows(
            ICollection<string> blockedKeys,
            Dictionary<string, VrModEntry> representatives)
        {
            if (blockedKeys.Count == 0)
                return new List<VrModReviewMatchEntry>();

            var rows = new List<VrModReviewMatchEntry>(blockedKeys.Count);
            foreach (var key in blockedKeys)
            {
                // A stored key with no source half is corrupt data, and would render as a row with an
                // empty source column. Leaving it out keeps the grid honest about what it knows.
                if (!VrModNameMatcher.TrySplitBlockKey(key, out var sourceId, out var identity))
                    continue;

                representatives.TryGetValue(key, out var entry);
                var source = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId);
                var blockedAt = _settings.GetBlockTimestampUtc(key);

                rows.Add(new VrModReviewMatchEntry
                {
                    SourceId = sourceId!,
                    SourceName = source?.DisplayName ?? sourceId!,
                    SourceGameName = entry?.GameName ?? identity!,
                    SourceUrl = entry?.SourceUrl ?? source?.WebsiteUrl,
                    // The listing's own categories and facets, so the Tags column says what this mod
                    // would have put on a game. Information only: a block row is never applied.
                    Categories = entry?.Categories ?? new List<string>(),
                    Qualities = entry?.Qualities ?? new List<string>(),
                    Motions = entry?.Motions ?? new List<string>(),
                    ModStatuses = entry?.Statuses ?? new List<string>(),
                    Is6DOF = entry?.Is6DOF,
                    // The row says what kind it is; nothing infers it. This is the only place a listing-level
                    // block row is born from storage, so it is the only place the flag belongs.
                    IsBlockRow = true,
                    BlockState = VrModBlockRowState.Blocked,
                    PersistedBlocked = true,
                    ListingIsBlocked = true,
                    // The stored key travels with the row: the grid shows the listing's name, while the
                    // key holds its identity, and lifting the block has to address the key - not a
                    // guess rebuilt from the name.
                    BlockKey = key,
                    // A block row has no decision of its own, so its saved date IS the block's: the two
                    // fields carry the one instant here, and only here. A mapping row keeps them apart.
                    BlockedAtUtc = blockedAt,
                    SavedAtUtc = blockedAt,
                    DecidedAtUtc = blockedAt ?? DateTime.MinValue,
                });
            }

            return rows;
        }

        /// <summary>
        /// Notes on every mapping row whose listing is blocked, so the grid's <b>Blocked</b> filter finds
        /// those pairings next to the listing's own line. A blocked listing that still has a pairing is two
        /// rows: the listing's line saying <b>Blocked</b>, and this pairing saying what it decided (Saved,
        /// Rejected, Pending). One status cell can speak one fact, and the pairing is still his to change.
        ///
        /// The block key comes from the row's own decision key, which is built from the same listing
        /// identity a block key is - so nothing is guessed from display names, and an App-ID-keyed listing
        /// whose title differs from the game's still matches its own block.
        ///
        /// This deliberately does not set the block axis. A row's
        /// <see cref="VrModReviewMatchEntry.BlockState"/> means "this row carries a block change the user is
        /// making"; a listing that is simply blocked already has its own row to carry that.
        /// </summary>
        /// <param name="rows">The review rows built for this run; marked in place.</param>
        /// <param name="blockedKeys">The block keys as this run snapshotted them.</param>
        private static void MarkRowsOfBlockedListings(
            List<VrModReviewMatchEntry> rows,
            HashSet<string> blockedKeys)
        {
            if (blockedKeys.Count == 0)
                return;

            foreach (var row in rows)
            {
                if (row.IsBlockRow || row.DecisionKey.Length == 0)
                    continue;

                var blockKey = VrModNameMatcher.BlockKeyOfDecisionKey(row.DecisionKey);
                if (blockKey == null || !blockedKeys.Contains(blockKey))
                    continue;

                row.ListingIsBlocked = true;
                // The stored key travels with the pairing as well: blocking or lifting addressed from this
                // row has to use the key, not a guess rebuilt from the name in the grid.
                row.BlockKey = blockKey;
            }
        }

        /// <summary>
        /// Drops the blocks whose listing a source stopped offering. A block exists to
        /// stop one listing being offered; once the source does not offer it, the block has nothing left
        /// to do, and keeping it would hide a re-appearance behind an invisible rule.
        ///
        /// A block expires only when this scan read the source in a way that makes absence mean
        /// something:
        ///
        /// - the source is enabled and its fetch SUCCEEDED. A page that fails throws out of the parser
        ///   (BaseVrModParser.FetchStringAsync throws on a transport failure, a 4xx/5xx or a refused
        ///   redirect, after bounded retries) and the per-source catch leaves the source out of
        ///   succeeded sources - so a successful read is complete by construction, and no separate
        ///   "was it truncated" flag is needed (measured against that code path, 2026-11-30).
        /// - and it returned at least one entry. A source that answered with nothing proves nothing
        ///   about any particular listing; it is far likelier to be broken than to have removed every
        ///   mod it lists.
        ///
        /// A source served from cache counts as read: the cache holds the last COMPLETE listing, so
        /// asking it is asking the source's most recent answer. A source that is disabled, missing from
        /// the registry, failed, or empty is simply absent from the counts and expires nothing.
        ///
        /// The consequence of guessing wrong is one re-block, which is why this is deliberately eager -
        /// and the reason it is logged: a block that quietly disappeared is a suggestion that came back
        /// for no visible reason, and this line is the only explanation the user can be given.
        /// </summary>
        /// <param name="blockedKeys">The block keys as this scan snapshotted them.</param>
        /// <param name="succeededSourceIds">Sources whose fetch this run reached the end of.</param>
        /// <param name="allEntries">What every enabled source produced this run.</param>
        /// <param name="blockedKeysStillOffered">Blocked keys seen among those entries.</param>
        private void ExpireBlocksForListingsNoLongerOffered(
            IReadOnlyCollection<string> blockedKeys,
            System.Collections.Concurrent.ConcurrentBag<string> succeededSourceIds,
            ConcurrentDictionary<string, ConcurrentBag<VrModEntry>> allEntries,
            HashSet<string> blockedKeysStillOffered)
        {
            if (blockedKeys.Count == 0)
                return;

            var authoritative = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var sourceId in succeededSourceIds)
            {
                if (allEntries.TryGetValue(sourceId, out var entries) && !entries.IsEmpty)
                    authoritative[sourceId] = entries.Count;
            }

            var expired = ExpiredBlockKeys(blockedKeys, authoritative, blockedKeysStillOffered);
            foreach (var key in expired)
            {
                if (!_settings.ClearListingBlocked(key))
                    continue;

                VrModNameMatcher.TrySplitBlockKey(key, out var sourceId, out var listing);
                // Both halves can be null in principle (a stored key that is not a block key), and the
                // log is the one place a user is told why a block vanished - so it names the unknown
                // rather than throwing on a corrupt entry or printing an empty string.
                var listingText = listing ?? "(unrecognised block)";
                var sourceText = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId)?.DisplayName
                    ?? sourceId
                    ?? "(unknown source)";
                _logger.Info(
                    $"VRMod Tag Service: Lifted the block on '{SafeLogText(listingText)}' (source {SafeLogText(sourceText)}): "
                    + "this source no longer offers that listing.");
            }
        }

        /// <summary>
        /// Which stored blocks a scan authorises dropping: blocked, absent from what the source offered,
        /// and read from a source whose read counted. Pure, so the three conditions are testable without
        /// a network, a registry or a library.
        /// </summary>
        /// <param name="blockedKeys">Stored block keys.</param>
        /// <param name="authoritativeEntryCounts">
        /// Entry count per source this scan read authoritatively (succeeded AND non-empty). A source
        /// that is disabled, absent, failed or empty is not in here - absence from a listing set nobody
        /// read is not evidence of absence.
        /// </param>
        /// <param name="blockedKeysStillOffered">Blocked keys present among this scan's entries.</param>
        /// <returns>The block keys to remove, in the order they were asked about.</returns>
        internal static List<string> ExpiredBlockKeys(
            IEnumerable<string> blockedKeys,
            Dictionary<string, int> authoritativeEntryCounts,
            ICollection<string> blockedKeysStillOffered)
        {
            var expired = new List<string>();
            foreach (var key in blockedKeys)
            {
                // A stored key with no source half is corrupt data, not a block of any listing; leaving
                // it alone is right, and it can never match a listing either.
                if (!VrModNameMatcher.TrySplitBlockKey(key, out var sourceId, out _))
                    continue;

                if (!authoritativeEntryCounts.TryGetValue(sourceId!, out var entryCount) || entryCount == 0)
                    continue;

                if (blockedKeysStillOffered.Contains(key))
                    continue;

                expired.Add(key);
            }

            return expired;
        }

        /// <summary>
        /// The review-row status for a match built from a stored decision (the full "show all"
        /// review list). Accepted and Rejected mappings become rows with their decision. A Pending
        /// mapping becomes a row only at or above the threshold, and the two scores are told apart:
        /// <c>score</c> is what the pairing is <em>worth</em> (a shared Steam App ID makes it 1.00,
        /// so it clears the threshold and is ranked as an exact pairing), <c>autoAccept</c> is
        /// whether the plugin may <em>act</em> on it without a decision (the names match exactly).
        /// A 1.00 that is 1.00 only because of an App ID is a row shown as Pending: the pairing is
        /// certain, the decision is not the plugin's to make. A Pending mapping below the threshold
        /// produces no row (null). Pure and testable.
        /// </summary>
        /// <param name="decision">The stored decision for the mapping (Pending = never decided).</param>
        /// <param name="score">What the pairing is worth as a match (0–1).</param>
        /// <param name="autoAccept">Whether the plugin may apply it with no decision (exact name match).</param>
        /// <param name="threshold">The fuzzy-match threshold (0–1).</param>
        /// <param name="blocked">Whether the listing this pairing comes from is blocked.
        /// A blocked listing keeps its decided mappings and any pairing with exact evidence, and offers
        /// no fuzzy suggestion: the row that would have been Pending is no row at all.</param>
        /// <returns>The row status, or null for no row.</returns>
        internal static MatchDecision? ReviewRowStatus(MatchDecision decision, float score, bool autoAccept, float threshold, bool blocked = false)
        {
            switch (decision)
            {
                case MatchDecision.Accepted:
                    return MatchDecision.Accepted;
                case MatchDecision.Rejected:
                    return MatchDecision.Rejected;
                default: // Pending: reviewable only at or above the threshold.
                    if (score < threshold)
                        return null;
                    if (blocked && !HasExactPairingEvidence(score, autoAccept))
                        return null;
                    return autoAccept ? MatchDecision.Accepted : MatchDecision.Pending;
            }
        }

        /// <summary>
        /// The decision key of one (source listing, Playnite game) mapping, built from the listing's
        /// stable identity rather than its current display name (see
        /// <see cref="VrModEntry.DecisionKeyComponent"/>). Every place in this service that reads,
        /// writes or clears a mapping's decision goes through it, so a listing that keeps its App ID
        /// or its page URL keeps its decision across a rename on the site.
        /// </summary>
        private static string EntryDecisionKey(string sourceId, VrModEntry entry, Guid gameId)
            => entry.MakeDecisionKey(sourceId, gameId);

        /// <summary>
        /// Decision lookup for a source entry, including the carry-forward of a decision filed under a
        /// shape this listing no longer has: the stored decision (with its timestamp and its tag
        /// baseline) is moved onto the listing's current identity key and returned.
        ///
        /// A scan is the only place that can recognise an older key, because it is the only place that
        /// holds an entry whose URL and name are the ones that key was built from. Doing it here means
        /// the next time the site renames that listing there is nothing left to lose.
        /// </summary>
        private bool TryGetEntryDecision(string sourceId, VrModEntry entry, Guid gameId,
            out MatchDecision decision)
        {
            var identityKey = EntryDecisionKey(sourceId, entry, gameId);
            if (_settings.TryGetDecisionByKey(identityKey, out decision))
                return true;

            foreach (var legacyKey in LegacyEntryDecisionKeys(sourceId, entry, gameId))
            {
                if (!_settings.TryGetDecisionByKey(legacyKey, out decision))
                    continue;
                _settings.TryRekeyDecision(legacyKey, identityKey);
                return true;
            }

            decision = MatchDecision.Pending;
            return false;
        }

        /// <summary>
        /// The keys a decision about this listing could have been filed under before the listing had the
        /// identity it has now, oldest shape first:
        ///
        /// - the listing's URL, for a listing that only gained an App ID because the source started
        ///   publishing one for it (a store link the site added, an id a parser started reading out of
        ///   the page). Those decisions are real and they are under the URL; a scan that looks only for
        ///   the App ID key reads them as "nobody decided" and puts a finished match back into review.
        /// - the listing's display name, which is what this plugin wrote before keys carried any
        ///   identity at all.
        ///
        /// A shape that IS the current key is skipped, and so is an empty listing slot: a decision
        /// filed under an empty component is one no lookup can read again.
        /// </summary>
        private static List<string> LegacyEntryDecisionKeys(string sourceId, VrModEntry entry, Guid gameId)
        {
            var current = entry.DecisionKeyComponent;
            var keys = new List<string>(2);
            foreach (var identity in ListingIdentitiesFiledUnder(entry))
            {
                if (string.Equals(identity, current, StringComparison.Ordinal))
                    continue;           // the current shape is tried first by the caller
                keys.Add(VrModNameMatcher.MakeDecisionKey(sourceId, identity, gameId));
            }
            return keys;
        }

        /// <summary>
        /// <see cref="TryGetEntryDecision"/> for callers that only need the decision.
        /// </summary>
        private MatchDecision GetEntryDecision(string sourceId, VrModEntry entry, Guid gameId)
            => TryGetEntryDecision(sourceId, entry, gameId, out var decision)
                ? decision
                : MatchDecision.Pending;

        /// <summary>
        /// Builds a <see cref="VrModReviewMatchEntry"/> for the review dialog from a matched
        /// entry. Centralizes the source lookup + field mapping so the scan's per-decision
        /// collection (accepted / rejected / pending) stays consistent.
        /// </summary>
        /// <param name="sourceId">The source that produced the entry.</param>
        /// <param name="entry">The source entry.</param>
        /// <param name="game">The matched Playnite game.</param>
        /// <param name="category">The VR mod category.</param>
        /// <param name="score">The match score (0-1).</param>
        /// <param name="status">The decision to record (Accepted / Rejected / Pending).</param>
        private VrModReviewMatchEntry MakeReviewMatch(string sourceId, VrModEntry entry, Game game, float score, MatchDecision status,
            string? suggestionReason = null)
        {
            var source = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId);
            // Per-mapping decision key (NO category): the decision is a property of the
            // source-game→game mapping, not the tags — one yes/no covers all of a mod's
            // categories. Keyed by the game's stable Id so store duplicates of the same name
            // each carry their own decision, and by the listing's identity (not its name) so the
            // mapping survives the site renaming the listing.
            var key = EntryDecisionKey(sourceId, entry, game.Id);
            var decidedAtUtc = _settings.EnsureDecisionTimestampUtc(key, DateTime.UtcNow);
            // The persisted (saved-to-JSON) decision + its save time, so the review dialog can
            // tell an already-saved mapping from a new (not-yet-saved) one. Pending means there is
            // no saved decision (the first-seen timestamp is not a saved decision).
            var persisted = _settings.TryGetDecisionByKey(key, out var storedDecision) ? storedDecision : MatchDecision.Pending;
            MatchDecision? persistedDecision = persisted == MatchDecision.Pending ? null : persisted;
            DateTime? savedAtUtc = persisted == MatchDecision.Pending ? null : _settings.GetDecisionTimestampUtc(key);
            // Changed-tag detection: only an already-ACCEPTED decision has a stored baseline
            // (a rejected match is "not the same game", a pending one has no saved decision),
            // so only then is there anything to diff the current source tags against.
            bool tagsChanged = false;
            string tagDeltaText = string.Empty;
            if (persistedDecision == MatchDecision.Accepted)
            {
                tagsChanged = ComputeTagDelta(_settings.GetSourceTags(key),
                    VrModCategories.TagNamesFor(entry), out tagDeltaText);
            }
            return new VrModReviewMatchEntry
            {
                SourceId = sourceId,
                SourceName = source?.DisplayName ?? sourceId,
                SourceGameName = entry.GameName,
                DecisionKey = key,
                SourceUrl = entry.SourceUrl ?? source?.WebsiteUrl,
                PlayniteGame = game,
                GameDisplayName = GetGameDisplayName(game),
                Score = score,
                Categories = entry.Categories,
                Is6DOF = entry.Is6DOF,
                IsFirstPerson = entry.IsFirstPerson,
                IsThirdPerson = entry.IsThirdPerson,
                Qualities = entry.Qualities,
                Motions = entry.Motions,
                ModStatuses = entry.Statuses,
                Status = status,
                DecidedAtUtc = decidedAtUtc,
                PersistedDecision = persistedDecision,
                SavedAtUtc = savedAtUtc,
                TagsChanged = tagsChanged,
                TagDeltaText = tagDeltaText,
                Reason = suggestionReason ?? string.Empty,
                IsSuggestion = suggestionReason != null
            };
        }

        /// <summary>
        /// Counts an already-accepted match whose source tags changed since the last accept into
        /// <see cref="ChangedAcceptedCount"/>, and reports whether it changed so the caller can add
        /// the row to the auto-scan review. Only an accepted match has a stored baseline to diff
        /// against (a rejected match is "not the same game", a pending one has no saved decision).
        /// </summary>
        /// <returns>true when the source tags changed since the last accept.</returns>
        private bool CountChangedAcceptedMatch(string sourceId, VrModEntry entry, Game game)
        {
            var key = EntryDecisionKey(sourceId, entry, game.Id);
            if (ComputeTagDelta(_settings.GetSourceTags(key), VrModCategories.TagNamesFor(entry), out _))
            {
                _changedAcceptedCount++;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Computes the changed-tag delta for an already-accepted match: diffs the entry's
        /// current source tags (<paramref name="currentTags"/>) against the baseline stored when
        /// the match was last accepted (<paramref name="storedTags"/>). Returns true (and fills
        /// <paramref name="deltaText"/>) when the source added or removed a tag since the last
        /// accept. A missing baseline (<c>null</c> — the decision predates this feature) is
        /// reported as no change, so pre-existing decisions are not flagged. Pure function, no
        /// instance state, for direct unit testing.
        /// </summary>
        internal static bool ComputeTagDelta(List<string>? storedTags, IReadOnlyCollection<string> currentTags, out string deltaText)
        {
            if (storedTags == null)
            {
                deltaText = string.Empty;
                return false;
            }
            // Both sides go through CanonicalTagName: a baseline stored before the plugin renamed one of
            // its own tag names carries the same claim, and diffing it literally would put every old
            // decision back in front of the user as "changed".
            var storedNames = storedTags.Select(VrModCategories.CanonicalTagName).ToList();
            var currentNames = currentTags.Select(VrModCategories.CanonicalTagName).ToList();
            var added = currentNames.Where(c => !storedNames.Contains(c)).ToList();
            var removed = storedNames.Where(s => !currentNames.Contains(s)).ToList();
            if (added.Count == 0 && removed.Count == 0)
            {
                deltaText = string.Empty;
                return false;
            }
            var parts = new List<string>();
            if (added.Count > 0)
                parts.Add("+ " + string.Join("+ ", added));
            if (removed.Count > 0)
                parts.Add("- " + string.Join("- ", removed));
            deltaText = string.Join("  ", parts);
            return true;
        }

        public async Task ScanGameAsync(Game game, System.Action<List<VrModReviewMatchEntry>>? reviewCallback = null, System.Threading.CancellationToken cancellationToken = default)
        {
            // Same single-scan gate as RunFullScanAsync (see TryBeginScan): a coinciding trigger
            // returns here without touching state; the lease releases the gate on disposal.
            using var _ = TryBeginScan();
            if (_ == null) return;

            _logger.Info($"VRMod Tag Service: Scanning game '{SafeLogText(game.Name)}'...");
            BuildGameIndex();

            var enabledSources = _registry.GetEnabledSources().ToList();
            if (enabledSources.Count == 0)
                return;

            var (allEntries, failedSources, _) = await FetchAllEnabledSourcesAsync("single-game scan", cancellationToken);

            using (var buffer = _api.Database.BufferedUpdate())
            {
                ScanGameCore(game, allEntries, failedSources, reviewCallback);
            }

            FlushLedgerChanges();
        }

        /// <summary>
        /// Scans a BATCH of new games in ONE gated scan: the single-scan gate is acquired once, all
        /// enabled sources are fetched (or cache-served) once, and the per-game match/apply core
        /// runs for every game. This is the OnLibraryUpdated path — a library update can add
        /// several games at once, and scanning them in one batch guarantees EACH game gets its
        /// tags (a per-game ScanGameAsync loop would be gate-skipped after the first).
        /// </summary>
        /// <param name="games">The new games to scan.</param>
        /// <returns>True if the games were scanned; false if the scan was not run (empty batch,
        /// a scan already held the single-scan gate, or no sources are enabled) — the caller
        /// (the new-game drain) uses this to re-queue the batch so it is not lost.</returns>
        public Task<bool> ScanGamesAsync(IEnumerable<Game> games, System.Threading.CancellationToken cancellationToken = default)
            => ScanGamesCoreAsync(games, null, null, cancellationToken);

        /// <summary>
        /// Scans only the given games - the game context menu's "Check this game for VR mods..." -
        /// and returns the review rows for them. The rows come from the cached source listings after
        /// the scan, so the list holds every status the review dialog shows for those games (assigned,
        /// rejected, pending, and the near-miss suggestions), not only what this scan found new.
        /// </summary>
        /// <param name="games">The selected games.</param>
        /// <param name="onProgress">Per-game progress report.</param>
        /// <param name="cancellationToken">Cancellation token for the fetch.</param>
        /// <returns>The rows for <paramref name="games"/>, or null when the scan did not run
        /// (the gate is held, or no source is enabled).</returns>
        public List<VrModReviewMatchEntry>? RunScanForGamesWithReview(IReadOnlyList<Game> games, System.Action<int, int, string>? onProgress = null, System.Threading.CancellationToken cancellationToken = default)
            => ScanGamesForReviewAsync(games, onProgress, cancellationToken).GetAwaiter().GetResult();

        /// <summary>
        /// Async body behind <see cref="RunScanForGamesWithReview"/>. Blocks by design
        /// (see <see cref="RunSingleGameScan"/>); a menu action hands it a background thread.
        /// </summary>
        public async Task<List<VrModReviewMatchEntry>?> ScanGamesForReviewAsync(IEnumerable<Game> games, System.Action<int, int, string>? onProgress = null, System.Threading.CancellationToken cancellationToken = default)
        {
            var gameList = (games ?? Enumerable.Empty<Game>()).Where(g => g != null).ToList();
            if (gameList.Count == 0)
                return null;

            // Rows this scan reported as pending. Only a fallback: after a scan that just fetched,
            // the cached-listing pass below is the source of the full picture for these games.
            var reported = new List<VrModReviewMatchEntry>();
            var ran = await ScanGamesCoreAsync(gameList, onProgress, batch => reported.AddRange(batch), cancellationToken);
            if (!ran)
                return null;

            var ids = new HashSet<Guid>(gameList.Select(g => g.Id));
            var rows = BuildReviewMatchesFromCache();
            if (rows == null)
            {
                _logger.Info("VRMod Tag Service: Check-scan review: no cached source data after the scan; showing only the matches this scan reported.");
                return reported;
            }

            var scoped = ScopeRowsToGames(rows, ids);
            _logger.Info($"VRMod Tag Service: Check-scan review: {scoped.Count} row(s) for {gameList.Count} game(s).");
            return scoped;
        }

        /// <summary>
        /// Narrows cached review rows to the games the user asked about (right-click a game, or a new game)
        /// and carries each blocked listing's own line along with the pairings it belongs to.
        ///
        /// Narrowing by game cannot keep a block line on its own: a block names no game, which is the whole
        /// assertion it makes. Filtering on the game alone therefore discarded every block line, and the
        /// dialog opened from a game showed a blocked listing as a plain pairing - no <b>Blocked</b>, no
        /// <b>Unblock</b>, so the state was neither visible nor liftable from the very place a user goes to
        /// look at that one game. Keeping a line only where one of its pairings survived the narrowing holds
        /// this dialog to the games chosen: a block for an unrelated listing stays in the full review.
        ///
        /// A pairing and its listing's line carry the same stored
        /// <see cref="VrModReviewMatchEntry.BlockKey"/>, so the two are matched by identity and never by a
        /// display name rebuilt from the grid.
        /// </summary>
        /// <param name="rows">Every cached review row.</param>
        /// <param name="gameIds">The games this dialog was opened for.</param>
        /// <returns>The rows for those games, each blocked listing's line beside its pairings.</returns>
        internal static List<VrModReviewMatchEntry> ScopeRowsToGames(
            List<VrModReviewMatchEntry> rows,
            HashSet<Guid> gameIds)
        {
            var scoped = rows
                .Where(r => r.PlayniteGame != null && gameIds.Contains(r.PlayniteGame.Id))
                .ToList();

            var blockedHere = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in scoped.Where(r => r.ListingIsBlocked && r.BlockKey != null))
            {
                blockedHere.Add(row.BlockKey!);
            }

            scoped.AddRange(rows.Where(r =>
                r.IsBlockRow && r.BlockKey != null && blockedHere.Contains(r.BlockKey)));

            return scoped;
        }

        /// <summary>
        /// The batch scan body shared by <see cref="ScanGamesAsync"/> (unattended: auto-apply, no
        /// dialog) and <see cref="ScanGamesForReviewAsync"/> (attended: collect the pending matches
        /// and show them). reviewCallback null means auto-apply.
        /// </summary>
        private async Task<bool> ScanGamesCoreAsync(IEnumerable<Game> games, System.Action<int, int, string>? onProgress, System.Action<List<VrModReviewMatchEntry>>? reviewCallback, System.Threading.CancellationToken cancellationToken)
        {
            var gameList = (games ?? Enumerable.Empty<Game>()).Where(g => g != null).ToList();
            if (gameList.Count == 0)
                return false;

            using var _ = TryBeginScan();
            if (_ == null) return false;

            _logger.Info($"VRMod Tag Service: Scanning {gameList.Count} new game(s)...");
            BuildGameIndex();

            var enabledSources = _registry.GetEnabledSources().ToList();
            if (enabledSources.Count == 0)
            {
                _logger.Warn("VRMod Tag Service: No sources enabled. Skipping new-game scan.");
                return false;
            }

            // Fetch (or cache-serve) ALL enabled sources ONCE for the whole batch — the per-game
            // core below then matches each game against these shared entries.
            var (allEntries, failedSources, _) = await FetchAllEnabledSourcesAsync("new-game scan", cancellationToken);

            // One buffered-update window for the whole batch (one flush at the end), like a full
            // scan; each game's tags/links are applied inside it.
            using (var buffer = _api.Database.BufferedUpdate())
            {
                var done = 0;
                foreach (var game in gameList)
                {
                    onProgress?.Invoke(++done, gameList.Count, SafeLogText(game.Name));
                    ScanGameCore(game, allEntries, failedSources, reviewCallback);
                }
            }

            _logger.Info($"VRMod Tag Service: New-game scan complete for {gameList.Count} game(s).");
            return true;
        }

        /// <summary>
        /// The per-game match/apply core shared by <see cref="ScanGameAsync"/> and
        /// <see cref="ScanGamesAsync"/>: matches the game against the (already-fetched) source
        /// entries, applies the tags its ACCEPTED decisions back, takes off what nothing backs, and
        /// reconciles source links. The caller owns the single-scan gate and the database
        /// buffered-update window. reviewCallback null = no dialog, so a pairing nobody answered for is
        /// logged and dropped; otherwise those pairings are handed to it as rows to decide.
        /// </summary>
        private void ScanGameCore(Game game, ConcurrentDictionary<string, ConcurrentBag<VrModEntry>> allEntries, int failedSources, System.Action<List<VrModReviewMatchEntry>>? reviewCallback)
        {
            var currentMatchedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var has6DOF = false;
            var qualityTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var motionTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var statusTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pendingMatches = new List<VrModReviewMatchEntry>();

            var normalizedGame = GetNormalizedGameName(game);
            var normalizedGameTail = EditionTailVariant(normalizedGame);
            var threshold = _settings.FuzzyMatchThreshold;

            // What this game IS in Steam terms, worked out once for the whole catalog walk. A shared
            // App ID is a match on its own terms; a disagreement about App IDs is a refusal, whatever
            // the two names score.
            var gameAppIds = GetGameSteamAppIds(game);

            // Blocked listings, snapshotted once for the whole catalog walk (see RunFullScanAsync).
            var blockedKeys = new HashSet<string>(_settings.GetBlockedKeySnapshot(), StringComparer.Ordinal);

            foreach (var kvp in allEntries)
            {
                var sourceId = kvp.Key;

                foreach (var entry in kvp.Value)
                {
                    var entryAppId = entry.SteamAppIdForMatch;
                    var steamIdMatch = SteamIdsMatch(entryAppId, gameAppIds);

                    // Entries the user has never reviewed are the overwhelming majority of this loop,
                    // and almost all of them cannot reach the threshold with this game's name: skip
                    // those on the length bound before doing any name work.
                    // Entries that DO carry a stored decision are never pruned: a decision can come
                    // from a Steam App ID match, where the two names are unrelated by design, and
                    // pruning those would silently drop a decision the user made.
                    if (!TryGetEntryDecision(sourceId, entry, game.Id, out var decision))
                    {
                        // An App ID match needs no name similarity at all. A listing called "Morrowind"
                        // and a game called "The Elder Scrolls III: Morrowind GOTY Edition" are the same
                        // product, and the App ID each side publishes is what says so - the length bound
                        // below would never have compared them.
                        var normalizedEntry = GetNormalizedEntryName(entry.GameName);
                        if (!steamIdMatch
                            && !NameCanReachThreshold(normalizedEntry, normalizedGame, normalizedGameTail, threshold))
                            continue;
                        decision = MatchDecision.Pending;
                    }

                    switch (decision)
                    {
                        case MatchDecision.Accepted:
                            foreach (var cat in entry.Categories) currentMatchedCategories.Add(cat);
                            if (entry.Is6DOF == true) has6DOF = true;
                            foreach (var q in entry.Qualities) qualityTags.Add(q);
                            foreach (var m in entry.Motions) motionTags.Add(m);
                            foreach (var s in entry.Statuses) statusTags.Add(s);
                            // Per-match detail goes to Debug, as it does on the per-game path: a full scan
                            // writes one of these per game per listing, and Playnite's log would drown in it.
                            // The scan summary is the Info line.
                            _logger.Debug($"VRMod Tag Service: Auto-applied (accepted) '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}' ({CategoryTagSummary(entry)})");
                            break;
                        case MatchDecision.Rejected:
                            _logger.Debug($"VRMod Tag Service: Auto-skipped (rejected) '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}'");
                            break;
                        case MatchDecision.Pending:
                            // An App ID match scores as itself: it is not a fuzzy guess, it is the
                            // product identifier both sides publish.
                            var score = steamIdMatch
                                ? 1.0f
                                : BestNameScore(GetNormalizedEntryName(entry.GameName), normalizedGame, normalizedGameTail);
                            // A blocked listing offers this game on exact evidence only -
                            // the same rule the full scan and the cache builder apply. The Accepted
                            // branch above is deliberately not filtered: this path rebuilds the game's
                            // tags from its accepted matches and strips what nothing backs, so dropping
                            // a blocked listing's accepted pairing here would take its tags off - the
                            // one thing a block must never do.
                            if (blockedKeys.Contains(entry.MakeBlockKey(sourceId))
                                && !HasExactPairingEvidence(score, NameScoreFor(entry, game) >= 1.0f))
                                break;
                            if (score >= threshold)
                            {
                                // The names agree and the App IDs do not: that is a refusal, not a near
                                // miss. It is asked only of pairs nobody has decided about - a saved
                                // decision is the user's answer to exactly this question.
                                if (!steamIdMatch && SteamIdsConflict(entryAppId, gameAppIds))
                                {
                                    LogSteamIdRefusal(entry, game, gameAppIds);
                                    continue;
                                }

                                if (reviewCallback == null)
                                {
                                    // No dialog open, and no answer recorded for this pairing either. Not
                                    // ours to write: the game keeps whatever its saved decisions back and
                                    // gains nothing from this pass.
                                    _logger.Info($"VRMod Tag Service: Held '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}' for review (never accepted, nothing applied)");
                                }
                                else
                                {
                                    var src = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId);
                                    pendingMatches.Add(new VrModReviewMatchEntry
                                    {
                                        SourceId = sourceId,
                                        SourceName = src?.DisplayName ?? sourceId,
                                        SourceGameName = entry.GameName,
                                        DecisionKey = entry.MakeDecisionKey(sourceId, game.Id),
                                        SourceUrl = entry.SourceUrl ?? src?.WebsiteUrl,
                                        PlayniteGame = game,
                                        GameDisplayName = GetGameDisplayName(game),
                                        Score = score,
                                        Categories = entry.Categories,
                                        Is6DOF = entry.Is6DOF,
                                        Qualities = entry.Qualities,
                                        Motions = entry.Motions,
                                        ModStatuses = entry.Statuses,
                                        Status = NameScoreFor(entry, game) >= 1.0f
                                            ? MatchDecision.Accepted : MatchDecision.Pending
                                    });
                                }
                            }
                            else
                            {
                                // "Pending" is also what GetDecision answers for every entry nobody
                                // has ever decided about, so this branch runs against the entire catalog
                                // for every game scanned. A -1 score is the matcher's "cannot reach the
                                // threshold by any edit distance" prune, not a near miss: one renamed
                                // game logged 3173 of these, and Playnite rotates extension logs at a
                                // few MB, which would evict the lines that actually matter.
                                if (score > 0f)
                                    _logger.Debug($"VRMod Tag Service: Skipped Pending match for '{SafeLogText(entry.GameName)}' -> '{SafeLogText(game.Name)}' (score: {score:F2} < threshold: {_settings.FuzzyMatchThreshold:F2})");
                            }
                            break;
                    }
                }
            }

            if (currentMatchedCategories.Count > 0)
            {
                var umbrellaTag = EnsureTag(VrModCategories.TagUmbrella);
                foreach (var cat in currentMatchedCategories)
                {
                    if (VrModCategories.IsCatalogCategory(cat))
                        continue;
                    var tagName = VrModCategories.TagNameFor(cat);
                    var tag = EnsureTag(tagName);
                    AddTagToGame(game, tag);
                }
                if (has6DOF)
                    AddTagToGame(game, EnsureTag(VrModCategories.Tag6DOF));
                foreach (var q in qualityTags)
                    AddTagToGame(game, EnsureTag(VrModCategories.TagNameForQuality(q)));
                foreach (var m in motionTags)
                    AddTagToGame(game, EnsureTag(VrModCategories.TagNameForMotion(m)));
                foreach (var s in statusTags)
                    AddTagToGame(game, EnsureTag(VrModCategories.TagNameForStatus(s)));
                AddTagToGame(game, umbrellaTag);
            }

            var currentTagIds = new HashSet<Guid>();
            foreach (var cat in currentMatchedCategories)
            {
                if (VrModCategories.IsCatalogCategory(cat))
                    continue;
                var tag = EnsureTag(VrModCategories.TagNameFor(cat));
                currentTagIds.Add(tag.Id);
            }
            if (currentMatchedCategories.Count > 0)
            {
                var umbrellaTagForRemoval = EnsureTag(VrModCategories.TagUmbrella);
                currentTagIds.Add(umbrellaTagForRemoval.Id);
                if (has6DOF)
                    currentTagIds.Add(EnsureTag(VrModCategories.Tag6DOF).Id);
                foreach (var q in qualityTags)
                    currentTagIds.Add(EnsureTag(VrModCategories.TagNameForQuality(q)).Id);
                foreach (var m in motionTags)
                    currentTagIds.Add(EnsureTag(VrModCategories.TagNameForMotion(m)).Id);
                foreach (var s in statusTags)
                    currentTagIds.Add(EnsureTag(VrModCategories.TagNameForStatus(s)).Id);
            }

            if (failedSources > 0)
            {
                _logger.Warn($"VRMod Tag Service: {failedSources} source(s) failed this scan; skipping stale tag removal for '{SafeLogText(game.Name)}' (previously applied tags are preserved).");
            }
            else
            {
                // This scan saw the whole catalogue for this game, so its accepted matches are what
                // backs the game's plugin tags right now. Anything we own that they do not back comes
                // off - the same rule every other path uses, from a source going disabled to reset.
                var (tagsRemoved, linksChanged) = ReconcileOwnedTagsAndLinks(game, currentTagIds);
                if (tagsRemoved > 0)
                    _logger.Info($"VRMod Tag Service: Removed {tagsRemoved} stale VRMod tag(s) from '{SafeLogText(game.Name)}'");
                if (tagsRemoved > 0 || linksChanged)
                    _api.Database.Games.Update(game);
            }

            if (reviewCallback != null && pendingMatches.Count != 0)
            {
                reviewCallback(pendingMatches);
            }

            _logger.Info($"VRMod Tag Service: Game scan complete for '{SafeLogText(game.Name)}'.");
        }

        /// <summary>
        /// Takes <c>_newGameLock</c> and records the hold on the calling thread; disposing the
        /// return value releases it. Use as <c>using (NewGameLock()) { ... }</c> - the one
        /// sanctioned way to take this lock, because <see cref="EnsureUiHopIsSafe"/> can only see
        /// holds made here. Semantics are identical to a <c>lock</c> statement: Monitor.Enter/Exit
        /// in a try/finally, reentrant on the same thread (the depth counts nested holds).
        /// </summary>
        internal IDisposable NewGameLock()
        {
            Monitor.Enter(_newGameLock);
            _newGameLockDepth++;
            return new NewGameLockRelease(_newGameLock);
        }

        /// <summary>
        /// True when the calling thread currently holds <c>_newGameLock</c> through
        /// <see cref="NewGameLock"/>.
        /// </summary>
        internal static bool CurrentThreadHoldsNewGameLock => _newGameLockDepth > 0;

        /// <summary>
        /// The invariant a UI hop depends on: a thread that holds <c>_newGameLock</c> must not wait
        /// on Playnite's UI thread. That pair deadlocks - the waiting side cannot release the lock
        /// because it is parked in the dispatcher wait, while the UI thread (which pumps Playnite's
        /// library-change events, and those take this lock, see <see cref="NotifyLibraryUpdated"/>)
        /// cannot run while it is blocked behind that wait. Playnite's progress window is opened with
        /// <c>ShowDialog</c>, so the UI thread does pump during a scan - and what it pumps can be
        /// exactly the handler that needs this lock. This is the shape that once stalled a drain for
        /// the whole timeout the hop used to carry, and the hop no longer carries a timeout.
        ///
        /// It fails here instead of hanging: the log names the cause, and the exception ends the
        /// caller's progress action, which Playnite reports as a failed operation that the review
        /// dialog now surfaces (see <see cref="VrModReviewDialog.ProgressFailureText"/>). Only holds
        /// taken through <see cref="NewGameLock"/> are visible - a raw <c>lock (_newGameLock)</c>
        /// bypasses this, which is why the field's comment forbids it.
        ///
        /// The rule this enforces, and what a caller does instead of hopping, are in
        /// <c>agents/threading.md</c>. That pointer lives here and not in the message
        /// below: the message is read from an installed extension, where nothing of
        /// this repo is on disk to open.
        /// </summary>
        internal void EnsureUiHopIsSafe()
        {
            if (_newGameLockDepth == 0)
                return;
            var message = "VRMod Tag Service: refused to wait on Playnite's UI thread while holding "
                + "the new-game lock (lock-order inversion: the UI thread pumps library-change "
                + "handlers that take that lock).";
            _logger.Error(message);
            throw new InvalidOperationException(message);
        }

        /// <summary>Releases the new-game hold recorded by <see cref="NewGameLock"/>.</summary>
        private sealed class NewGameLockRelease : IDisposable
        {
            private readonly object _monitor;
            private bool _released;

            public NewGameLockRelease(object monitor)
            {
                _monitor = monitor;
            }

            public void Dispose()
            {
                if (_released)
                    return;
                _released = true;
                _newGameLockDepth--;
                Monitor.Exit(_monitor);
            }
        }

        /// <summary>
        /// Seeds the known-game set with every game currently in the library. Called from
        /// OnApplicationStarted (before the startup full scan runs): games present at seed time
        /// are covered by that full scan, so only games added to the library AFTER seeding are
        /// "new" and routed through <see cref="NotifyGamesAdded"/> / <see cref="NotifyLibraryUpdated"/>.
        /// Seeding is also where the library change events are subscribed: the baseline must exist
        /// before the first event can be judged against it.
        /// </summary>
        public void SeedKnownGames()
        {
            // The library walk happens OUTSIDE _newGameLock (see the lock-order note at the field):
            // enumerating Playnite's games is Playnite's work, over a LiteDB result set, with a
            // duration this class cannot bound. Holding our own lock across it would make every
            // library-change event thread - which arrives on Playnite's thread, and on a big library
            // that walk is seconds long - wait for it.
            var ids = SnapshotGameIds();
            using (NewGameLock())
                _knownGameIds = ids;
            SubscribeToLibraryChanges();
            _logger.Info("VRMod Tag Service: Seeded known games (new-game detection baseline).");
        }

        /// <summary>
        /// Reads the current library's game Ids into a local set. Exists so the only walks of
        /// <c>Database.Games</c> that happen near new-game state happen OUTSIDE that state's lock.
        /// A game added during the walk is not lost: Playnite raises <c>ItemCollectionChanged</c>
        /// for it, and the next drain re-reads the library.
        /// </summary>
        private HashSet<Guid> SnapshotGameIds()
        {
            var ids = new HashSet<Guid>();
            foreach (var g in _api.Database.Games)
                if (g != null && g.Id != Guid.Empty)
                    ids.Add(g.Id);
            return ids;
        }

        /// <summary>
        /// Subscribes to Playnite's per-game add/remove events. This is the trigger that actually
        /// sees a new game: Playnite raises OnLibraryUpdated only after an emulator/ROM library
        /// import, so manual adds, store-integration imports and "from installed" adds are invisible
        /// to it. Idempotent; paired with <see cref="UnsubscribeFromLibraryChanges"/> on dispose.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Attaching the handler only faults when Playnite's collection is already torn down (an unload racing startup). The full scan still covers those games, so the subscribe failure is logged and the service keeps working on its other triggers.")]
        public void SubscribeToLibraryChanges()
        {
            using (NewGameLock())
            {
                if (_libraryEventsSubscribed)
                    return;
                _libraryEventsSubscribed = true;
            }

            try
            {
                _api.Database.Games.ItemCollectionChanged += OnGamesItemCollectionChanged;
                _api.Database.Games.ItemUpdated += OnGamesItemUpdated;
                // Logged because "did Playnite ever call us?" is otherwise unanswerable from a
                // live session: without this line a missing tag looks like a matcher bug instead
                // of a missing event.
                _logger.Debug("VRMod Tag Service: subscribed to library collection changes.");
            }
            catch (Exception ex)
            {
                // Attach only faults if Playnite's collection is already torn down (plugin unload
                // racing startup). The full scan still covers those games, so a failed subscribe is
                // logged and the service keeps working on its other triggers.
                using (NewGameLock())
                    _libraryEventsSubscribed = false;
                _logger.Error($"VRMod Tag Service: could not subscribe to library change events: {ex}");
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Detaching from a collection Playnite has already destroyed throws, and the handler dies with that collection anyway. Nothing the plugin can still do about it, so it is logged at debug level.")]
        public void UnsubscribeFromLibraryChanges()
        {
            using (NewGameLock())
            {
                if (!_libraryEventsSubscribed)
                    return;
                _libraryEventsSubscribed = false;
            }

            try
            {
                _api.Database.Games.ItemCollectionChanged -= OnGamesItemCollectionChanged;
                _api.Database.Games.ItemUpdated -= OnGamesItemUpdated;
            }
            catch (Exception ex)
            {
                // Playnite's collection is already gone (plugin unload during shutdown): the handler
                // dies with it, so a failed detach is not a fault worth reporting.
                _logger.Debug($"VRMod Tag Service: library change event detach failed: {ex}");
            }

            _newGameDebounceTimer?.Dispose();
            _newGameDebounceTimer = null;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "An event handler that throws unwinds Playnite's own database write, so the game the user just added would be added by Playnite and never reported to us. Anything the handler faults on is deferred to the next scan instead.")]
        private void OnGamesItemCollectionChanged(object? sender, ItemCollectionChangedEventArgs<Game> args)
        {
            try
            {
                // Debug-level and one line per event: the only direct evidence, in a real Playnite
                // session, of which add paths reach the plugin at all.
                _logger.Debug($"VRMod Tag Service: library collection changed (+{args.AddedItems?.Count ?? 0} / -{args.RemovedItems?.Count ?? 0}).");
                NotifyGamesAdded(args.AddedItems);
            }
            catch (Exception ex)
            {
                _logger.Error($"VRMod Tag Service: new-game event handler faulted: {ex}");
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Same contract as the add handler: a handler that throws unwinds Playnite's own write, which would corrupt the very edit the user just made. A rename we miss is picked up by the next full scan.")]
        private void OnGamesItemUpdated(object? sender, ItemUpdatedEventArgs<Game> args)
        {
            try
            {
                var renamed = new List<Game>();
                if (args.UpdatedItems != null)
                {
                    foreach (var update in args.UpdatedItems)
                    {
                        // Playnite raises this for every edit: playtime, completion status, icon,
                        // links, sorting name. Only the name can change which VR mod entry a game
                        // matches, and "Add game → Manually…" is the case that matters most: Playnite
                        // inserts a placeholder game (named "New Game") the moment the dialog opens —
                        // that add is what reaches the collection-changed handler — and the user's
                        // Save is an Update that renames it. Without this path the finished title is
                        // only matched again by the next scheduled full scan.
                        var game = update.NewData;
                        var oldName = update.OldData?.Name;
                        if (game == null || game.Id == Guid.Empty || string.IsNullOrWhiteSpace(game.Name))
                            continue;
                        if (oldName != null && string.Equals(oldName, game.Name, StringComparison.OrdinalIgnoreCase))
                            continue;
                        renamed.Add(game);
                    }
                }

                if (renamed.Count == 0)
                    return;

                _logger.Debug($"VRMod Tag Service: library update event, {renamed.Count} game(s) renamed.");
                NotifyGamesRenamed(renamed);
            }
            catch (Exception ex)
            {
                _logger.Error($"VRMod Tag Service: game update event handler faulted: {ex}");
            }
        }

        /// <summary>
        /// A game Playnite says was just added to the library: mark it known (so the diff path does
        /// not report it a second time) and queue it for the fast per-game scan. Removals are not
        /// interesting here; a removed game's tags and decisions are handled by the reconcile path.
        /// </summary>
        public void NotifyGamesAdded(IEnumerable<Game>? addedGames)
        {
            if (addedGames == null)
                return;

            var newIds = new List<Guid>();
            using (NewGameLock())
            {
                // Playnite raises collection events while it is still starting up, before
                // OnApplicationStarted has seeded. With no baseline the event is the only evidence
                // there is, and it is authoritative about who was added, so those games are queued
                // anyway instead of being swallowed as "already known".
                _knownGameIds ??= new HashSet<Guid>();
                foreach (var game in addedGames)
                {
                    if (game == null || game.Id == Guid.Empty)
                        continue;
                    if (_knownGameIds.Add(game.Id))
                    {
                        _pendingNewGameIds.Add(game.Id);
                        newIds.Add(game.Id);
                    }
                }
            }

            if (newIds.Count == 0)
                return;

            _logger.Info($"VRMod Tag Service: Library changed: {newIds.Count} new game(s) queued for a VR mod scan.");
            ScheduleNewGameDrain();
        }

        /// <summary>
        /// A game whose name Playnite just changed. Matching keys off the name, so the new title has
        /// to be matched again. These games are already in the known-game baseline, so they cannot go
        /// through <see cref="NotifyGamesAdded"/> (which drops anything already known). Batched and
        /// debounced exactly like adds: one rename or a hundred cost a single source fetch.
        /// </summary>
        public void NotifyGamesRenamed(IEnumerable<Game>? renamedGames)
        {
            if (renamedGames == null)
                return;

            var queued = new List<Guid>();
            using (NewGameLock())
            {
                _knownGameIds ??= new HashSet<Guid>();
                foreach (var game in renamedGames)
                {
                    if (game == null || game.Id == Guid.Empty)
                        continue;
                    _knownGameIds.Add(game.Id);
                    if (_pendingNewGameIds.Add(game.Id))
                        queued.Add(game.Id);
                }
            }

            if (queued.Count == 0)
                return;

            _logger.Info($"VRMod Tag Service: Library changed: {queued.Count} renamed game(s) queued for a VR mod scan.");
            ScheduleNewGameDrain();
        }

        /// <summary>
        /// Runs <see cref="TryDrainNewGames"/> once the add burst has settled. Re-arming the one-shot
        /// timer on every event slides the deadline, so a bulk import drains as a single batch.
        /// </summary>
        private void ScheduleNewGameDrain()
        {
            Timer? timer;
            using (NewGameLock())
            {
                _newGameDebounceTimer ??= new Timer(_ => TryDrainNewGames(), null, Timeout.Infinite, Timeout.Infinite);
                timer = _newGameDebounceTimer;
            }

            try
            {
                timer?.Change(_newGameDebounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Unsubscribe/dispose raced this schedule. The batch is not lost: the pending Ids
                // stay queued and the next scan completion (ReleaseScanGate) drains them.
            }
        }

        /// <summary>
        /// Called from OnLibraryUpdated (Playnite fires it after a library update adds games AND
        /// downloads their "normal" metadata). Detects games added since the last seed/notify,
        /// marks them known, and schedules a batch scan for them. None are lost even if a scan
        /// holds the single-scan gate: they are kept pending and drained when that scan
        /// completes (see <see cref="TryDrainNewGames"/>).
        /// </summary>
        public void NotifyLibraryUpdated()
        {
            // Snapshot first, diff under the lock - the same leaf-lock rule as SeedKnownGames: the
            // walk of Playnite's collection must not happen while _newGameLock is held, because this
            // runs on Playnite's thread and the drain path on a timer thread wants the same lock.
            var currentIds = SnapshotGameIds();

            List<Guid> newIds;
            using (NewGameLock())
            {
                if (_knownGameIds == null)
                {
                    // Unseeded (defensive; OnApplicationStarted seeds before OnLibraryUpdated can
                    // fire). Adopt all current games as known so we never mass-scan; report nothing.
                    _knownGameIds = currentIds;
                    return;
                }

                newIds = new List<Guid>();
                foreach (var id in currentIds)
                {
                    if (_knownGameIds.Add(id))
                        newIds.Add(id);
                }
                foreach (var id in newIds)
                    _pendingNewGameIds.Add(id);
            }

            if (newIds.Count == 0)
                return;

            _logger.Info($"VRMod Tag Service: Library updated: {newIds.Count} new game(s) queued for a VR mod scan.");
            TryDrainNewGames();
        }

        /// <summary>
        /// Scans the pending new games (if any): snapshots the pending Ids, resolves them to live
        /// Game objects, and runs ONE gated batch scan (sources fetched once). Called from
        /// NotifyLibraryUpdated and after EVERY scan completes (see <see cref="ReleaseScanGate"/>),
        /// so a new game detected while a scan held the gate is still scanned. No-op when nothing
        /// is pending.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "A faulted drain re-queues its batch for the next scan; letting it escape would end the drain loop.")]
        private void TryDrainNewGames()
        {
            List<Guid> batch;
            using (NewGameLock())
            {
                if (_pendingNewGameIds.Count == 0)
                    return;
                batch = new List<Guid>(_pendingNewGameIds);
                _pendingNewGameIds.Clear();
            }

            var games = new List<Game>();
            foreach (var g in _api.Database.Games)
                if (batch.Contains(g.Id))
                    games.Add(g);
            if (games.Count == 0)
                return;

            // Background: the drain may run on a scan-completion thread; ScanGamesAsync acquires
            // the (just-freed) gate and fetches sources, so keep it off the caller's thread. If
            // the batch could not be scanned (a scan still holds the gate, or none was possible),
            // the batch is put back so the NEXT trigger (scan completion / library update) drains
            // it — a new game is never lost, only deferred.
            _ = Task.Run(async () =>
            {
                try
                {
                    // A bulk rename (a metadata-provider pass, a library import, pasting a curated VR
                    // list) arrives here as one batch, and per-game scans are the wrong shape for it
                    // (see MaxPerGameScanBatch): one catalog walk per game. Past that count the batch
                    // goes through the entry-driven full scan, which walks the catalog once.
                    var useFullScan = games.Count > MaxPerGameScanBatch;
                    if (useFullScan)
                        _logger.Info($"VRMod Tag Service: {games.Count} new/renamed game(s) queued at once; running one full library scan instead of {games.Count} per-game scans.");

                    var scanned = useFullScan
                        ? await RunFullScanAsync(null, false)
                        : await ScanGamesAsync(games);
                    if (!scanned)
                        RequeueNewGames(batch);
                }
                catch (Exception ex)
                {
                    _logger.Error($"VRMod Tag Service: new-game drain scan faulted: {ex}");
                    RequeueNewGames(batch);
                }
            });
        }

        /// <summary>
        /// Returns a just-taken batch of pending new-game Ids to the pending set (after a scan
        /// attempt that did not run, e.g. gate-skipped), so a later trigger drains them.
        /// </summary>
        private void RequeueNewGames(IEnumerable<Guid> ids)
        {
            using (NewGameLock())
            {
                foreach (var id in ids)
                    _pendingNewGameIds.Add(id);
            }
        }

        /// <summary>
        /// Every entry currently held in the per-source cache. A view of state rather than an
        /// operation, so it is exposed as a property.
        /// </summary>
        public IEnumerable<VrModEntry> AllCachedEntries
        {
            get
            {
                foreach (var kvp in _sourceCache)
                {
                    foreach (var entry in kvp.Value.Entries)
                    {
                        yield return entry;
                    }
                }
            }
        }

        private static readonly string[] DecisionKeySeparators = { "||" };

        public IEnumerable<VrModEntry> GetVrModEntriesForGame(Game game, IEnumerable<VrModEntry> allEntries)
        {
            var normalizedGame = GetNormalizedGameName(game);
            var normalizedGameTail = EditionTailVariant(normalizedGame);
            var threshold = _settings.FuzzyMatchThreshold;
            var gameAppIds = GetGameSteamAppIds(game);

            foreach (var entry in allEntries)
            {
                if (EntryMatchesGame(entry, normalizedGame, normalizedGameTail, gameAppIds, threshold))
                {
                    yield return entry;
                }
            }
        }

        public List<MetadataNameProperty> GetVrTagsForGame(Game game)
        {
            var tags = new List<MetadataNameProperty>();
            var tagIds = game.TagIds ?? new List<Guid>();
            var tagLookup = _tagIdCache ?? new Dictionary<Guid, Tag>();

            foreach (var tagId in tagIds)
            {
                if (!tagLookup.TryGetValue(tagId, out var tag))
                {
                    tag = _api.Database.Tags.FirstOrDefault(t => t.Id == tagId);
                    if (tag != null)
                        tagLookup[tagId] = tag;
                }
                if (tag != null && VrModCategories.IsPluginTagName(tag.Name))
                {
                    tags.Add(new MetadataNameProperty(tag.Name));
                }
            }

            return tags;
        }

        public List<MetadataNameProperty> ComputeTagsForGame(Game game)
        {
            var tagNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tags = new List<MetadataNameProperty>();
            var allEntries = AllCachedEntries.ToList();

            if (allEntries.Count == 0)
                return tags;

            var normalizedGame = GetNormalizedGameName(game);
            var normalizedGameTail = EditionTailVariant(normalizedGame);
            var threshold = _settings.FuzzyMatchThreshold;
            var gameAppIds = GetGameSteamAppIds(game);

            foreach (var entry in allEntries)
            {
                if (EntryMatchesGame(entry, normalizedGame, normalizedGameTail, gameAppIds, threshold))
                {
                    // One category tag per (non-catalog) category — a mod may have several.
                    foreach (var category in entry.Categories)
                    {
                        var tagName = VrModCategories.TagNameFor(category);
                        if (!VrModCategories.IsCatalogCategory(category) && tagNames.Add(tagName))
                        {
                            tags.Add(new MetadataNameProperty(tagName));
                        }
                    }
                    if (entry.Is6DOF == true && tagNames.Add(VrModCategories.Tag6DOF))
                    {
                        tags.Add(new MetadataNameProperty(VrModCategories.Tag6DOF));
                    }
                    foreach (var q in entry.Qualities)
                    {
                        var qTag = VrModCategories.TagNameForQuality(q);
                        if (tagNames.Add(qTag))
                            tags.Add(new MetadataNameProperty(qTag));
                    }
                    foreach (var m in entry.Motions)
                    {
                        var mTag = VrModCategories.TagNameForMotion(m);
                        if (tagNames.Add(mTag))
                            tags.Add(new MetadataNameProperty(mTag));
                    }
                    foreach (var s in entry.Statuses)
                    {
                        var sTag = VrModCategories.TagNameForStatus(s);
                        if (tagNames.Add(sTag))
                            tags.Add(new MetadataNameProperty(sTag));
                    }
                }
            }

            return tags;
        }

        private Tag EnsureTag(string tagName)
        {
            if (_tagCache != null && _tagCache.TryGetValue(tagName, out var cached))
                return cached;

            var tag = _api.Database.Tags.FirstOrDefault(t => t.Name == tagName);
            if (tag == null)
                tag = _api.Database.Tags.Add(tagName);

            _tagCache?.Add(tagName, tag);
            if (_tagIdCache != null && !_tagIdCache.ContainsKey(tag.Id))
                _tagIdCache[tag.Id] = tag;
            return tag;
        }

        private Tag? GetCachedOrDbTag(Guid tagId)
        {
            if (_tagIdCache != null && _tagIdCache.TryGetValue(tagId, out var cached))
                return cached;
            return _api.Database.Tags.FirstOrDefault(t => t.Id == tagId);
        }

        private void AddTagToGame(Game game, Tag tag)
        {
            var current = game.TagIds;
            if (current != null && current.Contains(tag.Id))
                return;

            var next = current == null ? new List<Guid>() : new List<Guid>(current);
            next.Add(tag.Id);
            // The order is deliberate: SetTags is what a game's views listen to, Update() is a
            // separate listener and the one required for the change to reach games.db.
            VrModGameTags.SetTags(game, next);
            _api.Database.Games.Update(game);
        }

        /// <summary>
        /// Applies the primary category tag plus any orthogonal capability facet
        /// tags (e.g. the 6DOF tag) for a matched entry to a game. Returns the ids of
        /// every tag it applied (the category tag plus any facet tags), so a caller can
        /// track the exact tag set a scan expects on each game and reconcile away stale
        /// facets/categories on later scans (see ReconcileMatchedGameTags).
        /// </summary>
        private List<Guid> ApplyEntryTags(Game game, VrModEntry entry)
        {
            // Apply every tag this entry's own set names (the category tag and any facets).
            // A catalog category contributes none of these (see IsCatalogCategory), so a
            // catalog match applies no tag of its own - only the umbrella, which the caller
            // adds at the game level. TagNamesFor is the single source of truth shared with
            // the review-dialog preview and the changed-tag detection, so all three stay in
            // lockstep.
            var applied = new List<Guid>();
            foreach (var name in VrModCategories.TagNamesFor(entry))
            {
                var tag = EnsureTag(name);
                AddTagToGame(game, tag);
                applied.Add(tag.Id);
            }
            return applied;
        }

        private void LogScanSummary(ConcurrentDictionary<string, (int TotalEntries, int Matches, int Rejected)> statsBySource, HashSet<Guid> matchedGames, List<VrModReviewMatchEntry> pendingMatches)
        {
            _logger.Info("VRMod Tag Service: === Scan Summary ===");

            int totalEntries = 0, totalMatches = 0, totalRejected = 0;
            foreach (var kvp in statsBySource)
            {
                var sourceId = kvp.Key;
                var total = kvp.Value.TotalEntries;
                var matches = kvp.Value.Matches;
                var rejected = kvp.Value.Rejected;
                var source = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId);
                var displayName = source?.DisplayName ?? sourceId;
                _logger.Info($"VRMod Tag Service:   [{displayName}] Total: {total}, Matches: {matches}, Rejected: {rejected}");
                totalEntries += total;
                totalMatches += matches;
                totalRejected += rejected;
            }
            _logger.Info($"VRMod Tag Service: Total entries scanned: {totalEntries}, Total matches: {totalMatches}, Total rejected: {totalRejected}");

            if (pendingMatches.Count != 0)
            {
                var accepted = pendingMatches.Count(m => m.Status == MatchDecision.Accepted);
                var stillPending = pendingMatches.Count(m => m.Status == MatchDecision.Pending);
                _logger.Info($"VRMod Tag Service: Pending review: {pendingMatches.Count} (auto-accepted: {accepted}, still pending: {stillPending})");
            }

            if (matchedGames.Count > 0)
            {
                _logger.Info($"VRMod Tag Service: Tagged games: {matchedGames.Count}");
                foreach (var gameId in matchedGames)
                {
                    // O(1) via the per-scan game-id index (a database scan would be O(games)).
                    if (_gameIdCache != null && _gameIdCache.TryGetValue(gameId, out var game))
                        _logger.Debug($"VRMod Tag Service:   - {SafeLogText(game.Name)}");
                }
            }

            if (_lastUnmatchedEntries != null && _lastUnmatchedEntries.Count > 0)
            {
                var topSources = _lastUnmatchedEntries
                    .GroupBy(e => e.SourceName)
                    .OrderByDescending(g => g.Count())
                    .Take(3)
                    .ToList();

                _logger.Info($"VRMod Tag Service: {_lastUnmatchedEntries.Count} source entries did not match any game:");
                foreach (var src in topSources)
                {
                    _logger.Info($"VRMod Tag Service:   [{src.Key}] {src.Count()} unmatched: {string.Join(", ", src.Take(3).Select(e => $"\"{SafeLogText(e.EntryName)}\""))}");
                }
                if (_lastUnmatchedEntries.Count > 15)
                {
                    _logger.Info($"VRMod Tag Service:   ... and {_lastUnmatchedEntries.Count - 15} more");
                }
            }

            if (_lastSuggestions != null && _lastSuggestions.Count > 0)
            {
                // A scan that matched nothing is not a scan that found nothing. These pairings are not
                // applied and not counted as matches; they are the review dialog's to decide, and the
                // log is where a user who never opens that dialog can find out they exist.
                _logger.Info($"VRMod Tag Service: {_lastSuggestions.Count} listing(s) have a candidate game the name rules will not assert "
                    + "— open 'Review all matches' to decide them:");
                foreach (var s in _lastSuggestions.Take(10))
                {
                    _logger.Info($"VRMod Tag Service:   [{s.SourceName}] '{SafeLogText(s.EntryName)}' ~ '{SafeLogText(s.GameName)}' — {s.Reason}");
                }
                if (_lastSuggestions.Count > 10)
                {
                    _logger.Info($"VRMod Tag Service:   ... and {_lastSuggestions.Count - 10} more");
                }
            }

            // Surface enabled sources that returned 0 entries (anomalous — a healthy source always
            // returns entries). Such a source is invisible to the per-source stats above because it
            // contributed no entries, so flag it explicitly here.
            var noDataSources = _registry.GetEnabledSources().Where(s =>
                _settings.SourceStatuses != null
                && _settings.SourceStatuses.TryGetValue(s.SourceId.ToLowerInvariant(), out var st)
                && st.LastResult && st.LastEntryCount == 0);
            foreach (var source in noDataSources)
                _logger.Warn($"VRMod Tag Service: Source {source.DisplayName} returned 0 entries (no data). It may have changed or be temporarily unavailable.");

            _logger.Info("VRMod Tag Service: === End Summary ===");
        }

        /// <summary>
        /// The game context menu's "Reset my decisions for this game...": forgets the selected games' stored
        /// decisions, and takes off what those decisions put on the games - their tags and source links - in
        /// the same action. Those were always two halves of one thing: the tags are the projection of the
        /// record, so forgetting the record and leaving the tags up leaves a game claiming a mod the plugin
        /// knows nothing about, which no later scan is obliged to notice (a failed source skips the stale
        /// pass, and a mod the sources stopped listing never returns to it). The next scan offers the mods
        /// again, which is the point of the item, and is also the way back from a reject.
        /// </summary>
        /// <remarks>
        /// Decisions are cleared before the games are cleaned, because a game's links are partly kept alive
        /// by its own recorded decisions - reconciling first would re-earn a link for a decision that is
        /// about to be deleted. The tag and link work goes through
        /// <see cref="ReconcileOwnedTagsAndLinks"/>, the one rule, with nothing left to back any of it.
        ///
        /// Like the other menu actions this neither fetches nor scans, so it runs without the single-scan
        /// gate rather than queueing behind a running scan.
        /// </remarks>
        /// <param name="games">The selected games. Games outside this set are not touched.</param>
        /// <param name="onProgress">Optional <c>(current, total, gameName)</c> called once per game.</param>
        /// <param name="cancellationToken">Checked once per game.</param>
        /// <returns>The number of games whose tags or links changed.</returns>
        public int ResetDecisionsForGames(IReadOnlyList<Game>? games, System.Action<int, int, string>? onProgress = null, System.Threading.CancellationToken cancellationToken = default)
        {
            var gameList = (games ?? new List<Game>()).Where(g => g != null).ToList();
            if (gameList.Count == 0)
                return 0;

            _settings.ClearDecisionsForGames(gameList.Select(g => g.Id).ToList());

            var gamesChanged = 0;
            var current = 0;
            var ownedTagIds = PluginTagIds();
            using (_api.Database.BufferedUpdate())
            {
                foreach (var game in gameList)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    onProgress?.Invoke(++current, gameList.Count, SafeLogText(game.Name));

                    var (removedCount, linkChanged) = ReconcileOwnedTagsAndLinks(game, keepTagIds: null, ownedTagIds);
                    if (removedCount > 0 || linkChanged)
                    {
                        _api.Database.Games.Update(game);
                        gamesChanged++;
                        _logger.Info($"VRMod Tag Service: Reset the decisions of '{SafeLogText(game.Name)}' and removed {removedCount} tag(s){(linkChanged ? " and its source link(s)" : string.Empty)}.");
                    }
                }
            }

            _logger.Info($"VRMod Tag Service: Reset {gameList.Count} game(s); {gamesChanged} game(s) had tags or links to clean.");
            // Whatever this pass removed from the links, it also dropped from the ledger; see RemoveTagsForSource.
            FlushLedgerChanges();
            return gamesChanged;
        }

        /// <summary>
        /// THE rule for what the plugin may take off a game: a tag this plugin owns comes off when nothing
        /// backs it any more, and the game's source links are reconciled against its decisions in the same
        /// pass. Every path that changes or loses track of a game's decisions goes through here - the scan's
        /// stale pass, the per-facet reconciliation, a source being disabled, a reject, a reset - because
        /// five copies of the loop is five chances for "what backs a tag" to mean five different things.
        ///
        /// It changes the in-memory game only and never persists it: the callers keep their own update
        /// shape, and the scan paths must not call Update while enumerating the game collection.
        /// </summary>
        /// <param name="game">The game to clean.</param>
        /// <param name="keepTagIds">
        /// Tags that stay although they are ours. Null means nothing backs any of them, so every owned tag
        /// on the game comes off - which is what a reset, a reject or a game that dropped out of every match
        /// means. An empty set means the same thing as a collection; pass null for "no record exists".
        /// </param>
        /// <param name="candidateTagIds">Tags considered at all, when the caller can only speak for some of
        /// them: a disabled source names the tags its own decisions claimed, and must not touch a tag another
        /// source put there. Null means every tag this plugin owns is a candidate.</param>
        /// <param name="reconcileLinks">Whether to reconcile the game's source links too. Only the facet
        /// pass, which changes no decision and so invalidates no link, passes false.</param>
        /// <returns>How many tags came off, and whether a link changed.</returns>
        private (int TagsRemoved, bool LinksChanged) ReconcileOwnedTagsAndLinks(
            Game game,
            HashSet<Guid>? keepTagIds,
            HashSet<Guid>? candidateTagIds = null,
            bool reconcileLinks = true)
        {
            var removedCount = 0;
            var tagIds = game.TagIds;
            if (tagIds != null && tagIds.Count > 0)
            {
                // "Ours" is decided by the tag NAME, never by a tag id seen somewhere: a tag id taken from
                // a game is not proof the plugin made it, and the ids outlive the games they were made for.
                var owned = candidateTagIds ?? PluginTagIds();
                // Collected into a new list rather than shortened where it stands: a game's views
                // refresh when the tag list is handed over, not when an id vanishes out of the one it
                // already has (see VrModGameTags). Surviving ids keep their order and duplicates.
                var kept = new List<Guid>(tagIds.Count);
                foreach (var tagId in tagIds)
                {
                    if (owned.Contains(tagId) && (keepTagIds == null || !keepTagIds.Contains(tagId)))
                    {
                        removedCount++;
                        continue;
                    }

                    kept.Add(tagId);
                }

                if (removedCount > 0)
                    VrModGameTags.SetTags(game, kept);
            }

            return (removedCount, reconcileLinks ? ReconcileSourceLinksCore(game) : false);
        }

        private void RemoveStaleTags(HashSet<Guid> currentMatches)
        {
            var gamesToUpdate = new List<Game>();
            var staleGames = new List<Game>();
            // Once for the pass, not once per game: this loop walks the whole library, and the tag
            // database does not change while tags are only ever taken off games.
            var ownedTagIds = PluginTagIds();
            foreach (var game in _api.Database.Games)
            {
                if (game.TagIds == null)
                    continue;

                if (currentMatches.Contains(game.Id))
                    continue;

                // No decision of this game survived the drop-out check above, so nothing backs any tag we
                // own on it: wipe the lot through the one rule. Links are NOT reconciled here - the clear
                // below deletes the decisions they are judged against, so the reconcile belongs after it.
                var (removedCount, _) = ReconcileOwnedTagsAndLinks(game, keepTagIds: null, ownedTagIds, reconcileLinks: false);
                if (removedCount > 0)
                {
                    _logger.Info($"VRMod Tag Service: Removed {removedCount} stale VRMod tag(s) from '{SafeLogText(game.Name)}' (no longer matched)");

                    // The game dropped out of every match - drop ALL its per-mapping decisions
                    // (keyed by this game's Id, so a same-name store duplicate is NOT cleared).
                    // Deferred to one bulk clear below, not per game: ClearDecisionsForGame locates a
                    // game's keys by walking the whole decision map, so one call per stale game is
                    // O(games x stored decisions).
                    staleGames.Add(game);
                }
                if (removedCount > 0)
                    gamesToUpdate.Add(game);
            }

            // Decisions go first, then link reconciliation - the order the per-game loop had. A game's
            // links are partly kept alive by its own recorded decisions (BuildLinkPlan walks
            // GetDecisionsForGame), so reconciling before the clear would re-earn a link for a decision
            // that is about to be deleted. Cross-game order does not matter: a clear touches only keys
            // carrying that game's Id, and a reconcile reads only its own game's decisions.
            _settings.ClearDecisionsForGames(staleGames.Select(g => g.Id).ToList());
            foreach (var game in staleGames)
                ReconcileSourceLinksCore(game);

            // Persist after enumeration finishes (calling Update mid-foreach invalidates the enumerator).
            foreach (var game in gamesToUpdate)
                _api.Database.Games.Update(game);
        }

        /// <summary>
        /// Reconciles the VRMod tags on games that are still matched this scan: any VRMod tag that
        /// the scan no longer justifies (a facet like 6DOF dropped from a source entry, or a
        /// category the source no longer lists the game under) is removed. Only auto-applied games
        /// are touched (the ones in expectedTagsByGame), and only after a clean scan (no failed
        /// sources) — see RunFullScanAsync. Decisions are not touched (facets are not decisions).
        /// </summary>
        private void ReconcileMatchedGameTags(Dictionary<Guid, HashSet<Guid>> expectedTagsByGame)
        {
            if (expectedTagsByGame.Count == 0)
                return;

            foreach (var kvp in expectedTagsByGame)
            {
                if (_gameIdCache == null || !_gameIdCache.TryGetValue(kvp.Key, out var game))
                    continue;

                // What the scan still justifies stays; every other tag we own on this game came off. Links
                // are left alone: this pass changes no decision, so no link it reads has gone stale.
                var (removedCount, _) = ReconcileOwnedTagsAndLinks(game, kvp.Value, reconcileLinks: false);
                if (removedCount > 0)
                {
                    _logger.Info($"VRMod Tag Service: Removed {removedCount} VRMod tag(s) from '{SafeLogText(game.Name)}' (no longer listed by a source this scan)");
                    _api.Database.Games.Update(game);
                }
            }
        }

        /// <summary>
        /// Rewrites the tag names this plugin used to mint into the spelling it mints today, on the games
        /// it tagged. <see cref="VrModCategories.TagValueAliases"/> is the list; today it holds one rename:
        /// "VRMod Full Motion Controls" (RototRobot's category) into "VRMod Full Motion" (PCVR Central's
        /// motion level) - two tags on one game for one claim, measured on a real library as 54 games with
        /// the new name, 37 with the old, 22 carrying both.
        ///
        /// Runs on every full scan and does nothing when no game carries an old name, so it is self-healing
        /// (a library restored from an older backup gets folded again) instead of a versioned one-shot. Only
        /// games carrying the umbrella "VRMod" tag - the marker this plugin applies - are touched, and only
        /// the rename itself: a game that already has the current tag simply loses the old one.
        /// </summary>
        /// <returns>The number of games whose tags were rewritten.</returns>
        public int MigrateLegacyTagNames()
        {
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var alias in VrModCategories.TagValueAliases)
            {
                var legacyName = $"{VrModCategories.TagUmbrella} {alias.Key}";
                var canonicalName = VrModCategories.TagNameFor(alias.Key);
                if (!legacyName.Equals(canonicalName, StringComparison.Ordinal))
                    renames[legacyName] = canonicalName;
            }
            if (renames.Count == 0)
                return 0;

            var legacyTags = _api.Database.Tags
                .Where(t => t.Name != null && renames.ContainsKey(t.Name))
                .ToList();
            if (legacyTags.Count == 0)
                return 0;

            var replacementById = new Dictionary<Guid, (string LegacyName, string CanonicalName, Tag ReplacementTag)>();
            foreach (var tag in legacyTags)
            {
                var legacyName = tag.Name!;
                var canonicalName = renames[legacyName];
                replacementById[tag.Id] = (legacyName, canonicalName, EnsureTag(canonicalName));
            }
            var umbrellaTag = EnsureTag(VrModCategories.TagUmbrella);

            // O(1) per game through the per-scan index when a scan built one; a database walk otherwise.
            var games = _gameIdCache != null ? _gameIdCache.Values.ToList() : _api.Database.Games.ToList();
            var changedGames = 0;
            foreach (var game in games)
            {
                if (game.TagIds == null || !game.TagIds.Contains(umbrellaTag.Id))
                    continue;

                var rewritten = false;
                // Written as a new list rather than edited where it stands (see VrModGameTags): a
                // legacy tag removed in place leaves the game on screen still wearing it.
                var tagIds = new List<Guid>(game.TagIds.Count);
                foreach (var tagId in game.TagIds)
                {
                    if (!replacementById.TryGetValue(tagId, out var rename))
                    {
                        tagIds.Add(tagId);
                        continue;
                    }

                    rewritten = true;
                    if (!game.TagIds.Contains(rename.ReplacementTag.Id) && !tagIds.Contains(rename.ReplacementTag.Id))
                        tagIds.Add(rename.ReplacementTag.Id);
                    _logger.Info($"VRMod Tag Service: Replaced '{SafeLogText(rename.LegacyName)}' with '{SafeLogText(rename.CanonicalName)}' on '{SafeLogText(game.Name)}'");
                }

                if (rewritten)
                {
                    changedGames++;
                    VrModGameTags.SetTags(game, tagIds);
                    _api.Database.Games.Update(game);
                }
            }

            if (changedGames > 0)
                _logger.Info($"VRMod Tag Service: legacy tag rename applied to {changedGames} game(s)");
            return changedGames;
        }

        /// <summary>
        /// Removes the VRMod tags that came from a source the user just disabled, so the library
        /// stays clean. A game that had this source as its ONLY source loses all its VRMod tags;
        /// a game shared with other sources loses only the category tags whose category this source
        /// was the sole accepted source for (facets like 6DOF and the umbrella tag are kept — a
        /// still-matched game keeps them). Decisions are intentionally NOT touched here: an accepted
        /// decision stays (dormant while the source is disabled) so re-enabling the source re-applies
        /// the tags automatically on the next scan; X-only games have theirs cleared naturally by the
        /// next scan's stale-tag pass (RemoveStaleTags).
        /// </summary>
        /// <param name="sourceId">The source the user disabled.</param>
        /// <returns>The number of games whose tags were changed.</returns>
        public int RemoveTagsForSource(string sourceId)
        {
            var source = _registry.Sources.FirstOrDefault(s => string.Equals(s.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
            if (source == null)
                return 0;
            if (source.IsEnabled)
            {
                _logger.Info($"VRMod Tag Service: RemoveTagsForSource('{source.DisplayName}'): source is still enabled; nothing to clean up.");
                return 0;
            }

            // Group every recorded decision by Playnite game Id. The decision key is
            // sourceId||sourceGame||{gameId:D} (per-mapping); the game Id is parts[2].
            var byGame = new Dictionary<string, List<(string SourceId, string Key, string Decision)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _settings.SnapshotMatchDecisions())
            {
                var parts = kvp.Key.Split(DecisionKeySeparators, StringSplitOptions.None);
                if (parts.Length < 3)
                    continue;
                if (!byGame.TryGetValue(parts[2], out var list))
                {
                    list = new List<(string, string, string)>();
                    byGame[parts[2]] = list;
                }
                list.Add((parts[0], kvp.Key, kvp.Value));
            }

            // Precompute the VR tag id set and a name->id map so per-game removal needs no per-tag DB lookups.
            var nameToTagId = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _api.Database.Tags)
            {
                if (string.IsNullOrEmpty(t.Name))
                    continue;
                nameToTagId[t.Name] = t.Id;
            }

            // The tag ids an accepted decision's stored baseline resolves to (its category tags + facets).
            List<Guid> BaselineTagIds(string key)
            {
                var ids = new List<Guid>();
                var baseline = _settings.GetSourceTags(key);
                if (baseline == null)
                    return ids;
                foreach (var name in baseline)
                {
                    if (name.Length > 0 && nameToTagId.TryGetValue(name, out var id))
                        ids.Add(id);
                }
                return ids;
            }

            var gamesToUpdate = new List<Game>();
            foreach (var game in _api.Database.Games)
            {
                if (!byGame.TryGetValue(game.Id.ToString("D"), out var gameDecisions) || gameDecisions.Count == 0)
                    continue;

                var xDecisions = gameDecisions.Where(d => string.Equals(d.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (xDecisions.Count == 0)
                    continue;

                // Tags this source still backs via an accepted decision (from the stored baselines).
                var xTagIds = new HashSet<Guid>();
                foreach (var d in xDecisions.Where(d => string.Equals(d.Decision, "Accepted", StringComparison.OrdinalIgnoreCase)))
                    foreach (var id in BaselineTagIds(d.Key))
                        xTagIds.Add(id);

                // Tags still backed by an accepted decision from ANOTHER source (so a shared tag survives).
                var otherTagIds = new HashSet<Guid>();
                var hasOtherAccepted = false;
                foreach (var d in gameDecisions)
                {
                    if (string.Equals(d.SourceId, sourceId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.Equals(d.Decision, "Accepted", StringComparison.OrdinalIgnoreCase))
                        continue;
                    hasOtherAccepted = true;
                    foreach (var id in BaselineTagIds(d.Key))
                        otherTagIds.Add(id);
                }

                var (removedCount, linkChanged) = ReconcileOwnedTagsAndLinks(
                    game,
                    hasOtherAccepted ? otherTagIds : null,
                    hasOtherAccepted ? xTagIds : null);

                if (removedCount > 0 || linkChanged)
                {
                    _logger.Info($"VRMod Tag Service: Removed {removedCount} VRMod tag(s) and stale source link(s) from '{SafeLogText(game.Name)}' (source '{source.DisplayName}' disabled).");
                    gamesToUpdate.Add(game);
                }
            }

            // Persist after enumeration finishes (calling Update mid-foreach invalidates the enumerator).
            foreach (var game in gamesToUpdate)
                _api.Database.Games.Update(game);

            // The ledger goes here, not at the caller. This runs from the settings dialog, which only
            // writes that file if the user presses Save afterwards - dismiss it instead and the links are
            // already off the games while the file still says they are ours. An operation that moved the
            // ledger asks for the write itself, whatever the caller does next; it is a no-op when the
            // ledger did not move, so a pass that changed no links still writes nothing.
            FlushLedgerChanges();

            return gamesToUpdate.Count;
        }

        /// <summary>
        /// Removes every VRMod tag from every game in the library (the "Reset and remove tags"
        /// option of the review dialog's reset confirmation). This is a clean wipe: after it, the
        /// library has no VRMod tags at all, matching the cleared decisions. Unlike
        /// <see cref="RemoveTagsForSource"/> it is not gated on a disabled source — it is called
        /// when the user explicitly asked for a full reset.
        /// </summary>
        /// <returns>The number of games whose tags were changed.</returns>
        public int RemoveAllVrModTags()
        {
            return RemoveAllVrModTags(null, CancellationToken.None);
        }

        /// <summary>
        /// Removes every VRMod tag from every game, reporting progress per game so a long reset
        /// (hundreds/thousands of games) can show a progress bar instead of a frozen UI. The
        /// per-game work (tag removal + source-link reconciliation) is pure in-memory mutation;
        /// the actual <c>Games.Update</c> calls are issued once, after the loop, inside a
        /// <see cref="IDatabase.BufferedUpdate"/> so they commit — and notify the UI — once.
        /// </summary>
        /// <param name="onProgress">Optional <c>(current, total, gameName)</c> called once per game, before its work.</param>
        /// <param name="cancellationToken">When cancelled, remaining games are skipped (the work done
        /// so far still commits).</param>
        /// <returns>The number of games changed.</returns>
        public int RemoveAllVrModTags(System.Action<int, int, string>? onProgress, System.Threading.CancellationToken cancellationToken = default)
        {
            return RemoveAllVrModTags(null, onProgress, cancellationToken);
        }

        /// <summary>
        /// Removes every VRMod tag, reporting progress per game. When <paramref name="games"/> is
        /// supplied, only those games are touched — the review dialog passes its matched games so a
        /// reset on a big library is fast. A game carries a VRMod tag only if it was matched (tags
        /// are applied on accept / during the scan), so scoping to the matches misses nothing; a
        /// match row without the tag is a cheap no-op. When <c>null</c>, the whole library is
        /// scanned (the <see cref="UninstallCleanup"/> path, a full wipe). The per-game work (tag
        /// removal + source-link reconciliation) is pure in-memory mutation; the
        /// <c>Games.Update</c> calls are issued once, after the loop, inside a
        /// <see cref="IDatabase.BufferedUpdate"/> so they commit — and notify the UI — once.
        /// </summary>
        /// <param name="games">The games to scope the removal to, or <c>null</c> for the whole library.</param>
        /// <param name="onProgress">Optional <c>(current, total, gameName)</c> called once per game, before its work.</param>
        /// <param name="cancellationToken">When cancelled, remaining games are skipped (the work done so far still commits).</param>
        /// <returns>The number of games changed.</returns>
        public int RemoveAllVrModTags(System.Collections.Generic.IEnumerable<Game>? games, System.Action<int, int, string>? onProgress = null, System.Threading.CancellationToken cancellationToken = default)
        {
            // Scope the loop: the supplied games (the review dialog's matches) or the whole library.
            // De-duplicated (by reference) so a game matched by several sources is touched once.
            var scope = games == null
                ? _api.Database.Games.ToList()
                : games.Where(g => g != null).Distinct().ToList();
            var total = scope.Count;
            var gamesToUpdate = new List<Game>();
            var ownedTagIds = PluginTagIds();
            var current = 0;
            foreach (var game in scope)
            {
                current++;
                onProgress?.Invoke(current, total, game.Name);
                if (cancellationToken.IsCancellationRequested)
                    break;

                var (removedCount, linkChanged) = ReconcileOwnedTagsAndLinks(game, keepTagIds: null, ownedTagIds);

                if (removedCount > 0)
                    _logger.Info($"VRMod Tag Service: Removed {removedCount} VRMod tag(s) from '{SafeLogText(game.Name)}' (all decisions reset).");

                if (removedCount > 0 || linkChanged)
                    gamesToUpdate.Add(game);
            }

            // Persist after the loop. Buffered so the per-game updates commit — and notify the UI — once.
            using (_api.Database.BufferedUpdate())
            {
                foreach (var game in gamesToUpdate)
                    _api.Database.Games.Update(game);
            }

            // Flushed here for the same reason as RemoveTagsForSource, and sharper here: the review
            // dialog's reset writes settings *before* it asks for this removal, so on this path the
            // caller's save cannot possibly cover it - the links come off the games after the file was
            // written, and the file keeps claiming rows that no longer exist.
            FlushLedgerChanges();

            return gamesToUpdate.Count;
        }

        /// <summary>
        /// The game context menu's "Reject all assigned VR mods on this game...": marks the source
        /// listings assigned to these games as <see cref="MatchDecision.Rejected"/>, and removes what
        /// those assignments left behind - the games' VRMod tags and their source links - now, instead of
        /// leaving it to a later scan's stale-tag pass, which any failed source skips and which would
        /// offer the mods again.
        /// </summary>
        /// <remarks>
        /// What gets vetoed is what the record can name: this game's accepted decisions. Every other
        /// listing that merely fits the game is a suggestion the user has not answered, and "this mod is
        /// wrong" is not "no mod could ever be right" - so a suggestion stays a suggestion, and the
        /// label's promise that other mods keep being offered is true.
        ///
        /// One state needs the catalog instead of the record: a game that wears our tags while no decision
        /// names any pairing for it. That is what an older build left behind, back when a scan could apply
        /// a Pending match without asking; a scan cannot do that any more, so the state is legacy and the
        /// record is blind to it. For those games alone the cached listings are matched against the game
        /// and the matches are vetoed as the best available reading of what put the tags there. With no
        /// cached listings the tags and links still come off, but such a pairing is not vetoed and the
        /// next scan offers it again - logged as a Warn, because the user asked for the opposite.
        ///
        /// A vetoed pairing keeps showing up in the review list as Rejected, which is what makes "Reset
        /// my decisions..." able to undo this.
        ///
        /// Runs without the single-scan gate, like <see cref="RemoveAllVrModTags"/> and
        /// <see cref="RemoveTagsForSource"/>: this neither fetches nor scans, and queueing behind a running
        /// scan would hang the menu action behind it.
        /// </remarks>
        /// <param name="games">The selected games. Games outside this set are not touched.</param>
        /// <param name="onProgress">Optional <c>(current, total, gameName)</c> called once per game, before its work.</param>
        /// <param name="cancellationToken">Checked once per game.</param>
        /// <returns>The number of pairings marked rejected, and the number of games whose tags or links changed.</returns>
        public (int Rejected, int GamesChanged) RejectAssignedVrMods(IReadOnlyList<Game>? games, System.Action<int, int, string>? onProgress = null, System.Threading.CancellationToken cancellationToken = default)
        {
            var gameList = (games ?? new List<Game>()).Where(g => g != null).ToList();
            if (gameList.Count == 0)
                return (0, 0);

            if (_sourceCache.IsEmpty)
                _logger.Warn("VRMod Tag Service: Reject: no cached source listings, so a tag an older build left with no decision behind it cannot be traced to a listing. Its tags and links come off, but the pairing is not vetoed and a later scan will offer it again.");

            // Decisions first, tags and links second: the link reconciliation below reads the decisions to
            // work out which links are still wanted, so a veto written after it would leave the link behind.
            // "Ours" is decided by the tag name, as everywhere else (see ReconcileOwnedTagsAndLinks);
            // collected once here because this loop runs over the whole selection and the answer is the
            // same for every game.
            var ownedTagIds = PluginTagIds();
            var writes = new List<(string Key, MatchDecision Decision, string? SourceTags)>();
            foreach (var game in gameList)
            {
                // The pairings to veto: this game's Accepted decisions, straight out of the per-game
                // index (only an Accepted key names an assignment - a Rejected one already says no).
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in _settings.GetAcceptedDecisionKeysForGame(game.Id))
                    keys.Add(key);

                // The catalog is consulted only where the record names nothing and the game still wears
                // our tags: the legacy state of a tag no decision was ever written for. Where the record
                // does speak it is the whole answer, and the other listings that fit this game are
                // left as the suggestions they are.
                if (keys.Count == 0 && CarriesOwnedTags(game, ownedTagIds))
                {
                    foreach (var pair in CachedEntriesMatching(game))
                        keys.Add(pair.Entry.MakeDecisionKey(pair.SourceId, game.Id));
                }

                foreach (var key in keys)
                {
                    if (_settings.GetDecisionByKey(key) != MatchDecision.Rejected)
                        writes.Add((key, MatchDecision.Rejected, null));
                }
            }

            if (writes.Count > 0)
                _settings.SetDecisionsByKey(writes);

            var gamesChanged = 0;
            var current = 0;
            using (_api.Database.BufferedUpdate())
            {
                foreach (var game in gameList)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    onProgress?.Invoke(++current, gameList.Count, SafeLogText(game.Name));

                    // Every assignment to this game was vetoed above, so nothing backs a tag we own on it.
                    var (removedCount, linkChanged) = ReconcileOwnedTagsAndLinks(game, keepTagIds: null, ownedTagIds);
                    if (removedCount > 0)
                        _logger.Info($"VRMod Tag Service: Rejected the assigned VR mods of '{SafeLogText(game.Name)}' and removed {removedCount} tag(s){(linkChanged ? " and stale source link(s)" : string.Empty)}.");

                    if (removedCount > 0 || linkChanged)
                    {
                        _api.Database.Games.Update(game);
                        gamesChanged++;
                    }
                }
            }

            _logger.Info($"VRMod Tag Service: Reject: vetoed {writes.Count} listing(s) over {gameList.Count} game(s); {gamesChanged} game(s) changed.");
            // Whatever this pass removed from the links, it also dropped from the ledger; see RemoveTagsForSource.
            FlushLedgerChanges();
            return (writes.Count, gamesChanged);
        }

        /// <summary>
        /// What the game context menu asks before offering its two decision items: does any of these
        /// games have a mod assigned to it by the plugin, and does any of them hold a decision at all.
        /// Both answers come from the plugin's own saved decisions and nothing else - they are the
        /// plugin's record of what it did, while the tags on a game are a library field anyone can
        /// change, and reading them back was a second, weaker answer to the same question.
        ///
        /// "Assigned" means an Accepted pairing ("Reject my VR mods" has something to undo); "a decision
        /// at all" means Accepted, Rejected or Pending ("Reset my decisions" must be offered where every
        /// mod was voted down and nothing was assigned, which is exactly the state only Reset can undo).
        /// </summary>
        /// <remarks>
        /// Runs on every right-click, so it asks the per-game index over the decisions (see
        /// <see cref="VrModTagSettings.GetDecisionStateForGame"/>) instead of walking the stored keys,
        /// and stops at the first accepted pairing, which answers both questions at once.
        ///
        /// One case the saved decisions cannot see, and now say so: a match an unattended scan applied
        /// records nothing (<see cref="ScanGameCore"/>), so such a game carries the plugin's tags with no
        /// pairing behind them and neither menu item appears for it. "Check this game for VR mods..."
        /// still surfaces it, and its row in the review dialog is where the pairing gets a decision. The
        /// honest fix is upstream: stop applying anything the user has not saved.
        /// </remarks>
        /// <param name="games">The selected games.</param>
        /// <returns>Whether any of them has an assignment, and whether any of them holds a decision.</returns>
        public (bool AnyAssigned, bool AnyStoredDecision) GetDecisionStateForGames(IReadOnlyList<Game>? games)
        {
            var gameList = (games ?? new List<Game>()).Where(g => g != null).ToList();

            var anyAssigned = false;
            var anyDecision = false;
            foreach (var game in gameList)
            {
                var state = _settings.GetDecisionStateForGame(game.Id);
                if (state == GameDecisionState.None)
                    continue;

                anyDecision = true;
                if ((state & GameDecisionState.HasAccepted) != 0)
                {
                    anyAssigned = true;
                    break; // One accepted pairing answers both questions; no later game can change them.
                }
            }

            return (anyAssigned, anyDecision);
        }

        /// <summary>
        /// The cached source listings that match one game, each with the source that published it - the
        /// per-game catalog walk of <see cref="GetVrModEntriesForGame"/> keeping the source ids it throws
        /// away, because a decision key needs one.
        /// </summary>
        /// <summary>
        /// Whether the game carries any tag this plugin owns - the mark that something this plugin wrote is
        /// on it, which is what makes a decision-less game worth reading through the catalog (see
        /// <see cref="RejectAssignedVrMods"/>). A game with none of our tags was never tagged by us, so no
        /// assignment of ours is hiding in the listings that happen to fit it.
        /// </summary>
        private static bool CarriesOwnedTags(Game game, HashSet<Guid> ownedTagIds)
        {
            var tagIds = game.TagIds;
            if (tagIds == null)
                return false;

            foreach (var tagId in tagIds)
            {
                if (ownedTagIds.Contains(tagId))
                    return true;
            }

            return false;
        }

        private List<(string SourceId, VrModEntry Entry)> CachedEntriesMatching(Game game)
        {
            var normalizedGame = GetNormalizedGameName(game);
            var normalizedGameTail = EditionTailVariant(normalizedGame);
            var threshold = _settings.FuzzyMatchThreshold;
            var gameAppIds = GetGameSteamAppIds(game);

            var hits = new List<(string SourceId, VrModEntry Entry)>();
            foreach (var kvp in _sourceCache)
            {
                foreach (var entry in kvp.Value.Entries)
                {
                    if (EntryMatchesGame(entry, normalizedGame, normalizedGameTail, gameAppIds, threshold))
                        hits.Add((kvp.Key, entry));
                }
            }
            return hits;
        }

        /// <summary>
        /// The ids of every tag this plugin owns (<see cref="VrModCategories.IsPluginTagName"/>), collected
        /// once per call so the per-game checks below need no tag lookups.
        /// </summary>
        private HashSet<Guid> PluginTagIds()
        {
            var ids = new HashSet<Guid>();
            foreach (var tag in _api.Database.Tags)
            {
                if (!string.IsNullOrEmpty(tag.Name) && VrModCategories.IsPluginTagName(tag.Name))
                    ids.Add(tag.Id);
            }
            return ids;
        }

        /// <summary>
        /// Complete uninstall cleanup: clears all match decisions, removes every VRMod tag
        /// (from the games and from the tag collection) and every source link it can still
        /// identify as one it wrote, so the shared library keeps nothing the plugin still
        /// stands behind. What counts as “one it wrote” is decided by the pages the sources
        /// publish (see <see cref="BuildLinkPlan"/>): a link whose card no source lists any
        /// more is no longer recognisable as ours, and stays — guessing there would risk
        /// deleting a link the user added. Called only when Playnite queued this plugin for
        /// uninstall (see <c>VrModTagPlugin</c> Dispose) — never on a normal shutdown.
        /// </summary>
        public void UninstallCleanup()
        {
            // Clear decisions first: RemoveAllVrModTags then reconciles the source links
            // against the cleared decisions and removes every plugin-owned link.
            _settings.ClearAllDecisions();
            RemoveAllVrModTags();

            // RemoveAllVrModTags walks tagged games, so it cannot reach a row we wrote on a game that
            // has no plugin tag - the same blind spot the stale-tag sweep has. The uninstall promise is
            // "no plugin-named link survives", which is only true if the ledger gets the last word:
            // reconcile every game it names, then drop the ledger itself.
            var orphaned = 0;
            foreach (var gameId in _settings.GetGamesWithLinkClaims())
            {
                var game = _api.Database.Games.Get(gameId);
                if (game == null)
                    continue;
                if (ReconcileSourceLinksCore(game))
                {
                    _api.Database.Games.Update(game);
                    orphaned++;
                }
            }

            var dropped = _settings.ClearAllLinkClaims();
            if (orphaned > 0 || dropped > 0)
            {
                _logger.Info(
                    $"VRMod Tag Service: Uninstall cleanup reached {orphaned} untagged game(s) through the ledger"
                    + $", cleared {dropped} ledger entry(ies).");
            }

            // Remove the tag definitions too, so no orphaned VRMod* tags remain in the user's
            // tag collection (nothing references them anymore). Each Remove is persisted
            // directly by the collection, no Update needed.
            var vrTags = new List<Tag>();
            foreach (var t in _api.Database.Tags)
            {
                if (t.Name != null && VrModCategories.IsPluginTagName(t.Name))
                    vrTags.Add(t);
            }
            foreach (var t in vrTags)
                _api.Database.Tags.Remove(t);

            if (vrTags.Count > 0)
                _logger.Info($"VRMod Tag Service: Removed {vrTags.Count} VRMod tag definition(s) from the tags collection (uninstall cleanup).");
        }

        #region Source link reconciliation

        /// <summary>
        /// Called when the service has changed state that only the plugin can persist. Playnite does not
        /// rewrite this plugin's config.json on exit - the plugin's own save calls are what write that
        /// file - and a scan is not a settings edit, so without this the ledger would live only in memory
        /// for the run: the claims dropped when a row was removed would come back from the stale file on
        /// the next start, along with the row they describe.
        ///
        /// A settable callback rather than an event because there is exactly one subscriber (the plugin
        /// that owns the settings file) and the service raises it at most once per operation.
        /// </summary>
        public Action? SettingsPersistRequested { get; set; }

        /// <summary>
        /// Asks the plugin to write settings if the ledger changed since the last request. Call at the end
        /// of an operation that can mutate links, never per game: the ledger is written under a lock and
        /// cloned per change, but the file write is 480 KB and belongs once per scan, not 400 times.
        /// </summary>
        private void FlushLedgerChanges()
        {
            if (!_settings.ConsumePendingLedgerWrites())
                return;

            SettingsPersistRequested?.Invoke();
        }

        /// <summary>
        /// One-shot migration: record a ledger claim for every source-link row on this library that only
        /// an older version of this plugin could have written, so those rows stay removable.
        ///
        /// The ledger is written as links are added, so a fresh install needs nothing. An existing
        /// library is the problem: it holds rows from versions that kept no record, and without a claim
        /// the reconcile has no way to tell them from a link the user typed. This runs once, before the
        /// startup scan, and adoption alone deletes nothing - it only makes the next reconcile able to
        /// see rows it could previously only walk past.
        ///
        /// The evidence for "only we could have written this" is the pair the writer itself would
        /// produce: the row's name is exactly that source's display name AND the URL is on that source's
        /// own site. Name alone would sweep up any link the user happened to caption with our source's
        /// name; site alone would sweep up the game's page on a big host, which is what retired shapes
        /// and Playnite's own imports both look like. Rows any source has retired are skipped outright,
        /// so a store-page leftover is never adopted into a claim - retire comes before adopt, in this
        /// pass too.
        /// </summary>
        /// <returns>The number of claims recorded (0 on every later run).</returns>
        public int AdoptExistingSourceLinks()
        {
            List<RetiredLinkRule>? retired = null;
            foreach (var source in _registry.Sources)
            {
                var rules = source.RetiredLinks;
                if (rules.Count > 0)
                {
                    retired ??= new List<RetiredLinkRule>();
                    retired.AddRange(rules);
                }
            }

            var batch = new List<(Guid GameId, string SourceId, string Name, string Url)>();
            foreach (var game in _api.Database.Games)
            {
                var links = game.Links;
                if (links == null || links.Count == 0)
                    continue;

                foreach (var link in links)
                {
                    if (string.IsNullOrWhiteSpace(link.Url) || string.IsNullOrWhiteSpace(link.Name))
                        continue;

                    // Retire before adopt: a row we stopped writing must go, not gain a claim.
                    if (retired != null && retired.Any(r => r.Matches(link.Name, link.Url)))
                        continue;

                    var owner = FindAdoptableSource(link.Name, link.Url);
                    if (owner == null)
                        continue;

                    batch.Add((game.Id, owner, link.Name!, link.Url!));
                }
            }

            var adopted = _settings.AdoptLinkClaims(batch);
            if (adopted > 0)
            {
                _logger.Info(
                    $"VRMod Tag Service: Adopted {adopted} source link(s) written by an older version into the ledger "
                    + $"({batch.Count} candidate row(s) matched a source's own name and site).");
            }

            return adopted;
        }

        /// <summary>
        /// The source whose own name and own site a link row carries, or null when no registered source
        /// can claim authorship of it. Disabled sources count: a row they wrote while switched on is
        /// still ours, and remembering that is the only way it can ever be removed again.
        /// </summary>
        private string? FindAdoptableSource(string linkName, string url)
        {
            foreach (var source in _registry.Sources)
            {
                if (string.IsNullOrWhiteSpace(source.WebsiteUrl))
                    continue;
                if (!string.Equals(source.DisplayName, linkName, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Either the exact page we hand out, or any page on the site that publishes the mod -
                // the same two cases the writer distinguishes between.
                if (string.Equals(url.TrimEnd('/'), source.WebsiteUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                    || WebUrl.IsSameSiteHost(url, source.WebsiteUrl))
                    return source.SourceId;
            }

            return null;
        }

        /// <summary>
        /// Whether the user saved an Accepted decision for this match for this game.
        /// Pending (unreviewed) and rejected matches return false — this is the
        /// "saved matches only" gate for source links.
        /// </summary>
        public bool IsSavedAccepted(Game game, VrModEntry entry)
        {
            var sourceId = entry.SourceId ?? string.Empty;
            if (sourceId.Length == 0)
                return false;

            return GetEntryDecision(sourceId, entry, game.Id) == MatchDecision.Accepted;
        }

        /// <summary>
        /// Display name used as the text for the source link (falls back to the source ID
        /// if the source is not registered).
        /// </summary>
        public string GetSourceDisplayName(VrModEntry entry)
        {
            var displayName = _registry.Sources.FirstOrDefault(s => s.SourceId == entry.SourceId)?.DisplayName;
            return string.IsNullOrEmpty(displayName) ? (entry.SourceId ?? "Source") : displayName!;
        }

        /// <summary>
        /// The source's own website. Used as the link target when the parser does not
        /// provide a per-game deep link. Empty if the source is not registered.
        /// </summary>
        public string GetSourceWebsiteUrl(VrModEntry entry)
        {
            var websiteUrl = _registry.Sources.FirstOrDefault(s => s.SourceId == entry.SourceId)?.WebsiteUrl;
            return websiteUrl ?? string.Empty;
        }

        /// <summary>
        /// The link target for an entry's source link: the mod's page on the source's own site when
        /// the parser provided one, otherwise the source's general page, where the user can search
        /// for the game. Never a third party's page - a deep link from another site is a game's
        /// store page or the original publisher's home, and neither says anything about the mod -
        /// so a foreign host falls back to the source's own page. Empty if neither is available.
        /// </summary>
        public string GetSourceLinkUrl(VrModEntry entry)
        {
            // Defense in depth on top of VrModEntry.SourceUrls validation: this value is written
            // into the library as a Playnite Link, and Playnite opens a Link with the OS shell
            // without checking the scheme, so an unsafe scraped URL must never leave here.
            var website = GetSourceWebsiteUrl(entry);
            if (WebUrl.IsSafeLinkUrl(entry.SourceUrl))
            {
                // Same-site rule, enforced once here so no parser can regress it. It is only
                // applied when the source's own site is on record: with no website to compare
                // against (a source that is not registered) the choice would be a guess, and
                // dropping a working link is the worse guess.
                if (website.Length == 0 || WebUrl.IsSameSiteHost(entry.SourceUrl, website))
                    return entry.SourceUrl!;
            }
            return WebUrl.IsSafeLinkUrl(website) ? website : string.Empty;
        }

        /// <summary>
        /// Whether the source for the entry is registered and enabled.
        /// </summary>
        public bool IsSourceEnabled(string? sourceId)
        {
            var source = _registry.Sources.FirstOrDefault(s => s.SourceId == sourceId);
            return source != null && source.IsEnabled;
        }

        /// <summary>
        /// Reconciles the plugin-owned source links on this game: adds links for saved
        /// accepted matches (source enabled and its per-source "Links" toggle on), and
        /// removes plugin-owned links that are no longer desired (match rejected or
        /// reverted to pending, source disabled, or the per-source "Links" toggle off).
        /// Links the plugin could not have generated are never touched.
        /// Persists the game if its Links changed.
        /// </summary>
        public void ReconcileSourceLinks(Game game)
        {
            if (ReconcileSourceLinksCore(game))
                _api.Database.Games.Update(game);
        }

        /// <summary>
        /// Reconciles source links on every game the ledger names that this pass did not already visit.
        ///
        /// The scan reconciles the games that matched this time. That is the whole set a healthy library
        /// needs, and the whole set a leak needs too: a game we linked in an older version, whose match
        /// has since disappeared, has no tag (so the stale-tag sweep, which walks tagged games, skips
        /// it), no decision (the sweep cleared them on the way out), and no current match (so the scan
        /// never asks about it). Nothing in a later pass ever looks at its Links again. Measured on a
        /// live 3 045-game library: 114 rows we wrote, 26 of them on games that no longer carry a
        /// VRMod tag, and no path that could remove them.
        ///
        /// The ledger is the index of exactly those games, and it is small - it names what we touched,
        /// not the library - so reaching them costs one lookup per game we ever wrote.
        /// </summary>
        private void ReconcileLedgeredGames(HashSet<Guid> alreadyReconciled)
        {
            var reconciled = 0;
            var forgotten = 0;

            // A snapshot list, not the live map: reconciliation drops claims, and dropping the entry
            // being enumerated would throw halfway through the sweep.
            foreach (var gameId in _settings.GetGamesWithLinkClaims())
            {
                if (alreadyReconciled.Contains(gameId))
                    continue;

                var game = _api.Database.Games.Get(gameId);
                if (game == null)
                {
                    // The game left the library. Its rows went with it, so its claims must too, or the
                    // ledger grows by every game the user ever deletes and this sweep never converges.
                    _settings.ClearLinkClaimsForGame(gameId);
                    forgotten++;
                    continue;
                }

                if (ReconcileSourceLinksCore(game))
                {
                    _api.Database.Games.Update(game);
                    reconciled++;
                }
            }

            if (reconciled > 0 || forgotten > 0)
            {
                _logger.Info(
                    $"VRMod Tag Service: Reconciled ledgered links on {reconciled} game(s) no current match reaches" +
                    (forgotten > 0 ? $", forgot {forgotten} game(s) no longer in the library" : string.Empty) + ".");
            }
        }

        /// <summary>
        /// Runs <paramref name="work"/> on the Playnite UI (Dispatcher) thread, marshaling when the
        /// caller is on a background thread. Playnite's per-game collections (notably
        /// <c>Game.Links</c>, an <see cref="System.Collections.ObjectModel.ObservableCollection{T}"/>)
        /// are bound to WPF <c>CollectionView</c>s, so mutating them off the UI thread throws
        /// <see cref="System.NotSupportedException"/> ("...changes to its SourceCollection from a
        /// thread different from the Dispatcher thread"). The scan and reset run on a background
        /// thread (Playnite's global-progress pattern), so their collection mutations must be
        /// marshaled here. When already on the UI thread — or with no UI (unit tests) — runs inline.
        ///
        /// Before marshaling it runs <see cref="EnsureUiHopIsSafe"/>: this hop is only safe from a
        /// thread that holds no service lock.
        /// </summary>
        private T RunOnUiThread<T>(Func<T> work)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                return work();
            EnsureUiHopIsSafe();
            return dispatcher.Invoke<T>(work);
        }

        /// <summary>
        /// The core of <see cref="ReconcileSourceLinks(Game)"/> without persistence:
        /// mutates <c>game.Links</c> in place and returns whether anything changed.
        /// Callers that batch persistence (scans, source-disable, reset, stale-tag
        /// cleanup) use this and persist the game themselves.
        ///
        /// "Owned" links — the ones this plugin may remove — are the (name, url) pairs it
        /// could have generated for this game: deep links from entries that currently
        /// match the game or that have an Accepted/Rejected decision recorded for it, plus
        /// the website link of every registered source.
        /// </summary>
        internal bool ReconcileSourceLinksCore(Game game)
        {
            if (game == null)
                return false;

            // Plan on whichever thread asked for it; hop to Playnite's UI thread only for the
            // one thing that needs it (mutating game.Links). Until now the hop carried the whole
            // method: a catalog walk plus a decision lookup per cached entry, on the UI thread,
            // per game.
            var plan = BuildLinkPlan(game);
            return RunOnUiThread(() => ApplyLinkPlan(game, plan));
        }

        /// <summary>
        /// Everything a reconcile needs EXCEPT the mutation of <c>game.Links</c>: the catalog walk,
        /// the stored decisions for this game, the source website keys, the desired link set.
        /// Runs on the calling (scan) thread. It touches no WPF-bound collection, so none of it
        /// belongs on Playnite's UI thread - which is where all of it used to run.
        /// </summary>
        private LinkPlan BuildLinkPlan(Game game)
        {
            // Match through the catalog index: this used to copy every cached entry and fuzzy-score
            // all of it, per reconciled game.
            var gameEntries = GetCachedEntriesForGame(game);

            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in gameEntries)
                AddOwnedLink(owned, entry);
            // An entry no longer matching the game can still own a link if a decision for it is
            // recorded (the match was saved before the source renamed it). Walk the decisions this
            // game actually has instead of asking every cached entry whether it owns one: same
            // answer - same Ordinal key semantics, same last-write-wins entry - and the cost is
            // what the user recorded (a handful per game) instead of one key-building lookup per
            // catalog entry. Keyed by game Id so a same-name store duplicate's links stay
            // independent.
            foreach (var (decisionSourceId, decisionGameName, decision) in _settings.GetDecisionsForGame(game.Id))
            {
                if (decision != MatchDecision.Accepted && decision != MatchDecision.Rejected)
                    continue;
                var entry = FindCachedEntry(decisionSourceId, decisionGameName);
                if (entry == null)
                    continue;
                AddOwnedLink(owned, entry);
            }
            // Rows this plugin wrote on an earlier pass, whatever produced them. This is the input the
            // two above cannot replace: for a game whose match went away there are no entries here, and
            // once the stale-tag sweep has cleared its decisions there are no decisions either - so
            // nothing above can name the row still sitting on that game, and the row outlives every
            // trace of why it was added. The ledger remembers, which is what makes the row ours to
            // remove again instead of litter in the user's library forever.
            var claims = _settings.GetLinkClaims(game.Id);
            foreach (var claim in claims)
                owned.Add(OwnedKey(claim.Name, claim.Url));

            List<RetiredLinkRule>? retiredRules = null;
            foreach (var source in _registry.Sources)
            {
                if (!string.IsNullOrEmpty(source.WebsiteUrl))
                    owned.Add(OwnedKey(source.DisplayName, source.WebsiteUrl));

                // Rows this source's older versions wrote and nothing generates any more. Gathered
                // from every registered source, disabled ones included: removing a row we wrote is
                // not authoring a new one, so a source being switched off is no reason to keep its
                // leftovers. Most sources retire nothing, so this stays empty in the common case.
                var rules = source.RetiredLinks;
                if (rules.Count > 0)
                {
                    retiredRules ??= new List<RetiredLinkRule>();
                    retiredRules.AddRange(rules);
                }
            }

            var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var desiredUrls = new List<(string SourceId, string Name, string Url)>();
            foreach (var entry in gameEntries)
            {
                var sourceId = entry.SourceId ?? string.Empty;
                if (sourceId.Length == 0)
                    continue;
                if (!IsSourceEnabled(sourceId))
                    continue;
                if (!IsSavedAccepted(game, entry))
                    continue;
                if (!_settings.IsSourceLinksEnabled(sourceId))
                    continue;

                var url = GetSourceLinkUrl(entry);
                if (url.Length == 0)
                    continue;
                var key = OwnedKey(GetSourceDisplayName(entry), url);
                desired.Add(key);

                // Not deduplicated by key, deliberately. Two sources can want the same row, and the
                // ledger needs one claim per claimant, not one per row: collapse them here and the
                // second claimant is invisible, so when the first withdraws, the row that the other one
                // still wants is removed and re-added inside one pass. ApplyLinkPlan is idempotent per
                // URL, so listing both costs nothing but the ledger's accuracy.
                desiredUrls.Add((sourceId, GetSourceDisplayName(entry), url));
            }

            return new LinkPlan(owned, desired, desiredUrls, retiredRules, claims);
        }

        /// <summary>
        /// The only part of a reconcile that must run on Playnite's UI thread: mutating
        /// <c>game.Links</c>, an ObservableCollection bound to a WPF CollectionView. Everything it
        /// needs was decided off the UI thread by <see cref="BuildLinkPlan"/>.
        /// </summary>
        private bool ApplyLinkPlan(Game game, LinkPlan plan)
        {
            var owned = plan.Owned;
            var desired = plan.Desired;
            var desiredUrls = plan.DesiredUrls;

            var changed = false;
            var links = game.Links;
            if (links != null)
            {
                var retiring = plan.Retired;
                for (var i = links.Count - 1; i >= 0; i--)
                {
                    var link = links[i];

                    // Retired rows go first, ahead of the ownership test - which is the whole point:
                    // a row an old version wrote from data that has since gone is precisely the row
                    // the ownership test can no longer see. Done before the additions below, so a
                    // row is never retired and then re-derived in the same pass.
                    var retiredRule = retiring == null
                        ? null
                        : retiring.FirstOrDefault(r => r.Matches(link.Name, link.Url));
                    if (retiredRule != null)
                    {
                        links.RemoveAt(i);
                        changed = true;
                        DropClaimsFor(game.Id, plan, link);
                        _logger.Info($"VRMod Tag Service: Removed retired source link '{link.Name}' from '{SafeLogText(game.Name)}' ({retiredRule.Why}).");
                        continue;
                    }

                    var key = OwnedKey(link.Name ?? string.Empty, link.Url ?? string.Empty);
                    if (owned.Contains(key) && !desired.Contains(key))
                    {
                        links.RemoveAt(i);
                        changed = true;
                        DropClaimsFor(game.Id, plan, link);
                        _logger.Info($"VRMod Tag Service: Removed source link '{link.Name}' from '{SafeLogText(game.Name)}' (no longer a saved accepted match).");
                    }
                }
            }
            foreach (var (sourceId, name, url) in desiredUrls)
            {
                var existing = links?.FirstOrDefault(l => string.Equals(l.Url, url, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    // The row is already here. Claim it only if it carries our name too - that is a row
                    // we wrote in an earlier version, or a second claimant's row for the same URL, and
                    // either way the claim is what keeps it alive while any claimant still wants it. A
                    // row with somebody else's name on this URL is theirs, and claiming it would put a
                    // removal instruction in our ledger against a link the user made.
                    if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                        _settings.RecordLinkClaim(game.Id, sourceId, name, url);
                    continue;
                }

                if (links == null)
                {
                    links = new ObservableCollection<Link>();
                    game.Links = links;
                }
                links.Add(new Link(name, url));
                changed = true;
                // Recorded with the row, not afterwards: this is the moment we know the source, the
                // name and the URL together, and it is the only evidence a later version can have that
                // this row is ours.
                _settings.RecordLinkClaim(game.Id, sourceId, name, url);
                _logger.Info($"VRMod Tag Service: Added source link '{name}' to '{SafeLogText(game.Name)}'.");
            }

            if (plan.Claims.Count > 0)
            {
                // A claim whose row is gone describes nothing. Left in place it would make a link the
                // user typed by hand ours again - same URL, and the next pass would delete it from under
                // them - so the ledger is reconciled against reality on every pass that had claims.
                var present = new List<string>();
                if (links != null)
                {
                    foreach (var link in links)
                    {
                        if (!string.IsNullOrEmpty(link.Url))
                            present.Add(link.Url!);
                    }
                }

                _settings.PruneLinkClaims(game.Id, present);
            }

            return changed;
        }

        /// <summary>
        /// Forgets the ledger entries for a row this pass removed. Every claim describing that exact
        /// row goes, including a second source's claim on the same URL: the row is gone, so no claim may
        /// survive to re-add it while that source is merely disabled.
        /// </summary>
        private void DropClaimsFor(Guid gameId, LinkPlan plan, Link link)
        {
            foreach (var claim in plan.Claims)
            {
                if (claim.OwnsRow(link.Name, link.Url))
                    _settings.RemoveLinkClaim(gameId, claim.SourceId, claim.Url);
            }
        }

        /// <summary>
        /// The computed half of a link reconcile: what the plugin owns, what it wants, and the
        /// links that realize it. Built on the calling thread, applied on the UI thread.
        /// </summary>
        private sealed class LinkPlan
        {
            public LinkPlan(
                HashSet<string> owned,
                HashSet<string> desired,
                List<(string SourceId, string Name, string Url)> desiredUrls,
                List<RetiredLinkRule>? retired,
                List<SourceLinkClaim> claims)
            {
                Owned = owned;
                Desired = desired;
                DesiredUrls = desiredUrls;
                Retired = retired;
                Claims = claims;
            }

            public HashSet<string> Owned { get; }
            public HashSet<string> Desired { get; }
            public List<(string SourceId, string Name, string Url)> DesiredUrls { get; }

            /// <summary>Rows older versions wrote and this source no longer writes, null when no
            /// registered source retires anything (the normal case). Evaluated on the UI thread,
            /// against rows that can only be read there.</summary>
            public List<RetiredLinkRule>? Retired { get; }

            /// <summary>What the ledger says this plugin wrote on this game. Read on the planning
            /// thread, used on the UI thread to forget rows it removes.</summary>
            public List<SourceLinkClaim> Claims { get; }
        }

        /// <summary>
        /// Indexes over the current <c>_sourceCache</c> contents, built once per cache generation
        /// instead of once per game:
        ///
        /// - <c>BySourceAndName</c>: (sourceId, entry name) -> entry, so a stored decision can find
        ///   the entry it points at. Keys compare Ordinal because the decision keys they serve were
        ///   built Ordinal out of these very strings.
        /// - <c>ByKeyLength</c>: normalized-name length -> candidates, the blocking index behind
        ///   <see cref="GetCachedEntriesForGame"/>. Each candidate carries the match key the matcher
        ///   would have derived from it and a character histogram, both computed once for the whole
        ///   catalog instead of once per (game, entry) pair.
        ///
        /// Dictionary is not thread-safe, so an index is built into locals and published with
        /// volatile writes together with the cache version it was built for; every mutation of
        /// <c>_sourceCache</c> bumps that version. A reader whose version no longer matches the
        /// published index rebuilds it, so the worst case is one wasted rebuild - never a stale
        /// entry, and never a half-built map being observed.
        /// </summary>
        private CatalogIndex? _catalogIndex;
        private int _catalogIndexVersion = -1;
        private int _sourceCacheVersion;

        private sealed class CatalogCandidate
        {
            public CatalogCandidate(VrModEntry entry, string matchKey, int[] letterCounts)
            {
                Entry = entry;
                MatchKey = matchKey;
                LetterCounts = letterCounts;
            }

            public VrModEntry Entry { get; }
            public string MatchKey { get; }
            public int[] LetterCounts { get; }
        }

        private sealed class CatalogIndex
        {
            public Dictionary<string, Dictionary<string, VrModEntry>> BySourceAndName { get; } =
                new Dictionary<string, Dictionary<string, VrModEntry>>(StringComparer.Ordinal);
            public Dictionary<int, List<CatalogCandidate>> ByKeyLength { get; } =
                new Dictionary<int, List<CatalogCandidate>>();
            public int MinKeyLength { get; private set; } = int.MaxValue;
            public int MaxKeyLength { get; private set; }

            public void Add(int keyLength, CatalogCandidate candidate)
            {
                if (!ByKeyLength.TryGetValue(keyLength, out var bucket))
                    ByKeyLength[keyLength] = bucket = new List<CatalogCandidate>();
                bucket.Add(candidate);
                if (keyLength < MinKeyLength) MinKeyLength = keyLength;
                if (keyLength > MaxKeyLength) MaxKeyLength = keyLength;
            }
        }

        private CatalogIndex GetCatalogIndex()
        {
            var version = Volatile.Read(ref _sourceCacheVersion);
            var index = Volatile.Read(ref _catalogIndex);
            if (index == null || Volatile.Read(ref _catalogIndexVersion) != version)
            {
                index = BuildCatalogIndex();
                Volatile.Write(ref _catalogIndex, index);
                Volatile.Write(ref _catalogIndexVersion, version);
            }
            return index;
        }

        private CatalogIndex BuildCatalogIndex()
        {
            var index = new CatalogIndex();
            foreach (var cached in _sourceCache)
            {
                foreach (var entry in cached.Value.Entries)
                {
                    var sourceId = entry.SourceId ?? string.Empty;
                    if (sourceId.Length == 0)
                        continue;
                    if (!index.BySourceAndName.TryGetValue(sourceId, out var byName))
                        index.BySourceAndName[sourceId] = byName = new Dictionary<string, VrModEntry>(StringComparer.Ordinal);
                    byName[entry.GameName] = entry;    // last write wins, as the old catalog scan did

                    // The same two-step normalization GetMatchScore(string, string, ..) performs on
                    // its inputs, applied once per entry instead of once per game-entry pair.
                    var matchKey = VrModNameMatcher.Normalize(NormalizeForMatchFast(entry.GameName));
                    index.Add(matchKey.Length, new CatalogCandidate(entry, matchKey, LetterHistogram(matchKey)));
                }
            }
            return index;
        }

        private VrModEntry? FindCachedEntry(string sourceId, string entryName)
        {
            var index = GetCatalogIndex();
            return index.BySourceAndName.TryGetValue(sourceId, out var byName) && byName.TryGetValue(entryName, out var entry)
                ? entry
                : null;
        }

        /// <summary>
        /// The cached catalog entries that match one game, without walking the catalog per game.
        /// <see cref="GetVrModEntriesForGame(Game, IEnumerable{VrModEntry})"/> scores every entry it
        /// is handed, which for a reconciled library meant ~3 100 normalizations and ~3 100 edit
        /// distances per game. This asks the index for the entries that could possibly score up to
        /// the threshold, and only scores those.
        ///
        /// The blocking rules are derivations of the matcher's own prunes, so they can only skip
        /// candidates the matcher would have rejected anyway:
        ///
        /// - Length: similarity is <c>1 - distance / maxLen</c> and edit distance is never smaller
        ///   than the difference in length, so a pair can reach the threshold only when both lengths
        ///   lie in <c>[threshold * L, L / threshold]</c> (the same bound as
        ///   <see cref="VrModNameMatcher.CanReachSimilarity"/>). Buckets outside it are not visited.
        /// - Character counts: <c>distance >= maxLen - LCS(a, b)</c>, so reaching the threshold needs
        ///   <c>LCS >= threshold * maxLen</c>. The per-character sum of <c>min(count_a, count_b)</c>
        ///   over-estimates LCS (non-letters are pooled into one bucket, which can only raise it), so
        ///   a candidate a whole character short of the requirement cannot score up to it.
        ///
        /// Survivors are scored with exactly the strings <see cref="VrModNameMatcher.GetMatchScore"/>
        /// would have built, thresholds and all, and the margin on both bounds is one character to
        /// keep float rounding out of a decision that changes a match.
        /// </summary>
        /// <summary>
        /// The canonical keys this game is looked up by: the name as written, plus - only for the 6 % of
        /// library names that carry one - the name without its re-release tail. Two passes on 6 % of games
        /// is the whole cost of the rule on this path.
        /// </summary>
        private string[] GameKeysForLookup(Game game)
        {
            var key = VrModNameMatcher.Normalize(GetNormalizedGameName(game));
            var tail = EditionTailVariant(key);
            return tail == null ? new[] { key } : new[] { key, tail };
        }

        internal List<VrModEntry> GetCachedEntriesForGame(Game game)
        {
            var threshold = _settings.FuzzyMatchThreshold;
            var index = GetCatalogIndex();
            var result = new List<VrModEntry>();
            var seen = new HashSet<VrModEntry>();   // entries are shared objects; identity is the dedupe
            foreach (var gameKey in GameKeysForLookup(game))
            {
                var gameCounts = LetterHistogram(gameKey);

                var low = Math.Max(index.MinKeyLength, (int)Math.Floor(threshold * gameKey.Length) - 1);
                var high = threshold > 0f
                    ? Math.Min(index.MaxKeyLength, (int)Math.Ceiling(gameKey.Length / threshold) + 1)
                    : index.MaxKeyLength;
                for (var length = low; length <= high; length++)
                {
                    if (!index.ByKeyLength.TryGetValue(length, out var bucket))
                        continue;
                    foreach (var candidate in bucket)
                    {
                        var maxLen = Math.Max(length, gameKey.Length);
                        if (LetterOverlapUpperBound(gameCounts, candidate.LetterCounts) < threshold * maxLen - 1)
                            continue;
                        if (VrModNameMatcher.GetMatchScoreNormalized(candidate.MatchKey, gameKey, threshold) >= threshold
                            && seen.Add(candidate.Entry))
                            result.Add(candidate.Entry);
                    }
                }
            }
            return result;
        }

        // Histogram buckets: a-z plus one bucket for everything else (digits, spaces, accents,
        // punctuation). Pooling the non-letters can only raise the sum, which keeps it an upper bound.
        private const int LetterHistogramBuckets = 27;

        private static int[] LetterHistogram(string key)
        {
            var counts = new int[LetterHistogramBuckets];
            foreach (var ch in key)
            {
                if (ch >= 'a' && ch <= 'z') counts[ch - 'a']++;
                else counts[26]++;
            }
            return counts;
        }

        private static int LetterOverlapUpperBound(int[] a, int[] b)
        {
            var sum = 0;
            for (var i = 0; i < LetterHistogramBuckets; i++)
                sum += Math.Min(a[i], b[i]);
            return sum;
        }

        private void InvalidateEntryIndex()
        {
            Interlocked.Increment(ref _sourceCacheVersion);
            Volatile.Write(ref _catalogIndex, null);
        }

        /// <summary>
        /// Reconciles one source's links across the whole library, used when the source's
        /// "Links" toggle changes in the settings UI.
        ///
        /// Unchecking the toggle removes every link the source owns (its website link and any
        /// per-game deep links present in the cache). Checking it restores links for saved
        /// accepted matches - only when the source's entries are cached; with a cold cache
        /// nothing is restored (the next scan adds the links). Stale-link cleanup (links whose
        /// match was rejected) happens on the next scan or review save, not here.
        /// </summary>
        /// <param name="sourceId">The source whose Links toggle changed.</param>
        public void ReconcileSourceLinksForSource(string sourceId)
        {
            var source = _registry.Sources.FirstOrDefault(s => string.Equals(s.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
            if (source == null)
                return;

            var sourceEntries = AllCachedEntries
                .Where(e => string.Equals(e.SourceId, sourceId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // URLs this source owns: its website plus any per-game deep links in the cache.
            var ownedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(source.WebsiteUrl))
                ownedUrls.Add(source.WebsiteUrl);
            foreach (var entry in sourceEntries)
            {
                // A merged game can own several distinct deep links — the source owns all of them.
                foreach (var url in entry.SourceUrls)
                    if (!string.IsNullOrEmpty(url))
                        ownedUrls.Add(url);
            }

            var linksEnabled = _settings.IsSourceLinksEnabled(sourceId);

            // Games that can gain a link back (toggle checked): saved accepted matches of this source.
            var restoreByGame = new Dictionary<Guid, List<(string Name, string Url)>>();
            if (linksEnabled && source.IsEnabled)
            {
                foreach (var entry in sourceEntries)
                {
                    var games = FindGamesByIndex(entry);
                    foreach (var game in games)
                    {
                        if (GetEntryDecision(sourceId, entry, game.Id) != MatchDecision.Accepted)
                            continue;
                        var url = GetSourceLinkUrl(entry);
                        if (url.Length == 0)
                            continue;
                        if (!restoreByGame.TryGetValue(game.Id, out var list))
                            restoreByGame[game.Id] = list = new List<(string Name, string Url)>();
                        list.Add((GetSourceDisplayName(entry), url));
                    }
                }
            }

            var gamesToUpdate = new List<Game>();
            foreach (var game in _api.Database.Games)
            {
                // Cheap pre-filter on the calling thread, and deliberately nothing that reads what
                // is INSIDE game.Links: that collection is bound to a WPF view, so both reading and
                // writing its contents happen on Playnite's UI thread, in ApplySourceLinkToggle.
                // (Until this method hopped, the whole loop ran wherever it was called from.)
                var links = game.Links;
                if ((links == null || links.Count == 0) && !restoreByGame.ContainsKey(game.Id))
                    continue;
                if (RunOnUiThread(() => ApplySourceLinkToggle(game, source.DisplayName, ownedUrls, linksEnabled, restoreByGame)))
                    gamesToUpdate.Add(game);
            }

            foreach (var game in gamesToUpdate)
                _api.Database.Games.Update(game);

            // Toggling a source's Links writes claims in bulk, and the toggle is not a settings edit
            // either - the user can change it and close the page without saving.
            FlushLedgerChanges();
        }

        /// <summary>
        /// The UI-thread half of <see cref="ReconcileSourceLinksForSource"/> for one game: remove the
        /// links the source owns when its Links toggle went off, restore the saved accepted matches
        /// when it came back on. Returns true if any link moved.
        /// </summary>
        private bool ApplySourceLinkToggle(
            Game game,
            string sourceDisplayName,
            HashSet<string> ownedUrls,
            bool linksEnabled,
            Dictionary<Guid, List<(string Name, string Url)>> restoreByGame)
        {
            var links = game.Links;
            var hasOwned = links != null && links.Any(l =>
                string.Equals(l.Name, sourceDisplayName, StringComparison.OrdinalIgnoreCase)
                && l.Url != null
                && ownedUrls.Contains(l.Url));
            if (!hasOwned && !restoreByGame.ContainsKey(game.Id))
                return false;

            var changed = false;
            if (!linksEnabled && links != null)
            {
                for (var i = links.Count - 1; i >= 0; i--)
                {
                    var link = links[i];
                    if (!string.Equals(link.Name, sourceDisplayName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (link.Url == null || !ownedUrls.Contains(link.Url))
                        continue;
                    links.RemoveAt(i);
                    changed = true;
                    _logger.Info($"VRMod Tag Service: Removed '{link.Name}' link for '{SafeLogText(game.Name)}' (source links disabled).");
                }
            }
            if (linksEnabled && restoreByGame.TryGetValue(game.Id, out var restore))
            {
                foreach (var (name, url) in restore)
                {
                    if (links != null && links.Any(l => string.Equals(l.Url, url, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (links == null)
                    {
                        links = new ObservableCollection<Link>();
                        game.Links = links;
                    }
                    links.Add(new Link(name, url));
                    changed = true;
                    _logger.Info($"VRMod Tag Service: Restored '{name}' link for '{SafeLogText(game.Name)}' (source links re-enabled).");
                }
            }
            return changed;
        }
        private void AddOwnedLink(HashSet<string> owned, VrModEntry entry)
        {
            var url = GetSourceLinkUrl(entry);
            if (url.Length > 0)
                owned.Add(OwnedKey(GetSourceDisplayName(entry), url));
        }

        private static string OwnedKey(string name, string url) => name + "\u0000" + url;

        #endregion

        public void FetchAndMatchEntries(Game game, out List<VrModEntry> allEntries, out IEnumerable<VrModEntry> matches)
        {
            allEntries = new List<VrModEntry>();

            foreach (var source in _registry.GetEnabledSources())
            {
                if (!source.IsEnabled)
                    continue;
                if (_sourceCache.TryGetValue(source.SourceId, out var cached))
                {
                    allEntries.AddRange(cached.Entries);
                }
            }

            matches = GetVrModEntriesForGame(game, allEntries);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the scan state. Overridable so a subclass cleans up in its own Dispose(bool)
        /// override instead of shadowing <see cref="Dispose()"/>.
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (_isDisposed)
                return;

            if (disposing)
            {
                UnsubscribeFromLibraryChanges();

                // A scan that is still running when the service goes away is stopped here: the token
                // its in-flight requests observe is this object's to release, and releasing it also
                // gives the cancel path in CancelActiveScan nothing left to cancel.
                var activeScan = _activeScanCts;
                _activeScanCts = null;
                activeScan?.Dispose();
            }

            _sourceCache.Clear();
            InvalidateEntryIndex();
            _isDisposed = true;
        }
    }
}
