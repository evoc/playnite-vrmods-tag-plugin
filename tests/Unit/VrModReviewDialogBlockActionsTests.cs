using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// The rules behind the grid's Block / Unblock commands: which rows a Block means,
    /// which of those would take something off the library, and what the menu says about it. All the
    /// judgement is in these pure members, so the whole feature's safety is testable without a window,
    /// a database or a scan.
    /// </summary>
    [TestFixture]
    public class VrModReviewDialogBlockActionsTests
    {
        private const string Source = "4d5690d1-0000-0000-0000-000000000000";
        private static readonly Guid GameA = Guid.Parse("11111111-0000-0000-0000-000000000001");
        private static readonly Guid GameB = Guid.Parse("11111111-0000-0000-0000-000000000002");

        private static VrModReviewMatchEntry Row(
            string listing, Guid gameId, MatchDecision status = MatchDecision.Pending,
            MatchDecision? persisted = null)
            => new()
            {
                SourceId = Source,
                SourceName = "UeVR Profiles",
                SourceGameName = listing,
                DecisionKey = VrModNameMatcher.MakeDecisionKey(Source, listing, gameId),
                GameDisplayName = "Game " + gameId.ToString("N").Substring(0, 4),
                Status = status,
                PersistedDecision = persisted,
            };

        private static VrModReviewMatchEntry BlockRow(string listing, bool persisted = true)
            => new()
            {
                SourceId = Source,
                SourceName = "UeVR Profiles",
                SourceGameName = listing,
                DecisionKey = string.Empty,
                // Set explicitly, exactly as BuildBlockRows does: the row states its own kind, so a row
                // built without a game is not accidentally a block row (nor this one accidentally a mapping).
                IsBlockRow = true,
                BlockState = VrModBlockRowState.Blocked,
                PersistedBlocked = persisted,
            };

        // --- the scope of a Block -------------------------------------------------------------

        /// <summary>
        /// Block acts on the selection, or on nothing — never on "every row the filter happens to show".
        /// That fallback is right for Accept/Reject (per-row, undoable) and wrong here: one click would
        /// block every listing on screen, and a block suppresses evidence rather than restating a row.
        /// </summary>
        [Test]
        public void BlockScope_NeverWidensToEverythingVisible()
        {
            var visible = new List<VrModReviewMatchEntry>
            {
                Row("BoneWorks (UEVR Profile)", GameA),
                Row("Resident Evil 4 (UEVR)", GameB),
            };

            Assert.That(VrModReviewDialog.BlockScope(Array.Empty<VrModReviewMatchEntry>(), visible), Is.Empty,
                "no selection is not an instruction to block the screen");
        }

        /// <summary>
        /// A row a filter is hiding is not a target — the same rule the bulk buttons follow, and for the
        /// same reason: what is on screen is what changes.
        /// </summary>
        [Test]
        public void BlockScope_TakesTheSelectionAndOnlyVisibleRowsOfIt()
        {
            var shown = Row("BoneWorks (UEVR Profile)", GameA);
            var hidden = Row("Resident Evil 4 (UEVR)", GameB);
            var other = Row("Muse", GameA);

            var targets = VrModReviewDialog.BlockScope(
                new[] { shown, hidden }, new[] { shown, other });

            Assert.That(targets, Is.EquivalentTo(new[] { shown }));
        }

        /// <summary>
        /// A block row is lifted, not blocked, and a row already blocked this session is not blocked
        /// again: blocking must not create rows that claim a second decision about one listing.
        /// </summary>
        [Test]
        public void BlockScope_SkipsBlockRowsAndRowsAlreadyBlockedThisSession()
        {
            var plain = Row("BoneWorks (UEVR Profile)", GameA);
            var blockRow = BlockRow("Resident Evil 4 (UEVR)");
            var justBlocked = Row("Muse", GameB);
            justBlocked.BlockState = VrModBlockRowState.Blocked;

            var targets = VrModReviewDialog.BlockScope(
                new[] { plain, blockRow, justBlocked }, new[] { plain, blockRow, justBlocked });

            Assert.That(targets, Is.EquivalentTo(new[] { plain }));
        }

        // --- what a Block destroys, and what it says about it ------------------------------------

        /// <summary>
        /// Only a mapping that is SAVED has tags and a link sitting in the library, so only those make a
        /// block destructive. A suggestion has nothing applied; an accept staged in this dialog has not
        /// been applied either (tags are written on Save) - warning about a removal that cannot happen
        /// would teach the user to dismiss the warning that matters.
        /// </summary>
        [Test]
        public void RowsBlockingWouldUnmap_IsTheSavedMappingsOnly()
        {
            var suggestion = Row("BoneWorks (UEVR Profile)", GameA);
            var stagedAccept = Row("Resident Evil 4 (UEVR)", GameB, MatchDecision.Accepted, null);
            var savedMapping = Row("Muse", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            var savedRejection = Row("Half-Life 2", GameB, MatchDecision.Rejected, MatchDecision.Rejected);

            var doomed = VrModReviewDialog.RowsBlockingWouldUnmap(
                new[] { suggestion, stagedAccept, savedMapping, savedRejection });

            Assert.That(doomed, Is.EquivalentTo(new[] { savedMapping }),
                "the tags are in the library only behind a saved accept");
        }

        /// <summary>
        /// The label counts listings, not rows - several suggestions of one listing are one mod - and it
        /// says "for other games" because that is all a block does: mappings the user did not select, and
        /// any pairing with exact evidence, survive it.
        /// </summary>
        [Test]
        public void BlockMenuLabel_NamesListingsAndAnyRemoval()
        {
            Assert.That(VrModReviewDialog.BlockMenuLabel(1, 0), Is.EqualTo("Block this mod for other games"));
            Assert.That(VrModReviewDialog.BlockMenuLabel(3, 0), Is.EqualTo("Block these 3 mods for other games"));
            Assert.That(VrModReviewDialog.BlockMenuLabel(1, 1), Is.EqualTo("Block this mod and remove 1 mapping"));
            Assert.That(VrModReviewDialog.BlockMenuLabel(2, 4), Is.EqualTo("Block these 2 mods and remove 4 mappings"));
        }

        // --- the paths that must leave a block row alone ----------------------------------------

        /// <summary>
        /// Accept/Reject never act on a block row: giving one a status would make it read as "New" while
        /// Save skipped it (no decision key), a row lying about what it did. Its one transition is
        /// Unblock. Tested for both halves of the bulk rule, including the no-selection fallback, which
        /// is the half that would otherwise leak block rows into "Accept All".
        /// </summary>
        [Test]
        public void BulkTargets_NeverTargetsBlockRows()
        {
            var mapping = Row("BoneWorks (UEVR Profile)", GameA);
            var blocked = BlockRow("Resident Evil 4 (UEVR)");
            var visible = new List<VrModReviewMatchEntry> { mapping, blocked };

            Assert.That(VrModReviewDialog.BulkTargets(new[] { blocked }, visible), Is.Empty,
                "a block row alone is not a target");
            Assert.That(VrModReviewDialog.BulkTargets(Array.Empty<VrModReviewMatchEntry>(), visible),
                Is.EquivalentTo(new[] { mapping }),
                "the fallback must not block-rows its way into the grid either");
        }

        /// <summary>Double-clicking a block row must not hand it a decision.</summary>
        [Test]
        public void CycleStatus_OnABlockRow_IsANoOp()
        {
            var blocked = BlockRow("BoneWorks (UEVR Profile)");

            VrModReviewDialog.CycleStatus(blocked);
            VrModReviewDialog.CycleStatus(blocked);
            VrModReviewDialog.CycleStatus(blocked);

            Assert.That(blocked.Status, Is.EqualTo(MatchDecision.Pending),
                "a row that names no game gains no decision from a double-click");
            Assert.That(blocked.BlockState, Is.EqualTo(VrModBlockRowState.Blocked));
        }

        // --- what a Save does with the block axis ------------------------------------------

        /// <summary>
        /// Several rows of one listing are one mod, so a Save writes its block once. Without this, one
        /// listing blocked from a grid of six suggestions would try to write six entries - and a later
        /// Unblock from any single row would leave five behind.
        /// </summary>
        [Test]
        public void CommitBlockStates_WritesOneBlockPerListingNotPerRow()
        {
            var settings = new VrModTagSettings();
            var first = Row("BoneWorks (UEVR Profile)", GameA);
            var second = Row("BoneWorks (UEVR Profile)", GameB);
            first.BlockState = VrModBlockRowState.Blocked;
            second.BlockState = VrModBlockRowState.Blocked;

            var (blocked, unblocked) = VrModReviewDialog.CommitBlockStates(
                settings, new[] { first, second }, DateTime.UtcNow);

            Assert.That(blocked, Is.EqualTo(1));
            Assert.That(unblocked, Is.EqualTo(0));
            Assert.That(settings.BlockedListingCount, Is.EqualTo(1));
            Assert.That(
                settings.IsListingBlocked(VrModReviewDialog.ListingKeyOf(first)),
                Is.True,
                "stored under the listing's own key, which is what the matcher asks about");
        }

        /// <summary>
        /// The two "nothing to do" combinations, spelled out as cases because they are the ones an
        /// implementation gets wrong by accident: a block row the user never touched must not be rewritten
        /// (it would refresh its own date), and a block placed and lifted in one session must not be
        /// written at all - the user changed his mind before saving, and nothing should remain.
        /// </summary>
        [Test]
        public void CommitBlockStates_WritesNothingTheUserDidNotAskFor()
        {
            var settings = new VrModTagSettings();
            var untouched = BlockRow("Resident Evil 4 (UEVR)");
            var placedThenLifted = Row("Muse", GameA);
            placedThenLifted.BlockState = VrModBlockRowState.Unblocked;   // PersistedBlocked stays false

            var (blocked, unblocked) = VrModReviewDialog.CommitBlockStates(
                settings, new[] { untouched, placedThenLifted }, DateTime.UtcNow);

            Assert.That(blocked, Is.EqualTo(0));
            Assert.That(unblocked, Is.EqualTo(0));
            Assert.That(settings.BlockedListingCount, Is.EqualTo(0));
        }

        /// <summary>A saved block the user lifted is gone from the settings, and only that one.</summary>
        [Test]
        public void CommitBlockStates_LiftsASavedBlock()
        {
            var settings = new VrModTagSettings();
            var liftedKey = VrModNameMatcher.MakeBlockKey(Source, "steam:823130");
            var stayingKey = VrModNameMatcher.MakeBlockKey(Source, "Muse");
            settings.SetListingBlocked(liftedKey, DateTime.UtcNow);
            settings.SetListingBlocked(stayingKey, DateTime.UtcNow);

            var lifted = BlockRow("Resident Evil 4 (UEVR)");   // displays a name, stores an App ID
            lifted.BlockKey = liftedKey;
            lifted.BlockState = VrModBlockRowState.Unblocked;

            var (blocked, unblocked) = VrModReviewDialog.CommitBlockStates(
                settings, new[] { lifted }, DateTime.UtcNow);

            Assert.That(unblocked, Is.EqualTo(1));
            Assert.That(blocked, Is.EqualTo(0));
            Assert.That(settings.IsListingBlocked(liftedKey), Is.False, "the stored block is gone");
            Assert.That(settings.IsListingBlocked(stayingKey), Is.True, "the one he left alone stays");
        }

        /// <summary>
        /// Saving twice must not accumulate or re-date. The second call finds the block already stored,
        /// which is also the case that costs no copy of the published map.
        /// </summary>
        [Test]
        public void CommitBlockStates_IsIdempotent()
        {
            var settings = new VrModTagSettings();
            var row = Row("BoneWorks (UEVR Profile)", GameA);
            row.BlockState = VrModBlockRowState.Blocked;
            var when = new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);

            VrModReviewDialog.CommitBlockStates(settings, new[] { row }, when);
            var second = VrModReviewDialog.CommitBlockStates(
                settings, new[] { row }, when.AddDays(30));

            Assert.That(second.Blocked, Is.EqualTo(0));
            Assert.That(
                settings.GetBlockTimestampUtc(VrModReviewDialog.ListingKeyOf(row)),
                Is.EqualTo(when),
                "the date is when the user decided, not when a Save noticed it again");
        }

        /// <summary>
        /// The bug this exists to prevent: a stored block key carries the listing's IDENTITY (a Steam App
        /// ID here), while the row shows its DISPLAY NAME. A key rebuilt from what the grid shows matches
        /// nothing, so lifting the block would report success and leave the block in place forever.
        /// </summary>
        [Test]
        public void ListingKeyOf_PrefersTheStoredKeyOverTheDisplayedName()
        {
            var stored = VrModNameMatcher.MakeBlockKey(Source, "steam:823130");
            var row = BlockRow("Resident Evil 4 (UEVR)");
            row.BlockKey = stored;

            Assert.That(VrModReviewDialog.ListingKeyOf(row), Is.EqualTo(stored));
            Assert.That(
                VrModReviewDialog.ListingKeyOf(row),
                Is.Not.EqualTo(VrModNameMatcher.MakeBlockKey(Source, "Resident Evil 4 (UEVR)")));
        }

        /// <summary>
        /// "Block and remove" is carried into the save path as the instruction that path already
        /// understands - a saved decision reverted to Pending - and ONLY for rows whose mapping is saved.
        /// Reverting a suggestion or an accept staged this session would clear a decision nobody made, or
        /// strip tags that were never applied.
        /// </summary>
        [Test]
        public void RevertMappingsOfBlockedRowsMarkedForRemoval_TouchesSavedMappingsOnly()
        {
            var suggestion = Row("BoneWorks (UEVR Profile)", GameA);
            suggestion.BlockState = VrModBlockRowState.Blocked;

            var stagedAccept = Row("Resident Evil 4 (UEVR)", GameB, MatchDecision.Accepted, null);
            stagedAccept.BlockState = VrModBlockRowState.Blocked;

            var savedMapping = Row("Muse", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            savedMapping.BlockState = VrModBlockRowState.Blocked;

            var keptElsewhere = Row("Half-Life 2", GameB, MatchDecision.Accepted, MatchDecision.Accepted);
            // deliberately NOT blocked: the same listing's other mapping, which the user did not select

            var reverted = VrModReviewDialog.RevertMappingsOfBlockedRowsMarkedForRemoval(
                new[] { suggestion, stagedAccept, savedMapping, keptElsewhere });

            Assert.That(reverted, Is.EqualTo(1));
            Assert.That(suggestion.Status, Is.EqualTo(MatchDecision.Pending));
            Assert.That(stagedAccept.Status, Is.EqualTo(MatchDecision.Accepted), "staged, never applied");
            Assert.That(savedMapping.Status, Is.EqualTo(MatchDecision.Pending), "the save path unwinds it");
            Assert.That(keptElsewhere.Status, Is.EqualTo(MatchDecision.Accepted), "not selected, not touched");
        }

        /// <summary>
        /// The listing a row belongs to, for grouping: derived from its decision key, so it is the same
        /// identity the block list stores - and so several rows of one listing (its suggestions, its
        /// categories) move together.
        /// </summary>
        [Test]
        public void ListingKeyOf_GroupsEveryRowOfOneListing()
        {
            var first = Row("BoneWorks (UEVR Profile)", GameA);
            var second = Row("BoneWorks (UEVR Profile)", GameB);
            var other = Row("Muse", GameA);

            Assert.That(VrModReviewDialog.ListingKeyOf(first),
                Is.EqualTo(VrModReviewDialog.ListingKeyOf(second)));
            Assert.That(VrModReviewDialog.ListingKeyOf(first),
                Is.Not.EqualTo(VrModReviewDialog.ListingKeyOf(other)));
            Assert.That(VrModReviewDialog.ListingKeyOf(first),
                Is.EqualTo(VrModNameMatcher.MakeBlockKey(Source, "BoneWorks (UEVR Profile)")));
        }

        // --- the listing's own line -------------------------------------------------------

        /// <summary>
        /// A block is a fact about a listing, and a listing has its own line - born here, when the user
        /// blocks from a pairing row, so the grid reads the same before the Save as after it. Two pairings
        /// of one listing still get ONE line, and those pairings stay themselves: the row he clicked says
        /// Saved, not Blocked, because blocking the listing did not unmake the pairing.
        /// </summary>
        [Test]
        public void AddBlockRowsForPendingBlocks_GivesEachBlockedListingOneLineOfItsOwn()
        {
            var accepted = Row("Boneworks", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            var suggested = Row("Boneworks", GameB);
            suggested.IsSuggestion = true;
            var matches = new List<VrModReviewMatchEntry> { accepted, suggested };

            // What the Block command leaves behind on the rows it acted on.
            accepted.BlockState = suggested.BlockState = VrModBlockRowState.Blocked;
            accepted.ListingIsBlocked = suggested.ListingIsBlocked = true;

            Assert.That(
                VrModReviewDialog.AddBlockRowsForPendingBlocks(matches, new[] { accepted, suggested }),
                Is.EqualTo(1), "two pairings, one listing, one line");

            var line = matches.Single(r => r.IsBlockRow);
            Assert.Multiple(() =>
            {
                Assert.That(line.SourceGameName, Is.EqualTo("Boneworks"));
                Assert.That(line.PlayniteGame, Is.Null, "a listing line names no game");
                Assert.That(line.PersistedBlocked, Is.False, "nothing saved yet");
                Assert.That(line.DisplayStatusText, Is.EqualTo("Blocked (new)"));
                Assert.That(line.SavedAtDisplay, Is.EqualTo("—"), "a block placed this session has no date");
                Assert.That(line.BlockKey,
                    Is.EqualTo(VrModReviewDialog.ListingKeyOf(accepted)),
                    "so Unblock lifts the identity the pairing belongs to, not the name on screen");
                Assert.That(line.Categories, Is.Not.SameAs(accepted.Categories),
                    "siblings show the same tags; they must not share one mutable list");
            });

            // The pairings keep their own states - which is the whole reason for two lines. Blocking a
            // listing does not restate the pairing's own state: a Suggested row the user blocked from stays
            // Suggested (and must look it too - inert shading on a row whose state is not inert is the
            // contradiction the single-row design left behind), while the listing's line beside it is the
            // thing that reads Blocked.
            Assert.Multiple(() =>
            {
                Assert.That(accepted.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted));
                Assert.That(accepted.DisplayStatusText, Is.EqualTo("Saved"));
                Assert.That(suggested.RowStatus, Is.EqualTo(VrModReviewRowStatus.Pending));
                Assert.That(suggested.DisplayStatusText, Is.EqualTo("Suggested"),
                    "the block says nothing about this pairing's own decision");
                Assert.That(suggested.IsUnsaved, Is.False,
                    "the unsaved block is the listing's business, not this row's");
            });

            Assert.That(
                VrModReviewDialog.AddBlockRowsForPendingBlocks(matches, new[] { accepted, suggested }),
                Is.Zero, "the listing already has its line");
        }

        /// <summary>
        /// The caption counts the lines the grid shows. A Block adds the listing's own line to the row list
        /// after the dialog is open, and the caption was computed once at construction: measured live on
        /// 2026-12-04, five lines sat under a title that said four. The caption is therefore a function of
        /// the live list, re-taken whenever the block states change.
        /// </summary>
        [Test]
        public void ReviewWindowTitle_CountsTheLineABlockAddsAfterTheDialogOpened()
        {
            var pairing = Row("Boneworks", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            var matches = new List<VrModReviewMatchEntry> { pairing };
            Assert.That(
                VrModReviewDialog.ReviewWindowTitle(matches),
                Is.EqualTo("VRMod: Review Matches (1)"));

            pairing.BlockState = VrModBlockRowState.Blocked;
            pairing.ListingIsBlocked = true;
            VrModReviewDialog.AddBlockRowsForPendingBlocks(matches, new[] { pairing });

            Assert.That(
                VrModReviewDialog.ReviewWindowTitle(matches),
                Is.EqualTo("VRMod: Review Matches (2)"),
                "the title says what the grid shows, including the line this Block just added");
        }

        /// <summary>
        /// Lifting is addressed to a listing, so every line of it lifts together: the saved line stays and
        /// reads Unblocked with a ? where its game will be, the pairing goes back to being only a pairing,
        /// and nothing about either depends on which line the user happened to select.
        /// </summary>
        [Test]
        public void LiftBlocksForKeys_LiftsEveryLineOfOneListingTogether()
        {
            var pairing = Row("Boneworks", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            pairing.ListingIsBlocked = true;
            pairing.BlockState = VrModBlockRowState.Blocked;   // blocked by hand from this very row
            var savedLine = BlockRow("Boneworks");
            var otherListingLine = BlockRow("Zarkon Protocol", persisted: false);
            var matches = new List<VrModReviewMatchEntry> { pairing, savedLine, otherListingLine };

            var (unblocked, removed) = VrModReviewDialog.LiftBlocksForKeys(
                matches,
                new[] { VrModReviewDialog.ListingKeyOf(pairing) });

            Assert.Multiple(() =>
            {
                Assert.That(unblocked, Is.EqualTo(1));
                Assert.That(removed, Is.Zero, "the other listing's unsaved line is not this one's business");
                Assert.That(savedLine.BlockState, Is.EqualTo(VrModBlockRowState.Unblocked));
                Assert.That(savedLine.GameDisplayName, Is.EqualTo("?"),
                    "what it will map to again is a question for the next scan");
                Assert.That(pairing.BlockState, Is.EqualTo(VrModBlockRowState.None));
                Assert.That(pairing.ListingIsBlocked, Is.False);
                Assert.That(pairing.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted));
                Assert.That(matches, Has.Exactly(1).Matches<VrModReviewMatchEntry>(
                    r => r.SourceGameName == "Zarkon Protocol"), "untouched");
            });
        }

        /// <summary>
        /// A listing line born minutes ago from a block that was never saved leaves nothing behind: nothing
        /// was written, so there is nothing to show as lifted. Its pairing goes back to plain.
        /// </summary>
        [Test]
        public void LiftBlocksForKeys_RemovesALineBornThisSession()
        {
            var pairing = Row("Boneworks", GameA, MatchDecision.Accepted, MatchDecision.Accepted);
            pairing.ListingIsBlocked = true;
            pairing.BlockState = VrModBlockRowState.Blocked;
            var freshLine = BlockRow("Boneworks", persisted: false);
            var matches = new List<VrModReviewMatchEntry> { pairing, freshLine };

            var (unblocked, removed) = VrModReviewDialog.LiftBlocksForKeys(
                matches,
                new[] { VrModReviewDialog.ListingKeyOf(pairing) });

            Assert.Multiple(() =>
            {
                Assert.That(unblocked, Is.Zero, "nothing was saved, so nothing reads Unblocked");
                Assert.That(removed, Is.EqualTo(1));
                Assert.That(matches, Has.None.Matches<VrModReviewMatchEntry>(r => r.IsBlockRow));
                Assert.That(pairing.ListingIsBlocked, Is.False);
                Assert.That(pairing.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted));
            });
        }

        // --- sorting --------------------------------------------------------------------

        /// <summary>
        /// Only the status order has anything to say about blocked lines. Sort by source entry, by game, by
        /// date - a blocked listing sorts where its own text puts it, mixed in with everything else. This is
        /// a negative rule, so it is pinned on the sort composition itself rather than on a screenful of
        /// rows: the moment a block rank joins the tiebreakers, blocked lines start collecting at the bottom
        /// of every column and the grid stops being sortable.
        /// </summary>
        [Test]
        public void SortingByAnythingButStatusCarriesNoBlockBias()
        {
            var bySourceEntry = VrModReviewDialog.BuildSortDescriptions(
                nameof(VrModReviewMatchEntry.SourceGameName), ListSortDirection.Ascending);
            var byStatus = VrModReviewDialog.BuildSortDescriptions(
                nameof(VrModReviewMatchEntry.StatusSortRank), ListSortDirection.Ascending);

            Assert.Multiple(() =>
            {
                Assert.That(
                    bySourceEntry.Select(d => d.PropertyName),
                    Has.None.EqualTo(nameof(VrModReviewMatchEntry.StatusSortRank)),
                    "a Source-entry sort mixes blocked lines in, as any sort should");
                Assert.That(
                    bySourceEntry.Select(d => d.PropertyName),
                    Has.None.EqualTo(nameof(VrModReviewMatchEntry.BlockState)));
                Assert.That(byStatus[0].PropertyName,
                    Is.EqualTo(nameof(VrModReviewMatchEntry.StatusSortRank)),
                    "the default order is the one that groups by state, and ranks Blocked last");
                Assert.That(bySourceEntry, Has.Count.EqualTo(byStatus.Count),
                    "the same tiebreakers either way - the difference is the primary, not extra rules");
            });
        }
    }
}
