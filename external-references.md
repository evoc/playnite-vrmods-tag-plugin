# External References

External locations this plugin depends on: the VR mod data sources it reads,
the sites it was evaluated against, the Playnite SDK, and the packages it
builds with.

## VR mod data sources

Every source the plugin ships. Every number below is from a single live scan on
**2026-12-05** driven through the plugin's own parsers (`FetchEntriesAsync()` on
each registered source, nothing mocked); see *Verification run* for how it was
done and what it exposed.

- `Listings` - mod entries the parser emitted from the live fetch.
- `Unique` - games that **no other source in the plugin lists**. This is the
  number that says what a source is worth: a big `Listings` count that duplicates
  other sources adds corroboration, not reach. `Reg.` is the registration order,
  i.e. the order a scan walks; it moves when a source is added. It is **not** the
  order the settings page shows — that table sorts. The three sources adopted on
  2026-12-05 landed in the middle of this list, so most rows below carry a new
  `Reg.`.

The rating axes are **quality** (curatedness and structure), **actuality** (how
live), **access** (how scrapeable) and **fit** (how well the data maps onto the
plugin's framework, quality, motion and status facets).

| Rank | Reg. | Source | Site | Served as | Listings | Unique | Quality | Actuality | Access | Fit |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 1 | PCVR Central | [pcvrcentral.com/mods](https://pcvrcentral.com/mods) | Next.js RSC payload inlined in the catalogue page | 1186 | ~202 | ★★★★★ | ★★★★ | ★★★ | ★★★★★ |
| 2 | 3 | MyUEVR | [myuevr.pages.dev](https://myuevr.pages.dev/) | One unauthenticated JSON GET (the site's own client endpoint) | 1083 | ~573 | ★★★★ | ★★★★★ | ★★★★★ | ★★★★ |
| 3 | 7 | UnflatVR | [unflatvr.com](https://unflatvr.com/) | One inline JSON island holding the whole catalogue | 974 | ~251 | ★★★★ | ★★★★★ | ★★★★ | ★★★★ |
| 4 | 9 | CompoundVR | [compoundvr.com](https://compoundvr.com/) | HTML cards | 291 | ~120 | ★★★★ | ★★★★ | ★★★★ | ★★★ |
| 5 | 8 | PCVR Mods Installer Hub | [github.com/Mr-Nlce/PCVR-Mods-Installer-Hub](https://github.com/Mr-Nlce/PCVR-Mods-Installer-Hub) | GitHub markdown, plus the repo's git tree and per-game install scripts for App IDs | 370 | ~123 | ★★★★ | ★★★★ | ★★★★★ | ★★★★ |
| 6 | 6 | RototRobot VRMods-List | [rototrobot.github.io/VRMods-List](https://rototrobot.github.io/VRMods-List/) | GitHub markdown, rendered site too | 234 | ~38 | ★★★★ | ★★★★★ | ★★★★★ | ★★★★ |
| 7 | 5 | PCVR Gamer | [pcvrgamer.net/pcvr-mod-home](https://pcvrgamer.net/pcvr-mod-home/) | WordPress REST API (taxonomy + 2 post pages) | 142 | ~38 | ★★★★ | ★★★★★ | ★★★★ | ★★★ |
| 8 | 15 | VorpX | [vorpx.com](https://www.vorpx.com/) | Supported-games table | 271 | ~67 | ★★★★ | ★★★★ | ★★★★ | ★★ |
| 9 | 4 | UEVR Hub | [uevr-profiles.github.io](https://uevr-profiles.github.io/) · `raw.githubusercontent.com/uevr-profiles/repo/main/repo.json` | One versioned JSON file on raw GitHub | 421 | ~28 | ★★★★ | ★★★★ | ★★★★★ | ★★★ |
| 10 | 10 | Mr Survivor VR HUB | [mrsurvivor-installers.com](https://mrsurvivor-installers.com/) | HTML table | 94 | ~37 | ★★★ | ★★★★★ | ★★★★ | ★★ |
| 11 | 11 | Steam Curator "UEVR Compatibility" | [store.steampowered.com](https://store.steampowered.com/) | Curator recommendations endpoint | 22 | 16 | ★★★ | ★★★ | ★★★★ | ★★★ |
| 12 | 12 | Steam Curator "VorpX Games" | [store.steampowered.com](https://store.steampowered.com/) | Curator recommendations endpoint | 97 | 17 | ★★ | ★★ | ★★★★ | ★★ |
| 13 | 14 | Flat2VR Studios | [flat2vrstudios.com](https://flat2vrstudios.com/) | HTML grid | 10 | 7 | ★★★ | ★★★ | ★★★★ | ★★ |
| 14 | 16 | Luke Ross / R.E.A.L. VR | [patreon.com/realvr](https://www.patreon.com/realvr) | **Static snapshot in the plugin - never fetched** | 36 | ~3 | ★★★ | ★ | n/a | ★★ |
| 15 | 13 | REFramework | [github.com/praydog/REFramework](https://github.com/praydog/REFramework) | README in the repository | 19 | ~2 | ★★★ | ★★★★ | ★★★★★ | ★★ |
| 16 | 2 | UeVR Profiles | [uevr-profiles.com](https://uevr-profiles.com/) | Public Firestore REST endpoint | 484 | **0** | ★★★★ | ★★ | ★★★ | ★★ |
| | | **Total** | | | **5734** | **~2761 distinct games across all sources** | | | | |

`Unique` is exact for sources that publish Steam App IDs. Every figure in the
table — `Listings`, `Unique` and the union in the total — is measured with all
sixteen sources enabled, including the three that are now opt-in, so a default
install sees somewhat less than the total. For the seven sources
that publish none it is a name-matched estimate, so it is a bracket rather
than a
figure - the strict count (which counts every differently-spelled title as new)
and the realistic one are both in *Verification run*. PCVR Gamer publishes an App
ID on 53 of its 142 listings, so its figure is estimated on the other 89.
Since this measurement, PCVR Mods Installer Hub also derives App IDs from the
repo's install scripts (task 224, 2026-12-08), so its `~123` is the last
name-matched estimate it will carry; the table keeps the measured figure rather
than a re-estimate.

The order of this table is **relevance after the 2026-12-05 re-measure**. It is
deliberately no longer the registration order: changing the shipped order is a
code change, and *Removal recommendations* says what to do about the gap.

Three sources are **opt-in** and disabled by default: VorpX, Luke Ross /
R.E.A.L. VR, and the Steam Curator "VorpX Games" list (opt-in since
2026-12-06). None of the three is a general flat-to-VR mod catalogue: the first
is a paid driver's supported-games table, the second one author's catalogue,
and the third restates VorpX (17 unique games out of 97 listings, and an
archive rather than a feed). They stay off until someone asks for them. Only
the defaults changed - a saved settings file wins, so a user who already had
the curator list enabled keeps it.

### What each source brings

- **PCVR Central** - Hand-curated catalogue, one page per game, structured mod
  facts with quality labels and a visible freshness date per claim. Most of its
  entries carry a Steam App ID, so most matches are exact rather than
  name-based. It is the only source publishing per-mod framework, quality,
  motion and status data; how that is mapped is in
  [architecture.md](architecture.md).
- **MyUEVR** - Added 2026-12-05. The largest UEVR source available and, by unique
  reach, now the second most valuable source in the plugin: 4606 game records, of
  which the 1096 that carry a community UEVR profile are emitted (1083 after
  deduplication), because "this is an Unreal game" is not the claim the plugin
  tags on. 991 of those carry a Steam App ID, so most matches are exact. It also
  publishes 6DOF and camera perspective on most records - both read into the
  existing facets - and a compatibility verdict, which is carried in the entry's
  info line in the site's own words rather than translated into PCVR Central's
  quality scale. Contains 472 of the 483 App IDs the UeVR Profiles source
  publishes plus 520 more profiled games, and is updated daily (a profile dated
  2026-12-06 was present during the measurement). One request per scan.
- **UeVR Profiles** - Unreal Engine only, and the only source that carries
  community profile documents. It is no longer fresh (newest game document
  2026-01-09) and its every scan currently runs on the hardcoded Firebase fallback
  because the bundle scrape no longer matches - see *Verification run*. Its 484
  listings duplicate games every other source already reaches.
- **UEVR Hub** - Added 2026-12-05. The profile repository the site at
  uevr-profiles.github.io loads from: 726 published profiles over 421 games,
  folded here to one entry per game because the plugin tags games, not files.
  It is **not** a reach source - 393 of its 421 games another source already
  lists, so it contributes ~28 - and it publishes no Steam App ID, so all of its
  matches are name-based. It is here for two other reasons: it is the cheapest
  and least fragile access in the plugin (one versioned JSON file on
  raw.githubusercontent.com, no auth, no JS, no key scraping, nothing in front of
  it), and it carries the same corpus as MyUEVR by a second route (205 of its
  230 profile authors also appear in MyUEVR), so if MyUEVR's API disappears the
  way the Firestore endpoint it replaced did, the plugin's UEVR coverage
  survives. Per profile it also keeps the author and the `createdDate`, which
  are what make a UEVR claim checkable; both are carried in the entry's info
  line.
- **PCVR Gamer** - Added 2026-12-05. A curated mod directory read through the
  site's own WordPress REST API: 142 posts, one per game, each a real page the
  user can open. It ranks above VorpX despite listing half as many games because
  of what its listings are: 53 carry a Steam App ID (exact matches rather than
  name comparisons), every one has a per-game source link, and the newest page is
  dated 2026-12-04. It is a **catalog** category, so it contributes the umbrella
  tag and no framework tag - the hub says a VR mod exists, not which injector
  runs it. Its three editorial labels ("official left-handed support",
  "MrSurviv0r-compatible", "hall-of-fame") are quoted into the info line and
  deliberately not mapped onto the plugin's motion, framework or quality facets.
  Three requests per scan (~1.1 MB). One caveat is recorded in the parser: the
  site's former `pcvrgamer.com` domain now redirects into a dead `www` host, so
  this source is addressed at `pcvrgamer.net`.
- **RototRobot VRMods-List** - Community-standard flat list in GitHub markdown:
  the most robust access in the set, author names on 233 of 234 entries, and one
  of only two sources carrying motion-control information (Full Motion Controls,
  Head Tracked, Motion Gesture - the `Motions` facet is empty because that
  vocabulary arrives as categories). Reach is small (~38 unique) and 12 duplicate
  listings are merged per game, but the vocabulary is not replicated anywhere.
- **UnflatVR** - Directory of flat-screen games that gained VR through a mod: a
  hub per game, a page per mod, its own A-D grade per mod, and Steam App IDs on
  most hubs (836 of 974). One unauthenticated request returns the entire
  catalogue, so a scan costs a single fetch. Grew 734 → 974 hubs since the last
  measurement and is now the largest contributor of unique games. Its per-mod
  status, control and framework data (1237 mods: PCVR 1054, Quest 149, Steam
  Frame 34) is published but not read - see *Not built*.
- **PCVR Mods Installer Hub (Mr. Nlce)** - MIT-licensed installer list,
  trivially scrapeable (21 KB, one GET), and one of the two sources that carry
  motion-control information. Its README bullets carry no Steam App ID, so until
  2026-12-08 every one of its 370 titles was matched by name; 4 bullets are
  skipped as tools rather than titles. Since then (task 224) the parser also
  reads the repo's git tree and each `Core/<folder>/<folder>-core.ps1` install
  script, which carry an App ID and a game title the README lacks, and merges
  them by normalised title - so script-covered titles take the App-ID-first
  matching path. Measured 2026-12-08 against the repo's 358 scripts: 140 of
  384 titles gain an App ID; 168 scripts carry none. The listing itself has
  two routes in a fixed order (task 225): the API tree first, then the web
  tree page's embedded JSON island - the surface that served 200 through every
  broken window the API's git view answered with windowed false 404s for this
  repo - and README-only when neither answers. The run log names the route
  that ran; every failure on the second route (listing unavailable, script
  unreadable, title unmatched) is logged and leaves the README-only entries
  untouched. Task 230 adds the pairing gates on top: exact matches attach as
  before; a forced loose pair - one candidate on each side under the prefix or
  subset rules - attaches only when the script's App ID is corroborated by an
  in-scan name for that id (library games plus fetched sources); contested or
  uncorroborated pairs are named in the run log's audit lines and never
  attached, because the repo's own metadata can lie (script "Mouse" carries
  App ID 1301230, which Steam says is *Astrodogs*).
- **CompoundVR** - Curated flat-to-VR catalogue with a per-game S to F tier, a
  written verdict and a per-card update timestamp. Contributes titles no other
  source lists (~120). No Steam App IDs, so it matches by name only. Of 578 cards
  on the page it accepts 291: 213 are gated as not-a-mod (183 native VR, 30
  official hybrid) and 74 by technology, which is why the listing count fell from
  the 486 recorded before that gating existed.
- **Mr Survivor VR HUB** - Current, with per-game platform and framework
  (UEVR / VRO / Meta Quest), which the parser does not read. Clean HTML table,
  94 entries, no Steam App IDs.
- **Steam Curator "UEVR Compatibility"** - Playtested indie titles absent from
  the canonical UEVR list, each with the curator's own note.
- **Steam Curator "VorpX Games"** - Older VorpX titles the vendor's own current
  list omits, so it fills a real gap. A curator's archive rather than a live
  feed, and 17 unique games of its 97 listings: **opt-in since 2026-12-06**,
  because it restates the VorpX source it sits beside.
- **REFramework** and **Flat2VR Studios** - Single-franchise and single-port
  coverage. Free to run, negligible ceiling.
- **VorpX** - The supported-games table of one paid VR driver. Broad but low
  fit: it says a game runs on VorpX, not that a flat-to-VR mod exists. All 271
  entries match by name, which is also why its real reach is uncertain (~67).
- **Luke Ross / R.E.A.L. VR** - One author's catalogue, and **not a live source**:
  the parser returns a static array with no network access at all, because the
  list lives in a Cloudflare-walled Patreon post the plugin cannot fetch. Zero
  scan cost; staleness is the whole risk ("as of 15 March 2026"). 33 of its 36
  titles are games other sources already list, so its worth is the R.E.A.L. VR
  attribution on those games, not reach.

### Not built

- **UnflatVR's per-mod facets.** Status, control scheme and framework are
  published per mod and would feed the quality, motion and status facets.
  Reading them needs a second fetch phase, one request per matched game; the
  source as shipped uses the listing level only.
- **A matching layer over the Steam Web API** for titles whose source spelling
  does not survive normalisation.

### Verification run (2026-12-05)

One scan, all 13 registered sources fetched live through their own
`FetchEntriesAsync()` - nothing mocked, no fixtures. Requests were sequential with
the robots policy and redirect rules in force. Captured per source: entry counts,
field coverage, the parser's own run log, and every emitted entry (source, App ID,
normalised name) dumped so sources could be compared against each other.

Identity between sources follows the plugin's own rule: **Steam App ID where the
source publishes one, otherwise the normalised name**. For the six sources with
no App IDs then (seven today: UEVR Hub is the seventh), a name match needed
≥ 0.75 token overlap, so their `Unique` is a
bracket: the strict count treats every differently-spelled title as new, the
realistic one subtracts the titles that reappear in an App-ID-bearing source.

All 13 sources returned entries; none threw, none served an error page.

What the run exposed:

1. **UeVR Profiles' key scrape is dead, and the source is stale.** Its run log
   says `Using FALLBACK Firebase config (the key/project scrape from the site
   failed)` - but the site answered `200` for both the page and the JS bundle, so
   it is our scrape pattern that no longer matches, not an unreachable site. The
   fallback was written for "briefly unreachable", and is now the only path. The
   Firestore documents' own `createdAt` puts the newest game at **2026-01-09**,
   with 4 documents in the last 12 months: the previous claim here, "the freshest
   data in the set", was wrong.
2. **CompoundVR 486 → 291 is us, not the site.** Run log:
   `parsed 578 card(s) → 291 in scope · excluded 74 by tech + 213 by route
   (Native VR 183, Official Hybrid 30)`. The old figure predates the not-a-mod
   gating. 0 unrecognised tokens, so the vocabulary is current. Nine card titles
   are article headlines ("Mass Effect 3 in VR: The Whole Trilogy, Finally Inside
   Your Headset") which can never match a library name - the only junk this scan
   found in that source.
3. **UnflatVR grew 734 → 974 hubs** (1237 mods: PCVR 1054, Quest 149, Steam Frame
   34). It is now the second-largest source and the largest contributor of games
   nothing else has.
4. **1062 of 4088 listings match by name only.** Six sources published no Steam
   App ID at all (seven today, with UEVR Hub): MrNlceHub 0/370, CompoundVR
   0/291, VorpX 0/271, MrSurvivorHub 0/94,
   LukeRoss 0/36, ReFramework 0/19. That is the single biggest lever on match
   quality, and it is what the Steam Web API layer under *Not built* would pay
   for. *Since this run:* MrNlceHub's 0 is no longer the shipped behaviour -
   task 224 reads App IDs out of the repo's install scripts - but the figure
   stands as the measurement it was.
5. **Luke Ross is never fetched** (static array). Its row used to read "Patreon
   posts" as though it were scraped per scan.
6. **Mr Survivor's run log has no summary line** - every other parser reports
   parsed and skipped counts, this one reports only the GET.
7. Latent, not a live bug: **`BaseVrModParser.Dispose()` closes the shared static
   `HttpClient`**, so disposing one parser while others are mid-scan breaks them
   all. The plugin disposes every source at shutdown only, so nothing hits it
   today. I found it by tripping over it: a harness that disposed each parser
   after use poisoned all twelve later sources with `ObjectDisposedException`
   disguised as `HttpRequestException ... (still failing after 3 attempts)`.

**Second run, same day, after MyUEVR and UEVR Hub landed.** All 15 registered
sources fetched live through their own parsers again: none threw, none served an
error page, and the union of distinct game names came out **2723**. That run is
where the `Unique` column comes from now, so it superseded the 2911 figure this
table carried before - a name-folded union measured end to end, which is also why
the number moved. UEVR Hub contributed **28** games on top of the other
fourteen, which is why it ranks by role rather than by reach.

**Third run, same day, after PCVR Gamer landed.** All 16 registered sources again
fetched live with no failures, and the union is **2761** distinct game names. Its
142 listings contributed **38** new games - the largest marginal gain of the
three sources added today, from the smallest of them.

### Removal recommendations

One item below has since been applied (item 2: the curator list went opt-in on
2026-12-06). The rest is the recommendation the measurement supports and has
not been acted on.

1. **Drop UeVR Profiles, and take MyUEVR instead** (see the candidate table).
   It is the only source contributing **zero** unique games, it has added no game
   since 2026-01-09, and it is the most expensive source per scan: seven requests
   and ~3 MB (SPA shell + an 888 KB JS bundle + five Firestore pages) for no
   reach. MyUEVR contains 472 of its 483 App IDs, carries 520 more profiled games,
   and is updated to today. Replacing it loses no coverage and gains ~573 games.
   If the source is kept for any reason, its bundle scrape pattern needs fixing
   regardless, because the plugin is currently running blind on a hardcoded key.
2. **Steam Curator "VorpX Games" went opt-in on 2026-12-06; Flat2VR Studios
   is the half still open.** The curator list is 17 unique of 97, is an archive
   rather than a feed, and restates the VorpX source it sits beside. Flat2VR
   Studios is 7 unique, and its entries
   are that studio's *paid* ports - a different claim from "a mod exists for a
   game you own", like VorpX already is. Both are cheap, so this is about honesty
   of the source list rather than cost.
3. **Keep RototRobot despite ~38 unique games.** Its reach is small, but it is
   one of two sources with motion-control vocabulary, it names an author on 233
   of 234 entries, and GitHub markdown is the least fragile access in the set.
   Uniqueness is the wrong measure for it.
4. **Keep REFramework and Luke Ross.** ~2 and ~3 unique games respectively, but
   they cost 2.7 KB and nothing at all, so removing them would save a user nothing
   while deleting the only REFramework claim and the only R.E.A.L. VR claim.
5. **The table order above is the proposed registration order.** Adopting it is
   a reorder of the `Register()` calls in `VrModTagPlugin` — which changes scan
   order, not what the settings page shows, since that table sorts. It is not
   applied here, and until it is, `Reg.` records where each source actually
   sits.

## Candidate sources evaluated 2026-12-05

Fetched and measured against every source above on the same axes, in the same way:
net-new games counted against the plugin's 2338-game union, not asserted.

| Rank | Candidate | Site | Served as | Scale | Unique | Verdict |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | **MyUEVR** | [myuevr.pages.dev](https://myuevr.pages.dev/) · `myuevr-api.utopland.net/api/games` | One unauthenticated JSON GET (5.3 MB) | 4606 games, 4195 with App IDs, 1096 with a community profile | **~573** | **Adopted 2026-12-05** as the `MyUevr` source; see the row above. ★★★★ quality / ★★★★★ actuality (profile dated 2026-12-06, live during this scan) / ★★★★★ access / ★★★★ fit. Also carries Steam tags, perspectives, multiplayer, genres, controller support, rating and price - the metadata layer this plugin had nowhere else. Supersedes UeVR Profiles (472 of its 483 App IDs, plus 520 more profiled games). |
| 2 | **UEVR Hub** | [uevr-profiles.github.io](https://uevr-profiles.github.io/) → [raw `repo.json`](https://raw.githubusercontent.com/uevr-profiles/repo/main/repo.json) | Plain versioned JSON on raw GitHub | 726 profiles across 421 games, 18 in the last 90 days | **~28** | **Adopted 2026-12-05** as the `UevrHub` source; see the row in the table above. Best access of any candidate (no auth, no JS, no key scraping), but no App IDs, and 205 of its 230 profile authors also appear in MyUEVR - the same corpus, arriving by a second route. Kept as the fallback that keeps UEVR coverage alive if MyUEVR's API goes the way of the Firestore endpoint it replaced. |
| 3 | flat2vr Discord sheet | [Google Sheet](https://docs.google.com/spreadsheets/d/1bRAQg4vqb4LuyaZVQj643zOIyFFk-DWkXpmY1pSYoLc/export?format=csv) · [context](https://www.reddit.com/r/uevr/comments/1jhd3wd/full_list_of_uevr_games_from_discord/) | CSV export | 4368 rows with verdicts: Works Perfectly 1331, Well 1727, OK 687, Poorly 230, Profile 2011, 6DOF 138 | 142 new to both MyUEVR and the plugin | Do not add as a source. It is the only place publishing a compatibility *verdict* at scale, but 3313 of its 3455 otherwise-new titles are already inside MyUEVR, it has no App IDs, and it is a ~Dec 2025 snapshot. Mine it for the verdict vocabulary, not for listings. |
| 4 | **PCVR Gamer PCVR Mod Hub** | [pcvrgamer.net/pcvr-mod-home](https://pcvrgamer.net/pcvr-mod-home/) | WordPress REST API | 142 games, one real page each, 53 with a Steam App ID | **~38** | **Adopted 2026-12-05** as the `PcvrGamerHub` source; see the row in the table above. The earlier verdict here ("skip, mostly derived from sources already covered") was measured against the wrong domain: `pcvrgamer.com`, whose WordPress API served 100 posts on 2026-12-05 and then began redirecting `https://pcvrgamer.com/*` into `http://www.pcvrgamer.com/*`, which 404s on every path. The hub itself lives on `pcvrgamer.net` and is healthy. Measured through the parsers it adds 38 games nothing else lists - the largest marginal gain of the three sources adopted today. |
| 5 | VRWaypoint | [vrwaypoint.com](https://vrwaypoint.com/) | HTML tier list | 123 mods tiered S-C, 118 titles | ~7 | Skip as a source, cite as corroboration. The best editorial verdicts of the candidates - each mod checked against its creator's page - but ~94% redundant with PCVR Central and CompoundVR, and its tiers duplicate CompoundVR's S-F labels. |
| 6 | VRPortNews | [vrportnews.com](https://vrportnews.com/) | App shell only | claims 1537 ports, exposes none | n/a | Reject: no sitemap, no API, `/ports` returns the same SPA shell, and 1.1 MB of page contains one Steam link. Nothing to parse. |
| 7 | Rhiyo/flat2vr-list | [github.com/Rhiyo/flat2vr-list](https://github.com/Rhiyo/flat2vr-list) | GitHub README | 39 rows | ~6 | Reject: untouched since 2024, 33 of 39 already covered. |
| 8 | tech.lekovr.com | [tech.lekovr.com](https://tech.lekovr.com/) | - | - | - | Reject: the host no longer resolves. Recorded so it is not re-investigated. |
| 9 | Nexus Mods | [nexusmods.com](https://www.nexusmods.com/) | per-game mod pages | - | - | Reject as a *source*: hosting is per game, there is no cross-game flat-to-VR index, and the API needs a user key. Individual VR patches found here (e.g. the Ace Combat 7 PC VR patch) are already indexed by PCVR Central and UnflatVR. |
| 10 | Steam Workshop collections, `praydog/UEVR` README, editorial listicles (vr.org, nerdzap) | - | - | 10-21 items each | - | Reject: user collections per game, an engine-version table with no game list, and newsround-up respectively. |

## Candidate sources evaluated and not used

Flat-to-VR collections that were fetched, compared against every source above,
and rejected. Recorded so they are not re-investigated. The comparison is source
against source, not against any particular library.

| Source | Site | Result |
| --- | --- | --- |
| Steam Curator "VR Moddable" | [store.steampowered.com/curator/45016999-VR-Moddable](https://store.steampowered.com/curator/45016999-VR-Moddable/) | 90 apps, all but two already covered by App ID; the two exceptions are a native-VR title and a stereo-3D tip, both out of scope. Updated in one bulk wave, and it curates from sources already read. |
| SpaceRoachVR | [spaceroachvr.com/vr-mods](https://spaceroachvr.com/vr-mods) | 19 flat-to-VR entries, every one of them already present in PCVR Central at mod level. Fresh, but nothing to gain. |
| Beyond Flatscreen VR Mod Hub | [beyondflatscreen.vercel.app](https://beyondflatscreen.vercel.app/) | 107 games through a clean JSON API; all but one already covered, and the one net-new entry is a native-VR port. Best API of the candidates. |
| Flat2VR Modding Group | [beastsaber.notion.site](https://beastsaber.notion.site/Flat2VR-Modding-Group-8eb9ae0535144eac843f428abb104de9) | Not published to the web: the URL answers 200 with Notion's generic marketing metadata and the public page API rejects anonymous reads. Unreachable without a workspace token. Worth revisiting if it ever goes public. |
| UEVR Easy Injector (UEVRDeluxe) | [uevrdeluxe.org](https://uevrdeluxe.org) · [github.com/oduis/UEVRDeluxe](https://github.com/oduis/UEVRDeluxe) | Rejected on the owner's terms, not on quality: a curated UEVR profile database with supported games, actively maintained (V3510, 2026-11-24), but its backend is privately hosted on Azure and the README says do not use the backend database from other apps; the project is copyrighted, non-commercial use only (license NOASSERTION). A plugin source would be exactly the "other app" the terms forbid, so it is neither a source nor an open candidate. It stays listed in the README's related projects as a front end. |

## General game databases

Not VR mod sources. Name-resolution and metadata services, relevant if matching
needs a canonical title rather than a source's own spelling.

- **Steam Web API** (`api.steampowered.com`) - free, no key required.
- **Steam Grid DB API v2** - icons and metadata by App ID, free.
- **IGDB** (`api.igdb.com/v4/`) - the richest cross-platform metadata, but it
  needs a user-supplied Twitch developer app and OAuth credentials.

## Playnite SDK and documentation

| Item | Location |
| --- | --- |
| Playnite SDK | `PlayniteSDK/` folder of a Playnite source checkout |
| Playnite source repo | root of the same checkout |
| Playnite test plugin (event and database patterns) | `source/Tests/TestPlugin/` of the same checkout |
| Plugin API docs | <https://api.playnite.link/docs/> |
| Plugin tutorial | <https://api.playnite.link/docs/tutorials/extensions/plugins.html> |

## Packages

| Package | Version | Where |
| --- | --- | --- |
| PlayniteSDK | 6.18.0 | plugin |
| System.Text.Json | 8.0.5 | plugin |
| System.ValueTuple | 4.5.0 | plugin, .NET Framework 4.6.2 tuple support |
| NUnit | 4.2.2 | tests |
| NUnit3TestAdapter | 4.6.0 | tests |
| NSubstitute | 5.1.0 | tests |
| Microsoft.NET.Test.Sdk | 17.11.1 | tests |
| GitVersion.MsBuild | 6.8.2 | build |
| Microsoft.NETFramework.ReferenceAssemblies | 1.0.3 or newer | build |
