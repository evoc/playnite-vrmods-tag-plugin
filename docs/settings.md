# Settings

The settings page lives in Playnite's **Add-ons** window (press
**F9** or use the **Add-ons** toolbar icon), under **Extensions
settings** → **Metadata Sources** → **VRMod Tags**. Playnite's
main **Settings** window does *not* contain add-on settings —
if you don't see the plugin there, you're in the wrong window.

![The settings page in Playnite's Add-ons window: the page header, the scan
actions and the Sources table - sorted by default, with the opt-in sources
unchecked and sunk to the bottom. The scan settings and Plugin updates groups
below the table are documented in their own sections further down](img/settings.png)

## Top of the page

- **Games with VR mods: N** — how many games in
  your library currently carry a `VRMod` tag.
- **· blocked: N** — how many source listings you blocked with **Block this mod**
  ([review dialog → Blocking a listing you do not own](review.md#blocking-a-listing-you-do-not-own)).
  It counts listings, not games, and it is a different kind of number from the one
  beside it: it says what the sources stopped offering, not what your library gained.
  Unblock them from the dialog's **Blocked** status filter.
- **Full Scan** — checks every enabled source and re-applies what your saved
  decisions back, without a dialog (the fast "update my tags" action). Pairings
  you never decided are not applied by it; they wait in the review dialog. When
  it cannot start (another scan is still running, or no source is enabled) or
  does not finish, a window says so; `extensions.log` holds the cause.
- **Review VR Mods** — opens the review dialog for every matched game
  (new and already-decided) so you can review or change your decisions.
  It opens instantly from the data of your last scan — it does not
  rescan. Only when no scan data is available yet (right after Playnite
  started, before the first scan finished) it runs a scan first. When
  nothing in the sources matches a game of yours, a window says that
  instead of an empty dialog.
- **Help** (top right) — opens the user manual that ships inside the installed
  package, so the documentation always matches the version you have installed.

## Sources

One row per data source. Click a column header to sort by that column, and click
it again to run it the other way; whichever column the table is ordered by is the
one marked. Before you touch anything the table is already
sorted: the sources you have enabled come first, and inside each group the one
listing more mods comes first — which puts the opt-in sources together at the
bottom instead of dotted between the active rows. The listing count also breaks
ties on every other column: a tie there has no natural order, and without a rule
it would fall back on the order the plugin happens to register its sources in.
Sources with the same number of listings are then alphabetical by name, A to Z —
the one tie you can see and check for yourself; that stays A to Z whichever column
you clicked and whichever way it runs, so two rows never swap for no reason.
Switching a source off leaves its row where it is until the next sort — click a
header, or reopen this page.

| Column | What it does |
| --- | --- |
| **Active** | The checkbox enables the source for matching. Unchecking it asks whether to also remove the tags that came from it (tags shared with other sources are kept). |
| **Source** | The source name — click it to open the source's website. |
| **Links** | The per-source link toggle: when an accepted match from this source is saved, the game gets a link to the source's page for it (or to the source's own site when it has no per-game page) in its **Links** section. Links follow the match: added when you accept, removed again if the match is later rejected, reverted to pending, the source is disabled, or this toggle is switched off. |
| **Last scan** | Health and time of the last scan. Green = healthy, orange = "No data" (the source answered normally but listed nothing), red = failed (a network error — timeout, DNS, refused connection — or the source returned an HTTP error status such as 404 or 503), gray = **Never scanned** (no scan has run in this Playnite session yet — e.g. an opt-in source that is still disabled). Hover the value for the full status. |
| **Lists** | How many games the source lists. |
| **Matched** | How many games have an *accepted* match from this source (pending and rejected don't count). |
| **Blocked** | How many of this source's listings you blocked with **Block this mod**. They are still counted in **Lists** — a block changes what the plugin offers, not what the source publishes — and they stop offering suggestions from the next scan. A blocked listing the source no longer offers disappears from this column by itself, on the next scan that reads the source successfully. |
| **Log** | A **Last run** button that opens a small dialog with this source's last scan: when it ran, the result (green = success, orange = "No data", red = failed — with the failure reason on the line directly below it: HTTP status code with its text (e.g. "HTTP 404 (Not Found)"), "request timed out after 30 s", or the socket error; transient failures — a refused or reset connection, a timeout, or HTTP 5xx / 429 — are retried automatically, up to 3 attempts with a short pause, each one recorded in the debug log, and a failure that still persists after all of them is named as such in the error line ("… (still failing after 3 attempts)")), how many entries it listed, how many of those carry tags / a source deep link (what the run *found*, independent of matching and apply), and a multiline, selectable **debug log** of the run (every web request with its HTTP status, per-game extraction problems, and what the apply phase actually applied — 0/0 when nothing was). Log and error are selectable so you can copy them. The data is in-memory, so it resets when Playnite restarts (a failed source re-fails on the next scan). A source with no scan yet in this session opens a short dialog that says so — "This source has not been scanned yet" — instead of a window with nothing in it. |

A source that fails (red) never takes other tags down with
it: the scan continues for the healthy sources and skips
removing any stale tags and any stale source links that scan, so
nothing is lost while a source is down. The next healthy scan
restores normal cleanup. What the healthy sources found is still
applied — see [when a source is down](getting-started.md#when-a-source-is-down-or-you-cancel-a-scan).

**VorpX**, **Luke Ross (R.E.A.L. VR)** and **Steam Curator "VorpX Games"**
are **opt-in** sources: they are **disabled by default**, so on a fresh
install their **Active** checkbox is unticked and they are not scanned — or
even fetched — until you enable them. They are capability/author lists rather
than general mod catalogs: VorpX is a single paid VR-driver product (its
"catalog" is the static list of games it supports), R.E.A.L. VR is one mod
author (the source is the publicly listed subset of his games; the full list
is Patreon-gated), and the curator list restates VorpX — only 17 of its 97
games are ones no other source has, and it is an archive rather than a feed.
That is a changed default, not a changed setting: a saved settings file wins,
so if you had one of these ticked, it stays ticked. Ticking **Active**
includes the source in the very next scan; **Save** keeps it enabled across
Playnite restarts. While disabled, the row reads **Never scanned** with 0
lists / 0 matched, and the source takes no part in startup, scheduled, or
**Full Scan** runs.

## Scan settings

- **Fuzzy match threshold** — how confident a name match
  must be to count as a match. Lower = more matches to
  review; 100% = exact names only. The default is 80%.
- **Scan interval** — how often Playnite automatically re-checks every enabled
  source for new VR mod listings. A preset ladder from 15 minutes to 30
  days, plus **Never**. The default is 7 days. Only runs while Playnite's
  **desktop app** is open — closing it stops the schedule; a scan runs on next
  startup, and none in [fullscreen mode](getting-started.md#fullscreen-mode).
- **Cache duration (minutes)** — how long a downloaded source
  listing is kept before the next scan re-downloads it (60 = 1
  hour). The default is 10. Used by every scan (startup + scheduled +
  single-game on install), which only run while Playnite's desktop app is open.

## Plugin updates

![The Plugin updates group: the automatic check toggle with its explanation, and
the Manual check row holding Check now and Update log](img/plugin-updates.png)

- **Automatic check → Tell me when a new version of VRMod Tags is out** —
  after a background scan (the one at Playnite startup, or the scheduled
  one) the plugin also looks at its own releases. When a newer version is
  out you get a notification in Playnite's bell, and clicking that
  notification opens the same window the button below opens. The check
  only asks GitHub which versions exist: it never downloads or installs
  anything on its own. On by default; switching it off leaves the check
  below working.
- **Manual check → Check now** — opens the update window straight away.
  It shows the version you have installed, the newest published version,
  and the change messages of every version in between. Its action button
  downloads that release — checking its size and its published checksum
  first — and hands it to Playnite, which then asks you to confirm and to
  restart: the same confirmation you get when you double-click a `.pext`
  yourself. While a check or a download runs, **Cancel** stops it, and
  **Open releases page** shows the same notes in your browser. See
  [getting-started.md](getting-started.md#updating).
- **Manual check → Update log** — opens the plugin's own record of its
  updates: one line per step (a check and what it found, a download with its
  size and whether its checksum verified, the hand-off to Playnite, a
  cancellation), oldest first. From there you can **Copy** the whole thing, **Open
  in editor**, or **Delete log**. It is a plain text file in the plugin's data
  folder (`update.log`), separate from Playnite's shared `extensions.log` on
  purpose: that one holds every other extension's lines and Playnite rotates it
  by size without asking, so it is neither filtered nor deletable by us. The same
  lines still go to `extensions.log`.

![The update log window: one entry, its count in the status bar, and the
Copy, Open in editor and Delete log buttons](img/update-log.png)

The figure leaves out the window's header line, which names the full path of
`update.log` — that path is different on every machine, so it is worth seeing in
the window rather than here.

Playnite's own "some add-ons have updates" list cannot show this plugin:
that list contains only the official add-on database, and submissions
there are on hold until the new portal ships. So the plugin checks its own
releases instead — and Playnite still does the installing.

The downloaded package is kept in the plugin's own data folder and deleted
on the next Playnite start, once the new version is installed. On that first
start the plugin also reports the outcome once in Playnite's bell — that the new
version is running, or that the downloaded update has still not been installed —
and clicking it opens the update log. Otherwise it stays quiet.

See [getting-started.md](getting-started.md#updating).
