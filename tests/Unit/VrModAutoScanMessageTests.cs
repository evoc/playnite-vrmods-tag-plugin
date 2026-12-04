using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Unit tests for <see cref="VrModTagPlugin.BuildAutoScanMessage"/> — the auto-scan
    /// (startup / scheduled timer) notification text. The message must be clear and
    /// actionable: it reports the pending match count (and how to get rid of it — click
    /// to review), a note on sources that returned no data, and how many already-accepted
    /// matches picked up tag changes since the last accept. When the scan found nothing to
    /// report (no new matches, no tag changes), it returns null and NO notification is
    /// posted at all. The old, confusing "0 games tagged, 377 matches pending review"
    /// wording is deliberately gone.
    /// </summary>
    [TestFixture]
    public class VrModAutoScanMessageTests
    {
        [Test]
        public void WithPending_ReturnsReviewMessage()
        {
            var result = VrModTagPlugin.BuildAutoScanMessage(377, 0, 0);

            Assert.That(result, Is.EqualTo("VRMod scan: 377 pending matches. Click to review."));
        }

        [Test]
        public void WithPendingAndNoData_AppendsNoDataSuffix()
        {
            var result = VrModTagPlugin.BuildAutoScanMessage(5, 2, 0);

            Assert.That(result, Is.EqualTo("VRMod scan: 5 pending matches. Click to review. 2 sources returned no data."));
        }

        [Test]
        public void WithSinglePending_SaysMatchNotMatches()
        {
            // Supersedes the earlier always-plural rule, which confused "avoid the match(es) hack" with
            // "ignore agreement": a user reading "1 pending matches" is being told a scan counted
            // something and could not say what. Singular for one, plural for the rest.
            var result = VrModTagPlugin.BuildAutoScanMessage(1, 0, 0);

            Assert.That(result, Is.EqualTo("VRMod scan: 1 pending match. Click to review."));
        }

        [Test]
        public void WithPending_NoMentionOfTaggedGames()
        {
            // The confusing "N games tagged" phrasing is gone: the pending count is what
            // matters, and "click to review" tells the user how to clear it.
            var result = VrModTagPlugin.BuildAutoScanMessage(377, 0, 0);

            Assert.That(result, Does.Not.Contain("tagged"));
            Assert.That(result, Does.Contain("Click to review"));
        }

        [Test]
        public void WithPendingAndChanged_AppendsChangedSuffix()
        {
            var result = VrModTagPlugin.BuildAutoScanMessage(5, 0, 3);

            Assert.That(result, Is.EqualTo("VRMod scan: 5 pending matches. Click to review. 3 accepted matches have tag changes."));
        }

        [Test]
        public void WithPendingNoDataAndChanged_AppendsBothSuffixes()
        {
            var result = VrModTagPlugin.BuildAutoScanMessage(5, 2, 3);

            Assert.That(result, Is.EqualTo("VRMod scan: 5 pending matches. Click to review. 2 sources returned no data. 3 accepted matches have tag changes."));
        }

        [Test]
        public void NoPendingNoChanges_ReturnsNoNotification()
        {
            // A scan that found no new matches and no tag changes reports nothing: null means
            // NO notification is posted at all (not even "no new matches").
            var result = VrModTagPlugin.BuildAutoScanMessage(0, 0, 0);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void NoPendingNoChangesNoDataOnly_ReturnsNoNotification()
        {
            // Sources that returned no data alone do not warrant a notification either — the
            // per-source last-run status in the settings view shows it.
            var result = VrModTagPlugin.BuildAutoScanMessage(0, 3, 0);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void NoPendingWithChanged_ReturnsChangedMessage()
        {
            // A scan with no new pending matches but tag changes on already-accepted matches
            // still reports the changes (that is the whole point of the changed count).
            var result = VrModTagPlugin.BuildAutoScanMessage(0, 0, 3);

            Assert.That(result, Is.EqualTo("VRMod scan complete: 3 accepted matches have tag changes."));
        }

        [Test]
        public void WithSingleNoData_SaysSourceNotSources()
        {
            // "1 sources returned no data" was in front of the user on a live run on 2026-12-04.
            var result = VrModTagPlugin.BuildAutoScanMessage(2, 1, 0);

            Assert.That(result, Is.EqualTo(
                "VRMod scan: 2 pending matches. Click to review. 1 source returned no data."));
        }

        [Test]
        public void WithSingleChanged_SaysMatchHasNotMatchesHave()
        {
            // The verb goes with the noun: one accepted match HAS tag changes.
            var result = VrModTagPlugin.BuildAutoScanMessage(0, 0, 1);

            Assert.That(result, Is.EqualTo("VRMod scan complete: 1 accepted match has tag changes."));
        }

        [Test]
        public void WithOneOfEverything_EveryClauseIsSingular()
        {
            var result = VrModTagPlugin.BuildAutoScanMessage(1, 1, 1);

            Assert.That(result, Is.EqualTo(
                "VRMod scan: 1 pending match. Click to review. 1 source returned no data. "
                + "1 accepted match has tag changes."));
            Assert.That(result, Does.Not.Contain("matches").And.Not.Contain("sources"),
                "no clause of a one-each scan may speak in the plural");
        }

        [Test]
        public void TheTwoBranchesReportTheCountsTheSameWay()
        {
            // Both branches (with pending matches, and changes-only) end with the same two clauses. Built
            // from shared phrases, so a fix to one half cannot leave the other saying "1 sources".
            Assert.That(VrModTagPlugin.AcceptedChangesPhrase(1), Is.EqualTo("1 accepted match has tag changes."));
            Assert.That(VrModTagPlugin.AcceptedChangesPhrase(4), Is.EqualTo("4 accepted matches have tag changes."));
            Assert.That(VrModTagPlugin.NoDataPhrase(1), Is.EqualTo("1 source returned no data."));
            Assert.That(VrModTagPlugin.NoDataPhrase(0), Is.EqualTo("0 sources returned no data."));
            Assert.That(VrModTagPlugin.PendingMatchPhrase(1), Is.EqualTo("1 pending match"));
            Assert.That(VrModTagPlugin.PendingMatchPhrase(377), Is.EqualTo("377 pending matches"));
        }
    }
}
