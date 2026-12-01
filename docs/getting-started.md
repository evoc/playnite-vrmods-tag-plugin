# Getting started

## Installing

1. Download the latest release package (`VRMod.Tags-<version>.pext`)
   from the project's GitHub Releases page. The name GitHub
   serves the download under is spelled with a dot, not a space.
2. Double-click the package. Playnite registers itself as the handler
   for `.pext` files, asks for confirmation, and installs the add-on.
3. Restart Playnite — the package is applied on the next startup.

You'll find the plugin's settings page in the **Add-ons** window (press **F9**
or click the **Add-ons** icon in Playnite's toolbar) under
**Extensions settings** → **Metadata Sources** → **VRMod Tags**.

> **Note:** this is *not* Playnite's main **Settings** window. Add-on settings
> are not listed there — the only place to configure this plugin is the
> **Add-ons** window.

## What happens on install and on the first scan

Installing the add-on doesn't change anything in your library yet.
As soon as Playnite's **desktop app** starts with the add-on installed, it runs
a scan:

- It downloads the listing of every **enabled** source (the
  first run does the downloads; afterwards each listing is cached
  for the duration you configure, so normal starts are fast).
- It matches every listing against your library. Matching is
  exact first (a Steam App ID match is preferred whenever the
  source has one), then by normalized game name with a similarity
  threshold (the default is 80% — see [Settings](settings.md)).
- Nothing is written to a game before you agree to it. An exact match (score
  1.00) arrives in the review dialog already marked as a yes, so confirming it
  is one press of **Save**; everything else starts as **Pending**. A pairing you
  have not saved gets no tags and no link.

When the scan finds matches, Playnite posts a notification —
the bell in the title bar gets a badge and the panel says:

![The VRMod scan notification](img/bell.png)

"VRMod scan: 382 pending matches. Click to review." Every notification
is **clickable**: new pending matches — or tag changes on matches
you already saved — open the review dialog. A scan that finds nothing
new posts no notification at all — the per-source status in the
settings page says what happened (e.g. a source that returned no data).

## Automatic scans

The plugin scans automatically:

- **at desktop-app startup**,
- **when you add a game to your library** — that game is scanned in the
  background, with no window: the tags your saved decisions back are written,
  and a pairing nobody was asked about is left alone until you review it,
- **on a schedule you configure** — the default
  is every 7 days; see [Settings](settings.md).

What a scan does does not depend on what started it: a pairing you **accepted**
gets its tags and its link, a pairing you **rejected** gets nothing, and a
pairing nobody has been asked about gets nothing either — it waits in the review
list. A tag therefore always means "you agreed to this mod for this game".

The startup and scheduled scans report their findings in the bell; clicking it
opens the review dialog — the pending matches, or every matched game when your
saved matches picked up tag changes. A scan that finds nothing new stays silent,
and the per-source status on the settings page says what happened. The new-game
scan posts no bell: reach the result yourself with the game's own menu (see
[Menus](#menus)) or the review dialog.

You can also open the review dialog any time from the settings page: the
**Review VR Mods** button opens it directly from the data of your last scan
(without rescanning) — with every matched game (new and already-decided), so you
can review or change your decisions; the **Full Scan** button rescans every
enabled source and re-applies what your saved decisions back, without a dialog —
the fast "update my tags" action. Pairings you never decided are not applied by
it; they wait in the review list.

## Fullscreen mode

The add-on works in Playnite's **desktop app** only. Start Playnite in
**fullscreen** mode and it stays inactive: no startup scan, no scan schedule, no
**VRMod Tags** menus, no dialogs.

That is deliberate. Fullscreen loads add-ons the same way the desktop app does,
so the add-on used to run its whole startup scan there and offer **Scan...** —
while fullscreen shows no tags at all. It spent your startup producing something
you could not see, and the windows it opened were built for a mouse on a screen
driven by a controller. Games added while in fullscreen are picked up by the next
desktop-app start, which is also the first moment their tags can appear.

Playnite gives add-ons no switch for this: an add-on is loaded in both modes
(only *themes* come in desktop and fullscreen variants), so the add-on declines
fullscreen itself. When that happens, one line in Playnite's `extensions.log`
says so.

## When a source is down, or you cancel a scan

A scan that cannot reach one of its sources does not stop. The sources that
answered are matched and applied as usual, so the mods you already agreed to keep
their tags and their links. What such a scan will not do is take anything off:
removing tags and links happens only after a scan in which every enabled source
answered. Otherwise a site being offline for an afternoon would read as "these
mods no longer exist". The next scan where everything answers does the cleanup it
skipped. The failed source is the red row in the [sources
list](settings.md#sources); its **Last run** button names the reason.

Cancelling is a different thing. The progress window of a manual scan (**Scan...**
in the Extensions menu, **Full Scan** in the settings page) has a **Cancel**
button. Cancel while the sources are still answering — the long part of a scan —
and it stops before writing anything: no tags, no links, no review dialog, and
whatever earlier scans applied stays as it was. That is the one point where a
cancel is looked for, so once every source has answered the scan finishes its
local work and writes what it found; a click after that cannot take it back. The
automatic scans (startup, schedule, a new game) have no window, so there is
nothing to cancel.

## Menus

The plugin adds two submenus to Playnite, both titled **VRMod Tags** — one under
the main menu's **Extensions**, one in the context menu of a game or selection.
Neither appears in [fullscreen mode](#fullscreen-mode), where the add-on does
nothing at all.

Anything you start from these menus answers in a **window**: a menu closes the
moment you click it, so a result with nothing else on screen to carry it would
never arrive. The bell is reserved for the scans you did not start — startup,
the schedule, a new game (see [Automatic scans](#automatic-scans)). When
something did not work, the window says so and the cause is in Playnite's
`extensions.log`, next to `Playnite.dll`.

### Extensions → VRMod Tags

- **Scan...** — scans the whole library and ends in the review dialog, showing
  every matched game: what this scan found, your accepted and rejected pairings,
  and everything still waiting for you. When no mod in the sources fits any game
  in your library, a window says that instead of an empty dialog; when the scan
  does not finish, the window says so, and `extensions.log` holds the cause.
- **Settings...** — opens this plugin's page in the **Add-ons** window (see the
  note under [Installing](#installing): add-on settings are not in Playnite's
  main **Settings** window).

![The Extensions menu with the plugin's Scan and Settings items](img/extensions-menu.png)

### Right-click a game → VRMod Tags

The labels count your selection, so a multi-selection reads "these 4 games"
where one game reads "this game".

- **Check this game for VR mods...** — scans only the selected games and opens
  their review list. Always offered. When those games have no mod, it says so in
  a window rather than a bell; and when a scan is already running (or no source
  is enabled) it says the scan did not start, rather than opening an empty
  window.
- **Reset my decisions for this game...** — offered when the plugin holds a
  saved decision (accepted, rejected, or merely asked) for at least one selected
  game. It forgets those decisions *and* removes the tags and links they had put
  on those games, in one action, so a game keeps nothing the plugin no longer
  stands behind. The next scan offers the mods for review again — which makes
  this also the way back from a reject.
- **Reject all assigned VR mods on this game...** — offered when the plugin
  holds an accepted pairing for at least one selected game. The mods assigned to
  those games are refused: their tags and links come off now, and the plugin will
  not offer them again. Other mods that fit the game are still suggested — the
  veto is per mod and per game, not a ban on the game.

The last two ask for confirmation first, and the confirmation says what will be
removed and how to undo it. Neither one touches a tag the plugin did not add: your
own tags and links stay yours. Every route by which a tag comes back off — the
two above, the review dialog, a source you switch off, and what a full scan does
when a mod's listing disappears — is in
[Tags & data sources](tags.md#how-a-tag-comes-off-again).

The menu items appear only where they can do something — which is why a game with
no VR mod of yours in it shows only **Check this game for VR mods...**.

![A game with no VR mod of yours: the plugin's submenu holds only the check](img/game-menu.png)

One
state asks for that separately: a game tagged by an **older** version of the
plugin, which could tag a match it had never asked you about, carries tags with
no saved decision behind them. For such a game the two decision items do not
appear, because there is no decision to reset or refuse; **Check this game for VR
mods...** lists it, and deciding its row in the dialog gives it a decision — from
then on the menu treats it like any other game. The current version never
creates that state.

Everything a menu does to one game, the review dialog does to a whole set at
once — see [Review dialog](review.md).

## Updating

Playnite's own "some add-ons have updates" list cannot show this
plugin. That list is built from Playnite's official add-on database,
and submissions there are on hold until the new portal ships — so the
plugin is not in it, and no plugin can add itself. Instead the plugin
checks its own releases, and Playnite still does the installing.

Two ways to hear about a new version:

- **Automatically.** After a background scan (the one at Playnite
  startup, or the scheduled one) the plugin also looks at its own
  **Releases** page. When a newer version is out, a notification
  appears in Playnite's bell. Clicking it opens the update window.
  This does not download or install anything by itself, and you can
  switch it off in the settings (see
  [settings.md](settings.md#plugin-updates)).
- **When you ask.** In the plugin's settings, **Check now** opens the
  same window straight away. The **Update log** button beside it opens
  the record of what the plugin has done about updates so far.

That window shows the version you have installed, the newest published
version, and what changed between them — the release notes cut down to
their change messages, so the parts a release writes for itself
(comparison links, the list of merged pull requests, checksums) do not
fill the box. If you skipped more releases than fit, the last line says
how many were left out and points at the **Open releases page** button,
which lists every one of them.

Four controls, and only one of them changes anything:

- **Open releases page** — opens this release in your browser. Read the
  notes there, or install from there. Never touches your installation.
- **The action button** — downloads the newest release. Its caption is
  always what is happening right now: `Checking…`, `Check again`,
  `Up to date`, `Download 1.5.1 (2.0 MB)`, `Downloading… 40%`,
  `Opening Playnite…`. Playnite then asks you to confirm and to restart,
  exactly as if you had double-clicked the package yourself. Nothing is
  installed before you confirm, and the plugin cannot restart Playnite
  for you.
- **Cancel** — shown only while a check or a download is in flight. It
  stops that request, a half-downloaded file is thrown away, and the
  window stays open with the answer it had before.
- **Close** — closes the window. Anything still running stops with it,
  and a package that finished after you left is deleted instead of being
  quietly queued for install.

Before the package reaches Playnite it is checked: its size has to be the
one GitHub reported, and its SHA-256 has to match the one the release
publishes. A file that matches neither way is deleted, and the window
says so — the comparison is what proves the download is the file this
release published, and a release that publishes no checksum (the older
ones do not) is handed over with that said out loud instead.

Every update step is also written to a log of the plugin's own. Open it with
**Update log** in the settings, or by clicking the notification that follows an
update. It is a plain text file
(`%APPDATA%\Playnite\ExtensionsData\<plugin id>\update.log`), one line per
step, oldest first:

```text
2026-11-30 12:50:42|INFO|update check: installed 1.2.0, newest 1.5.1, 7 release(s) to fetch
2026-11-30 12:51:13|INFO|downloaded VRMod.Tags-1.5.1.pext (2,072,252 bytes); sha256 c4937f2b… matches the digest this release publishes
2026-11-30 12:51:15|INFO|handed the update package to Playnite for installation
```

The window shows those lines and offers three things. **Copy** takes the whole
log, and it reports "copied" only after reading the text back out of the
clipboard — so what you paste is known to be what was logged. **Open in editor**
hands the file to whatever your machine uses for `.log`. **Delete log** asks
first, then removes the file.

Why the plugin keeps its own file rather than pointing you at Playnite's
`extensions.log`: that one holds every other extension's lines as well, and
Playnite rotates it by size without asking a plugin — on a full scan it fills
within minutes, so the record of your update would be gone by the time you went
looking for it. And deleting it would delete other extensions' history, which is
not this plugin's to delete. The same sentences still go to `extensions.log` for
anyone reading the update alongside the rest of the plugin.

After Playnite restarts, the plugin reports the outcome in the bell, once: that
the new version is installed, or that the downloaded update has still not been
installed (its restart was declined, or Playnite's installer refused the
package). Clicking either one opens the log. On every other start, when nothing
landed and nothing is waiting, it says nothing.

You can always do it the old way: download the new `.pext` from the
releases page and double-click it — the same flow as the first install.

The downloaded package is kept in the plugin's own data folder
(`%APPDATA%\Playnite\ExtensionsData\<plugin id>\updates\`) rather than
in Playnite's temporary directory, and it is deleted on the next
Playnite start, once the new version is installed. Uninstalling the
plugin removes whatever is left there.

Your settings and your saved decisions survive the update.

## Uninstalling

Remove "VRMod Tags" from Playnite's **Add-ons** window, then restart Playnite.
The plugin detects the queued uninstall as Playnite shuts down and removes
everything it can still recognise as its own: all `VRMod*` tags from your games,
the source links it added, the `VRMod*` tag definitions, and its own settings
file. Playnite then deletes the plugin files on startup.

The plugin keeps its own record of the links it added, so they are removed even
from games that no longer match any source any more — you do not have to clean up
links behind mods that were taken off a source's list.

One case can still leave a link behind: a link that carries the name of one of our
sources but points at a site that source does not publish from. That is
indistinguishable from a link you typed yourself, and guessing would mean deleting
something you made. Delete it on the game's **Links** section if you want it gone.
