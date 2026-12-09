using System;
using System.Collections.Generic;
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
    /// Option A of task 222: a scan offers every above-threshold pairing for a listing, not only the
    /// name family the rules resolved it to. The per-game route has always scored every listing against
    /// the game being scanned and offered what clears the threshold; the entry-driven route used to show
    /// only the family, so a second candidate surfaced - if at all - on the scan after the first was
    /// rejected. These pin the offered set, and the one rule that must not bend with it: a candidate is
    /// a question, never a claim. Nothing in this fixture is applied to a game unless a decision says so.
    /// </summary>
    [TestFixture]
    public class VrModCandidatePairingTests
    {
        private const string TestSourceId = "test-cands";
        private static readonly Guid FamilyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid CandidateId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly Guid UnrelatedId = Guid.Parse("33333333-3333-3333-3333-333333333333");

        private IPlayniteAPI _api = null!;
        private FakeItemCollection<Game> _games = null!;

        [SetUp]
        public void SetUp()
        {
            _api = Substitute.For<IPlayniteAPI>();
            var db = Substitute.For<IGameDatabaseAPI>();
            _games = new FakeItemCollection<Game>();
            db.Games.Returns(_games);
            db.Tags.Returns(new FakeItemCollection<Tag>());
            db.BufferedUpdate().Returns(new FakeBufferedUpdate());
            _api.Database.Returns(db);
        }

        /// <summary>
        /// The library the fixture shares: the family target, one above-threshold candidate outside the
        /// family, and one game no listing can reach. The candidate's name is deliberately NOT a
        /// substring or an edition of the family's: <see cref="VrModNameMatcher.GetMatchScore"/>
        /// returns -1 for those by design (the sequel/edition guard), so no threshold could ever offer
        /// "Boneworks HD" beside "Boneworks". "Bene Works" is a near miss the similarity tier can
        /// reach. The threshold is pinned low on purpose - the fixture is about WHICH pairings are
        /// offered, not about where the similarity line sits, and the production threshold is pinned
        /// by its own tests.
        /// </summary>
        private VrModTagService Build(VrModTagSettings settings, VrModEntry entry)
        {
            var family = new Game("Boneworks") { Id = FamilyId, TagIds = new List<Guid>() };
            var candidate = new Game("Bene Works") { Id = CandidateId, TagIds = new List<Guid>() };
            var unrelated = new Game("Zarkon Protocol") { Id = UnrelatedId, TagIds = new List<Guid>() };
            _games.Items.Add(family);
            _games.Items.Add(candidate);
            _games.Items.Add(unrelated);

            var registry = new VrModSourceRegistry();
            registry.Register(new TestParser(TestSourceId, entry));
            return new VrModTagService(_api, settings, new NullLogger(), registry);
        }

        private static VrModEntry Listing() =>
            new VrModEntry { GameName = "Boneworks VR Mod", Category = "Full Motion Controls" };

        [Test]
        public void AScan_OffersTheAboveThresholdCandidateBesideTheFamilyMatch()
        {
            var settings = new VrModTagSettings { FuzzyMatchThreshold = 0.01f };
            var service = Build(settings, Listing());
            var rows = new List<VrModReviewMatchEntry>();

            service.RunFullScanAsync(rows.AddRange, reviewAll: true).GetAwaiter().GetResult();

            var candidateRow = rows.Single(r => r.PlayniteGame?.Id == CandidateId);
            Assert.That(candidateRow.RowStatus, Is.EqualTo(VrModReviewRowStatus.Pending),
                "a candidate is offered, not applied: it arrives as a question");
            Assert.That(candidateRow.CandidateTotal, Is.EqualTo(1));

            var familyRow = rows.Single(r => r.PlayniteGame?.Id == FamilyId);
            Assert.That(rows.Count(r => r.PlayniteGame?.Id == UnrelatedId), Is.EqualTo(0),
                "a game no listing can reach is not offered");

            Assert.That(_games.First(g => g.Id == CandidateId).TagIds, Is.Empty,
                "offering is not applying: the candidate's game gains nothing until a decision says so");
            Assert.That(_games.First(g => g.Id == FamilyId).TagIds, Is.Empty,
                "and neither does the family match, which is pending until accepted");
        }

        [Test]
        public void ARejectedPairing_IsNotOfferedAgain_ButReviewAllStillShowsWhatWasDecided()
        {
            var settings = new VrModTagSettings { FuzzyMatchThreshold = 0.01f };
            var entry = Listing();
            settings.SetDecisionByKey(entry.MakeDecisionKey(TestSourceId, CandidateId), MatchDecision.Rejected);
            var service = Build(settings, entry);

            var pendingRows = new List<VrModReviewMatchEntry>();
            service.RunFullScanAsync(pendingRows.AddRange).GetAwaiter().GetResult();
            Assert.That(pendingRows.Any(r => r.PlayniteGame?.Id == CandidateId), Is.False,
                "a rejected pairing is not asked again - that is what makes rejecting final");

            var allRows = new List<VrModReviewMatchEntry>();
            var service2 = Build(settings, entry);
            service2.RunFullScanAsync(allRows.AddRange, reviewAll: true).GetAwaiter().GetResult();
            Assert.That(allRows.Any(r => r.PlayniteGame?.Id == CandidateId), Is.True,
                "review-all shows every decided pairing, so the rejection stays visible there");
        }

        [Test]
        public void ABlockedListing_OffersNoCandidates_WhileTheFamilyMatchStands()
        {
            var settings = new VrModTagSettings { FuzzyMatchThreshold = 0.01f };
            var entry = Listing();
            settings.SetListingBlocked(entry.MakeBlockKey(TestSourceId), new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc));
            var service = Build(settings, entry);
            var rows = new List<VrModReviewMatchEntry>();

            service.RunFullScanAsync(rows.AddRange, reviewAll: true).GetAwaiter().GetResult();

            Assert.That(rows.Any(r => r.PlayniteGame?.Id == CandidateId), Is.False,
                "a block silences fuzzy offers exactly where the per-game route silences them");
            Assert.That(rows.Any(r => r.IsBlockRow), Is.True,
                "the listing's own line stays - that is where the block lives and where lifting it is aimed");
        }

        [Test]
        public void AnAcceptedFamilyMatch_IsApplied_WhileTheCandidateStaysAQuestion()
        {
            var settings = new VrModTagSettings { FuzzyMatchThreshold = 0.01f };
            var entry = Listing();
            settings.SetDecisionByKey(entry.MakeDecisionKey(TestSourceId, FamilyId), MatchDecision.Accepted);
            var service = Build(settings, entry);
            var rows = new List<VrModReviewMatchEntry>();

            service.RunFullScanAsync(rows.AddRange, reviewAll: true).GetAwaiter().GetResult();

            Assert.That(_games.First(g => g.Id == FamilyId).TagIds, Is.Not.Empty,
                "an accepted pairing applies its tags");
            Assert.That(_games.First(g => g.Id == CandidateId).TagIds, Is.Empty,
                "the candidate beside it stays a question");
            Assert.That(rows.Any(r => r.PlayniteGame?.Id == CandidateId), Is.True,
                "and it is still offered");
        }

        [Test]
        public void WithoutADialog_AScanStillHoldsTheCandidate_InsteadOfApplyingIt()
        {
            var settings = new VrModTagSettings { FuzzyMatchThreshold = 0.01f };
            var service = Build(settings, Listing());

            var ran = service.RunFullScanAsync(null).GetAwaiter().GetResult();

            Assert.That(ran, Is.True);
            Assert.That(_games.First(g => g.Id == CandidateId).TagIds, Is.Empty,
                "no dialog and no decision: the pairing is held, counted and reported, never applied");
        }

        /// <summary>A source whose listings are fixed, so the offered set is the thing under test.</summary>
        private class TestParser : BaseVrModParser
        {
            private readonly List<VrModEntry> _entries;

            public TestParser(string sourceId, params VrModEntry[] entries)
                : base(sourceId, "Test Candidates", "https://example.com/")
            {
                _entries = entries.ToList();
            }

            public override string? ChangeIdentifier => null;

            public override Task<IEnumerable<VrModEntry>> FetchEntriesAsync() => Task.FromResult(_entries.AsEnumerable());

            public override string? GetCanonicalName(VrModEntry entry) => StripVrSuffixes(entry.GameName);
        }
    }
}
