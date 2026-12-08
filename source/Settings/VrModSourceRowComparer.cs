using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;

namespace Playnite.VRMods
{
    /// <summary>
    /// The order rule for the settings page's Sources table.
    ///
    /// One column is primary - the header the user clicked - and <b>the number of
    /// listed mods is always the second key</b>: whenever the primary compares equal,
    /// the bigger catalogue wins, whatever the primary was and whichever way it runs.
    /// That second key is what keeps a tie from falling back on registration order,
    /// which is an accident of the constructor rather than anything the user chose.
    ///
    /// Before any header is clicked the table uses <see cref="Default"/>: enabled
    /// sources first, each group by listing count. That is the rule with the one
    /// visible job - the opt-in sources, which have nothing in common but being off,
    /// sit together at the bottom instead of dotted between the active rows.
    ///
    /// A final tie-break on the source id makes the order total. Without it two rows
    /// that compare equal (same count, same everything the user can see) are ordered
    /// by whatever the sort happened to do, and the list shuffles between refreshes:
    /// a scan rebuilds the rows, and rows that visibly jump for no reason read as a
    /// bug. It is not reachable from a header, so it never surprises anyone.
    ///
    /// Equal catalogue sizes fall to the source <b>name, alphabetical</b>, which is the
    /// one tie a user can actually see and check. Like the catalogue size it runs its
    /// own fixed way - A first - whatever the clicked column and its direction, so the
    /// table never rearranges itself just because a header was clicked twice. The id
    /// stays behind it for the case the name cannot settle on its own: two sources
    /// sharing a display name, where only the id is still unique.
    ///
    /// This is a <see cref="IComparer"/> rather than a set of sort descriptions
    /// because "second key always descending" is not expressible as a description
    /// list when the first key is sorted ascending - the view would flip both.
    /// </summary>
    internal sealed class VrModSourceRowComparer : IComparer<VrModSourceRowViewModel>, IComparer
    {
        /// <summary>The column that drives the default order: sources you switched on.</summary>
        internal const string ActiveMember = nameof(VrModSourceRowViewModel.IsEnabled);

        /// <summary>The source's display name.</summary>
        internal const string NameMember = nameof(VrModSourceRowViewModel.DisplayName);

        /// <summary>Whether this source's saved matches add a link.</summary>
        internal const string LinksMember = nameof(VrModSourceRowViewModel.LinksEnabled);

        /// <summary>When the source was last scanned.</summary>
        internal const string LastScanMember = nameof(VrModSourceRowViewModel.LastScanAt);

        /// <summary>The second key, and the one the default group ordering uses.</summary>
        internal const string ListsMember = nameof(VrModSourceRowViewModel.ListedCount);

        /// <summary>Accepted matches from this source.</summary>
        internal const string MatchedMember = nameof(VrModSourceRowViewModel.MatchedCount);

        /// <summary>Listings the user blocked.</summary>
        internal const string BlockedMember = nameof(VrModSourceRowViewModel.BlockedCount);

        /// <summary>
        /// Every member the table can order, i.e. every column with a <c>SortMemberPath</c>.
        /// Declared above <see cref="Default"/> on purpose: static initializers run in
        /// declaration order, and constructing the default comparer validates against this
        /// list. Move it below and the type fails to initialise at all.
        /// </summary>
        private static readonly string[] AllMembers =
        {
            ActiveMember, NameMember, LinksMember, LastScanMember, ListsMember, MatchedMember, BlockedMember,
        };

        /// <summary>The order the table starts in: active sources first, then by catalogue size.</summary>
        internal static readonly VrModSourceRowComparer Default =
            new VrModSourceRowComparer(ActiveMember, ListSortDirection.Descending);

        /// <summary>
        /// Creates the comparer for one primary column.
        /// </summary>
        /// <param name="primaryMember">
        /// The member the clicked column sorts on; must be one of this class's
        /// <c>*Member</c> constants (the XAML's <c>SortMemberPath</c> values).
        /// </param>
        /// <param name="primaryDirection">The direction the user asked that column to run.</param>
        /// <exception cref="ArgumentException">
        /// <paramref name="primaryMember"/> is not a member the table knows how to order.
        /// A <c>SortMemberPath</c> typo in the XAML is meant to fail here, loudly, rather
        /// than sort every row equal and leave the user with a header that does nothing.
        /// </exception>
        public VrModSourceRowComparer(string primaryMember, ListSortDirection primaryDirection)
        {
            if (!IsSortableMember(primaryMember))
            {
                throw new ArgumentException(
                    $"'{primaryMember}' is not a member the sources table can order (known: {string.Join(", ", SortableMembers)})",
                    nameof(primaryMember));
            }

            PrimaryMember = primaryMember;
            PrimaryDirection = primaryDirection;
        }

        /// <summary>The column currently driving the order.</summary>
        internal string PrimaryMember { get; }

        /// <summary>The direction that column runs in.</summary>
        internal ListSortDirection PrimaryDirection { get; }

        /// <summary>Every member the table can order, i.e. every column with a <c>SortMemberPath</c>.</summary>
        internal static IReadOnlyList<string> SortableMembers => AllMembers;

        /// <summary>
        /// True when <paramref name="member"/> is a column this comparer can order.
        /// Callers that only want to offer the header should use this rather than
        /// assuming the XAML stayed in step.
        /// </summary>
        internal static bool IsSortableMember(string? member)
            => member != null && Array.IndexOf(AllMembers, member) >= 0;

        /// <summary>
        /// The direction to start a column in on its first click. Booleans start
        /// showing the checked rows (a column of ticks is the point of clicking it),
        /// names start at A, and counts and scan times start with the biggest or most
        /// recent - the end a user is almost always looking for.
        /// </summary>
        internal static ListSortDirection FirstClickDirection(string member)
            => member == NameMember ? ListSortDirection.Ascending : ListSortDirection.Descending;

        /// <summary>
        /// The direction a header click produces: a column nobody has clicked yet gets
        /// <see cref="FirstClickDirection"/>, and a clicked column flips.
        /// </summary>
        /// <param name="current">The column's present arrow, or null when it has never been clicked.</param>
        /// <param name="member">The column's sort member.</param>
        internal static ListSortDirection NextDirection(ListSortDirection? current, string member)
            => current == null
                ? FirstClickDirection(member)
                : current == ListSortDirection.Ascending
                    ? ListSortDirection.Descending
                    : ListSortDirection.Ascending;

        /// <summary>
        /// Orders two rows by the primary column, then by catalogue size, then by name,
        /// then by id.
        /// </summary>
        public int Compare(VrModSourceRowViewModel? x, VrModSourceRowViewModel? y)
        {
            // The view can hand the comparer nulls during a rebuild; treat them as one
            // bucket rather than letting a comparison throw inside a layout pass.
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;

            var primary = By(PrimaryMember, x, y);
            if (primary != 0)
                return PrimaryDirection == ListSortDirection.Ascending ? primary : -primary;

            // The standing tie-breaks. Each is skipped when it is the primary key
            // itself, since the primary already ran in the user's chosen direction.
            if (PrimaryMember != ListsMember)
            {
                var bySize = By(ListsMember, x, y);
                if (bySize != 0)
                    return -bySize;
            }

            // Same number of listings: alphabetical, and always A-first. Negating this
            // with the primary would make two equal-count sources swap places on the
            // second click of any header, which looks like the table misbehaving.
            if (PrimaryMember != NameMember)
            {
                var byName = By(NameMember, x, y);
                if (byName != 0)
                    return byName;
            }

            // Last resort, for two sources sharing a display name.
            return string.CompareOrdinal(x.SourceId, y.SourceId);
        }

        /// <inheritdoc cref="Compare(VrModSourceRowViewModel, VrModSourceRowViewModel)"/>
        public int Compare(object? x, object? y)
            => Compare(x as VrModSourceRowViewModel, y as VrModSourceRowViewModel);

        /// <summary>
        /// The unordered (ascending) comparison on one member.
        /// </summary>
        /// <remarks>
        /// Never scanned sorts before every scan when the column runs ascending, so the
        /// direction the user picked decides whether "never scanned" ends up at the top
        /// or the bottom; there is no third, hidden placement for it.
        /// </remarks>
        private static int By(string member, VrModSourceRowViewModel x, VrModSourceRowViewModel y)
        {
            switch (member)
            {
                case ActiveMember:
                    return x.IsEnabled.CompareTo(y.IsEnabled);
                case LinksMember:
                    return x.LinksEnabled.CompareTo(y.LinksEnabled);
                case NameMember:
                    // Culture-aware, case-insensitive: this is a name a person reads, not
                    // an identifier, so it follows the rules of the language they set -
                    // and matches how the review dialog orders its text columns, which
                    // come out of SortDescriptions and use the culture comparer too.
#pragma warning disable CA1309 // Use ordinal string comparison
                    return string.Compare(x.DisplayName, y.DisplayName, StringComparison.CurrentCultureIgnoreCase);
#pragma warning restore CA1309
                case LastScanMember:
                    return CompareNullable(x.LastScanAt, y.LastScanAt);
                case ListsMember:
                    return x.ListedCount.CompareTo(y.ListedCount);
                case MatchedMember:
                    return x.MatchedCount.CompareTo(y.MatchedCount);
                case BlockedMember:
                    return x.BlockedCount.CompareTo(y.BlockedCount);
                default:
                    // Unreachable: the constructor rejects unknown members, and
                    // IsSortableMember is what the header wiring checks.
                    return 0;
            }
        }

        private static int CompareNullable(DateTime? left, DateTime? right)
        {
            if (!left.HasValue)
                return right.HasValue ? -1 : 0;
            if (!right.HasValue)
                return 1;
            return left.Value.CompareTo(right.Value);
        }
    }
}
