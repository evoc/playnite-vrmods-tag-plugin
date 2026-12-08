using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace Playnite.VRMods
{
    /// <summary>
    /// Settings view UserControl for the VRMod Tags plugin.
    ///
    /// This is the visual representation of the plugin's settings dialog, shown when
    /// the user opens Settings → Extensions → VRMod Tags in Playnite.
    ///
    /// The UI layout and bindings are defined entirely in VrModSettingsView.xaml.
    /// This code-behind file exists primarily to initialize the XAML components
    /// via InitializeComponent(). All logic is in the ViewModel (VrModSettingsViewModel).
    ///
    /// The DataContext is set to a VrModSettingsViewModel instance by the plugin's
    /// GetSettingsView() method, enabling data binding to settings properties
    /// and the merged source rows (enable checkbox, website link, scan status).
    /// </summary>
    public partial class VrModSettingsView : UserControl
    {
        /// <summary>
        /// Creates a new instance and initializes the XAML components.
        ///
        /// The DataContext should be set to a VrModSettingsViewModel instance
        /// by the plugin (in VrModTagPlugin.GetSettingsView) before this
        /// UserControl is displayed.
        /// </summary>
        public VrModSettingsView()
        {
            InitializeComponent();
        }

        /// <summary>True once the table has been put in its opening order for this instance.</summary>
        private bool _defaultSortApplied;

        /// <summary>
        /// Puts the sources table in its opening order: enabled sources first, each group
        /// by how many mods it lists.
        ///
        /// The plugin builds this view with its data context already set
        /// (<c>VrModTagPlugin.cs:204</c>), so the row collection is bound before the grid
        /// loads - and rows that arrive later (BeginEdit hands over the settings object, and
        /// that is what builds them) are sorted by the order already sitting on the
        /// collection's view. The live check in <c>VrModSourceSortLiveTests</c> covers both.
        /// Should the collection ever be unbound this early, <see cref="ApplyDefaultSort"/>
        /// reports false, the flag stays unset, and no header claims an order the rows are
        /// not in; clicking any header still sorts.
        /// </summary>
        /// <param name="sender">The sources grid.</param>
        /// <param name="e">RoutedEventArgs.</param>
        private void OnSourcesGridLoaded(object sender, RoutedEventArgs e)
        {
            if (_defaultSortApplied)
                return;

            _defaultSortApplied = ApplyDefaultSort();
        }

        /// <summary>
        /// Handles a click on a sources-table header.
        ///
        /// The DataGrid's own sorting is declined, not extended: it sorts by the clicked
        /// column alone, while the rule here keeps the listing count as a standing
        /// tie-break, and a <see cref="SortDescription"/> list cannot make that second key
        /// run its own way while the first runs whichever way the user asked for.
        /// See <see cref="VrModSourceRowComparer"/>.
        /// </summary>
        /// <param name="sender">The sources grid.</param>
        /// <param name="e">The header that was clicked.</param>
        private void OnSourcesSorting(object sender, DataGridSortingEventArgs e)
        {
            var member = e.Column.SortMemberPath;

            // Handled either way: an unhandled click on a column with no sort member
            // would let the DataGrid try to sort it and leave the header showing a
            // direction the rows do not follow.
            e.Handled = true;
            if (!VrModSourceRowComparer.IsSortableMember(member) || member == null)
                return;

            var direction = VrModSourceRowComparer.NextDirection(e.Column.SortDirection, member);

            // One arrow at a time: the table has one primary column, so a stale arrow on
            // another header would claim an order the rows are not in.
            foreach (var column in SourcesDataGrid.Columns)
                column.SortDirection = null;
            e.Column.SortDirection = direction;

            ApplySort(new VrModSourceRowComparer(member, direction));
        }

        /// <summary>
        /// Applies the opening order <b>and shows it</b> by marking the header that column
        /// runs in.
        ///
        /// The arrow is not decoration. Without it the table opens in an order nothing
        /// explains, and worse: the first click on the header that is actually driving that
        /// order (enabled sources first) is treated as a first click, which produces the
        /// order already on screen - so the header looks dead until clicked twice. The live
        /// check caught this; a unit test over the comparer alone could not, because the
        /// arrow is the grid's state, not the comparer's.
        /// </summary>
        /// <returns>False when there are no bound rows yet, so a caller can retry.</returns>
        private bool ApplyDefaultSort()
        {
            if (!ApplySort(VrModSourceRowComparer.Default))
                return false;

            var orderedColumn = -1;
            for (var i = 0; i < SourcesDataGrid.Columns.Count; i++)
            {
                var column = SourcesDataGrid.Columns[i];
                column.SortDirection = null;
                if (column.SortMemberPath == VrModSourceRowComparer.ActiveMember)
                    orderedColumn = i;
            }

            if (orderedColumn >= 0)
                SourcesDataGrid.Columns[orderedColumn].SortDirection = ListSortDirection.Descending;

            return true;
        }

        /// <summary>
        /// Puts a comparer on the grid's collection view.
        /// </summary>
        /// <param name="comparer">The order to apply.</param>
        /// <returns>False when there are no bound rows yet, so a caller can retry.</returns>
        private bool ApplySort(VrModSourceRowComparer comparer)
        {
            var items = SourcesDataGrid.ItemsSource;
            if (items == null)
                return false;

            // ObservableCollection is wrapped in a ListCollectionView, which is the type
            // that honours CustomSort.
            if (CollectionViewSource.GetDefaultView(items) is ListCollectionView view)
            {
                view.CustomSort = comparer;
                view.Refresh();
            }

            return true;
        }

        /// <summary>
        /// Opens the website of the source row whose name link was clicked.
        ///
        /// The Hyperlink's DataContext is the row's VrModSourceRowViewModel (inherited
        /// from the ItemsControl item), so the website URL is read from there and
        /// opened in the user's default browser. Failures (no default browser,
        /// bad URL) are silently ignored — a link click must never crash settings.
        /// </summary>
        /// <param name="sender">The clicked Hyperlink.</param>
        /// <param name="e">RoutedEventArgs.</param>
        private void OnSourceWebsiteClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not Hyperlink link)
                return;
            if (link.DataContext is not VrModSourceRowViewModel row)
                return;
            OpenInDefaultBrowser(row.WebsiteUrl);
        }

        /// <summary>
        /// Opens the per-source "last run" log dialog for the source row whose per-row button
        /// was clicked. The button sits in a cell DataTemplate, so its DataContext is the row's
        /// VrModSourceRowViewModel. A last-run click must never crash settings, so an unresolvable
        /// row is silently ignored.
        /// </summary>
        /// <param name="sender">The clicked Button.</param>
        /// <param name="e">RoutedEventArgs.</param>
        private void OnShowLastRunClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not FrameworkElement element
                || element.DataContext is not VrModSourceRowViewModel row)
                return;
            OpenLastRunDialog(row);
        }

        /// <summary>
        /// Opens the per-source last-run log dialog (modal) for the given row, owned by the
        /// window hosting this settings view. Mirrors how the review dialog is shown: set the
        /// owner, ShowDialog (modal), then re-raise Playnite's child-ownership re-evaluation so
        /// the owner's dim (Opacity 0.4, set while we were open) is lifted when we close.
        /// </summary>
        /// <param name="row">The source row whose last run is shown.</param>
        private void OpenLastRunDialog(VrModSourceRowViewModel row)
        {
            var dialog = new VrModSourceLogDialog(row.DisplayName, row.LastRun);
            var owner = Window.GetWindow(this);
            if (owner != null)
                dialog.Owner = owner;
            else
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowDialog();
            VrModReviewDialog.NotifyPlayniteChildOwnershipChanged(owner);
        }

        /// <summary>
        /// Opens the plugin's update dialog from the "Check now" button. Owned by the window hosting
        /// this settings page (Playnite's Add-ons window), the same ownership the last-run dialog uses,
        /// so the dialog sits on top of the window the user is looking at and that window is dimmed and
        /// undimmed correctly.
        ///
        /// The dialog does the asking — it fetches the newest release, shows what changed since the
        /// installed version, and only then offers to download. A settings page must not crash over a
        /// dialog that will not open, so a failure here is told to the user, not thrown into Playnite's
        /// click handler.
        /// </summary>
        /// <param name="sender">The clicked Button.</param>
        /// <param name="e">RoutedEventArgs.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Playnite's UI handler for a settings button: everything between here and the dialog is WPF window creation and Playnite's own dialog plumbing, none of which this page can classify, and letting any of it escape takes Playnite's settings window down with it.")]
        private void OnCheckForUpdateClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is not VrModSettingsViewModel model)
                return;

            try
            {
                model.OpenUpdateDialog(Window.GetWindow(this));
            }
            catch (System.Exception ex)
            {
                // The button did not open its window. A modal box is where the answer belongs: he
                // clicked here, so this is where he is looking (the same reasoning as the plugin's
                // TellMenu), and a silent button is worse than a plain one.
                Playnite.SDK.API.Instance.Dialogs.ShowMessage(
                    $"VRMod Tags could not open its update window:\n\n{ex.Message}", "Plugin updates");
            }
        }

        /// <summary>
        /// Opens the plugin's update log from the "Update log" button. Same ownership and the same
        /// failure handling as <see cref="OnCheckForUpdateClick"/>: the window belongs to the Add-ons
        /// window the user is looking at, and a window that will not open says so where he clicked
        /// rather than doing nothing.
        /// </summary>
        /// <param name="sender">The clicked Button.</param>
        /// <param name="e">RoutedEventArgs.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Playnite's UI handler for a settings button: everything between here and the window is WPF window creation and Playnite's own dialog plumbing, none of which this page can classify, and letting any of it escape takes Playnite's settings window down with it.")]
        private void OnUpdateLogClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is not VrModSettingsViewModel model)
                return;

            try
            {
                model.OpenUpdateLog(Window.GetWindow(this));
            }
            catch (System.Exception ex)
            {
                Playnite.SDK.API.Instance.Dialogs.ShowMessage(
                    $"VRMod Tags could not open its update log:\n\n{ex.Message}", "Plugin updates");
            }
        }

        /// <summary>
        /// Opens a URL in the user's default browser. Failures are silently ignored.
        /// </summary>
        /// <param name="url">The URL to open.</param>
        private static void OpenInDefaultBrowser(string url)
        {
            // Validation and the shell hand-off live in WebUrl. A refusal is the shell saying "no
            // application is associated with this URL type", which this dialog cannot report more
            // usefully than the browser not appearing.
            WebUrl.TryOpenInDefaultBrowser(url);
        }
    }
}
