using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Tests for the review dialog's "Status…" menu (<see cref="VrModReviewDialog.BuildStatusMenu"/>):
    /// one checkable item per status (checked = in the current selection), a separator, and two
    /// quick actions. Toggling a status item or clicking a quick action invokes the apply callback
    /// with the new selection (a multi-select union; an empty selection means "show all").
    /// </summary>
    [TestFixture]
    public class VrModReviewDialogStatusMenuTests
    {
        [Test]
        [Apartment(ApartmentState.STA)]
        public void BuildStatusMenu_HasFiveStatusItemsSeparatorAndTwoQuickActions()
        {
            var menu = VrModReviewDialog.BuildStatusMenu(new VrModReviewRowStatus[0], _ => { });

            // 5 status items + 1 separator + 2 quick actions = 8 items.
            Assert.That(menu.Items.Count, Is.EqualTo(8));
            Assert.That(menu.Items[0], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[1], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[2], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[3], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[4], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[5], Is.InstanceOf<Separator>());
            Assert.That(menu.Items[6], Is.InstanceOf<MenuItem>());
            Assert.That(menu.Items[7], Is.InstanceOf<MenuItem>());

            // The status items carry the status headers and start checkable; with no selection
            // none are checked.
            var pending = (MenuItem)menu.Items[0];
            Assert.That(pending.Header, Is.EqualTo("Pending"));
            Assert.That(pending.IsCheckable, Is.True);
            Assert.That(pending.IsChecked, Is.False, "no selection → unchecked");

            // Blocked and Unblocked are offered below the decisions: they are how a user finds the
            // listings he blocked so he can read them or undo them, and they are not decisions.
            Assert.That(((MenuItem)menu.Items[3]).Header, Is.EqualTo("Blocked"));
            Assert.That(((MenuItem)menu.Items[4]).Header, Is.EqualTo("Unblocked"));
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public void BuildStatusMenu_CheckmarksReflectCurrentSelection()
        {
            var menu = VrModReviewDialog.BuildStatusMenu(new[] { VrModReviewRowStatus.Pending }, _ => { });

            var pending = (MenuItem)menu.Items[0];
            var accepted = (MenuItem)menu.Items[1];
            Assert.That(pending.IsChecked, Is.True, "Pending is selected");
            Assert.That(accepted.IsChecked, Is.False, "Accepted is not selected");
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public void BuildStatusMenu_TogglingItemInvokesApplyWithUpdatedSet()
        {
            VrModReviewRowStatus[]? applied = null;
            var menu = VrModReviewDialog.BuildStatusMenu(new VrModReviewRowStatus[0], s => applied = s.ToArray());

            var pending = (MenuItem)menu.Items[0];
            pending.IsChecked = true; // toggling Pending on fires the Checked handler.

            Assert.That(applied, Is.Not.Null);
            Assert.That(applied, Has.Length.EqualTo(1));
            Assert.That(applied![0], Is.EqualTo(VrModReviewRowStatus.Pending));
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public void BuildStatusMenu_QuickActionPendingOnly_AppliesPending()
        {
            VrModReviewRowStatus[]? applied = null;
            var menu = VrModReviewDialog.BuildStatusMenu(new VrModReviewRowStatus[0], s => applied = s.ToArray());

            var pendingOnly = (MenuItem)menu.Items[6];
            Assert.That(pendingOnly.Header, Is.EqualTo("Pending only"));
            RaiseClick(pendingOnly);

            Assert.That(applied, Has.Length.EqualTo(1));
            Assert.That(applied![0], Is.EqualTo(VrModReviewRowStatus.Pending));
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public void BuildStatusMenu_QuickActionShowAll_AppliesEmpty()
        {
            VrModReviewRowStatus[]? applied = null;
            var menu = VrModReviewDialog.BuildStatusMenu(new[] { VrModReviewRowStatus.Rejected }, s => applied = s.ToArray());

            var showAll = (MenuItem)menu.Items[7];
            Assert.That(showAll.Header, Is.EqualTo("Show all"));
            RaiseClick(showAll);

            Assert.That(applied, Is.Not.Null);
            Assert.That(applied, Is.Empty);
        }

        /// <summary>
        /// Raises a MenuItem's Click event the way the menu would on user activation (the Click
        /// routed event is raised through the element).
        /// </summary>
        private static void RaiseClick(MenuItem item)
        {
            // MenuItem.Click is MenuItem.ClickEvent (MenuItem does NOT derive from ButtonBase),
            // so raise that exact routed event to fire the Click handler.
            item.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent, item));
        }
    }
}
