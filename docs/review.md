# Review dialog

The review dialog is where you decide which
suggested matches are right. You open it:

- from the **Review VR Mods** button on the settings page — without rescanning
  (it uses the data of your last scan), it lists every matched game (new and
  already-decided), pending first, so you can review or change your decisions;
- from the bell notification — the pending matches when there are new ones,
  or every matched game when your saved matches picked up tag changes (a scan
  that found nothing new posts no notification at all);
- from **Extensions → VRMod Tags → Scan...** — a full scan first, then this
  dialog with every matched game;
- from a game's context menu, **VRMod Tags → Check this game for VR mods...**
  — a scan of the selected games only, then their rows. Both menus are in
  [Getting started](getting-started.md#menus).

![The review dialog](img/review-dialog.png)

## Columns

| Column | What it shows |
| --- | --- |
| **Status** | The decision for this match: **Saved** or **New** (accepted), **Rejected** or **Rejected (new)**, **Suggested**, or **Pending**. A pairing the rules merely suspect — above the threshold but outside the listing's best-name family — arrives as **Pending** carrying a candidate rank, so one scan shows every candidate and you decide by saving, rejecting or blocking; nothing is tagged until you accept it. The status is *italic* while the decision has not yet been saved to your library. |
| **Source** | Which source the match came from. |
| **Source Entry** | The entry in that source's listing. |
| **Game** | The game in your library the entry matched. When the same title is in your library more than once (for example imported from Steam and from Epic), each import is its own row, shown with its store name in brackets. |
| **Score** | Match confidence — 1.00 means the plugin is certain about the pairing: either the two names match exactly (accepted by default), or the listing and the game publish the same Steam App ID (shown as **Pending** for you to decide — see "Matches by Steam App ID"). |
| **Saved at** | When the state this row reports was saved: a pairing's decision, or — on a blocked listing's own line — the day you blocked it. Hidden by default — enable it via the **Columns…** menu. |
| **Tags** | The tags the game gets when you accept: the `VRMod` umbrella tag plus the category tags. Italic with an "↑" marker when the source's tags changed since you last accepted. |
| **Changed** | Flagged when the source's tags changed since your last acceptance (for example, 6DOF support added to the listing later). Tick **Changed only** to filter to just those rows. |
| **Link to Mod** | The "↗" button opens the mod page for that entry in your browser. |

## Suggested rows

A **Suggested** row is a source listing and a library game where **one
name is the other name with words added**: *Morrowind* against *The Elder
Scrolls III: Morrowind GOTY Edition*, *Trine 2* against *Trine 2: Complete
Story*, *We Were Here* against *We Were Here Together*. The words in common
line up in order, and what is added is either re-release packaging (`GOTY`,
`Complete Edition`, a franchise prefix) or wording the name rules cannot judge.
The plugin never tags such a pairing on its own, because "is this the same
product or a different release of it" is your call, not a string metric's.

A disagreement is **not** suggested. If the two names carry different numbers
(*Age of Wonders 3* against *Age of Wonders 4*) or disagree about an edition
word, the pair is refused and never reaches the review grid at all — those rows
would be noise, and a wrong Accept there would write tags for the wrong game.

When several library games could fit one listing, **every** candidate the name
rules can offer is shown — not a first two — ranked with the strongest pairing
first: re-release packaging before wording the rules cannot judge, then the
longest unbroken run of shared words, then the fewest words left over on either
side. The **Score** number is not that ranking — *Morrowind* against *The Elder
Scrolls III: Morrowind GOTY Edition* scores 0.20 and is the strongest of those
two facts, which is why the number is shown as information rather than used to
decide what you are offered, or in what order.

- Hover the **Status** cell to read the reason and the rank: which words
  of the listing name the game name contains, which words of
  the game name are left over, whether a number disagrees, and where the
  row sits in its listing's candidate list (**candidate 3 of 8**). The grid
  sorts by column, so the rank the search decided lives in the tooltip.
- Accepting the row records the pairing by name. Every later scan then
  matches that listing to that game whatever either is called — for that
  listing and that game only, so a sibling sequel is not dragged in.
- Suggestions are never applied by a scan, and they are never counted
  as matches. Accept one and the tags appear at the next save.

## Matches by Steam App ID

Some listings say which Steam product they are for, and some library
games do too: a Steam import carries its product id, a listing from Steam
Curators or PCVR Central carries one, and both sides of a pairing can
therefore point at the same Steam App ID even when their names share
nothing — a listing called *Trageous Hallows* and a library game called
*Outlast 2*, both publishing 2521050. Those pairings are real matches
and they arrive as **Pending** rows at score 1.00: the App ID proves
which product the listing is for, not that you want this mod on it.
Nothing is tagged until you Accept the row, and a pending row keeps a
game's existing tags from being cleaned up as stale while you decide.

A listing and a game that publish **different** Steam App IDs are not
matched, even when their names are identical — *Resident Evil 4* (434120)
and the library's *Resident Evil 4* (2443190) are two products. If the names
argue for the pairing it still shows up as a **Suggested** row, flagged
with the disagreement and ranked last, so you can settle it yourself.

A side that says nothing is not a refusal. Listings from
sources that publish no App ID at all, and library games
with no Steam link, match by name exactly as they always did.

## Making decisions

- **Double-click a row** to cycle its status: Pending → Accepted → Rejected.
- **Right-click a row** for the row menu:
  **Accept**, **Reject**, **Set to Pending**, and **Block this mod** (or
  **Unblock**, on a row that is already blocked).

  ![The row menu](img/row-menu.png)
- **Keyboard** (with the list focused): **Enter** accepts the
  row, **R** rejects it, and **P** sets it to Pending — handy
  for reviewing row by row with the arrow keys. **Ctrl+S**
  saves (the **Save** button is no longer the Enter default).
- **Alt accelerators** (from anywhere in the dialog): **Alt+F** the filter
  box, **Alt+T** the time window, **Alt+S** the status menu, **Alt+C**
  the columns menu, **Alt+H** the help, and **Alt+A** / **Alt+R** accept
  / reject directly (the selected rows, or every row the filters are showing
  when none are selected). Each control also shows its accelerator in its
  tooltip.

- **Bulk buttons** (bottom right): with no row selected, **Accept All**
  / **Reject All** act on the rows the filters are showing. A row hidden by
  the filter box, the status menu, the time window or **Changed only** keeps
  the status it already has, and the caption counts both halves
  (**Reject 12 shown · 118 keep their status**). With one or more rows
  selected they become **Accept Selected** / **Reject Selected** and act on
  the selection alone.
- A decision you change in the dialog is *italic* in the **Status** column
  until you click **Save** — **Save** persists every changed decision to
  your library (tags and links are applied), **Cancel** closes the dialog
  and discards the unsaved changes. **Save** is disabled while everything
  is already saved. The **×** in the title bar also closes without saving.
- One game can appear as **two rows** when two sources list something for it —
  PCVR Central and CompoundVR, or UnflatVR and CompoundVR both reporting a Quest
  build. That is intended: a decision belongs to one source's listing paired with
  one game, so each row keeps its own source and its own link to the mod page.
  The tags do not multiply. Accepting both rows adds `VRMod Quest` once, and it
  stays until no source backs it any more.
- A source can also stop listing something. CompoundVR no longer offers a card it
  classifies as a natively-VR product — a game that shipped in VR, rather than one
  the modding scene made reachable in VR (measured on 2026-11-18: 213 of its 565
  cards). Its row is gone, so there is nothing to review. When another source still
  lists the game, its rows and tags are untouched: that is the union above working
  as intended, and it is why one source going quiet is not a loss. When nothing
  else lists it, the plugin's own tags come off and the decision you made
  about that pairing is cleared with them — so if a mod for that game ever
  appears, you are asked again rather than having it applied on an old yes.
  **The link is usually the one thing that stays.** The plugin recognises a link
  of its own by the source page behind it; with no source listing that card any
  more, there is nothing left to recognise it by, and it will not guess and
  delete a link you might have added yourself. Remove it on the game's **Links**
  section if you want it gone. The exception is a link the plugin knows it wrote
  and no longer writes: when we change where a source's links point, the old
  links come off on the next scan, because the plugin states in its own code
  which rows its earlier versions wrote.
- The library menu offers the same decisions one game at a time: a game's
  right-click menu → **VRMod Tags** → **Reset my decisions for this
  game...** or **Reject all assigned VR mods on this game...**. What each
  of them does to the tags and links — in this dialog and in that menu —
  is in [Tags & data sources](tags.md#how-a-tag-comes-off-again).

The dialog is a normal Playnite window: it can be
minimized, maximized, and resized from the edges.

## Finding rows

- **Filter** box — text filter over the list.
- **Time** filter — All times / Last hour / Last day / Last week / Last month.
- **Status** filter — show only rows with the chosen decision.
  The dropdown lists **Pending** / **Accepted** / **Rejected** / **Blocked** /
  **Unblocked** (tick several for a union); **Pending only** and **Show all** are
  one-click shortcuts. "Status: all" (nothing ticked) shows everything.
- **Changed only** — show only rows whose
  tags changed since your last acceptance.
- **Sorting** — click a column header to sort by it.
- **Columns…** menu — show and hide columns; a
  column can be reordered by dragging its header.

  ![The Columns menu](img/columns-menu.png)

## Blocking a listing you do not own

A source lists mods for games you will never own, and no amount of rejecting
changes that: the listing is still there next scan. **Block this mod** is the
stronger answer — it tells the plugin to stop offering that listing, and the
answer is remembered until you lift it or the source stops publishing it.

- **It is about the listing, not the game.** A block belongs to one source's
  listing. The same game listed by another source is untouched.
- **It applies from the next scan**, not while the dialog is open — a scan
  decides what is offered, and this dialog shows the result of the last one.
  Save closes the dialog; `extensions.log` records what will change on the next
  run. Nothing flickers in the grid, because nothing has changed yet.
- **It removes no tags and no links.** A block says "stop offering this", not
  "take what you already applied back". If you also want the pairing taken off,
  the row menu's **Block this mod** asks — only in that case, and only about the
  rows you selected: it offers to revert the accepted mapping as well, which is
  what removes the tags and link. ([Tags & data sources → How a tag comes off
  again](tags.md#how-a-tag-comes-off-again).)

  ![Blocking asks before removing tags](img/block-confirm.png)
- **A block is not blind.** A blocked listing keeps offering a pairing when
  the pairing carries exact evidence that it is the same product — the same
  name, or a shared Steam App ID. New information outranks an old guess; you
  can still reject it row by row. A merely-similar score is not information,
  and that is what a block silences.
- **A blocked listing gets a line of its own**, and its pairings keep
  theirs. The listing's line reads **Blocked** in the theme's muted colour,
  carries the day you blocked it in **Saved at**, and is what **Unblock**
  lifts. Under it, a pairing that survived the block reads what it decided —
  *Saved*, *Pending* — with the day it was decided. Two facts, two lines: one
  status cell can only say one thing, and while the block shared a line with
  the pairing it was neither visible nor reachable to undo.
- **Every route to the grid shows them** — the full review, and **Check this
  game for VR mods…** from a game's own menu alike. That per-game dialog is
  narrowed to the games you selected, and a blocked listing shows its line
  there whenever one of its pairings survived the narrowing; a block for a
  listing none of those games touches stays in the full review, where it
  belongs.
- **Blocked lines follow the sort you pick.** Sort by **Source entry**, by
  game or by date and they sit wherever their own text puts them, mixed in
  with everything else. Only the default order — and clicking **Status** —
  groups rows by state, and there **Blocked** comes last, under the rows still
  waiting for you. The **Status** filter answers **Blocked** with the
  listing's line *and* the pairings under it: that is the pair of lines you
  came to look at.

  ![A blocked listing, its line and its pairing](img/blocked-row.png)
- **Blocks expire on their own** when the source, read successfully, no longer
  offers the listing. Blocking a mod that left the catalogue is a block with
  nothing to block. A source that failed to load, or that is disabled, proves
  nothing and expires nothing.
- **Reset all decisions clears your blocks too.** That action means "ask me about
  everything again", and a block is an instruction not to be asked.

Blocked listings are counted on the [settings page](settings.md#sources) — in
total, and per source.

## Reset all decisions

**Reset all decisions** (bottom left) clears every decision so
all matches are reviewed again. It asks what to do with the tags:

- **Reset only** — keep the tags already applied to your games;
- **Reset and remove tags** — also remove every `VRMod*` tag from your library.

This is the library-wide hammer. To undo **one game**, use that game's
right-click menu instead — **Reset my decisions for this game...** or
**Reject all assigned VR mods on this game...**, both under **VRMod
Tags** ([Getting started → Menus](getting-started.md#menus)).
