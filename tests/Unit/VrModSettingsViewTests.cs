using NSubstitute;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.VRMods;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Tests for the settings view's XAML binding contract.
    ///
    /// Regression test: the source row template bound <c>DisplayName</c> (a
    /// get-only property) through a <see cref="System.Windows.Documents.Run"/>,
    /// whose <c>Text</c> property binds TwoWay by default. WPF throws
    /// InvalidOperationException ("A TwoWay or OneWayToSource binding cannot
    /// work on the read-only property ...") the moment the row template is
    /// materialized, which escaped as XamlParseException and crashed Playnite
    /// when the user opened the plugin settings.
    ///
    /// The view is hosted in a real (never-painted) Window and given a
    /// synchronous layout pass — the same code path the Playnite settings
    /// dialog uses: bindings attach, the ItemsControl generates one container
    /// per source row, each container applies the row DataTemplate, and
    /// template binding activation is what threw the live exception. Any
    /// TwoWay/OneWayToSource binding to a read-only property in the template
    /// will fail this test.
    /// </summary>
    [Apartment(ApartmentState.STA)]
    [TestFixture]
    public class VrModSettingsViewTests
    {
        [Test]
        public void SettingsView_SourceRows_LayoutMaterializesTemplates()
        {
            // LoadPluginSettings is unstubbed: the substitute returns null and the
            // ViewModel falls back to default settings, exactly like a first run.
            var plugin = Substitute.For<VrModTagPlugin>(Substitute.For<IPlayniteAPI>());
            var registry = new VrModSourceRegistry();
            // Same registration the plugin constructor performs — one row per source.
            registry.Register(new RototRobotVrModParser());
            registry.Register(new Flat2VrParser());
            registry.Register(new UeVrProfilesParser());
            registry.Register(new ReFrameworkParser());
            registry.Register(new PcvrCentralParser());
            registry.Register(new MrNlceHubParser());
            registry.Register(new MrSurvivorHubParser());

            var vm = new VrModSettingsViewModel(plugin, registry);
            Assert.That(vm.SourceRows, Has.Count.EqualTo(7),
                "one row per registered source — the template must materialize all of them");

            var window = new Window();
            try
            {
                var view = new VrModSettingsView();
                view.DataContext = vm;
                window.Content = view;
                // Show without a message pump: creates the HWND and connects the tree
                // (so bindings attach), but nothing is ever painted.
                window.Show();
                // The live crash: synchronous layout pass → item containers → row
                // DataTemplate application → binding activation.
                window.UpdateLayout();

                var itemsControl = FindItemsControl(view);
                Assert.That(itemsControl, Is.Not.Null, "the source rows ItemsControl must exist in the visual tree");
                Assert.That(itemsControl!.Items, Has.Count.EqualTo(7),
                    "layout must materialize one item per source row");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>
        /// The sources table's sorting contract, checked on the real grid rather than on
        /// the comparer: headers are clickable, every column that names a sort member
        /// names one the table can order, and the opening order is the one the settings
        /// page promises (enabled first, catalogue size second).
        ///
        /// A <c>SortMemberPath</c> typo in XAML compiles happily and would leave a header
        /// that compares every row equal - which reads to a user as a dead click, with
        /// nothing in the build to point at it.
        /// </summary>
        [Test]
        public void SettingsView_SourcesGrid_IsSortable_AndItsMembersAllExist()
        {
            var plugin = Substitute.For<VrModTagPlugin>(Substitute.For<IPlayniteAPI>());
            var registry = new VrModSourceRegistry();
            registry.Register(new PcvrCentralParser());
            registry.Register(new RototRobotVrModParser());

            var vm = new VrModSettingsViewModel(plugin, registry);
            var window = new Window();
            try
            {
                var view = new VrModSettingsView();
                view.DataContext = vm;
                window.Content = view;
                window.Show();
                window.UpdateLayout();

                Assert.That(view.FindName("SourcesDataGrid"), Is.InstanceOf<DataGrid>(),
                    "the sources table must be reachable by name to check its own contract");
                var grid = (DataGrid)view.FindName("SourcesDataGrid");

                Assert.That(grid.CanUserSortColumns, Is.True, "headers are how the user reorders this table");

                foreach (var column in grid.Columns)
                {
                    var label = (column.Header as TextBlock)?.Text ?? "(unnamed column)";
                    var member = column.SortMemberPath;
                    if (string.IsNullOrEmpty(member))
                    {
                        Assert.That(column.CanUserSort, Is.False,
                            $"'{label}' orders on nothing, so its header must not offer sorting");
                        continue;
                    }

                    Assert.That(VrModSourceRowComparer.IsSortableMember(member), Is.True,
                        $"'{label}' sorts on '{member}', which the table cannot order - the click would do nothing");
                }

                Assert.That(grid.Columns.Count, Is.EqualTo(8),
                    "active, source, links, last scan, lists, matched, blocked, log");

                var rowsView = CollectionViewSource.GetDefaultView(grid.ItemsSource) as ListCollectionView;
                Assert.That(rowsView?.CustomSort, Is.InstanceOf<VrModSourceRowComparer>(),
                    "the table opens ordered, not in the order the constructor registered sources");
                var applied = (VrModSourceRowComparer)rowsView!.CustomSort!;
                Assert.That(applied.PrimaryMember, Is.EqualTo(VrModSourceRowComparer.ActiveMember));
                Assert.That(applied.PrimaryDirection, Is.EqualTo(ListSortDirection.Descending),
                    "sources you enabled come first");

                // The arrow is the grid's own state, so only a rendered view can check it.
                // Without it the page opens ordered by nothing the user can see, and the
                // first click on the header driving that order yields the order already on
                // screen - a header that reads as dead until it is clicked twice.
                Assert.That(
                    grid.Columns.Single(c => c.SortMemberPath == VrModSourceRowComparer.ActiveMember).SortDirection,
                    Is.EqualTo(ListSortDirection.Descending),
                    "the opening order has to be visible in a header, not only applied");
                Assert.That(grid.Columns.Count(c => c.SortDirection != null), Is.EqualTo(1),
                    "one header claims the order at a time");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>
        /// Finds the first ItemsControl in the visual tree under <paramref name="root"/>.
        /// </summary>
        private static ItemsControl? FindItemsControl(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ItemsControl itemsControl)
                    return itemsControl;
                var found = FindItemsControl(child);
                if (found != null)
                    return found;
            }
            return null;
        }
    }
}
