using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// The block rules, before any of them reaches a grid: the key a block is stored under
    /// (<see cref="VrModNameMatcher.MakeBlockKey"/>), what a blocked listing is still allowed to offer
    /// (<see cref="VrModTagService.HasExactPairingEvidence"/> /
    /// <see cref="VrModTagService.ReviewRowStatus(Playnite.VRMods.MatchDecision, float, bool, float, bool)"/>),
    /// and the storage that answers "is this listing blocked" under a concurrent writer
    /// (<see cref="VrModTagSettings.BlockedListings"/>).
    /// </summary>
    [TestFixture]
    public class VrModBlockedListingsTests
    {
        private const string Source = "4d5690d1-0000-0000-0000-000000000000";
        private static readonly Guid Game = Guid.Parse("11111111-2222-3333-4444-555555555555");

        // ---- the key a block lives under ----------------------------------------------------------

        /// <summary>
        /// A block key is the mod half of a decision key and nothing else: same source, same identity,
        /// no game. Every lookup in the plugin depends on the two agreeing, so it is asserted as a
        /// string rather than implied.
        /// </summary>
        [Test]
        public void MakeBlockKey_IsTheDecisionKeyWithoutTheGame()
        {
            var decision = VrModNameMatcher.MakeDecisionKey(Source, "BoneWorks (UEVR Profile)", Game);
            var block = VrModNameMatcher.MakeBlockKey(Source, "BoneWorks (UEVR Profile)");

            Assert.That(block, Is.EqualTo("4d5690d1-0000-0000-0000-000000000000||BoneWorks (UEVR Profile)"));
            Assert.That(decision, Does.StartWith(block + VrModNameMatcher.DecisionKeySeparator));
        }

        /// <summary>
        /// The grid knows a mapping by its decision key only, so it has to be able to ask whether that
        /// mapping's listing is blocked without holding the source entry. A title containing the
        /// separator is the case that decides where the cut may be made - and it is cut from the right,
        /// because the game tail is the only half with a fixed shape.
        /// </summary>
        [Test]
        public void BlockKeyOfDecisionKey_CutsTheGameTailAndNothingElse()
        {
            var title = "Half-Life 2 || Black Mesa && Legacy";
            var decision = VrModNameMatcher.MakeDecisionKey(Source, title, Game);

            Assert.That(
                VrModNameMatcher.BlockKeyOfDecisionKey(decision),
                Is.EqualTo(VrModNameMatcher.MakeBlockKey(Source, title)),
                "a title carrying the separator must lose only its game tail");
        }

        /// <summary>
        /// A key with no Guid tail is not a decision key: the legacy name-keyed decisions still in
        /// users' config.json, and anything corrupt. Deriving a block key from those would silently
        /// block a listing nobody named.
        /// </summary>
        [Test]
        public void BlockKeyOfDecisionKey_RefusesKeysThatAreNotDecisionKeys()
        {
            Assert.That(VrModNameMatcher.BlockKeyOfDecisionKey(null), Is.Null);
            Assert.That(VrModNameMatcher.BlockKeyOfDecisionKey(string.Empty), Is.Null);
            Assert.That(VrModNameMatcher.BlockKeyOfDecisionKey("source||Some Listing"), Is.Null);
            Assert.That(VrModNameMatcher.BlockKeyOfDecisionKey("source||Some Listing||not-a-guid"), Is.Null);
        }

        /// <summary>
        /// Auto-expiry groups stored blocks by the source that would have offered them, so the source
        /// is taken from the LEFT - safe, because a source id is a Guid string, while the identity half
        /// may be a page path or a title containing the separator.
        /// </summary>
        [Test]
        public void TrySplitBlockKey_TakesTheSourceFromTheLeft()
        {
            Assert.That(
                VrModNameMatcher.TrySplitBlockKey(
                    VrModNameMatcher.MakeBlockKey(Source, "games/deep/rock||v2"),
                    out var sourceId, out var identity),
                Is.True);
            Assert.That(sourceId, Is.EqualTo(Source));
            Assert.That(identity, Is.EqualTo("games/deep/rock||v2"),
                "the identity half keeps every separator after the first");

            Assert.That(VrModNameMatcher.TrySplitBlockKey("no-separator", out _, out _), Is.False);
            Assert.That(VrModNameMatcher.TrySplitBlockKey("source||", out _, out _), Is.False);
            Assert.That(VrModNameMatcher.TrySplitBlockKey(null, out _, out _), Is.False);
        }

        // ---- what a blocked listing may still offer ---------------------------------------------

        /// <summary>
        /// Exact evidence is two things and only these two: the names are the same, or the pairing is
        /// worth 1.00 - which today a shared Steam App ID achieves on names that look unrelated. A fuzzy
        /// score is not evidence, it is the offer the user refused.
        /// </summary>
        [Test]
        public void HasExactPairingEvidence_OnlyTheTwoKindsOfExactness()
        {
            Assert.That(VrModTagService.HasExactPairingEvidence(0.83f, true), Is.True, "exact names");
            Assert.That(VrModTagService.HasExactPairingEvidence(1.0f, false), Is.True, "shared Steam App ID");
            Assert.That(VrModTagService.HasExactPairingEvidence(0.99f, false), Is.False, "a good guess");
            Assert.That(VrModTagService.HasExactPairingEvidence(0f, false), Is.False);
        }

        /// <summary>
        /// The row rule for a blocked listing, against the same table the unblocked case
        /// already had: a decided mapping stays a row (removing it would take the game out of the
        /// scan's keep set and let stale-removal strip its tags), an exact pairing stays offered
        /// (evidence that the user does own it outranks his old guess), and the fuzzy suggestion that
        /// prompted the block is no row at all.
        /// </summary>
        [Test]
        public void ReviewRowStatus_BlockedListingSilencesFuzzyAndKeepsTheRest()
        {
            const float threshold = 0.8f;

            // Decided mappings are rows whatever the listing's block state.
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Accepted, 0.4f, false, threshold, blocked: true),
                Is.EqualTo(MatchDecision.Accepted),
                "a block never removes a tag, and the accepted row is what keeps the tag justified");
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Rejected, 0.4f, false, threshold, blocked: true),
                Is.EqualTo(MatchDecision.Rejected));

            // Exact evidence is still offered - by App ID (1.00, names unrelated) as Pending, by exact
            // names as a pre-ticked row, exactly as an unblocked listing would.
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 1.0f, false, threshold, blocked: true),
                Is.EqualTo(MatchDecision.Pending));
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 1.0f, true, threshold, blocked: true),
                Is.EqualTo(MatchDecision.Accepted));

            // The fuzzy suggestion - silenced.
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 0.9f, false, threshold, blocked: true),
                Is.Null);
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 0.8f, false, threshold, blocked: true),
                Is.Null);

            // And the unblocked case is untouched: the same table, no blocked argument.
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 0.9f, false, threshold),
                Is.EqualTo(MatchDecision.Pending));
            Assert.That(VrModTagService.ReviewRowStatus(MatchDecision.Pending, 0.5f, false, threshold), Is.Null);
        }

        // ---- storage ----------------------------------------------------------------------------

        private VrModTagSettings _settings = null!;

        [SetUp]
        public void SetUp() => _settings = new VrModTagSettings();

        private string Key(string identity) => VrModNameMatcher.MakeBlockKey(Source, identity);

        [Test]
        public void Block_IsWrittenOnce_AndReadBackAsBlocked()
        {
            var key = Key("BoneWorks (UEVR Profile)");
            var when = new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);

            Assert.That(_settings.SetListingBlocked(key, when), Is.True);
            Assert.That(_settings.IsListingBlocked(key), Is.True);
            Assert.That(_settings.BlockedListingCount, Is.EqualTo(1));
            Assert.That(_settings.GetBlockTimestampUtc(key), Is.EqualTo(when),
                "the round-trip is exact: the grid shows this as the day the user blocked the mod");
        }

        /// <summary>
        /// Re-blocking what is already blocked changes nothing, and a write that changes nothing clones
        /// nothing - the publication rule the decision maps follow, and the reason a steady-state scan
        /// that re-blocks its whole list costs no copies of a growing map.
        /// </summary>
        [Test]
        public void Block_IsIdempotent_AndKeepsTheOriginalDate()
        {
            var key = Key("BoneWorks (UEVR Profile)");
            var first = new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);
            var later = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc);

            Assert.That(_settings.SetListingBlocked(key, first), Is.True);
            Assert.That(_settings.SetListingBlocked(key, later), Is.False);
            Assert.That(_settings.GetBlockTimestampUtc(key), Is.EqualTo(first),
                "a block's date is when the user decided, not when a scan noticed it again");
        }

        [Test]
        public void Unblock_RemovesIt_AndIsHonestWhenThereWasNothing()
        {
            var key = Key("BoneWorks (UEVR Profile)");
            Assert.That(_settings.ClearListingBlocked(key), Is.False, "never blocked: nothing was lifted");

            _settings.SetListingBlocked(key, DateTime.UtcNow);
            Assert.That(_settings.ClearListingBlocked(key), Is.True);
            Assert.That(_settings.IsListingBlocked(key), Is.False);
            Assert.That(_settings.GetBlockTimestampUtc(key), Is.Null);
            Assert.That(_settings.BlockedListingCount, Is.EqualTo(0));
        }

        [Test]
        public void BlocksOfDifferentListingsAndSourcesAreIndependent()
        {
            _settings.SetListingBlocked(Key("BoneWorks (UEVR Profile)"), DateTime.UtcNow);
            _settings.SetListingBlocked(Key("Resident Evil 4 (UEVR)"), DateTime.UtcNow);
            _settings.SetListingBlocked(
                VrModNameMatcher.MakeBlockKey("other-source", "BoneWorks (UEVR Profile)"), DateTime.UtcNow);

            Assert.That(_settings.BlockedListingCount, Is.EqualTo(3));
            Assert.That(_settings.ClearListingBlocked(Key("BoneWorks (UEVR Profile)")), Is.True);
            Assert.That(_settings.IsListingBlocked(Key("BoneWorks (UEVR Profile)")), Is.False);
            Assert.That(_settings.IsListingBlocked(Key("Resident Evil 4 (UEVR)")), Is.True);
            Assert.That(
                _settings.IsListingBlocked(VrModNameMatcher.MakeBlockKey("other-source", "BoneWorks (UEVR Profile)")),
                Is.True,
                "the same mod on a different source is a different listing, and was blocked separately");
        }

        /// <summary>
        /// "Reset all decisions" means ask me about everything again. A block is the opposite
        /// instruction, so it goes with the decisions - and the test exists because the block map is a
        /// separate field, which is exactly the kind of thing a reset forgets.
        /// </summary>
        [Test]
        public void ResetAllDecisions_ClearsBlocksToo()
        {
            _settings.SetDecisionByKey(VrModNameMatcher.MakeDecisionKey(Source, "X", Game), MatchDecision.Accepted);
            _settings.SetListingBlocked(Key("BoneWorks (UEVR Profile)"), DateTime.UtcNow);

            _settings.ClearAllDecisions();

            Assert.That(_settings.BlockedListingCount, Is.EqualTo(0));
            Assert.That(_settings.IsListingBlocked(Key("BoneWorks (UEVR Profile)")), Is.False);
        }

        /// <summary>
        /// The map is published copy-on-write and is read by a long-running scan loop while the UI
        /// thread blocks and unblocks. A snapshot must therefore be a snapshot: mutating afterwards may
        /// not change what a scan is working against, or a scan would see half a list.
        /// </summary>
        [Test]
        public void Snapshot_DoesNotMoveUnderAReader()
        {
            _settings.SetListingBlocked(Key("A"), DateTime.UtcNow);

            var snapshot = _settings.GetBlockedKeySnapshot();
            _settings.SetListingBlocked(Key("B"), DateTime.UtcNow);
            _settings.ClearListingBlocked(Key("A"));

            Assert.That(snapshot, Is.EquivalentTo(new[] { Key("A") }),
                "a scan that snapshotted the block list keeps working against it");
            Assert.That(_settings.GetBlockedKeySnapshot(), Is.EquivalentTo(new[] { Key("B") }));
        }

        /// <summary>
        /// An empty key cannot be written: it would file the block where no lookup can find it, and -
        /// worse - a lookup with an empty key would report a real listing as blocked. A read may ask
        /// with nothing, and the answer to that is simply "not blocked".
        /// </summary>
        [Test]
        public void EmptyKey_IsRefusedByWritesAndHarmlessInReads()
        {
            Assert.Multiple(() =>
            {
                Assert.That(() => _settings.SetListingBlocked(string.Empty, DateTime.UtcNow),
                    Throws.ArgumentException);
                Assert.That(() => _settings.ClearListingBlocked(string.Empty), Throws.ArgumentException);
                Assert.That(_settings.IsListingBlocked(string.Empty), Is.False);
                Assert.That(_settings.IsListingBlocked(null), Is.False);
                Assert.That(_settings.GetBlockTimestampUtc(null), Is.Null);
            });
        }

        /// <summary>
        /// A corrupt stored date degrades to "blocked, unknown when" instead of throwing: the block
        /// still does its job, and a review grid that cannot render one row is worse than one row
        /// without a date. Same leniency as the decision timestamps.
        /// </summary>
        [Test]
        public void CorruptStoredTimestamp_DoesNotThrow()
        {
            var key = Key("BoneWorks (UEVR Profile)");
            _settings.BlockedListings[key] = "not a date";

            Assert.That(_settings.IsListingBlocked(key), Is.True);
            Assert.That(_settings.GetBlockTimestampUtc(key), Is.Null);
        }
        /// <summary>
        /// A corrupt stored key is left alone: it names no source, so no source can be said to have
        /// stopped offering it, and it can never match a listing either.
        /// </summary>
        [Test]
        public void CorruptStoredBlockKey_SurvivesExpiryUnchanged()
        {
            var expired = VrModTagService.ExpiredBlockKeys(
                new[] { "no-separator-at-all" },
                new Dictionary<string, int> { ["some-source"] = 40 },
                new HashSet<string>());

            Assert.That(expired, Is.Empty);
        }

        // ---- auto-expiry ------------------------------------------------------------------------

        /// <summary>
        /// The whole expiry rule, one row per case. A block is there to stop one listing being offered;
        /// once the source does not offer it, the block has nothing left to do - but absence only means
        /// something when the source was actually read, and read to an answer. A failed read, an empty
        /// read and a disabled source all prove nothing about any particular listing, so they expire
        /// nothing; a read that returned other listings is evidence.
        /// </summary>
        [Test]
        public void ExpiredBlockKeys_OnlyWhenARealReadSaysTheListingIsGone()
        {
            var gone = VrModNameMatcher.MakeBlockKey(Source, "BoneWorks (UEVR Profile)");
            var stillHere = VrModNameMatcher.MakeBlockKey(Source, "Resident Evil 4 (UEVR)");
            var otherSourceBlock = VrModNameMatcher.MakeBlockKey("other-source", "BoneWorks (UEVR Profile)");
            var offered = new HashSet<string> { stillHere };

            // The source answered, with 343 other listings, and this one is not among them.
            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { gone },
                    new Dictionary<string, int> { [Source] = 343 },
                    offered),
                Is.EquivalentTo(new[] { gone }));

            // Still on the source: the block earns its keep.
            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { stillHere },
                    new Dictionary<string, int> { [Source] = 343 },
                    offered),
                Is.Empty);

            // Failed this run: absent from the source's answer, but nobody has an answer.
            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { gone },
                    new Dictionary<string, int>(),
                    offered),
                Is.Empty,
                "a failed read proves nothing, and expiring on one would silently undo a user's decision");

            // Succeeded but returned nothing: far likelier broken than empty.
            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { gone },
                    new Dictionary<string, int> { [Source] = 0 },
                    offered),
                Is.Empty);

            // Per source, not per scan: one source failing must not shelter another's dead blocks, and
            // a source nobody read must not expire the blocks belonging to it.
            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { gone, otherSourceBlock },
                    new Dictionary<string, int> { [Source] = 12 },
                    offered),
                Is.EquivalentTo(new[] { gone }),
                "the unread source's block is untouched while the read source's dead one goes");
        }

        /// <summary>
        /// Expiry is keyed on the listing's identity, not its display name - so the same test that
        /// matters for blocking matters here: a listing that changed its title while keeping its App ID
        /// or URL is the listing the user blocked, and its block must not expire just because the site
        /// re-lettered it.
        /// </summary>
        [Test]
        public void Expiry_IsKeyedOnIdentityNotOnTheTitle()
        {
            var blockedByAppId = VrModNameMatcher.MakeBlockKey(Source, "steam:823130");

            Assert.That(
                VrModTagService.ExpiredBlockKeys(
                    new[] { blockedByAppId },
                    new Dictionary<string, int> { [Source] = 5 },
                    new HashSet<string> { blockedByAppId }),
                Is.Empty,
                "the same Steam product, still offered, under a different title");
        }

        // ---- counting a source's blocks (the settings grid's Blocked column) ------------------------

        /// <summary>
        /// The per-source count is the one place the stored keys are read back by source, so it is where
        /// a wrong cut shows up as a wrong number on screen. Blocks of another source must not leak into
        /// a row - the figure is read as "this source owes me these", and a count that includes the whole
        /// store would be the same number on every row.
        /// </summary>
        [Test]
        public void CountBlockedListingsForSource_CountsThatSourceOnly()
        {
            var settings = new VrModTagSettings();
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey(Source, "BoneWorks (UEVR Profile)"), DateTime.UtcNow);
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey(Source, "Muse"), DateTime.UtcNow);
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey("other-source", "Resident Evil 4 (UEVR)"), DateTime.UtcNow);

            Assert.That(settings.CountBlockedListingsForSource(Source), Is.EqualTo(2));
            Assert.That(settings.CountBlockedListingsForSource("other-source"), Is.EqualTo(1));
            Assert.That(settings.CountBlockedListingsForSource("never-blocked"), Is.Zero);
        }

        /// <summary>
        /// Source ids are compared case-insensitively wherever the settings UI reads them, and the row's
        /// id comes from a parser while the key was built from a status dictionary - so the two halves of
        /// this comparison do not share a casing by construction.
        /// </summary>
        [Test]
        public void CountBlockedListingsForSource_MatchesTheSourceIdCaseInsensitively()
        {
            var settings = new VrModTagSettings();
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey("RototRobot", "Muse"), DateTime.UtcNow);

            Assert.That(settings.CountBlockedListingsForSource("rototrobot"), Is.EqualTo(1));
        }

        /// <summary>
        /// A listing identity may contain the separator (a title like "Half-Life 2 || Black Mesa"), and
        /// the count must still find it under its own source - the cut is made at the FIRST separator, so
        /// the identity's own separators stay inside the identity half.
        /// </summary>
        [Test]
        public void CountBlockedListingsForSource_KeepsAnIdentityThatHoldsSeparators()
        {
            var settings = new VrModTagSettings();
            var title = "Half-Life 2 || Black Mesa && Legacy";
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey(Source, title), DateTime.UtcNow);

            Assert.That(settings.CountBlockedListingsForSource(Source), Is.EqualTo(1));
            // The title's own separator must not invent a source: nothing is counted for a source named
            // after the piece that follows it.
            Assert.That(settings.CountBlockedListingsForSource("Black Mesa && Legacy"), Is.Zero);
        }

        /// <summary>
        /// Two degenerate cases, both answered 0 rather than throwing or counting: a stored key with no
        /// separator belongs to no source (it is skipped, not attributed to the whole store), and a blank
        /// source is asked by no row.
        /// </summary>
        [Test]
        public void CountBlockedListingsForSource_CountsNothingItCannotAttribute()
        {
            var settings = new VrModTagSettings();
            settings.SetListingBlocked("a-key-with-no-separator", DateTime.UtcNow);
            settings.SetListingBlocked(VrModNameMatcher.MakeBlockKey(Source, "Muse"), DateTime.UtcNow);

            Assert.That(settings.CountBlockedListingsForSource(null), Is.Zero);
            Assert.That(settings.CountBlockedListingsForSource("  "), Is.Zero);
            Assert.That(settings.CountBlockedListingsForSource(Source), Is.EqualTo(1),
                "the unattributable key is skipped, not counted for the source that was asked");
            Assert.That(settings.BlockedListingCount, Is.EqualTo(2),
                "and it is still a stored block, which the total counts");
        }
    }
}
