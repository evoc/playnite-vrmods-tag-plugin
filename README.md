# Playnite VR Mods Tag Plugin

**VRMod Tags** is a Playnite add-on — a metadata provider — that finds
VR mods, ports and conversions for the games already in your library.
It reads community-curated sources, matches their listings against
your games, and asks you about the pairings it finds: nothing is tagged
until you accept it. Accepted games get a set of `VRMod`
category tags — the framework the mod runs on and the features it adds (UEVR,
full motion, 6DOF, controller support, and so on) — plus a link, per matching
source, to that source's page for the match, or to the source's own site when
it has no page of its own for the game.

The whole loop in one picture — the game before the plugin, the check in
progress, and the same game enriched with `VRMod` tags and source links:

![The scan and the enriched game view](docs/img/quake-enrichment.gif)

> **AI disclosure.** This add-on was built with the help of an AI coding
> agent (pi) running local open-weight models on the owner's hardware
> (inference via llama.cpp and Strata, weights from Qwen and Meta's Muse
> Glimmer). The owner set the goals, made the design decisions, tested
> every change on a real Playnite library, and reviewed and approved
> every change. Please review it with that in mind, and report anything
> that looks wrong.
>
> Thanks to the free and open software behind this: pi, llama.cpp,
> Strata, Qwen (Alibaba) and Muse Glimmer (Meta) — and everyone involved.

## Features

- **Tags and links for what you accept** — `VRMod` plus category-specific tags (UEVR,
  Depth3D, REFramework, and the source's own framework and status
  vocabulary), and a `Link` pointing at the source that published the match — its
  page for that game, or its site when it publishes no page for the game.
- **Sixteen community sources** — thirteen enabled by default: PCVR Central,
  MyUEVR, UEVR Hub, UeVR Profiles, PCVR Gamer, RototRobot VRMods-List, PCVR
  Mods Installer Hub, CompoundVR, Mr Survivor VR HUB, UnflatVR, Steam Curator
  "UEVR Compatibility", REFramework, Flat2VR Studios. Three are opt-in and
  stay out of every scan until you enable them: VorpX, Luke Ross (R.E.A.L.
  VR), and the Steam Curator "VorpX Games" list, which went opt-in on
  2026-12-06 because it restates VorpX. Each source is individually
  toggleable, and the settings page shows each one's health and last
  result.
- **Matched by Steam App ID as well as by name** — when a listing and a library
  game publish the same Steam product id they pair even if their names share
  nothing; when they publish different ids, a pairing the names would have made
  is refused. A library game named *Game Complete Edition* is also looked up as
  *Game*, because the re-release words at the end of a name say which copy it
  is, not which product. A match resting on the App ID alone is a Pending row
  for you to decide, never a tag applied on its own.
- **A review dialog for every pairing it finds** — filter,
  sort, accept, reject, bulk actions, column control, open the mod page.
  Nothing reaches your library before you save it; an exact-name pairing simply
  arrives pre-ticked as a yes. Statuses are Saved/New (accepted), Rejected,
  Suggested and Pending.
- **Decisions stick** — an accepted or rejected pairing is keyed by the
  listing's identity (its App ID or page URL) and its game, so it survives a
  rename on the site and a rename in your library.
- **Scans** — at startup, when a game is added or renamed,
  and on a configurable interval, with per-source caching
  and a bell notification when something needs reviewing.
- **Menus** — **Extensions → VRMod Tags** for a full scan and the settings, and
  a game's own context menu to check these games for mods, reject the VR mods
  assigned to them, or reset your decisions for them.
- **A run log** — what each source returned, what failed and why, per scan.
- **Stays up to date** — tells you when a newer version of the plugin is
  out, shows what changed since the version you have, and hands the new
  package to Playnite to install. Playnite's own add-on update list cannot
  carry this plugin (see [Related projects](#related-projects)), so the
  plugin checks its own releases instead.
- **Clean uninstall** — every tag, link, queued
  change and setting the plugin added is removed.

## Install

1. Download the release package (`.pext`)
   from this repository's **Releases** page.
2. Double-click it. Playnite asks for confirmation and installs the add-on; a
   restart is required, because the package is applied on the next startup.
3. Press **F9** for Playnite's **Add-ons** window — the main **Settings** menu
   does *not* contain add-on settings — and configure it under Extensions
   settings → Metadata Sources → **VRMod Tags**.

Its settings file lives in Playnite's own add-on data directory
(`%APPDATA%\Playnite\ExtensionsData\<plugin id>\config.json`); the library
changes it makes are part of your Playnite library, not a private store.

## Documentation

- [docs/README.md](docs/README.md) — The user manual: quick
  start, the review dialog, the settings page, every tag and
  every source. This is what the plugin's **Help** button opens.
- [docs/getting-started.md](docs/getting-started.md) — Install,
  first scan, automatic scans, the plugin's menus, updating, uninstalling.
- [docs/review.md](docs/review.md) — Every column and status in the review
  dialog, filters, sorting, bulk actions, resetting decisions.
- [docs/settings.md](docs/settings.md) — The sources grid column by column,
  source health, the fuzzy-match threshold, scan interval, cache duration.
- [docs/tags.md](docs/tags.md) — Every tag the plugin can
  apply and what it means, plus the community sources.
- [SECURITY.md](SECURITY.md) — The threat model for
  scraping untrusted sites, and the gates the code enforces.
- [architecture.md](architecture.md) — Design,
  data model, matching and threading contract.
- [database.md](database.md) — How Playnite stores
  the library, and what the plugin writes into it.
- [external-references.md](external-references.md) —
  Source URLs, Playnite SDK pointers, NuGet versions.
- [AGENTS.md](AGENTS.md) — Contributor/agent guide:
  the first commands, the hard rules, and the index to
  `agents/`, where each topic's detail lives.

## Build

Windows only: the plugin targets `net462`
and WPF (Playnite's own extension target).

- .NET SDK 8, pinned by [`global.json`](global.json).
- `PlayniteSDK` 6.18.0 and `GitVersion.MsBuild` 6.8.2 from NuGet.
- Version comes from git through GitVersion: the nearest tag plus the
  commits since it. GitVersion applies one increment per release, with
  patch as the floor, and the Conventional-Commit messages decide whether
  it escalates to minor or major ([GitVersion.yml](GitVersion.yml)). A clone
  with no tags starts at GitVersion's own floor `0.1.0`, with the commit
  count as a prerelease suffix (`0.1.0-<n>`), and no Conventional-Commit
  increment applies until a tag exists (measured on 6.8.2: a `feat:` commit
  in a tag-less clone still stamps `0.1.0`). `extension.yaml` carries
  `1.0.0` as a baseline that nothing ships with: `tools/Build-Release.ps1`
  rewrites the manifest it packages from the version stamped on the published
  assembly, so a packaged manifest and the DLL beside it always agree.

### How a release is produced

[.github/workflows/release.yml](.github/workflows/release.yml) releases
on demand (Actions tab → Run workflow, optionally with an explicit 3-part
version): it resolves the version, builds on `windows-latest`, packages the
`.pext` users install, tags it `vX.Y.Z`, and publishes the release with the
package attached. An untagged history is named `1.0.0` by the workflow
itself — GitVersion would stamp `0.1.0`. After the first tag every release
bumps at least patch — a `feat:` takes it to a minor, `<type>!:` or a
`BREAKING CHANGE:` footer to a major. Third-party Actions are pinned to full
commit SHAs, and the job fails if anything in the dependency graph is flagged.

```powershell
# the add-on
dotnet build -c Release source/Playnite.VRMods.csproj
# unit, parser and integration suites
dotnet test tests/Playnite.VRMods.Tests.csproj
# a test build: dist\local\, double-clickable
pwsh tools/Build-Release.ps1
```

`tools/Build-Release.ps1` publishes, strips the `Playnite.SDK.dll`
that `dotnet publish` copies (the host process supplies the SDK the
plugin actually binds against), checks the package the way Playnite's
installer does, zips it, and re-opens the produced archive to verify
it again. To try a build without packaging, copy the published files to
`%LOCALAPPDATA%\Playnite\Extensions\<plugin id>\` and restart Playnite.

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
untrusted input that becomes library data, so [SECURITY.md](SECURITY.md)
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

## Related projects

Other projects in the same space, in three groups: Playnite add-ons
that tag the library the way this one does, installers and launchers
for the mods themselves, and catalogues that publish the mod lists.
All are independent codebases written by other people: this repository
neither maintains nor audits them, and they share none of this
plugin's matching code. Links and versions checked 8 December 2026.

### Playnite add-ons that tag the library

These ask the same question this plugin asks — *which games in my library can I
play in VR, and with what mod?* — and answer it by writing tags and links into
the library. The comparison below goes attribute by attribute, in the same order
for all three projects: [VR Mod Tagger][tagger] (Talha Muftee), [PCVR Central
Matcher][matcher] (SW-Fan1138), and VRMod Tags (this plugin).

#### Extension type

- VR Mod Tagger — Generic plugin; menu commands per game or per library
- PCVR Central Matcher — PowerShell script extension; one `Sync` menu command
- VRMod Tags — Metadata provider; scans on its own

#### Sources it reads

- VR Mod Tagger — Four: PCVR Central, PCVR Gamer,
  MrSurvivor Installers, PCVR Mods Installer Hub
- PCVR Central Matcher — One: PCVR Central
- VRMod Tags — Sixteen, individually toggleable

#### Built-in VR as its own fact

- VR Mod Tagger — Yes — a separate `Native VR` tag
- PCVR Central Matcher — Yes — a separate `PCVR-Native` tag
- VRMod Tags — No — mod availability and per-mod quality labels only

#### Human check before writing

- VR Mod Tagger — Shows the change list, **per game**, and asks
  first; optional review for similar-title matches whose approvals are kept
- PCVR Central Matcher — Applies on Sync; you create
  the `PCVR-Mod` and `PCVR-Native` tags yourself first
- VRMod Tags — Writes nothing until you accept it;
  every pairing waits in the review dialog, and a refusal is remembered

#### Tag vocabulary

- VR Mod Tagger — `VR Mod`, `Native VR`, optional Quest and per-source tags
- PCVR Central Matcher — `PCVR-Mod`, `PCVR-Native`
- VRMod Tags — `VRMod` plus the source's framework/quality vocabulary

#### Getting rid of it

- VR Mod Tagger — **Undo last run**, and a **tagging
  history** view: which games were tagged or untagged on which date, newest
  first, searchable; undoing a run also removes it from the history
- PCVR Central Matcher — Stale VR tags are dropped by the next Sync
- VRMod Tags — Clean uninstall removes
  every tag, link, queued change and setting

#### What it remembers

- VR Mod Tagger — Its own data folder: saved lists, the last run's record (for
  undo), and the tagging history
- PCVR Central Matcher — A sync snapshot, so later syncs
  take an update-only path
- VRMod Tags — A decision per pairing, kept across scans
  and renames; refusals are not asked again; per-run stats for the last-run view

#### State

- VR Mod Tagger — v0.2.1 (15 Nov 2026), MIT, beta
- PCVR Central Matcher — v1.1.0 (2 Nov 2026), MIT
- VRMod Tags — This repository's **Releases** page, MIT

Twelve of this plugin's sixteen sources appear in neither of the other two;
every source either add-on reads is now read here as well — PCVR Gamer, the
source that used to be the gap, joined on 2026-12-05.

Two things worth knowing before you install a second one:

- **Tag vocabularies do not line up.** Each add-on only manages the tags
  and links it owns, so running two gives you `VRMod` and `VR Mod` and
  `PCVR-Mod` on the same game, and a link per add-on. Filtering stays
  usable, but pick one per library if you want one clean vocabulary.
- **PowerShell extensions are on their way out.** Playnite's own
  docs state that PowerShell extension support is being removed in
  Playnite 11 ([intro to extensions][p11ext]), so a script-extension
  add-on needs a C# rewrite to survive the next Playnite major.

Neither this plugin nor either add-on above is listed in
Playnite's built-in add-on browser: submissions to the official
[add-on database](https://github.com/JosefNemec/PlayniteAddonDatabase)
are on hold until the new portal that ships with Playnite 11 and is
backported to 10, so each one is installed from its own **Releases** page.

That also keeps this plugin out of Playnite's "some add-ons have updates"
notification, which is built from the same database — and a plugin has no
way to add itself to it. So the plugin runs its own check against its
releases: it posts a notification when a newer version exists, shows what
changed since your version, and hands the downloaded package to Playnite,
which then asks you to confirm and restart. See
[Updating](docs/getting-started.md#updating).

[tagger]: https://github.com/tmuftee/playnite-vr-mod-tagger
[matcher]: https://github.com/SW-Fan1138/Playnite-PCVRCentralMatcher
[p11ext]: https://api.playnite.link/docs/master/tutorials/extensions/intro.html

### Mod installers and launchers, not library taggers

A different job, in the same ecosystem: none of these reads a Playnite library
or writes a tag. They are what you use after a tag has told you a mod exists.

- [**Rai Pal**](https://github.com/Raicuparta/rai-pal) (Raicuparta, GPL-3,
  Windows and Linux, v1.4.1 of 2026-12-07) — finds your installed and owned
  games across Steam, GOG, Epic, itch and PC Xbox, detects each game's engine
  and engine version, and installs/updates universal mods (UEVR, UUVR) and
  their profiles. It answers per game, per machine, and never per library tag.
  No Playnite integration; a Playnite extension was requested upstream in
  [rai-pal discussion #115](https://github.com/Raicuparta/rai-pal/discussions/115)
  in January 2024 and is still open.
- [**VR Mod Manager**](https://github.com/eiseneuter/vr-mod-manager)
  (Eisen, MIT, v0.3.0 of 2026-12-05, Windows, English or German) — a single
  portable exe that keeps your VR mods, UEVR profiles and the games they belong
  to in one place and starts a game together with its mod. It backs up and
  imports UEVR profiles from `%APPDATA%\UnrealVRMod`, recognises mods for
  praydog's REFramework, Luke Ross' REAL VR, UUVR and VRGIN, and finds installed
  games in Steam, Epic and standalone folders. No Playnite integration.
- [**PCVR Mods Installer Hub**](https://github.com/Mr-Nlce/PCVR-Mods-Installer-Hub)
  (Mr. Nlce, MIT, v0.8.9.4 of 2026-12-06) — a portable batch installer and
  launcher with Steam detection. It tags nothing, but
  its mod list is one of this plugin's sixteen sources.
- [**Unreal Easy Injector**](https://uevrdeluxe.org)
  ([oduis/UEVRDeluxe](https://github.com/oduis/UEVRDeluxe), V3510 of
  2026-11-24) — a friendlier front end for UEVR with an online database of
  profiles and supported games. Not a source candidate: its backend database is
  privately hosted and its terms say do not use it from other apps, and the
  project is copyrighted, non-commercial use only —
  see [external-references.md](external-references.md).

### Catalogues this plugin does not read today

Listings rather than add-ons, and candidates for future sources:
[UnflatVR](https://unflatvr.com/directory/) (flat-to-VR mod directory split by
PCVR, Quest and Steam Frame), [MyUEVR](https://myuevr.pages.dev/) (UEVR game
database and profile catalogue), [UEVR Hub](https://uevr-profiles.github.io/)
(community UEVR profiles, not a game list). A source joins the plugin when it
has a current, scrapeable structure and games no other source already covers —
see the ranking in [external-references.md](external-references.md).

### Know one this list is missing?

Open an issue or a PR. To belong here a project should read a public
VR-mod listing, write tags or links into the Playnite library,
and publish a public repository with releases — say which sources
it reads and what tags it writes, so the comparison stays useful.

## Contributing

[AGENTS.md](AGENTS.md) is the entry point, and commit messages are checked by
the [CI job](.github/workflows/ci.yml) in Conventional-Commits form, alongside
the format, vulnerable-package, analyzer and test gates. Builds restore from
committed `packages.lock.json` files in locked mode, against one named feed.
Dependabot is configured for the NuGet requirements and the workflow pins.

## License

[MIT](LICENSE). The sixteen community sources this plugin is built on are named
and linked in [docs/tags.md](docs/tags.md) and
[external-references.md](external-references.md).
