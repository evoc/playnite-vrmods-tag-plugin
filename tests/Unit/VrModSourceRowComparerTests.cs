using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// The settings table's order rule, pinned at the level the rule lives: one
    /// clicked column primary, the listing count always second, the source id last so
    /// an equal pair never shuffles.
    ///
    /// These go through a real <see cref="ListCollectionView"/> rather than calling the
    /// comparer directly, because the thing that broke historically is not arithmetic
    /// but the view ignoring an ordering the code believed it had.
    /// </summary>
    [TestFixture]
    public class VrModSourceRowComparerTests
    {
        [Test]
        public void Default_SitsTheEnabledSourcesAboveTheDisabledOnes()
        {
            // The one job the default order has: opt-in sources are not a family with a
            // shared reason to be near each other, they just share being off - so they
            // belong together at the bottom rather than dotted between the active rows.
            var rows = Ordered(
                Row("big-off", "Big Off", enabled: false, listed: 5000),
                Row("mid-on", "Mid On", enabled: true, listed: 100),
                Row("small-off", "Small Off", enabled: false, listed: 2),
                Row("top-on", "Top On", enabled: true, listed: 10));

            Assert.That(rows, Is.EqualTo(new[] { "mid-on", "top-on", "big-off", "small-off" }),
                "active first, and catalogue size inside each group - not size across the whole table");
        }

        [Test]
        public void TieOnTheClickedColumn_IsBrokenByCatalogueSize_EvenWhenTheColumnRunsAscending()
        {
            // The whole point of the second key: a primary that runs ascending must not
            // drag the tie-break ascending with it, or "biggest first" silently becomes
            // "smallest first" on half the columns.
            var rows = Ordered(
                new VrModSourceRowComparer(VrModSourceRowComparer.MatchedMember, ListSortDirection.Ascending),
                Row("thin", "Thin", enabled: true, listed: 10),
                Row("fat", "Fat", enabled: true, listed: 400));

            Assert.That(rows, Is.EqualTo(new[] { "fat", "thin" }),
                "both matched 0, so the tie-break decides - and it descends whatever the primary does");
        }

        [Test]
        public void TieBreak_IsTheSameWhicheverWayTheClickedColumnRuns()
        {
            var ascending = Ordered(
                new VrModSourceRowComparer(VrModSourceRowComparer.BlockedMember, ListSortDirection.Ascending),
                Row("a", "A", enabled: true, listed: 7),
                Row("b", "B", enabled: true, listed: 900));
            var descending = Ordered(
                new VrModSourceRowComparer(VrModSourceRowComparer.BlockedMember, ListSortDirection.Descending),
                Row("a", "A", enabled: true, listed: 7),
                Row("b", "B", enabled: true, listed: 900));

            Assert.That(ascending, Is.EqualTo(descending), "neither blocked anything, so size alone decides");
            Assert.That(ascending, Is.EqualTo(new[] { "b", "a" }));
        }

        [Test]
        public void WhenTheClickedColumn_IsTheCount_ItRunsTheWayTheUserAsked_AndNotBothWays()
        {
            // If the tie-break were applied blindly it would cancel the user's direction
            // on this one column: ascending would order by size ascending and then
            // descending, i.e. do nothing.
            var rows = Ordered(
                new VrModSourceRowComparer(VrModSourceRowComparer.ListsMember, ListSortDirection.Ascending),
                Row("big", "Big", enabled: true, listed: 900),
                Row("small", "Small", enabled: true, listed: 5),
                Row("mid", "Mid", enabled: true, listed: 60));

            Assert.That(rows, Is.EqualTo(new[] { "small", "mid", "big" }));
        }

        [Test]
        public void RowsThatCompareEqual_OnEverythingVisible_KeepOneOrder()
        {
            // A scan rebuilds the rows and re-sorts them. Two rows the user cannot tell
            // apart must not trade places between refreshes - that reads as the table
            // glitching, and there is no click that would put them back.
            var first = Ordered(
                Row("zulu", "Same", enabled: true, listed: 42),
                Row("alpha", "Same", enabled: true, listed: 42));
            var second = Ordered(
                Row("alpha", "Same", enabled: true, listed: 42),
                Row("zulu", "Same", enabled: true, listed: 42));

            Assert.That(first, Is.EqualTo(second), "the tie-break must be total, not whatever the sort left behind");
            Assert.That(first, Is.EqualTo(new[] { "alpha", "zulu" }), "by source id, which is what makes it stable");
        }

        [Test]
        public void SameNumberOfListings_FallsToTheSourceName_Alphabetically()
        {
            // Equal catalogue sizes are the one tie a user can see and check, so it has
            // to resolve on something in the table - the name - rather than on the id,
            // which the table never shows.
            var rows = Ordered(
                Row("uevrhub", "UEVR Hub", enabled: true, listed: 120),
                Row("myuevr", "MyUEVR", enabled: true, listed: 120),
                Row("pcvrcentral", "PCVR Central", enabled: true, listed: 120));

            Assert.That(
                rows,
                Is.EqualTo(new[] { "myuevr", "pcvrcentral", "uevrhub" }),
                "A to Z by display name, not in the order the plugin registered them");
        }

        [Test]
        public void TheNameTieBreak_RunsAFirst_WhicheverWayTheClickedColumnRuns()
        {
            // Two equal-count sources must not trade places because a header was clicked
            // twice. The primary flips; the alphabetical key is not the primary, so it
            // does not - otherwise every second click visibly shuffles the tied rows.
            var scan = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
            var tied = new[]
            {
                Row("zetarobot", "Zeta Robot", enabled: true, listed: 30, scanned: scan),
                Row("alpharobot", "Alpha Robot", enabled: true, listed: 30, scanned: scan),
            };

            var ascending = SortedBy(tied, VrModSourceRowComparer.LastScanMember, ListSortDirection.Ascending);
            var descending = SortedBy(tied, VrModSourceRowComparer.LastScanMember, ListSortDirection.Descending);

            Assert.That(ascending, Is.EqualTo(new[] { "alpharobot", "zetarobot" }));
            Assert.That(
                descending,
                Is.EqualTo(new[] { "alpharobot", "zetarobot" }),
                "the alphabetical key keeps its own direction while the clicked column flips");
        }

        [Test]
        public void CatalogueSize_OutranksTheName_TheNameIsOnlyTheSecondTieBreak()
        {
            // The user asked for the name between the count and the id, not ahead of the
            // count: a source listing 90 mods still beats one listing 10.
            var rows = Ordered(
                Row("zulusource", "Zulu", enabled: true, listed: 90),
                Row("alphasource", "Alpha", enabled: true, listed: 10));

            Assert.That(rows, Is.EqualTo(new[] { "zulusource", "alphasource" }));
        }

        [Test]
        public void Names_CompareIgnoringCase_SoZuluDoesNotJumpAheadOfAlpha()
        {
            // Catalogue names here are brands in mixed case ("MyUEVR", "UnflatVR"). A
            // case-sensitive comparison puts every capitalised name before every
            // lowercase one - 'Z' sorts above 'a' - which no reader calls alphabetical.
            var rows = Ordered(
                Row("zsource", "Zulu", enabled: true, listed: 60),
                Row("asource", "alpha", enabled: true, listed: 60));

            Assert.That(rows, Is.EqualTo(new[] { "asource", "zsource" }));
        }

        [Test]
        public void NeverScanned_GoesToWhicheverEndTheDirectionPoints_NoHiddenThirdPlace()
        {
            var items = new[]
            {
                Row("never", "Never", enabled: true, listed: 0),
                Row("old", "Old", enabled: true, listed: 1, scanned: new DateTime(2026, 1, 9, 0, 0, 0, DateTimeKind.Utc)),
                Row("new", "New", enabled: true, listed: 1, scanned: new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc)),
            };

            var oldestFirst = SortedBy(items, VrModSourceRowComparer.LastScanMember, ListSortDirection.Ascending);
            var newestFirst = SortedBy(items, VrModSourceRowComparer.LastScanMember, ListSortDirection.Descending);

            Assert.That(oldestFirst, Is.EqualTo(new[] { "never", "old", "new" }));
            Assert.That(newestFirst, Is.EqualTo(new[] { "new", "old", "never" }));
        }

        [Test]
        public void FirstClick_PutsEachColumnTypeAtTheEndPeopleActuallyWant()
        {
            Assert.That(
                VrModSourceRowComparer.FirstClickDirection(VrModSourceRowComparer.NameMember),
                Is.EqualTo(ListSortDirection.Ascending), "names start at A");
            Assert.That(
                VrModSourceRowComparer.FirstClickDirection(VrModSourceRowComparer.ListsMember),
                Is.EqualTo(ListSortDirection.Descending), "counts start at the biggest");
            Assert.That(
                VrModSourceRowComparer.FirstClickDirection(VrModSourceRowComparer.ActiveMember),
                Is.EqualTo(ListSortDirection.Descending), "a tick column first shows what is on");
        }

        [Test]
        public void ClickingTheSameHeaderAgain_Flips_AndOnlyThatColumnCarriesTheArrow()
        {
            var member = VrModSourceRowComparer.MatchedMember;
            var first = VrModSourceRowComparer.NextDirection(null, member);
            var second = VrModSourceRowComparer.NextDirection(first, member);
            var third = VrModSourceRowComparer.NextDirection(second, member);

            Assert.That(first, Is.EqualTo(ListSortDirection.Descending), "unclicked columns start at their first-click direction");
            Assert.That(second, Is.EqualTo(ListSortDirection.Ascending), "a second click reverses");
            Assert.That(third, Is.EqualTo(ListSortDirection.Descending), "a third returns");
        }

        [Test]
        public void AColumnThatNamesNothingTheComparerKnows_IsRefusedRatherThanSilentlyUnsorted()
        {
            // SortMemberPath lives in XAML, where a typo compiles and would otherwise
            // leave a header that sorts every row equal - looking like a broken click.
            var ex = Assert.Throws<ArgumentException>(
                () => new VrModSourceRowComparer("ListedCountz", ListSortDirection.Ascending));
            Assert.That(ex!.Message, Does.Contain("ListedCountz"));
            Assert.That(ex.Message, Does.Contain(VrModSourceRowComparer.ListsMember), "and says what is valid");
        }

        [Test]
        public void EveryMemberTheComparerKnows_AfterTheRowModelRenamesNothing()
        {
            Assert.That(VrModSourceRowComparer.SortableMembers, Has.Count.EqualTo(7));
            Assert.That(
                VrModSourceRowComparer.SortableMembers,
                Is.EquivalentTo(new[]
                {
                    nameof(VrModSourceRowViewModel.IsEnabled),
                    nameof(VrModSourceRowViewModel.DisplayName),
                    nameof(VrModSourceRowViewModel.LinksEnabled),
                    nameof(VrModSourceRowViewModel.LastScanAt),
                    nameof(VrModSourceRowViewModel.ListedCount),
                    nameof(VrModSourceRowViewModel.MatchedCount),
                    nameof(VrModSourceRowViewModel.BlockedCount),
                }),
                "the column set a user can click; changing it is a UI decision, so it fails here on purpose");
        }

        // ---- helpers ----------------------------------------------------------------------------

        /// <summary>Applies the default order through the view WPF will actually use.</summary>
        private static string[] Ordered(params VrModSourceRowViewModel[] rows)
            => Ordered(VrModSourceRowComparer.Default, rows);

        private static string[] Ordered(VrModSourceRowComparer comparer, params VrModSourceRowViewModel[] rows)
            => SortedBy(rows, comparer);

        private static string[] SortedBy(
            VrModSourceRowViewModel[] rows,
            string member,
            ListSortDirection direction)
            => SortedBy(rows, new VrModSourceRowComparer(member, direction));

        /// <summary>
        /// Sorts through a real <see cref="ListCollectionView"/> - the same view type
        /// WPF builds over the grid's <c>ObservableCollection</c>, and the one that
        /// honours <c>CustomSort</c>.
        /// </summary>
        private static string[] SortedBy(VrModSourceRowViewModel[] rows, VrModSourceRowComparer comparer)
        {
            var items = new ObservableCollection<VrModSourceRowViewModel>(rows);
            var view = (ListCollectionView)CollectionViewSource.GetDefaultView(items);
            try
            {
                view.CustomSort = comparer;
                view.Refresh();
                return view.Cast<VrModSourceRowViewModel>().Select(r => r.SourceId).ToArray();
            }
            finally
            {
                // The default view is cached per collection type-and-instance, and these
                // tests would otherwise inherit an order from whichever ran before.
                view.CustomSort = null;
                view.SortDescriptions.Clear();
            }
        }

        /// <summary>
        /// A row the settings table would show. Unmapped source ids keep the row reading
        /// enable state from the live object, so a test can set it without touching
        /// fifteen settings; counts and scan time come from the scan statuses the grid
        /// already reads.
        /// </summary>
        private static VrModSourceRowViewModel Row(
            string id,
            string display,
            bool enabled,
            int listed,
            DateTime? scanned = null)
        {
            var settings = new VrModTagSettings();
            if (listed > 0 || scanned != null)
            {
                settings.SourceStatuses[id.ToLowerInvariant()] = new SourceStatus
                {
                    LastEntryCount = listed,
                    LastResult = true,
                    LastScanTime = scanned ?? DateTime.UtcNow,
                };
            }

            return new VrModSourceRowViewModel(new SortTestSource(id, display, enabled), settings);
        }

        private sealed class SortTestSource : IVrModSource
        {
            public SortTestSource(string id, string display, bool enabled)
            {
                SourceId = id;
                DisplayName = display;
                IsEnabled = enabled;
            }

            public string SourceId { get; }
            public string DisplayName { get; }
            public bool IsEnabled { get; set; }
            public string WebsiteUrl => "https://example.invalid/";
            public IReadOnlyList<RetiredLinkRule> RetiredLinks => Array.Empty<RetiredLinkRule>();
            public string? ChangeIdentifier => null;
            public List<string>? RunLog { get; set; }
            public System.Threading.CancellationToken ScanToken { get; set; }
            public string? GetCanonicalName(VrModEntry entry) => entry.GameName;
            public System.Threading.Tasks.Task<IEnumerable<VrModEntry>> FetchEntriesAsync()
                => System.Threading.Tasks.Task.FromResult<IEnumerable<VrModEntry>>(Array.Empty<VrModEntry>());
        }
    }
}
