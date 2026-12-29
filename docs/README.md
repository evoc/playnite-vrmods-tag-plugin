# VRMod Tags — User Manual

**VRMod Tags** is a Playnite add-on that finds VR mods, ports, and conversions
for the games in your library. It matches your games against sixteen
community-curated sources (PCVR Central, MyUEVR, UEVR Hub, UeVR Profiles,
PCVR Gamer, RototRobot VRMods-List, PCVR Mods Installer Hub, CompoundVR,
Mr Survivor VR HUB, UnflatVR, Steam
Curator “UEVR Compatibility”, REFramework, and Flat2VR Studios), plus three
opt-in sources — VorpX, the Steam Curator “VorpX Games” list, and Luke Ross
(R.E.A.L. VR)
— that are disabled by default and stay out of every scan until you enable
them in the settings.
For every match you accept, it tags the game with a set of `VRMod`
category tags — framework and features (UEVR, full motion, 6DOF, controller
support, and so on) — and adds a link, per matching source, to that source's
page for the match, so VR-playable games are always easy to find.

## Quick start

1. **Install** — download the latest release package (`.pext`)
   from the project's GitHub Releases page and double-click it.
   Playnite asks for confirmation and installs the add-on; a
   restart is required (the package is applied on the next startup).
2. **First scan** — Playnite's **desktop app** starts scanning right after the
   restart. (The add-on does nothing in Playnite's
   [fullscreen mode](getting-started.md#fullscreen-mode).)
   When the scan finds matches, Playnite posts a notification —
   the bell in the title bar gets a badge and the panel says:

   ![The VRMod scan notification](img/bell.png)

   "VRMod scan: 382 pending matches. Click to
   review." — clicking it opens the review dialog.
3. **Review** — go through the suggested matches in the review dialog:
   accept the ones that are right, reject the false positives, and
   click **Save**. Accepted games get tagged (and linked), and your
   decisions are remembered — later scans won't ask about them again.

![The review dialog](img/review-dialog.png)

## Pages

| Page | What it covers |
| --- | --- |
| [Getting started](getting-started.md) | Installation, what happens on install and first scan, automatic scans, the plugin's two menus, the bell notification, updating, uninstalling. |
| [Review dialog](review.md) | Every column, the status values, accept/reject, filters, sorting, the columns menu, bulk actions, and resetting all decisions. |
| [Settings](settings.md) | The Sources grid column by column, source health, the fuzzy-match threshold, scan interval, cache duration, the plugin's own update check, its update log, and the Help button. |
| [Tags & data sources](tags.md) | Every tag the plugin can apply, what it means, how a tag comes off again, and the community sources this plugin is built on. |
| [For developers](for-developers.md) | Where the developer documentation lives. |

## Privacy, security and network use

**What it reads.** From Playnite's library database only: game names (for
matching), game IDs, the VRMod tags and links the plugin itself wrote (so
it can skip or clean up its own work), and your accept/reject decisions. It
does not read store logins, other add-ons' data, or anything outside
Playnite's database and its own data folder.

**What it sends.** Nothing about you or your library leaves your PC. It
downloads public mod lists over HTTPS from community-curated catalogue
sites — for example pcvrcentral.com, pcvrgamer.net, uevr-profiles.com and
unflatvr.com — and, separately and optionally, checks for its own updates
on api.github.com and downloads the package from GitHub's release-asset
hosts. Requests carry no User-Agent header at all (the documented stance
is below). Downloaded lists are cached in memory for the configured cache
duration, so most runs make no requests at all; nothing is cached on disk.

The lists themselves are the work of the community curators behind these
sites; this plugin is a reader on top of their curation, and thanks them
for it.

**What it keeps.** Its own add-on data folder only: settings including
your decisions, source health, the update log, and downloaded update
packages. All of it stays on your PC.

**What it writes.** Only `VRMod` tags, category tags and links on your
games — and only for matches you accepted in the review dialog (or, for
previously accepted matches, the auto-apply documented in the settings).
Removals take off only the plugin's own tags and links.

**Treating the sites as untrusted.** Everything read from the sources is
untrusted input that becomes library data, so [SECURITY.md](../SECURITY.md)
is written as a threat model rather than a vulnerability-report policy.
In short:

- One HTTP entry point (`BaseVrModParser.FetchStringAsync`); automatic
  redirects off, hops followed explicitly, capped, and only onto the host
  the plugin asked for.
- `Links` gated by `WebUrl.IsSafeLinkUrl` everywhere one is created or
  merged, so `file:`, `javascript:`, app-URI schemes, `search-ms:` and
  credential-bearing URLs never reach the library.
- Response size, volume and pace capped; downloaded text is never
  executed; release notes are never evaluated as markup; update packages
  are verified by size and SHA-256 before install.
- **robots.txt, the documented stance:** each host's robots file is read
  once per process and its `Crawl-delay` is honoured as a minimum spacing
  between requests (capped, so one slow host cannot stall a scan). Path
  rules (`Disallow`) are read as information about a site's intent and
  deliberately not enforced: those records are written for generic search
  crawlers, and enforcing them would silently switch sources off.
  Requests carry no User-Agent, so per RFC 9309 only records written for
  `User-agent: *` apply; where applicable records disagree, the largest
  delay wins.

**Supply chain.** Releases are reproducible and gated: committed package
lockfiles with SHA-512 content hashes, locked-mode restore in CI,
vulnerable-package and code-analysis gates that run before a tag exists,
and a release workflow that refuses to publish if any gate fails.
