using NSubstitute;
using NUnit.Framework;
using Playnite.VRMods;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Drives the real settings page: it shows <see cref="VrModSettingsView"/> in a real
    /// window, clicks real column headers through WPF's own click path, and reads the order
    /// back off the rows that were actually realised on screen. Screenshots land in a temp
    /// folder so a human can confirm what the arrows look like in the theme.
    ///
    /// Marked <see cref="ExplicitAttribute"/> on purpose. The unit suite covers the ordering
    /// rule itself through a <see cref="ListCollectionView"/>, which needs no window and so
    /// runs anywhere; this one proves the parts that only exist once the page is rendered —
    /// that the <c>Loaded</c> handler finds something to sort, that a header click reaches
    /// the handler at all, that the arrow is drawn, and that a click on a column which
    /// declines sorting leaves the table alone instead of throwing inside a layout pass.
    ///
    /// Run it with:
    ///   dotnet test --filter "FullyQualifiedName~VrModSourceSortLiveTests"
    /// </summary>
    [TestFixture]
    [Explicit("Shows a window and writes PNGs; run by name for the live check on the sources table.")]
    public class VrModSourceSortLiveTests
    {
        private static readonly string OutDir = Path.Combine(Path.GetTempPath(), "vrmod-sort-live");

        /// <summary>
        /// The catalogue this table is drawn with: real source names, realistic listing
        /// counts, in a registration order that deliberately fights the expected one.
        ///
        /// Two pairs share a listing count on purpose ("Mr. Nlce"/"UnflatVR" at 47 and
        /// "PCVR Gamer"/"REFramework" at 96), both registered with the alphabetically later
        /// name first. They are what the alphabetical tie-break exists for, and the only way
        /// to tell it fired from a regression that left registration order showing. One
        /// disabled source carries the largest count of all, so it can only end up near the
        /// bottom by being disabled.
        /// </summary>
        private static readonly (string Id, string Name, bool Enabled, int Listed)[] Catalogue =
        {
            ("unflatvr", "UnflatVR", true, 47),
            ("mrnlce", "Mr. Nlce", true, 47),
            ("uevrhub", "UEVR Hub", true, 726),
            ("vorp_x", "VorpX", false, 5120),
            ("pcvrgamer", "PCVR Gamer", true, 96),
            ("reframework", "REFramework", true, 96),
            ("myuevr", "MyUEVR", true, 4606),
            ("luke_ross", "Luke Ross / R.E.A.L. VR", false, 36),
            ("uevrprofiles", "UeVR Profiles", true, 484),
            ("compoundvr", "CompoundVR", true, 12),
            ("pcvrcentral", "PCVR Central", true, 4254),
            ("rototrobot", "RototRobot VR", true, 34),
            ("flat2vr", "Flat2VR Studios", true, 8),
        };

        [Test, Apartment(ApartmentState.STA)]
        public void Live_SourcesTable_OpensWithTheRuleApplied_AndSortsUnderRealHeaderClicks()
        {
            Directory.CreateDirectory(OutDir);
            var log = new List<string>();

            var settings = new VrModTagSettings();
            var rows = new ObservableCollection<VrModSourceRowViewModel>(
                Catalogue.Select(c => BuildRow(settings, c)));

            var view = new VrModSettingsView();
            var window = new Window
            {
                Title = "VRMod settings - live sort check",
                Width = 1100,
                Height = 1200,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = 0,
                Background = new SolidColorBrush(Color.FromRgb(21, 30, 40)),
                Content = view,
            };

            try
            {
                // Deliberately bound before Show, the way Playnite binds a settings page:
                // the grid has rows to sort by the time its Loaded handler runs.
                var grid = (DataGrid)view.FindName("SourcesDataGrid")!;
                grid.ItemsSource = rows;

                window.Show();
                Drain();

                // ---- 1. the opening order, read off the realised rows ----
                var opened = RenderedOrder(grid);
                log.Add("opened   : " + Describe(grid, opened));
                Assert.That(
                    opened,
                    Is.EqualTo(new[]
                    {
                        "myuevr", "pcvrcentral", "uevrhub", "uevrprofiles",
                        "pcvrgamer", "reframework", "mrnlce", "unflatvr",
                        "rototrobot", "compoundvr", "flat2vr",
                        "vorp_x", "luke_ross",
                    }),
                    "enabled sources first, then catalogue size, then the name - see the screenshot");
                Assert.That(grid.Columns.Single(c => c.SortMemberPath == VrModSourceRowComparer.ActiveMember).SortDirection,
                    Is.EqualTo(ListSortDirection.Descending), "the Active header carries the opening arrow");
                Assert.That(grid.Columns.Count(c => c.SortDirection != null), Is.EqualTo(1),
                    "one header may claim the order at a time");
                Capture(grid, "01-opened");

                // ---- 2. click Lists: first click is the end a user is looking for ----
                var listHeader = HeaderFor(grid, VrModSourceRowComparer.ListsMember);
                var sortingRaised = 0;
                grid.Sorting += (_, __) => sortingRaised++;
                PerformHeaderClick(listHeader);
                TestContext.WriteLine($"Lists header clicked: the grid raised Sorting {sortingRaised} time(s)");

                // Arrow first: it is the cheapest proof of whether the click reached the
                // sorting handler at all, so a failure here says "the click never landed"
                // rather than leaving the order assertion to guess about it.
                Assert.That(sortingRaised, Is.GreaterThan(0),
                    "clicking the Lists header raised no Sorting event, so the click never reached the page");
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Descending),
                    "the click on the Lists header never reached the sorting handler");

                var byListsDesc = RenderedOrder(grid);
                log.Add("lists 1x : " + Describe(grid, byListsDesc));
                Assert.That(byListsDesc.First(), Is.EqualTo("vorp_x"),
                    "descending listings puts the biggest catalogue first even though it is disabled");
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Descending));
                Capture(grid, "02-lists-descending");

                // ---- 3. click Lists again: this is where the new key is proved ----
                PerformHeaderClick(listHeader);
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Ascending));
                var byListsAsc = RenderedOrder(grid);
                log.Add("lists 2x : " + Describe(grid, byListsAsc));
                Assert.That(byListsAsc, Is.EqualTo(new[]
                {
                    "flat2vr", "compoundvr", "rototrobot", "luke_ross",
                    "mrnlce", "unflatvr",
                    "pcvrgamer", "reframework",
                    "uevrprofiles", "uevrhub", "pcvrcentral", "myuevr", "vorp_x",
                }),
                    "ascending by count - and here being disabled is irrelevant, because the "
                    + "clicked column is the primary: the two 47s and the two 96s stay A to Z");
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Ascending));
                Capture(grid, "03-lists-ascending-ties-alphabetical");

                // ---- 4. click Source: the name column takes over, A first on first click ----
                var nameHeader = HeaderFor(grid, VrModSourceRowComparer.NameMember);
                PerformHeaderClick(nameHeader);
                var byNameAsc = RenderedOrder(grid);
                log.Add("name 1x  : " + Describe(grid, byNameAsc));
                Assert.That(byNameAsc.Select(id => Catalogue.First(c => c.Id == id).Name),
                    Is.EqualTo(byNameAsc.Select(id => Catalogue.First(c => c.Id == id).Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)),
                    "clicking the name header gives an alphabetical table");
                Capture(grid, "04-name-ascending");

                PerformHeaderClick(nameHeader);
                var byNameDesc = RenderedOrder(grid);
                log.Add("name 2x  : " + Describe(grid, byNameDesc));
                Assert.That(byNameDesc.First(), Is.EqualTo("vorp_x"),
                    "Z to A on the second click, and 'VorpX' is the last name alphabetically");
                Assert.That(byNameAsc.Zip(byNameDesc, (a, b) => (a, b)).Reverse().Select(p => p.b),
                    Is.EqualTo(byNameAsc), "the second click is the first one reversed");
                Capture(grid, "05-name-descending");

                // ---- 5. the Log header declines sorting: nothing moves, nothing throws ----
                var before = RenderedOrder(grid);
                var logHeader = grid.Columns.Single(c => !c.CanUserSort);
                PerformHeaderClick(HeaderFor(grid, logHeader));
                var afterLogClick = RenderedOrder(grid);
                log.Add("log click: " + Describe(grid, afterLogClick));
                Assert.That(afterLogClick, Is.EqualTo(before),
                    "a column that sorts on nothing must leave the table exactly where it was");
                Assert.That(grid.Columns.Count(c => c.SortDirection != null), Is.EqualTo(1),
                    "the declined click must not add a second arrow");

                foreach (var line in log)
                    TestContext.WriteLine(line);
            }
            finally
            {
                window.Close();
                TestContext.WriteLine("screenshots: " + OutDir);
            }
        }

        /// <summary>
        /// A scan rebuilds every row of this table from nothing (<c>UpdateSourceRows</c> does
        /// <c>Clear</c> then <c>Add</c>), and it arrives with new numbers. Two things could
        /// go wrong there and neither is visible in the rows themselves: the column the user
        /// picked could be forgotten, or the table could keep the order the old numbers
        /// produced.
        ///
        /// So: pick a column, move the data under it, rebuild, and check that the row the
        /// scan just made the biggest sits on top - in the column that was asked for, with
        /// its arrow still on it.
        /// </summary>
        [Test, Apartment(ApartmentState.STA)]
        public void Live_AfterEveryRowIsRebuilt_TheUsersColumnStillRules()
        {
            var plugin = Substitute.For<VrModTagPlugin>(Substitute.For<Playnite.SDK.IPlayniteAPI>());
            var registry = new VrModSourceRegistry();
            registry.Register(new UevrHubParser());
            registry.Register(new UnflatVrParser());
            registry.Register(new PcvrCentralParser());
            var vm = new VrModSettingsViewModel(plugin, registry);

            var view = new VrModSettingsView();
            view.DataContext = vm;
            var window = new Window
            {
                Title = "VRMod settings - rows rebuilt by a scan",
                Width = 1100,
                Height = 900,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = 0,
                Background = new SolidColorBrush(Color.FromRgb(21, 30, 40)),
                Content = view,
            };

            try
            {
                var grid = (DataGrid)view.FindName("SourcesDataGrid")!;

                window.Show();
                Drain();

                var rows = grid.Items.Cast<VrModSourceRowViewModel>().ToList();
                TestContext.WriteLine("registered: " + string.Join(", ",
                    registry.Sources.Select(s => s.DisplayName)));
                TestContext.WriteLine("displayed : " + string.Join(", ",
                    rows.Select(r => $"{r.DisplayName}{(r.IsEnabled ? "" : "(off)")}:{r.ListedCount}")));

                Assert.That(rows.Count, Is.EqualTo(3),
                    "the page shows its sources as soon as it is up - the rest of this test needs them");

                // What a user does: click the catalogue column to see who lists the most.
                PerformHeaderClick(HeaderFor(grid, VrModSourceRowComparer.ListsMember));
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Descending),
                    "the click on the catalogue header never reached the page");
                var beforeScan = grid.Items.Cast<VrModSourceRowViewModel>().Select(r => r.SourceId).ToList();

                // Then a scan lands. These three have never been scanned, so the new numbers
                // are the only thing that can move a row: hand the last one in the table a
                // catalogue bigger than all the others, and rebuild every row the way a
                // finished scan does.
                var settings = vm.Settings;
                var promoted = grid.Items.Cast<VrModSourceRowViewModel>().Last();
                var status = new SourceStatus
                {
                    LastEntryCount = 99999,
                    LastResult = true,
                    LastScanTime = new DateTime(2026, 12, 6, 11, 0, 0, DateTimeKind.Utc),
                };
                settings.SourceStatuses[promoted.SourceId] = status;
                settings.SourceStatuses[promoted.SourceId.ToLowerInvariant()] = status;

                vm.RefreshAfterDecisionsChanged();
                Drain();

                var after = grid.Items.Cast<VrModSourceRowViewModel>().ToList();
                TestContext.WriteLine("rebuilt   : " + string.Join(", ",
                    after.Select(r => $"{r.DisplayName}{(r.IsEnabled ? "" : "(off)")}:{r.ListedCount}")));

                Assert.That(after.Select(r => r.SourceId).ToList(), Is.Not.EqualTo(beforeScan),
                    "the new numbers moved the table at all - otherwise nothing below is proven");
                Assert.That(after.First().SourceId, Is.EqualTo(promoted.SourceId),
                    "the source the scan made biggest sits on top of the column in use");
                Assert.That(DirectionOf(grid, VrModSourceRowComparer.ListsMember), Is.EqualTo(ListSortDirection.Descending),
                    "the column the user clicked survives a wholesale rebuild of the rows");

                Capture(grid, "06-after-the-rows-were-rebuilt");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>
        /// Raises a header click through <see cref="ButtonBase.PerformClick"/>, the same
        /// routed <c>Click</c> the DataGrid listens to when a person clicks with a mouse, then
        /// lets layout settle so the rows on screen are the sorted ones.
        /// </summary>
        /// <summary>
        /// The arrow a header currently shows, read from the grid's column rather than from
        /// the header element, so this checks the state the sort is driven from.
        /// </summary>
        private static ListSortDirection? DirectionOf(DataGrid grid, string member)
            => grid.Columns.Single(c => c.SortMemberPath == member).SortDirection;

        /// <summary>
        /// Clicks a rendered column header the way WPF clicks a button for automation and
        /// keyboard use: <c>ButtonBase.AutomationButtonBaseClick</c>, which runs the header's
        /// own <c>OnClick</c> and so reaches the grid's sorting the same way a mouse click
        /// does.
        ///
        /// Reflective because that entry point is internal. It is not reachable through the
        /// obvious doors, and this was measured rather than assumed: the header's peer is
        /// <c>DataGridColumnHeaderAutomationPeer</c> and returns null for the Invoke pattern;
        /// synthesised <c>MouseButtonEventArgs</c> are discarded, because WPF takes the pointer
        /// position from the real device and never from the arguments, so it cannot land on an
        /// off-screen header; and raising <c>DataGridColumnHeader.ClickEvent</c> by hand gets
        /// the DataGrid nowhere, because the grid is not driven by that routed event.
        ///
        /// The caller asserts the grid really raised <c>Sorting</c>, so this stays honest: if
        /// the entry point ever stops producing a click, the test fails instead of quietly
        /// clicking nothing.
        /// </summary>
        private static void PerformHeaderClick(DataGridColumnHeader header)
        {
            header.UpdateLayout();

            var click = header.GetType().GetMethod(
                "AutomationButtonBaseClick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(click, Is.Not.Null,
                $"{header.GetType().Name} no longer has AutomationButtonBaseClick - WPF changed, and the live click path needs rethinking");

            click!.Invoke(header, null);
            Drain();
        }

        /// <summary>
        /// Runs the dispatcher until WPF stops working, so container generation and drawing
        /// have caught up with a sort before anything is read or captured.
        /// </summary>
        private static void Drain()
        {
            for (var i = 0; i < 6; i++)
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
        }

        private static DataGridColumnHeader HeaderFor(DataGrid grid, string member)
            => HeaderFor(grid, grid.Columns.Single(c => c.SortMemberPath == member));

        /// <summary>
        /// Finds the rendered header of one column so it can be clicked. Asserts instead of
        /// returning null quietly: a header that never rendered means no click ever reached
        /// the table, which would turn this whole test into a claim it did not prove.
        ///
        /// The framework <see cref="DataGrid"/> draws its headers as
        /// <see cref="DataGridColumnHeader"/>, not the <c>GridViewColumnHeader</c> a
        /// <c>ListView</c> uses - searching for the wrong one finds a rendered table full of
        /// headers and reports none of them.
        /// </summary>
        private static DataGridColumnHeader HeaderFor(DataGrid grid, DataGridColumn column)
        {
            var headers = new List<DataGridColumnHeader>();
            CollectHeaders(grid, headers);

            var label = (column.Header as TextBlock)?.Text ?? column.SortMemberPath;
            var header = headers.FirstOrDefault(h => ReferenceEquals(h.Column, column));
            Assert.That(header, Is.Not.Null,
                $"'{label}' rendered no clickable header ({headers.Count} headers found), so the click path was never exercised");
            return header!;
        }

        private static void CollectHeaders(DependencyObject parent, List<DataGridColumnHeader> into)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is DataGridColumnHeader header)
                    into.Add(header);

                CollectHeaders(child, into);
            }
        }

        /// <summary>
        /// The row order the user is actually looking at: index 0 is the top row on screen.
        /// Rows outside the viewport are realised by scrolling, which is what the user would
        /// do, so nothing here reads the collection behind the table.
        /// </summary>
        private static List<string> RenderedOrder(DataGrid grid)
        {
            var order = new List<string>();
            for (var i = 0; i < grid.Items.Count; i++)
            {
                grid.ScrollIntoView(grid.Items[i]);
                grid.UpdateLayout();
                if (grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row
                    && row.Item is VrModSourceRowViewModel vm)
                {
                    order.Add(vm.SourceId);
                }
            }

            Assert.That(order.Count, Is.EqualTo(grid.Items.Count),
                "every row was realised and read off the screen, not off the bound collection");
            return order;
        }

        private static string Describe(DataGrid grid, List<string> ids)
        {
            var arrow = grid.Columns.Where(c => c.SortDirection != null)
                .Select(c => $"{(c.Header as TextBlock)?.Text ?? c.SortMemberPath} {(c.SortDirection == ListSortDirection.Ascending ? "asc" : "desc")}")
                .ToList();
            var arrowText = arrow.Count == 0 ? "no arrow" : string.Join(", ", arrow);
            return string.Join(" | ", ids.Select(id =>
            {
                var row = grid.Items.Cast<VrModSourceRowViewModel>().First(r => r.SourceId == id);
                return $"{id}{(row.IsEnabled ? "" : "(off)")}:{row.ListedCount}";
            })) + $"   [arrow: {arrowText}]";
        }

        private static VrModSourceRowViewModel BuildRow(
            VrModTagSettings settings,
            (string Id, string Name, bool Enabled, int Listed) spec)
        {
            settings.SourceStatuses[spec.Id.ToLowerInvariant()] = new SourceStatus
            {
                LastEntryCount = spec.Listed,
                LastResult = true,
                LastScanTime = new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc),
            };

            return new VrModSourceRowViewModel(new LiveSource(spec.Id, spec.Name, spec.Enabled), settings);
        }

        private static void Capture(FrameworkElement target, string name)
        {
            target.UpdateLayout();
            var width = (int)Math.Ceiling(target.ActualWidth);
            var height = (int)Math.Ceiling(target.ActualHeight);
            Assert.That(width, Is.GreaterThan(0), "the table laid out to a real width before capture");
            Assert.That(height, Is.GreaterThan(0), "the table laid out to a real height before capture");

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(target);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path = Path.Combine(OutDir, name + ".png");
            using (var file = File.Create(path))
                encoder.Save(file);

            TestContext.WriteLine("captured " + path);
        }

        private sealed class LiveSource : IVrModSource
        {
            public LiveSource(string id, string display, bool enabled)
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
            public Task<IEnumerable<VrModEntry>> FetchEntriesAsync()
                => Task.FromResult<IEnumerable<VrModEntry>>(Array.Empty<VrModEntry>());
        }
    }
}
