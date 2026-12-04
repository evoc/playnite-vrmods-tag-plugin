using System;
using System.Collections.Generic;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Unit tests for <see cref="VrModReviewMatchEntry.TagPreview"/> — the review dialog's
    /// "Tags" column, which previews the exact tags that would be applied on accept.
    /// </summary>
    [TestFixture]
    public class VrModReviewMatchEntryTests
    {
        [Test]
        public void TagPreview_CategoryOnly_ShowsCategoryTag()
        {
            var entry = new VrModReviewMatchEntry { Category = "UEVR" };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod UEVR"));
        }

        [Test]
        public void TagPreview_With6DOF_Adds6DOFTag()
        {
            var entry = new VrModReviewMatchEntry { Category = "UEVR", Is6DOF = true };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod UEVR  |  VRMod 6DOF"));
        }

        [Test]
        public void TagPreview_WithQuality_AddsQualityTag()
        {
            var entry = new VrModReviewMatchEntry { Category = "Flat2VR Port", Quality = "Playable" };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod Flat2VR Port  |  VRMod Playable"));
        }

        [Test]
        public void TagPreview_With6DOFAndQuality_AddsBothFacets()
        {
            var entry = new VrModReviewMatchEntry { Category = "UEVR", Is6DOF = true, Quality = "Playable" };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod UEVR  |  VRMod 6DOF  |  VRMod Playable"));
        }

        [Test]
        public void TagPreview_No6DOFAndNoQuality_OnlyCategory()
        {
            var entry = new VrModReviewMatchEntry { Category = "Full Motion Controls", Is6DOF = false, Quality = null };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod Full Motion"));
        }

        [Test]
        public void TagPreview_EmptyQuality_NotAdded()
        {
            var entry = new VrModReviewMatchEntry { Category = "UEVR", Quality = string.Empty };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod  |  VRMod UEVR"));
        }

        [Test]
        public void TagPreview_CatalogCategory_ShowsOnlyUmbrella()
        {
            // A catalog category (PCVR Central / PCVR Mods Hub / Mr Survivor) contributes no
            // category tag of its own - the umbrella alone carries the value, and the source
            // name + link carry the provenance. AppliedTagNames (the changed-tag baseline)
            // is empty for a catalog, so a catalog row never shows a spurious "changed".
            var entry = new VrModReviewMatchEntry { Category = VrModCategories.PcvrCentral };

            Assert.That(entry.TagPreview, Is.EqualTo("VRMod"));
            Assert.That(entry.AppliedTagNames, Is.Empty);
        }

        // --- Inline feature-change indicator (TagPreviewWithMarker / TagDeltaTooltip) ------
        //
        // #146: surface a source feature change (e.g. 6DOF added since the last accept)
        // directly on the Tags cell - an "up arrow" marker + italic (the DataTrigger)
        // driven by TagsChanged, with the delta as the cell tooltip. These reuse the
        // set-once TagsChanged / TagDeltaText / TagPreview members from the scan.

        [Test]
        public void TagPreviewWithMarker_Unchanged_EqualsTagPreview()
        {
            // No change (TagsChanged defaults to false): the marker is not appended, so the
            // Tags cell shows exactly the preview (unchanged rows look as before).
            var entry = new VrModReviewMatchEntry { Category = "UEVR", Is6DOF = true };

            Assert.That(entry.TagPreviewWithMarker, Is.EqualTo(entry.TagPreview));
            Assert.That(entry.TagPreviewWithMarker, Does.Not.Contain("\u2191"));
        }

        [Test]
        public void TagPreviewWithMarker_Changed_AppendsMarker()
        {
            // A changed row: the marker "  ↑" is appended after the preview, so the Tags
            // cell itself flags the change (visible even if the "Changed" column is hidden).
            var entry = new VrModReviewMatchEntry { Category = "UEVR", Is6DOF = true };
            entry.TagsChanged = true;

            Assert.That(entry.TagPreviewWithMarker, Is.EqualTo(entry.TagPreview + "  \u2191"));
        }

        [Test]
        public void TagPreviewWithMarker_ChangedMarkerIsAtTheEnd()
        {
            // The marker is a trailing marker on the tag list, not interleaved with the tags,
            // so the tag names themselves remain intact for reading / searching.
            var entry = new VrModReviewMatchEntry { Category = "Flat2VR Port", Quality = "Playable" };
            entry.TagsChanged = true;

            Assert.That(entry.TagPreviewWithMarker, Does.StartWith(entry.TagPreview));
            Assert.That(entry.TagPreviewWithMarker.EndsWith("\u2191"), Is.True);
        }

        [Test]
        public void TagDeltaTooltip_Unchanged_IsNull()
        {
            // No change: no tooltip (null so WPF does not show an empty tooltip bubble).
            var entry = new VrModReviewMatchEntry { Category = "UEVR" };

            Assert.That(entry.TagDeltaTooltip, Is.Null);
        }

        [Test]
        public void TagDeltaTooltip_Changed_IncludesDeltaWithPrefix()
        {
            // A changed row: the tooltip is a self-explanatory prefix + the same delta the
            // "Changed" column shows (TagDeltaText).
            var entry = new VrModReviewMatchEntry { Category = "UEVR" };
            entry.TagsChanged = true;
            entry.TagDeltaText = "+ VRMod 6DOF";

            Assert.That(entry.TagDeltaTooltip, Is.EqualTo("Changed since you saved this: + VRMod 6DOF"));
        }

        [Test]
        public void TagDeltaTooltip_Changed_MultipleTags_IncludesBothSections()
        {
            // A row that both gained and lost a tag: the tooltip carries the full two-section
            // delta (added + removed), matching the "Changed" column text.
            var entry = new VrModReviewMatchEntry { Category = "UEVR" };
            entry.TagsChanged = true;
            entry.TagDeltaText = "+ VRMod 6DOF  - VRMod First Person";

            Assert.That(entry.TagDeltaTooltip, Is.EqualTo("Changed since you saved this: + VRMod 6DOF  - VRMod First Person"));
        }

        [Test]
        public void StatusSortRank_Pending_IsZero()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            Assert.That(entry.StatusSortRank, Is.EqualTo(0));
        }

        [Test]
        public void StatusSortRank_Rejected_IsOne()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Rejected };

            Assert.That(entry.StatusSortRank, Is.EqualTo(1));
        }

        [Test]
        public void StatusSortRank_Accepted_IsTwo()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Accepted };

            Assert.That(entry.StatusSortRank, Is.EqualTo(2));
        }

        [Test]
        public void StatusSortRank_ReviewOrderIsPendingThenRejectedThenAccepted()
        {
            // The review sort must put pending first and accepted last, which differs from
            // the enum declaration order (Pending, Accepted, Rejected). The rank is what the
            // default review-dialog sort orders by ascending.
            var pending = new VrModReviewMatchEntry { Status = MatchDecision.Pending };
            var rejected = new VrModReviewMatchEntry { Status = MatchDecision.Rejected };
            var accepted = new VrModReviewMatchEntry { Status = MatchDecision.Accepted };

            Assert.That(pending.StatusSortRank, Is.LessThan(rejected.StatusSortRank));
            Assert.That(rejected.StatusSortRank, Is.LessThan(accepted.StatusSortRank));
        }

        [Test]
        public void Status_Set_RaisesPropertyChanged()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };
            var raised = new List<string?>();
            entry.PropertyChanged += (s, e) => raised.Add(e.PropertyName);

            entry.Status = MatchDecision.Accepted;

            // Setting Status also raises for the derived display members, so the status column
            // text, the italic marker, and the "Saved at" column all refresh in one change - and
            // for the grid's own status and sort rank, which a decision change moves too: an Accepted
            // row leaves a "Pending" filter and drops in the default sort order.
            Assert.That(raised, Is.EqualTo(new[]
            {
                nameof(VrModReviewMatchEntry.Status),
                nameof(VrModReviewMatchEntry.DisplayStatusText),
                nameof(VrModReviewMatchEntry.IsUnsaved),
                nameof(VrModReviewMatchEntry.SavedAtDisplay),
                nameof(VrModReviewMatchEntry.RowStatus),
                nameof(VrModReviewMatchEntry.StatusSortRank),
            }));
        }

        [Test]
        public void Status_SetSameValue_DoesNotRaise()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };
            var raised = 0;
            entry.PropertyChanged += (s, e) => raised++;

            entry.Status = MatchDecision.Pending;

            Assert.That(raised, Is.Zero);
        }

        [Test]
        public void DecidedAtUtc_DefaultsToMinValue()
        {
            var entry = new VrModReviewMatchEntry();

            // No recorded decision time: treated as the oldest by the time filter
            // (only visible under "Always").
            Assert.That(entry.DecidedAtUtc, Is.EqualTo(DateTime.MinValue));
        }

        [Test]
        public void DisplayStatusText_Pending_ReturnsPending()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            Assert.That(entry.DisplayStatusText, Is.EqualTo("Pending"));
        }

        [Test]
        public void DisplayStatusText_AcceptedNotSaved_ReturnsNew()
        {
            // Accepted this session, not yet persisted to JSON: shown as "New".
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Accepted };

            Assert.That(entry.DisplayStatusText, Is.EqualTo("New"));
        }

        [Test]
        public void DisplayStatusText_AcceptedSaved_ReturnsSaved()
        {
            // Accepted and already persisted to JSON: shown as "Saved".
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted
            };

            Assert.That(entry.DisplayStatusText, Is.EqualTo("Saved"));
        }

        [Test]
        public void DisplayStatusText_RejectedNotSaved_ReturnsRejectedNew()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Rejected };

            Assert.That(entry.DisplayStatusText, Is.EqualTo("Rejected (new)"));
        }

        [Test]
        public void DisplayStatusText_RejectedSaved_ReturnsRejected()
        {
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Rejected,
                PersistedDecision = MatchDecision.Rejected
            };

            Assert.That(entry.DisplayStatusText, Is.EqualTo("Rejected"));
        }

        [Test]
        public void IsUnsaved_Pending_False()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            Assert.That(entry.IsUnsaved, Is.False);
        }

        [Test]
        public void IsUnsaved_AcceptedNotPersisted_True()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Accepted };

            Assert.That(entry.IsUnsaved, Is.True);
        }

        [Test]
        public void IsUnsaved_AcceptedPersisted_False()
        {
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted
            };

            Assert.That(entry.IsUnsaved, Is.False);
        }

        [Test]
        public void SavedAtDisplay_Pending_ReturnsDash()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            Assert.That(entry.SavedAtDisplay, Is.EqualTo("—"));
        }

        [Test]
        public void SavedAtDisplay_Unsaved_ReturnsDash()
        {
            // A decision made this session (not the saved one): no "Saved at" time, even
            // though a saved time exists from a different prior decision.
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Rejected,
                SavedAtUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };

            Assert.That(entry.SavedAtDisplay, Is.EqualTo("—"));
        }

        [Test]
        public void SavedAtDisplay_Saved_FormatsTimestamp()
        {
            var savedAt = new DateTime(2024, 3, 5, 9, 7, 0, DateTimeKind.Utc);
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted,
                SavedAtUtc = savedAt
            };

            // Displayed in local time (the stored instant is UTC).
            Assert.That(entry.SavedAtDisplay, Is.EqualTo(
                savedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        }

        [Test]
        public void SavedAtDisplay_SavedButNoUtc_ReturnsDash()
        {
            // A saved decision with no recorded save time (defensive): falls back to the dash.
            var entry = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted
            };

            Assert.That(entry.SavedAtDisplay, Is.EqualTo("—"));
        }

        [Test]
        public void CycleStatus_PendingGoesToAccepted()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            VrModReviewDialog.CycleStatus(entry);

            Assert.That(entry.Status, Is.EqualTo(MatchDecision.Accepted));
        }

        [Test]
        public void CycleStatus_AcceptedGoesToRejected()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Accepted };

            VrModReviewDialog.CycleStatus(entry);

            Assert.That(entry.Status, Is.EqualTo(MatchDecision.Rejected));
        }

        [Test]
        public void CycleStatus_RejectedGoesToPending()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Rejected };

            VrModReviewDialog.CycleStatus(entry);

            Assert.That(entry.Status, Is.EqualTo(MatchDecision.Pending));
        }

        [Test]
        public void CycleStatus_FullCycleReturnsToStart()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            VrModReviewDialog.CycleStatus(entry);
            VrModReviewDialog.CycleStatus(entry);
            VrModReviewDialog.CycleStatus(entry);

            Assert.That(entry.Status, Is.EqualTo(MatchDecision.Pending));
        }

        [Test]
        public void CycleStatus_NullIsNoOp()
        {
            VrModReviewDialog.CycleStatus(null);

            Assert.Pass();
        }

        // --- The block axis: what a blocked listing shows ------------------------

        /// <summary>An ordinary row is a mapping row until the block axis says otherwise.</summary>
        [Test]
        public void BlockAxis_DefaultIsNoneAndNotABlockRow()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };

            Assert.That(entry.IsBlockRow, Is.False);
            Assert.That(entry.RowStatus, Is.EqualTo(VrModReviewRowStatus.Pending));
        }

        [Test]
        public void RowStatus_MapsTheDecisionForMappingRows()
        {
            Assert.That(
                new VrModReviewMatchEntry { Status = MatchDecision.Pending }.RowStatus,
                Is.EqualTo(VrModReviewRowStatus.Pending));
            Assert.That(
                new VrModReviewMatchEntry { Status = MatchDecision.Accepted }.RowStatus,
                Is.EqualTo(VrModReviewRowStatus.Accepted));
            Assert.That(
                new VrModReviewMatchEntry { Status = MatchDecision.Rejected }.RowStatus,
                Is.EqualTo(VrModReviewRowStatus.Rejected));
        }

        /// <summary>
        /// The block axis wins over the decision, and it wins because a block row's decision is a
        /// leftover Pending that means nothing: showing "Pending" for a listing the user finished with
        /// would put it back in the queue he is trying to clear.
        /// </summary>
        [Test]
        public void RowStatus_BlockStateWinsOverTheDecision()
        {
            var blocked = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked };
            var unblocked = new VrModReviewMatchEntry
            {
                IsBlockRow = true,
                Status = MatchDecision.Accepted,   // a stale decision the row status must ignore
                BlockState = VrModBlockRowState.Unblocked,
            };

            Assert.That(blocked.IsBlockRow, Is.True);
            Assert.That(blocked.RowStatus, Is.EqualTo(VrModReviewRowStatus.Blocked));
            Assert.That(unblocked.RowStatus, Is.EqualTo(VrModReviewRowStatus.Unblocked));
        }

        /// <summary>
        /// The block states sort under everything the user still has to look at, and apart from each
        /// other, because an Unblocked row is waiting for a scan while a Blocked row is waiting for
        /// nothing. The pending/rejected/accepted order itself is pinned by
        /// <see cref="StatusSortRank_ReviewOrderIsPendingThenRejectedThenAccepted"/>.
        /// </summary>
        [Test]
        public void StatusSortRank_BlockStatesSortUnderTheDecisions()
        {
            var accepted = new VrModReviewMatchEntry { Status = MatchDecision.Accepted }.StatusSortRank;
            var blocked = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked }.StatusSortRank;
            var unblocked = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Unblocked }.StatusSortRank;

            Assert.That(blocked, Is.GreaterThan(accepted), "blocked sorts under everything to review");
            Assert.That(unblocked, Is.GreaterThan(blocked));
        }

        /// <summary>
        /// "Blocked (new)" vs "Blocked" is the same new/saved pair the accepted and rejected rows use,
        /// because it answers the same question: is this still mine to cancel?
        /// </summary>
        [Test]
        public void DisplayStatusText_NamesNewAndSavedBlocksApart()
        {
            var fresh = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked };
            var saved = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked, PersistedBlocked = true };
            var lifted = new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Unblocked, PersistedBlocked = true };

            Assert.That(fresh.DisplayStatusText, Is.EqualTo("Blocked (new)"));
            Assert.That(saved.DisplayStatusText, Is.EqualTo("Blocked"));
            Assert.That(lifted.DisplayStatusText, Is.EqualTo("Unblocked"));
        }

        /// <summary>
        /// The unsaved (italic) marker on the block axis: unsaved when the block list and the row
        /// disagree. A block placed and lifted in the same session is not unsaved work - it is nothing,
        /// and the dialog drops the row rather than showing one that would save as no change.
        /// </summary>
        [Test]
        public void IsUnsaved_TracksTheBlockAxis()
        {
            Assert.Multiple(() =>
            {
                Assert.That(
                    new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked }.IsUnsaved,
                    Is.True, "blocked this session");
                Assert.That(
                    new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Blocked, PersistedBlocked = true }.IsUnsaved,
                    Is.False, "blocked, and the JSON knows it");
                Assert.That(
                    new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Unblocked, PersistedBlocked = true }.IsUnsaved,
                    Is.True, "lifting a saved block is a change");
                Assert.That(
                    new VrModReviewMatchEntry { IsBlockRow = true, BlockState = VrModBlockRowState.Unblocked, PersistedBlocked = false }.IsUnsaved,
                    Is.False, "placed and lifted in one session: nothing to save");
            });
        }

        /// <summary>
        /// A blocked row's "Saved at" is the day the user blocked the listing - the block list keeps its own
        /// timestamp for exactly that. A block placed this session has no date yet, and a lifted block has no
        /// date left to show.
        /// </summary>
        [Test]
        public void SavedAtDisplay_ShowsTheBlockDateOnlyWhileItIsTheSavedOne()
        {
            var when = new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);

            Assert.That(
                new VrModReviewMatchEntry
                {
                    IsBlockRow = true,
                    BlockState = VrModBlockRowState.Blocked,
                    PersistedBlocked = true,
                    BlockedAtUtc = when,
                }.SavedAtDisplay,
                Does.Match(@"^2026-11-30 \d{2}:\d{2}$"),
                "same format and localisation as a decided row");
            Assert.That(
                new VrModReviewMatchEntry
                {
                    IsBlockRow = true,
                    BlockState = VrModBlockRowState.Blocked,
                    BlockedAtUtc = when,
                }.SavedAtDisplay,
                Is.EqualTo("—"));
            Assert.That(
                new VrModReviewMatchEntry
                {
                    IsBlockRow = true,
                    BlockState = VrModBlockRowState.Unblocked,
                    PersistedBlocked = true,
                    BlockedAtUtc = when,
                }.SavedAtDisplay,
                Is.EqualTo("—"));
        }

        /// <summary>
        /// Each line shows the date of the state it reports, and not the other one. A live run exposed the
        /// alternative: one row carrying both a blocked listing and its accepted pairing printed the day the
        /// pairing was accepted beside a status reading "Blocked" - an instant the user had never acted on,
        /// two weeks stale next to a block made seconds ago. Splitting the two facts across two lines is what
        /// lets each keep its own date.
        /// </summary>
        [Test]
        public void SavedAtDisplay_EachLineShowsTheDateOfTheStateItReports()
        {
            var decidedAt = new DateTime(2026, 1, 8, 20, 30, 0, DateTimeKind.Utc);
            var blockedAt = new DateTime(2026, 12, 2, 13, 16, 21, DateTimeKind.Utc);

            var listingLine = new VrModReviewMatchEntry
            {
                IsBlockRow = true,
                BlockState = VrModBlockRowState.Blocked,
                PersistedBlocked = true,
                BlockedAtUtc = blockedAt,
                SavedAtUtc = blockedAt,
            };
            var pairingLine = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted,
                SavedAtUtc = decidedAt,
                ListingIsBlocked = true,
            };

            Assert.Multiple(() =>
            {
                Assert.That(
                    listingLine.SavedAtDisplay,
                    Is.EqualTo(blockedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                    "the listing's line is where the block date lives");
                Assert.That(
                    pairingLine.SavedAtDisplay,
                    Is.EqualTo(decidedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                    "the pairing keeps the day he decided");
                Assert.That(pairingLine.BlockedAtUtc, Is.Null, "the pairing never carries the block's date");
            });
        }

        /// <summary>
        /// A block placed in this session has no date to show - the dash and "Blocked (new)" say the same
        /// thing - and it does not reach across to blank out the pairing beside it, whose saved decision is
        /// still as old as it was.
        /// </summary>
        [Test]
        public void SavedAtDisplay_ABlockPlacedThisSession_HasNoDateAndGivesNoneAway()
        {
            var decidedAt = new DateTime(2026, 1, 8, 20, 30, 0, DateTimeKind.Utc);

            var freshBlock = new VrModReviewMatchEntry
            {
                IsBlockRow = true,
                BlockState = VrModBlockRowState.Blocked,
                PersistedBlocked = false,
            };
            var pairing = new VrModReviewMatchEntry
            {
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted,
                SavedAtUtc = decidedAt,
                BlockState = VrModBlockRowState.Blocked,   // the carrier of the write the user just made
                ListingIsBlocked = true,
            };

            Assert.That(freshBlock.SavedAtDisplay, Is.EqualTo("—"));
            Assert.That(
                pairing.SavedAtDisplay,
                Is.EqualTo(decidedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                "blocking the listing does not unsave the pairing");
        }

        /// <summary>
        /// "Saved at" sorts on a date, not on its own formatted text. The text sorted near-right by luck
        /// (ISO-shaped) and wrongly everywhere else: the dash compared as a string, and block dates landed in
        /// a string comparison against decision dates. Rows with nothing saved answer null, so they group at
        /// one end instead of scattering through the column.
        /// </summary>
        [Test]
        public void SavedAtSortKey_IsTheDateTheCellShows_NotItsText()
        {
            var decidedAt = new DateTime(2026, 1, 8, 20, 30, 0, DateTimeKind.Utc);
            var blockedAt = new DateTime(2026, 12, 2, 13, 16, 21, DateTimeKind.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(
                    new VrModReviewMatchEntry
                    {
                        IsBlockRow = true,
                        BlockState = VrModBlockRowState.Blocked,
                        PersistedBlocked = true,
                        BlockedAtUtc = blockedAt,
                        SavedAtUtc = blockedAt,
                    }.SavedAtSortKey,
                    Is.EqualTo(blockedAt));
                Assert.That(
                    new VrModReviewMatchEntry
                    {
                        Status = MatchDecision.Accepted,
                        PersistedDecision = MatchDecision.Accepted,
                        SavedAtUtc = decidedAt,
                    }.SavedAtSortKey,
                    Is.EqualTo(decidedAt));
                Assert.That(
                    new VrModReviewMatchEntry { Status = MatchDecision.Pending }.SavedAtSortKey,
                    Is.Null, "a pending row shows a dash, so it has no date to sort by");
                Assert.That(
                    new VrModReviewMatchEntry { Status = MatchDecision.Accepted }.SavedAtSortKey,
                    Is.Null, "a decision made this session is not saved yet");
                Assert.That(
                    new VrModReviewMatchEntry
                    {
                        IsBlockRow = true,
                        BlockState = VrModBlockRowState.Blocked,
                        PersistedBlocked = false,
                    }.SavedAtSortKey,
                    Is.Null, "a block placed this session has no date yet");
            });
        }

        /// <summary>
        /// The grid's Status cell, its filter and its sort order are bound to derived members, so moving
        /// the block axis has to announce them: a row that becomes Blocked must leave the "Pending"
        /// filter and move under the rows to review without the dialog being reopened. The decision
        /// axis raises the same set for the same reason
        /// (<see cref="Status_Set_RaisesPropertyChanged"/>).
        /// </summary>
        [Test]
        public void BlockStateChange_RaisesEveryDerivedMember()
        {
            var entry = new VrModReviewMatchEntry { Status = MatchDecision.Pending };
            var raised = new List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.BlockState = VrModBlockRowState.Blocked;

            Assert.That(
                raised,
                Is.SupersetOf(new[]
                {
                    "BlockState", "IsBlockRow", "RowStatus", "DisplayStatusText", "IsUnsaved",
                    "SavedAtDisplay", "SavedAtSortKey", "StatusSortRank",
                }));
        }

        /// <summary>
        /// The two axes stay orthogonal, and a pairing never becomes a block. A mapping row whose listing is
        /// blocked keeps its game, its decision, its date and its sort position - the only thing it gains is
        /// the note that the Blocked filter should show it beside its listing's line. Even a row the user
        /// blocked from by hand (so it carries the pending write) still speaks its decision: the block is
        /// shown by the listing's own line, where Unblock aims at it.
        ///
        /// The earlier definition of IsBlockRow ("the block axis is set") would have made this a block row,
        /// hiding the pairing and taking it out of the user's hands; collapsing the two lines did the same
        /// thing from the other side.
        /// </summary>
        [Test]
        public void BlockAxis_OnAMappingRow_NeverTurnsItIntoABlock()
        {
            var blockedListing = new VrModReviewMatchEntry
            {
                PlayniteGame = new Playnite.SDK.Models.Game("Boneworks")
                {
                    Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")
                },
                DecisionKey = "src||Boneworks||aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                Status = MatchDecision.Accepted,
                PersistedDecision = MatchDecision.Accepted,
                ListingIsBlocked = true,
            };

            Assert.Multiple(() =>
            {
                Assert.That(blockedListing.IsBlockRow, Is.False, "it names a game, so it is a mapping row");
                Assert.That(blockedListing.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted),
                    "it says what it decided");
                Assert.That(blockedListing.DisplayStatusText, Is.EqualTo("Saved"));
                Assert.That(blockedListing.ListingIsBlocked, Is.True, "the Blocked filter still finds it");
                Assert.That(
                    blockedListing.StatusSortRank,
                    Is.EqualTo(new VrModReviewMatchEntry { Status = MatchDecision.Accepted }.StatusSortRank),
                    "and it sorts with its own state, not in a block pile");
                Assert.That(blockedListing.IsUnsaved, Is.False, "a saved decision is not pending work");
            });

            // The same row, now carrying a block the user placed from it: still a pairing as far as the
            // grid is concerned.
            blockedListing.BlockState = VrModBlockRowState.Blocked;
            Assert.Multiple(() =>
            {
                Assert.That(blockedListing.RowStatus, Is.EqualTo(VrModReviewRowStatus.Accepted));
                Assert.That(blockedListing.DisplayStatusText, Is.EqualTo("Saved"));
                Assert.That(blockedListing.IsUnsaved, Is.False,
                    "the block is unsaved, but it is not THIS row's unsaved change");
            });
        }
    }
}
