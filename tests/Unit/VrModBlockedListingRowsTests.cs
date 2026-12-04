using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.VRMods;
using PlayniteVRMods.Tests.TestHelpers;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// What the review dialog is handed when a listing is blocked - the rows as they leave the service,
    /// through both paths that build them (a full scan, and the cache read behind "Review VR Mods").
    ///
    /// The rule these pin: <b>a blocked listing gets a line of its own, always</b>, and the pairings under
    /// it stay lines of their own too. Two facts, two rows - "stop offering this listing" and "this pairing
    /// is accepted" cannot share one status cell, and collapsed onto the pairing the block was neither
    /// visible nor reachable to lift. What must not happen is the reverse: a pairing hidden because its
    /// listing is blocked, or the two paths disagreeing on the shape.
    ///
    /// User-facing behaviour: <c>docs/review.md</c>, "Blocking a listing you do not own".
    /// </summary>
    [TestFixture]
    public class VrModBlockedListingRowsTests
    {
        // Named apart from BaseVrModParser.SourceId: a nested parser would otherwise resolve the
        // inherited instance property here and fail to compile for a reason unrelated to the test.
        private const string TestSourceId = "test-blocks";
        private static readonly Guid GameId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        private static readonly DateTime BlockedAt = new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);

        private IPlayniteAPI _api = null!;
        private FakeItemCollection<Game> _games = null!;
        private FakeItemCollection<Tag> _tags = null!;

        [SetUp]
        public void SetUp()
        {
            _api = Substitute.For<IPlayniteAPI>();
            var db = Substitute.For<IGameDatabaseAPI>();
            _games = new FakeItemCollection<Game>();
            _tags = new FakeItemCollection<Tag>();
            db.Games.Returns(_games);
            db.Tags.Returns(_tags);
            db.BufferedUpdate().Returns(new FakeBufferedUpdate());
            _api.Database.Returns(db);
        }

        /// <summary>
        /// A blocked listing the user still has an accepted pairing with gets TWO lines: the listing's own,
        /// reading Blocked and carrying the block date, and the pairing, reading Saved and keeping its game,
        /// its tags and its ability to be decided.
        ///
        /// Collapsing them was tried, and the cost was the whole point of the feature: the block state had
        /// to be shown in the status cell, so the pairing's own state disappeared - and with the row reading
        /// as a pairing, there was nothing obvious to select in order to lift the block. Neither fact may be
        /// bought at the price of the other.
        /// </summary>
        [Test]
        public void BlockedListing_WithASavedPairing_GetsItsOwnLineBesideThePairing()
        {
            var game = new Game("Boneworks") { Id = GameId, TagIds = new List<Guid>() };
            _games.Items.Add(game);

            var entry = new VrModEntry { GameName = "Boneworks", Category = "Full Motion Controls" };
            var parser = new TestParser(TestSourceId, entry);
            var registry = new VrModSourceRegistry();
            registry.Register(parser);

            var settings = new VrModTagSettings();
            settings.AcceptListingsFrom(parser, game.Id);                      // the saved pairing
            settings.SetListingBlocked(entry.MakeBlockKey(TestSourceId), BlockedAt);   // blocked afterwards

            var rows = Scan(settings, registry).Rows;
            var forListing = rows.Where(r => r.SourceGameName == "Boneworks").ToList();

            Assert.That(forListing, Has.Count.EqualTo(2),
                "the listing's line and the pairing's: one status cell can say one thing");

            var listingRow = forListing.Single(r => r.IsBlockRow);
            var pairingRow = forListing.Single(r => !r.IsBlockRow);

            // The listing's own line: this is where "Blocked" lives, and where Unblock is aimed.
            Assert.That(listingRow.PlayniteGame, Is.Null, "a block names no game");
            Assert.That(listingRow.RowStatus, Is.EqualTo(VrModReviewRowStatus.Blocked));
            Assert.That(listingRow.DisplayStatusText, Is.EqualTo("Blocked"));
            Assert.That(listingRow.PersistedBlocked, Is.True,
                "the block is in the plugin's JSON, not this session");
            Assert.That(listingRow.SavedAtUtc, Is.EqualTo(BlockedAt).Within(TimeSpan.FromSeconds(2)),
                "this line's date is the block, which is the state it reports");

            // The pairing: unchanged, still the user's, and marked as belonging to a blocked listing so the
            // Blocked filter shows the two lines together.
            Assert.That(pairingRow.PlayniteGame, Is.Not.Null);
            Assert.That(pairingRow.Status, Is.EqualTo(MatchDecision.Accepted));
            Assert.That(pairingRow.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted),
                "it says what it decided - a block on the listing does not rewrite that");
            Assert.That(pairingRow.DisplayStatusText, Is.EqualTo("Saved"));
            Assert.That(pairingRow.BlockState, Is.EqualTo(VrModBlockRowState.None),
                "it carries no block change; the listing's line does");
            Assert.That(pairingRow.ListingIsBlocked, Is.True, "the Blocked filter finds it beside its line");
            Assert.That(pairingRow.BlockKey, Is.EqualTo(entry.MakeBlockKey(TestSourceId)),
                "so blocking or lifting addressed from here uses the identity, not the displayed name");
            Assert.That(pairingRow.BlockedAtUtc, Is.Null,
                "and its date stays the decision's - the block date lives on the listing's line");
        }

        /// <summary>
        /// A blocked listing with nothing in the library behind it still gets a row - otherwise the block
        /// list would be invisible exactly when it is the only reason the user opened the dialog. The row
        /// names no game (that IS the assertion he made), shows the listing's own name, and carries the
        /// date he blocked it in "Saved at".
        /// </summary>
        [Test]
        public void BlockedListing_WithoutAPairing_GetsOneRowNamingNoGame()
        {
            var game = new Game("Boneworks") { Id = GameId, TagIds = new List<Guid>() };
            _games.Items.Add(game);

            // Two sources, because AcceptListingsFrom accepts a source's WHOLE listing set for a game: with
            // one source, "Zarkon Protocol" would have gained a saved pairing too, and the case under test
            // (a block with nothing in the library behind it) would not have existed.
            var keptParser = new TestParser(TestSourceId, new VrModEntry
            {
                GameName = "Half-Life 2",
                Category = "UEVR Profile"
            });
            var blockedSourceId = "test-blocks-2";
            var entry = new VrModEntry { GameName = "Zarkon Protocol", Category = "UEVR Profile" };
            var blockedParser = new TestParser(blockedSourceId, entry);

            var registry = new VrModSourceRegistry();
            registry.Register(keptParser);
            registry.Register(blockedParser);

            var settings = new VrModTagSettings();
            settings.AcceptListingsFrom(keptParser, game.Id);
            settings.SetListingBlocked(entry.MakeBlockKey(blockedSourceId), BlockedAt);

            var (_, rows) = Scan(settings, registry);
            var forListing = rows.Where(r => r.SourceGameName == "Zarkon Protocol").ToList();

            Assert.That(forListing, Has.Count.EqualTo(1));
            var row = forListing[0];
            Assert.That(row.IsBlockRow, Is.True, "it names no game, which is why nothing may apply it");
            Assert.That(row.PlayniteGame, Is.Null);
            Assert.That(row.DecisionKey, Is.Empty);
            Assert.That(row.BlockState, Is.EqualTo(VrModBlockRowState.Blocked));
            Assert.That(row.SavedAtUtc, Is.EqualTo(BlockedAt).Within(TimeSpan.FromSeconds(2)),
                "the day he decided, so a long block list can still be read");
        }

        /// <summary>
        /// The dialog opened without a scan reads the cache, and must agree with the scan path row for
        /// row: the same library showing a different grid depending on whether a fetch happened would make
        /// the Blocked filter untrustworthy.
        /// </summary>
        [Test]
        public void ReviewFromCache_AgreesWithTheScanOnABlockedListingWithAPairing()
        {
            var game = new Game("Boneworks") { Id = GameId, TagIds = new List<Guid>() };
            _games.Items.Add(game);

            var entry = new VrModEntry { GameName = "Boneworks", Category = "Full Motion Controls" };
            var parser = new TestParser(TestSourceId, entry);
            var registry = new VrModSourceRegistry();
            registry.Register(parser);

            var settings = new VrModTagSettings();
            settings.AcceptListingsFrom(parser, game.Id);
            settings.SetListingBlocked(entry.MakeBlockKey(TestSourceId), BlockedAt);

            // A scan first: that is what fills the in-memory cache the review path reads - and it is the
            // SAME service instance, because the cache lives in it. A second instance would answer "cold
            // start" and the test would prove nothing about the two paths agreeing.
            var (service, scanRows) = Scan(settings, registry);
            var cached = service.BuildReviewMatchesFromCache();

            Assert.That(cached, Is.Not.Null, "the cache holds this source's entries after a scan");

            var fromScan = scanRows.Where(r => r.SourceGameName == "Boneworks").ToList();
            var fromCache = cached!.Where(r => r.SourceGameName == "Boneworks").ToList();

            Assert.That(fromCache, Has.Count.EqualTo(fromScan.Count),
                "the same library must not show a different grid depending on whether a fetch happened");
            Assert.That(fromCache, Has.Exactly(1).Matches<VrModReviewMatchEntry>(r => r.IsBlockRow));
            Assert.That(fromCache, Has.Exactly(1).Matches<VrModReviewMatchEntry>(r => !r.IsBlockRow));

            var listingRow = fromCache.Single(r => r.IsBlockRow);
            var pairingRow = fromCache.Single(r => !r.IsBlockRow);
            Assert.That(listingRow.RowStatus, Is.EqualTo(VrModReviewRowStatus.Blocked));
            Assert.That(pairingRow.ListingIsBlocked, Is.True);
            Assert.That(pairingRow.BlockKey, Is.EqualTo(entry.MakeBlockKey(TestSourceId)));
            Assert.That(listingRow.BlockKey, Is.EqualTo(pairingRow.BlockKey),
                "the two lines are the same listing, which is what Unblock lifts them both by");
        }

        /// <summary>
        /// The dialog opened from ONE game (right-click a game → Check this game for VR mods…) narrows the
        /// cached rows to that game. A block line names no game, so narrowing on the game alone deleted
        /// every block line: measured live on 2026-12-04, the listing's key sat in the plugin's JSON and the
        /// full review showed both lines, while this dialog showed only the pairing - no <b>Blocked</b>, no
        /// <b>Unblock</b>, the state neither visible nor liftable from the place a user goes to look at that
        /// one game.
        ///
        /// So a block line is kept exactly where one of its pairings survived the narrowing - and a blocked
        /// listing that touches none of the chosen games stays out, because this dialog is about those
        /// games and no other.
        /// </summary>
        [Test]
        public void ScopedToItsGame_BlockedListingKeepsItsLine_AndAnUnrelatedBlockStaysOut()
        {
            var game = new Game("Boneworks") { Id = GameId, TagIds = new List<Guid>() };
            _games.Items.Add(game);

            var pairedEntry = new VrModEntry { GameName = "Boneworks", Category = "Full Motion Controls" };
            var pairedSource = new TestParser(TestSourceId, pairedEntry);
            var unrelatedEntry = new VrModEntry { GameName = "Zarkon Protocol", Category = "UEVR Profile" };
            const string unrelatedSourceId = "test-blocks-2";
            var unrelatedSource = new TestParser(unrelatedSourceId, unrelatedEntry);

            var registry = new VrModSourceRegistry();
            registry.Register(pairedSource);
            registry.Register(unrelatedSource);

            var settings = new VrModTagSettings();
            settings.AcceptListingsFrom(pairedSource, game.Id);
            settings.SetListingBlocked(pairedEntry.MakeBlockKey(TestSourceId), BlockedAt);
            settings.SetListingBlocked(unrelatedEntry.MakeBlockKey(unrelatedSourceId), BlockedAt);

            var rows = Scan(settings, registry).Rows;
            Assert.That(rows.Where(r => r.IsBlockRow).ToList(), Has.Count.EqualTo(2),
                "the full review shows both blocks - that half already worked");

            var scoped = VrModTagService.ScopeRowsToGames(rows, new HashSet<Guid> { game.Id });

            var forPaired = scoped.Where(r => r.SourceGameName == "Boneworks").ToList();
            Assert.That(forPaired, Has.Count.EqualTo(2), "the pairing AND the listing's own line");
            Assert.That(forPaired, Has.Exactly(1).Matches<VrModReviewMatchEntry>(r => r.IsBlockRow));
            Assert.That(forPaired, Has.Exactly(1).Matches<VrModReviewMatchEntry>(r => !r.IsBlockRow));
            Assert.That(forPaired.Single(r => r.IsBlockRow).DisplayStatusText, Is.EqualTo("Blocked"),
                "and it says the state, which is the whole reason the line exists");

            Assert.That(scoped.Where(r => r.SourceGameName == "Zarkon Protocol").ToList(), Has.Count.EqualTo(0),
                "nothing in these games touches that listing, so it is not this dialog's to show");
        }

        /// <summary>
        /// Runs a scan the way the review dialog does - with a callback, showing every decided pairing -
        /// and hands back what the dialog would receive, plus the service that produced it (its source
        /// cache is what the review-without-rescan path reads).
        /// </summary>
        private (VrModTagService Service, List<VrModReviewMatchEntry> Rows) Scan(
            VrModTagSettings settings, VrModSourceRegistry registry)
        {
            var rows = new List<VrModReviewMatchEntry>();
            var service = new VrModTagService(_api, settings, new NullLogger(), registry);
            service.RunFullScanAsync(rows.AddRange, reviewAll: true).GetAwaiter().GetResult();
            return (service, rows);
        }

        /// <summary>A source whose listings are fixed, so the row set is the thing under test.</summary>
        private class TestParser : BaseVrModParser
        {
            private readonly List<VrModEntry> _entries;

            public TestParser(string sourceId, params VrModEntry[] entries)
                : base(sourceId, "Test Blocks", "https://example.com/")
            {
                _entries = entries.ToList();
            }

            public override string? ChangeIdentifier => null;

            public override Task<IEnumerable<VrModEntry>> FetchEntriesAsync() => Task.FromResult(_entries.AsEnumerable());

            public override string? GetCanonicalName(VrModEntry entry) => StripVrSuffixes(entry.GameName);
        }
    }
}
