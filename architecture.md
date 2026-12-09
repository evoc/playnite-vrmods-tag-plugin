# Architecture — Playnite VR Mods Tag Plugin

A Playnite extension (`.pext`, `MetadataProvider` type) that scans
a small set of community-maintained "VR mod" sources, matches them
against the games in the user's Playnite library, and — after the
user confirms — writes VR-related **tags** onto those games. It is
built on top of the Playnite SDK (no Playnite core is modified).

**How to read this document.** A new developer should read it in order:

1. **Start here** — the mental model: what the plugin does, the five objects
   to keep in mind, the tag vocabulary, and how one scan flows end to end.
2. **The scan flow** — the overview flowchart plus the
   two sequence diagrams (full scan and single-game scan).
3. **Matching** and **Decisions & persistence** — the two algorithms
   that decide *which* games get tagged and *who gets to decide*.
4. **The review dialog** — the UI where the user makes those decisions.
5. **Object model** — the class diagram (a map,
   not a manual — read the code for bodies).
6. **Unusual things to know** — the project-specific
   gotchas that are not obvious from the code.
7. **Reference** — per-class deep dives, the source
   implementations, the settings view, the database layout,
   the manifest, the build, the constraints, and the file tree.

The README (repo root) is user-facing; `database.md` documents the
Playnite DB layout in full; `external-references.md` is the source-research
trail. `AGENTS.md` (project root, repo) is the agent guide's index;
its detail lives in `agents/`.

**Where the tests live.** `tests/Unit/` (58 files) is everything that
runs without Playnite's PMW wrapper plus the parser plumbing tests
— `BaseVrModParserFetchTests`, `BaseVrModParserFetchFailureTests`,
`PcvrCentralParseResilienceTests`, `UeVrProfilesFirebaseConfigTests`.
`tests/Parsers/` (13 files) holds one behavioural suite per source
(`PcvrCentralParserTests`, `VorpXParserTests`, …) that asserts what a
given site's HTML turns into. `tests/Integration/` (1 file) is the
PMW-wrapped end-to-end surface. So a parser is usually covered from
two folders, and the name of the test file says which slice it is.

---

## Start here

### What the plugin does

Playnite games are tagged (with `VRMod`, `VRMod {category}`, and optional facet
tags) when a community source says that game has a VR mod, **and** the user has
accepted the match. The plugin runs in the background on a timer (auto-scan)
and on demand from the settings page (manual scan). The matching is deliberately
conservative: it never tags a game on a plain substring, and every match starts
*Pending* until the user sees it in the review dialog and accepts it. Accepted
/ Rejected decisions are persisted so the same game is not asked about twice.

### The five objects to keep in mind

| Object | Type | What it is |
| --- | --- | --- |
| **Source** | `IVrModSource` (+ `BaseVrModParser`) | One external site/API. Sixteen registrations from fifteen parser classes, added in `VrModTagPlugin`'s constructor (`VrModTagPlugin.cs:127-148`; `SteamCuratorParser` is registered twice, for two curator feeds). Has an `IsEnabled` the user toggles and a `ChangeIdentifier` for caching. |
| **Entry** | `VrModEntry` | One source's claim about *one* game: name, a set of categories, optional Steam App ID, optional 6DOF/quality facet, the page URL it points at, and every listing URL it was seen at. |
| **Match** | `VrModReviewMatchEntry` | A source **Entry** joined to a **Playnite `Game`**. The single source of truth is its `Status` (`Pending`/`Accepted`/`Rejected`). |
| **Decision** | `MatchDecision` (enum) + a string **key** | What the user decided about a match. Persisted in `config.json`, keyed by (source, listing **identity**, game **Id**) — per mapping, not per category (see *Decisions & persistence*). |
| **Tag** | Playnite `Tag` | The persisted output. Umbrella `VRMod`, category `VRMod {category}`, facets `VRMod 6DOF` / `VRMod {quality}`. |

Everything else is plumbing around these five.

### The tag vocabulary

Tags written to the DB (all carry the `VRMod` prefix
so they are easy to find and safe to clean up):

- **Umbrella** `VRMod` — always added to every matched game.
- **Category** `VRMod {category}` — e.g. `VRMod UEVR`, `VRMod Flat2VR Port`,
  `VRMod REFramework`. One per known category on the entry, except
  **catalog** categories (`IsCatalogCategory`, `VrModCategories.cs:266`:
  PCVR Central, PCVR Mods Hub, Mr Survivor, CompoundVR, UnflatVR), which contribute
  no category tag of their own — only the umbrella (see "Cross-source
  overlap" below). An enriched catalog source can still emit *framework*
  categories alongside its catalog category: PCVR Central's per-game
  `mods` array yields `VRMod UEVR` / `VRMod Dedicated` / `VRMod VorpX`
  / `VRMod UUVR` / `VRMod Depth3D` … while its own `PcvrCentral` category
  stays tag-free (see **PCVR Central enrichment** under *Per-source notes*).
- **Facets** (optional, orthogonal to category): `VRMod 6DOF`,
  `VRMod First Person`, `VRMod Third Person` (fixed tag names), plus one
  tag per known **quality** grade (`Native-like`, `Excellent`, `Playable`,
  `Experimental`), per known **motion level** (`Full Motion`, `Partial Motion`,
  `Gamepad Only`, `No Motion`) and per known **mod status** (`Active`,
  `Update Detected`, `Outdated`, `Broken`, `Abandoned`) — `TagNameForQuality`
  / `TagNameForStatus`, applied by `VrModCategories.TagNamesFor`
  (`VrModCategories.cs:326`; `TagNamesFor(VrModEntry)` overload at `:371`).

**One vocabulary, checked in one place.** `VrModCategories.KnownTagValues`
(`VrModCategories.cs:168`) is the list of every value the plugin may turn into
a `VRMod {value}` tag: the category constants (frameworks, the five catalogs,
the two standalone-headset values, Full Motion Controls, Motion Gesture,
Head-Tracked), the four quality grades, the four motion levels, the five mod
statuses, and the three fixed facet values. Tag names are built by
concatenating a value that a website wrote onto the umbrella prefix, so the
check exists to stop a parser forwarding raw page text (a mod title, an HTML
fragment, a 200-character description) from becoming a tag in the user's
library (`IsValidTagName`, `VrModCategories.cs:220`). An off-vocabulary value
is **dropped and reported**: `DropUnknownFeatureValues`
(`VrModTagService.cs:447`) collects them with `UnknownTagValues`
(`VrModCategories.cs:198`), removes them from the entry, logs the dropped
values, and puts the same line in that source's run log
(`VrModTagService.cs:447-468`) — so a site renaming its categories shows up in
the log instead of looking like games quietly losing category tags. See also
**Source category allow-lists** below.

Tag *presence* means "accepted for this game"; the per-decision detail
(which source, when, by whom) lives in `config.json`, not on the tag.

### How a game's tags combine (union-all)

A game's tag set is the **union** of every tag yielded by every matched
entry (every mod, from every source), deduplicated by tag name. There
is **no single-value constraint across a game**: it can carry several
**categories** (a `UEVR` profile *and* a `VorpX` mod *and* full motion),
several **quality grades** (two mods graded differently), several
**mod statuses** (one mod still `Active`, another `Outdated`), and even
**conflicting facets** (`VRMod First Person` *and* `VRMod Third Person`)
— all coexist. The governing rule is **union-all**: *every tag a
source yields is applied to the game; conflicting values are both
kept.* (Same rule at the source level: "Cross-source overlap" below.)

A status set mixing `Active` with `Broken` is not a contradiction to resolve:
it means the game has a working mod *and* a broken one, which is the choice the
user is making. It is also why the majority status (`Active`, on 1,527 of PCVR
Central's 1,548 mods) is kept rather than dropped — a game with **no** status
tag then means "no source says anything about this mod", which is a different
fact from "a source says it works". Which mod each status belongs to is not
recoverable from the tag list; it is kept in `VrModEntry.AdditionalInfo`,
where PCVR Central writes a per-mod feature summary (`PcvrCentralParser.cs:220`
fills `AdditionalInfo` from `BuildModFeaturesInfo`, declared at `:660`).

**URLs are two fields, on purpose.** The `SourceUrls` list (`VrModEntry.cs:318`)
feeds the decision key, because `MakeDecisionKey` (`:489`) passes
`DecisionKeyComponent` (`:451`) through it — so its contents are load-bearing for
decisions users already stored. The `ListingUrls` list (`:374`) holds every URL
the entry was seen at — the page a bulk parser fetched, plus the item links found
inside the data — and never takes part in a key. A source whose whole catalogue
arrives in one request has no per-item URL of its own; its item links live here,
so a later per-item fetch (UnflatVR's phase 2, see `external-references.md`) does
not have to read the catalogue again. A parser that finds per-item URLs writes
them to `ListingUrls`, **not** to `SourceUrls`: the latter would move every
stored decision key and re-queue every accepted match. `MergeFeaturesInto`
(`BaseVrModParser.cs:1111-1116`) merges the listing URLs together with the other
fields when one game arrives from a source more than once.

Within one **entry** the categories are a **set** (`VrModEntry.Categories`):
a single mod can yield several categories (e.g. a RototRobot mod that
is both a UEVR profile *and* a full-motion rig yields `VRMod UEVR` *and*
`VRMod Full Motion`). `Category` remains a legacy single-value alias
(writing it appends to `Categories`); `Categories` is the source of truth. The
same applies to the graded facets: `Qualities`, `Motions` and `Statuses` are
collections and `Quality` / `Motion` (`VrModEntry.cs:231`, `:250`) are their
legacy single-value aliases, so one entry can carry several grades and several
motion levels. `Is6DOF` / `IsFirstPerson` / `IsThirdPerson` (`:171`, `:179`,
`:187`) stay one-valued per entry — they are yes/no answers, and both yes
and no add a tag. This is the **flat tags** model: a mod is a *set of tags*
with no first-match-wins category collapse (see the RototRobot fix below).

### Two scans, two triggers

| Scan | Method | Trigger | Result surface |
| --- | --- | --- | --- |
| **Full scan** | `VrModTagService.RunFullScanAsync` | Scan timer; Playnite startup (`OnApplicationStarted` runs a full library scan at every desktop-mode start, `VrModTagPlugin.cs:304`; the plugin declines fullscreen entirely); the **Full Scan** and **Review VR Mods** buttons, which live on the plugin's own settings page — Playnite shows that page under **Add-ons → Extensions settings** for this plugin; the plugin defines no Playnite `CommandDefinition`s | Timer → a Playnite **notification**. **Full Scan** → tags applied (no dialog). **Review VR Mods** → the **review dialog** built from the source cache (no scan); only a cold cache falls back to a full scan with `reviewAll: true`. |
| **New-game scan** | `VrModTagService.ScanGamesAsync` (batch; `ScanGameAsync` is the one-game case) | Two paths: `OnLibraryUpdated` → `NotifyLibraryUpdated` (diff against the known-game baseline), **and** the service's own `Database.Games.ItemCollectionChanged` / `ItemUpdated` subscriptions (`VrModTagService.cs:3214-3215`) — the latter is what catches a manually added game, which never raises `OnLibraryUpdated`. Batches are debounced 5 s (`DefaultNewGameDebounceMs`); more than `MaxPerGameScanBatch = 20` games in one batch runs **one full library scan** instead of a per-game scan. | Pending matches are **auto-applied** (tags written now, no dialog) — a game appearing in the library is not a moment to interrupt the user. The decision stays **Pending** (defined below). |

> **"Auto-applied", precisely (single-game scan):** the match's **tags** are
> written to
> the game immediately — so the tags are visible without a dialog — but the match's
> **decision** is left **Pending**; it is *not* saved as accepted. The game therefore
> shows the VR mod tags now, but the match reappears as a **Pending** row in
> the next
> full-scan review, where the user confirms it (→ accepted, and a source link
> is added)
> or rejects it (→ tags removed). Until confirmed, the game carries the tags
> but **no
> source link**.

The cut-off is a **scope threshold, not a performance calibration** (task 223,
owner decision 2026-12-08). Re-measured on the real catalog (4029 snapshot
entries over the dev library) the entry-driven scan only becomes the cheaper
route from about 250-350 renamed games, so batches of 21..~250 pay roughly
330% more wall-clock for the same batch. The constant stays because what it
buys is scope: a full scan refreshes the whole library, so a bulk rename also
fixes stale tags elsewhere, while the per-game route touches only the batch.
The crossover scales with catalog size, so no static constant tracks it; if
wall-clock ever matters more than that refresh, the cutoff is computed from
the entry count at drain time.

The **Review VR Mods** button opens the review dialog **without scanning**:
`VrModTagService.BuildReviewMatchesFromCache` recomputes the rows purely
from the in-memory source cache — no network, no progress window — so
the dialog shows **every** matched game (new and already-decided) with
pending sorted to the top. Only when no source has cached data at all
(a cold start, before the startup scan has populated the cache) does
it fall back to the *full* scan with `reviewAll: true`. The **Full
Scan** button runs the scan with no review callback (auto-applies
the matches, no dialog). The timer runs it with `reviewAll: false`
(pending only) and posts a notification instead of opening a window.

### How a scan flows

1. Playnite raises a start event (startup, settings button,
   timer, or a library update that added new games).
2. `VrModTagPlugin` dispatches to `VrModTagService`: full scan, or the new-game
   batch scan (`ScanGamesAsync`) for the games a library update just added.
3. For each **enabled** source the service fetches entries once
   (`FetchAllEnabledSourcesAsync`). Entries are cached per `SourceId`
   and served until `CacheDurationMinutes` expires; `ChangeIdentifier`
   decides the **source-status** change ("source changed since last
   scan"), not cache validity. Every request goes through `HttpHostGate` (4
   requests in flight overall, 1 per host) and `RobotsPolicy` (crawl-delay
   honoured). **Each source is isolated** so one failure neither cancels
   the others nor corrupts their tags (see the data-loss gate below).
4. Each entry is matched against the library: Steam App ID → exact
   normalized name → length-bounded Levenshtein (never a plain substring).
   A score below `FuzzyMatchThreshold` is a non-match, and only a score
   of exactly `1.0` (identical after normalization, or a shared normalized
   source identifier) is auto-Accepted — every other match is Pending.
5. Each match is checked against the **decision already stored for that
   pair** (this game + this source entry). A stored **Accepted** is applied
   again without asking; a stored **Rejected** is skipped and gets no tags;
   a pair the user has never decided on is **Pending** - the plugin has no
   opinion about it yet, and "Pending" is a stored state, not a transient one.
6. **Accepted** matches get their tags (and the entry's source deep link)
   applied to the game. **Pending** matches are collected for the review
   callback (dialog or notification) and otherwise change nothing - except in
   the new-game scan, where a Pending match's **tags** are written immediately
   while its decision stays Pending (see "Auto-applied, precisely" above).
7. After all sources, **stale tags** are removed — *but
   only if every enabled source succeeded*; if any source
   failed, removal is skipped (data-loss protection).
8. The pending list (or, for `reviewAll`, the full list) is handed to the
   review callback: a notification (auto) or the review dialog (manual).

> **The auto-scan notification.** The timer scan posts one Playnite
> notification — per-source failures and stale-removal skips, otherwise the
> number of
  > pending matches (`BuildAutoScanMessage`, `VrModTagPlugin.cs:1222`; the
  > dialog title names it a scheduled
> scan) — and clicking it opens the **review dialog** for that scan's pending matches.
> When the scan produced no pending matches the click target is `null`: the notification
> is informational and opens nothing. There is no "no news → settings view"
> target in
> the code, and the **Full Scan** button posts no notification at all.

---

## The scan flow

### Overview

```mermaid
flowchart TD
    A[Playnite events] --> B[VrModTagPlugin]
    B -->|OnApplicationStarted<br/>desktop mode only| T[Start scan timer<br/>+ startup scan when due]
    T -->|timer elapsed| E[RunScheduledScan<br/>full scan, notification]
    B -->|OnLibraryUpdated| C[ScanGamesAsync<br/>new games, batch]
    C -.->|more than 20 new games| G2[one full library scan]
    B -->|"Full Scan" button| G[RunFullScanApplyOnly<br/>full scan, no dialog]
    B -->|"Review VR Mods" button| D[RunReviewFromCache<br/>dialog from cache]
    D -.->|cold cache only| D2[RunShowGamesScan<br/>full scan, review dialog]
    B -->|settings Save| T2[OnSettingsChanged<br/>restart timer]

    D2 --> F[VrModTagService.RunFullScanAsync]
    E --> F
    G --> F
    F --> G3[Fetch enabled sources<br/>cached + per-source isolated]
    F --> H[Match entries vs library<br/>Steam ID / exact / Levenshtein]
    F --> I[Resolve decision per match]
    I -->|Accepted| J[Apply VRMod tags]
    I -->|Pending| K[Collect for review]
    F --> L{All sources OK?}
    L -->|yes| M[Remove stale tags]
    L -->|no| N[Skip stale removal<br/>data-loss protection]
    K --> O{reviewAll?}
    O -->|manual| P[Review dialog]
    O -->|auto| Q[Notification]
    C --> R[Match only the new games] --> S[Auto-apply pending<br/>no dialog]
```

**Diagram detail policy.** Orientation diagrams (this one, the
sequences below) stop at the *flow* and *object* level — they name
the moving parts and the branch points, not the per-class API surface.
The exhaustive method/field list is the **class diagram** and,
ultimately, the code; do not expect a diagram to be a complete reference.

### Full scan (`RunFullScanAsync`)

```mermaid
sequenceDiagram
    participant P as VrModTagPlugin
    participant S as VrModTagService
    participant R as VrModSourceRegistry
    participant SRC as IVrModSource (each)
    participant DB as PlayniteApi.Database
    participant U as Review dialog / notification

    P->>S: RunFullScanAsync(reviewCallback, reviewAll)
    S->>S: TryBeginScan() [gate: one scan at a time; a coinciding trigger is skipped]
    S->>S: Build game index (BuildGameIndex)
    S->>R: GetEnabledSources()
    loop Each enabled source
        S->>SRC: FetchEntriesAsync() [cached, per-source isolated]
        SRC-->>S: IEnumerable<VrModEntry>
        loop Each entry
            S->>S: Match (Steam ID / exact / Levenshtein)
            alt Accepted (existing decision)
                S->>DB: Apply tags
            else Pending (new)
                S->>S: Add to pending list
            end
        end
    end
    S->>S: RemoveStaleTags (only if all sources OK)
    S-->>P: Pending matches via callback
    alt reviewAll (manual)
        P->>U: Review dialog (all matched, pending first)
    else auto (timer)
        P->>U: Notification (new matches)
    end
```

### Single game scan (`ScanGameAsync`)

```mermaid
sequenceDiagram
    participant P as VrModTagPlugin
    participant S as VrModTagService
    participant R as VrModSourceRegistry
    participant SRC as IVrModSource (each)
    participant DB as PlayniteApi.Database

    P->>S: ScanGameAsync(game)
    S->>S: TryBeginScan() [gate; skipped if a scan is already running]
    S->>S: Fetch cached entries (if fresh)
    loop Each entry that matches this game
        S->>DB: Apply tags (auto, no review)
    end
    Note over P,S: Pending matches from a single-game scan are auto-applied (tags now, decision stays Pending — not accepted, no source link), not shown in a dialog
```

### Why the two routes once tagged different games, and why they no longer do

They used to implement different matching semantics. The per-game route
(`ScanGameCore`) scores every listing against the one game being scanned, so a
pairing matches when its name score reaches the threshold, an App ID agrees, or
a decision exists. The entry-driven route resolved each listing through
`FindGamesByIndex`, which constrains a listing to a single name family: every
game sharing the entry's exact normalized name — and when one exists that is all
it returns, fuzzy candidates are never considered — otherwise the games sharing
its single best-scoring normalized name, plus App-ID claimants and confirmed
decisions. A pairing outside that family, above threshold, with no App ID and no
decision, existed for the per-game route only: `ScanRouteBench` measured the
surplus at one to three games per run over renames that leave the name text
unchanged.

Task 222 chose the other direction: the per-game route's semantics became the
plugin's. `FindNonFamilyCandidates` now offers, beside the family rows, every
above-threshold pairing a listing has outside the family — ranked after them,
carrying a candidate rank and total, held as Pending and never applied — so one
scan shows every candidate and the user decides by saving, rejecting or blocking,
not by discovering the next one on the scan after rejecting this one. The filters
mirror the per-game route's, so the pair sets converge: decided pairs are skipped
or surfaced as decided rows exactly where the other route puts them, and App-ID
conflicts are refused in both. What stays conservative is application: a
candidate is a question, never a claim — nothing is tagged until a decision
accepts it, which is the same rule the family rows obey.

The family rule survives as what it always was at heart: the ordering and the
auto-apply hint, not a filter on what the user is shown.

---

## Matching (no substring)

`VrModNameMatcher` is a static utility shared by the service and
every parser; it only scores name pairs. The tiers themselves are
the service's lookup, `FindGamesByIndex` (`VrModTagService.cs:1287`),
and **a plain substring is never a match** (this is what eliminates
the sequel false positives — `hl` must not match "Half-Life 2"):

1. **Steam App ID** — the pairing rule that does not need names at
   all. Both sides publish ids: Each source that publishes one has its
   own way of knowing it, and **no source verifies an id by fetching
   the Steam product page** — nothing in the plugin does that: **PCVR
   Central** reads the `steamAppId` field of its own catalog JSON
   (`PcvrCentralParser.ReadSteamAppId`: a positive integer counts,
   `"$undefined"`, a zero, a negative and any other text do not); **Steam
   Curator** reads the `data-ds-appid` attribute of each curator item and
   builds the listing's store URL from it; **Flat2Vr** and **RototRobot**
   read it out of the Steam store link on the listing card; **UeVR Profiles**
   reads the `appID` field of its Firestore record; **UnflatVR** reads the App ID
   its own catalogue resolved (602 of its 715 hubs carry one). CompoundVR, VorpX,
   LukeRoss, ReFramework and the two hubs (`MrNlceHub`, `MrSurvivorHub`)
   publish none. On the library side an id comes from the game's `Links`
   to `https://store.steampowered.com/app/…` (`TryGetSteamAppIdFromLink`)
   **and**, when the game came from the Steam library plugin, from
   `Game.GameId` (`TryGetSteamAppIdFromProviderId`). Every id, scraped
   or read, passes the same validity rules before it may pair anything
   (`VrModEntry.NormalizeSteamAppId` on assignment; `SteamAppIdForMatch`
   exposes only a canonical, all-digit, length-bounded one). The per-scan
   maps are `_gameSteamAppIds` (game → the ids it claims) and `_steamCache`
   (App ID → every game claiming it), both built by `BuildGameIndex`
   (`:628-629`, filled at `:659-664`) from `ComputeGameSteamAppIds`. Matching,
   ranking, suggestions, tag computation and the game-driven scan all read
   the same primitives — `VrModEntry.SteamAppIdForMatch` (the only accessor
   matching is allowed to use), `GetGameSteamAppIds`, `SteamIdsMatch`,
   `SteamIdsConflict`. A shared id pairs them even when the names share
   nothing. **Conflicting** ids (both sides publish one, none shared)
   refuse a pairing the names would have made — and the refused pairing is
   still shown as a suggestion, flagged, ranked last. Silence is never a
   refusal: a listing with no id (the name-only sources) or a game with no
   Steam link matches exactly as before. An entry whose App ID the library
   has no link for is **not** stuck: name matching still runs below it.
2. **Exact normalized name** — normalized source name equals normalized
   game name → every game sharing it, i.e. store duplicates, and the
   lookup stops there (`:1239-1254`). Two normalizers are in play:
   `VrModNameMatcher.Normalize` (strip VR suffixes, lowercase, `-`/`_` → space,
   remove `.`, fold accents, collapse runs of spaces, trim, then write a series
   ordinal in digits) and the index-side `VrModTagService.NormalizeForMatchFast`
   (the same result in one pass; the two steps that cannot be done in a single
   pass are gated, so an ordinary ASCII name allocates nothing extra). The
   differential test locks them to the same output — over names carrying accents,
   ordinals and doubled spaces, not plain ASCII only.
   The three canonicalizations are there to close keys, not to score better: on
   2 520 real library names against 695 real catalog headings they change no
   pairing outcome at all, and each one merges a pair of library entries that
   were sitting on two keys (`Amnesia:  The Dark Descent`, `Trüberbrook`,
   `Syberia 2` / `Syberia II`) so a listing reaches every copy of the product.
   The ordinal rewrite has three exclusions and a value range, all measured on
   those same names: `x` is never a numeral (13 names carry a standalone `x`,
   `X-Wing` alone being four of them, and not one means twelve); a single roman
   letter that *opens* a name is a word (`I am Fish`, not `1 am fish`); and `i`
   *inside* a name is the pronoun, so `Before I Forget` and `I Have No Mouth And
   I Must Scream` keep their spelling while `Ultima Underworld I` and
   `Estranged: Act I` become `… 1`. What leaves `dlc`, `xl`, `dx`, `dc`, `il`,
   `xd` and `civil` alone — every one of them a standalone token in a real name
   here, every one spelled only in roman letters — is the 1-to-20 value range,
   not a word list. Dots stay **deleted** rather than spaced:
   that is what lets `Q.U.B.E. 2` and a heading written `QUBE 2 VR` land on one
   key, and spacing them loses those pairings and gains none.
   A library game is filed under a **second** key as well: its name with a
   re-release tail taken off
   (`Tomb Raider: Game of the Year Edition` also sits under `tomb raider`,
   `:654-656`), and every game-driven path carries that key beside
   the name as written — `NameScoreFor` (`:1103-1117`), `ScanGameCore`
   (`:2689`), `GetVrModEntriesForGame` (`:3356`) and `ComputeTagsForGame`
   (`:3395`) pass it to `EntryMatchesGame`. Only a tail of known re-release
   wording qualifies (`VrModNameMatcher.EditionTailWords` `:841` and
   `StripEditionTail`
(`VrModNameMatcher.cs:945`), through `VrModTagService.EditionTailVariant`
   `VrModTagService.cs:985`): the cut runs back from the last token,
   needs at least one edition
   word, and stops at the first word that is not packaging (`Thief Gold`
   keeps `gold`, `Outer Wilds` keeps `wilds`). Extra key, never a rewrite,
   and on the library side only — measured on 695 listing titles against
   2 520 library names by the out-of-repo A/B harness (what it is, and what
   it measured, are under [Unusual things to know](#unusual-things-to-know)):
   144 pairs
   with the rule against 135 without it, better than the comparison
   plugin's word-level strip, which scored 142 and cut `wilds` out of
   `Outer Wilds`, pairing *Outer Wilds VR* with *The Outer Worlds* at 0.818.
3. **Length-bounded Levenshtein** — only when no exact name hit: the
   best-scoring normalized name among the candidates sharing its 3-character
   bucket prefix (`HashBucketChars = 3`, `VrModTagService.cs:71`; the bucket
   walk is `:1259-1268`), and every game sharing *that* name (`:1287-1301`).
   Score = `1 - dist/maxLen`, returned only if >= the caller-supplied
   `threshold` (`FuzzyMatchThreshold`, default `0.80f`, validated to 0.50-1.00).

`GetMatchScore(sourceName, gameName, threshold)`
(`VrModNameMatcher.cs:519`) returns the best score of a pair,
or `-1` for no match. `Normalize` / `StripVrSuffixes` clean
names; `MakeDecisionKey` builds the persistence key (see below).

The **other direction** — which cached entries could match a given
game, which is what the review dialog and the reconciliation passes
ask — does not scan names at all. It queries the catalog index
(`GetCachedEntriesForGame`, `VrModTagService.cs:5197`) under each
key the game goes by (`GameKeysForLookup`, `:5000`: the name
as written, plus the name without a re-release tail where it has
one), whose prunes are derivations of the matcher's own: a length
window derived from the threshold and a letter-overlap upper bound
(`LetterOverlapUpperBound`, `:5054`), each with a one-character
margin so float rounding never decides a match, then
`CanReachSimilarity` (`1 − |Δlength|/maxLen` must reach the
threshold, `VrModNameMatcher.cs:577-584`).

The legitimate fuzzy matches (anything below a perfect 1.0) are
*expected*, but they are never auto-accepted. What decides is
**two different scores for one pairing**, because a shared App
ID makes the pairing score 1.00 without making it a decision:

- `MatchScoreFor(entry, game)` — what the pairing is **worth**:
  1.00 when the App IDs agree, otherwise the name score. Used
  for the threshold gate, for ranking, and for the score column.
- `NameScoreFor(entry, game)` — the name score alone, i.e. whether
  the plugin may **act** without asking. Only an exact name
  match (1.00 from the names) licenses an automatic Accept.

So `MatchDecision.Accepted` without a user requires an exact name match
(`ReviewRowStatus(decision, score, autoAccept, threshold)`, and the same
test at each decision site in the full scan, the game-driven scan and
the review-from-cache path). A pairing that is 1.00 **only** because the
two records publish the same Steam App ID is certain about the product
and undecided as a mod: it is a **Pending** row, in the review pass
and in the plain scan pass alike — the scan pass no longer applies its
tags, records it in `_lastSuggestions` with the reason "shared Steam
App ID", and keeps the game out of stale-tag removal until somebody
decides. Everything the name rules accept on their own behaves as before.

One source entry can match several `Game` rows: a title imported
from several stores yields several rows with an identical name.
`FindGamesByIndex` returns all of them (exact and fuzzy paths alike),
and each duplicate becomes its own review row and its own decision.

### Name runs, and the suggestions they produce

The tiers above answer one question: *may this listing be tagged as this
game*. They cannot answer the other question a user has — *is there a game
in my library this listing is about, that the lookup cannot see*. Two live
cases show the gap: *Age of Wonders 3* (a PCVR Central listing) against
*Age of Wonders 4 Golden EDITION* (a library game), and a GOG copy of *The
Elder Scrolls III: Morrowind GOTY Edition* against a listing called just
*Morrowind*. The first is refused by the hard exclusions, the second never
becomes a candidate at all — the listing name is a prefix of the *middle* of
the game name, so it is in neither 3-character bucket. Only the second shape
reaches a review row: a name disagreement is a refusal, and it stays one.

Rather than widen the tiers, this is a **second lookup with its
own verdict and its own rules**, whose output is never applied:

1. **`VrModTokenRun` / `CompareTokenRuns(sourceName, gameName)`**
   (`VrModTokenRun.cs`, `VrModNameMatcher.cs:1045`) classifies a normalized
   pair as `Unrelated` / `SameProduct` / `NeedsALook` / `DifferentProduct`.
   A *run* is the maximal leading stretch of word tokens that occurs in
   both names. Tokens are plain normalized strings from `TokenizeForMatch`
   (`:1007`) — letters, digits, apostrophes and hyphens survive, so a
   trademark glyph stays inside one token (`3™` is a single token). It tokenizes
   `NormalizeWords` — `Normalize` without the ordinal rewrite — because that
   rewrite is a key canonicalization: the tier parses ordinals itself
   (`ParseRomanNumeral` sees that `III` and `3` are one value), and its
   leftovers are quoted to a person, so they must be the words the library
   actually has. A token
   counts as an identifier when `ParseRomanNumeral` (`:666`, values 1 to
   `MaxRomanNumeralValue` = 20 at `:587`) or `IsIdentifierToken` (`:1028`)
   accepts it. A side's leftovers are judged by `PackagingWords` (`:856`) or
   an ordinal whose value the other name carries too (the leftover test is
   `LeftoversAreAgreedWording`, `:1166`, through `IdentifierValueOf`, `:1192`).
   - no shared run → `Unrelated`;
   - **carry filter** — after dropping packaging tokens, every leftover on
     a side must be contained in the *other* side's run: a listing whose
     leftover words are not in the game name ("Assassin's Creed Valhalla" vs
     "Valhalla Hills") is a different product, and a game whose leftover words
     are not in the listing name ("…Morrowind GOTY Edition" vs "Morrowind")
     is a different product **from the listing's point of view** — which
     is exactly the shape that makes a suggestion rather than a match;
   - **disagreeing ordinals** (`3` vs `4`, `II` vs `III`) →
     `DifferentProduct`, *unless* the leftovers on both sides
     are agreed wording (`Game` vs `Game Game of the Year`,
     `3 Unlock Unlocking` vs `3`); the escape is deliberately two-sided,
     since a one-sided leftover is what the carry filter exists to refuse;
   - **edition-word disagreement** (one side carries an edition
     word and the other a non-empty leftover) → `DifferentProduct`;
   - otherwise `SameProduct` when both sides' leftovers
     are agreed packaging wording (`BioShock Infinite` vs
     `BioShock Infinite Complete Edition`), `NeedsALook` when they are
     not (`Morrowind` vs `The Elder Scrolls III: Morrowind GOTY Edition`,
     whose leftovers are a series prefix rather than packaging).
2. **`BuildGameIndex`** (`VrModTagService.cs`) fills `_gameTokenIndex`:
   each *word* token of every library game maps to the games carrying it,
   alongside the 3-character prefix buckets the candidate path already used.
   `FindSuggestedGames(entry)` searches the listing's tokens in **rarest-first
   groups**: every token with one posting count is tried before the next
   posting count is, and the group that first admits a candidate ends the
   search — a word the library does not have at all is skipped, a token
   carried by more than `SuggestionPostingCap = 40` games is skipped (no live
   listing reaches that cap), and a rarer token that names nothing does not
   end the search: 'Yooka-Laylee Mod VookaRaylee by Eusth' reaches the library
   through `mod` (5 games, none of them the product) and the search continues
   to `yooka` (6 games). The group is the unit because posting counts belong
   to the library, not to the listing: 44 of the 1 348 live listing names tie
   for their rarest library-present word, and searching the whole tie group
   costs 57 CompareTokenRuns calls out of 7 569 (+0.8%) while a per-word
   stop lets the order the listing wrote its words in decide which rows a
   person is offered. Only `SameProduct` / `NeedsALook` verdicts where one
   name is carried whole become a row — at most `SuggestionRowsPerEntry = 2`
   per listing, chosen by App-ID agreement, then verdict kind, then how
   much of both names the shared run explains, then the display score.
3. **`VrModMatchSuggestion`** carries the verdict for display: `Reason` (built
   from the run — which words agree, in what order, and which words are left
   over on each side) and `DisplayScore`. It also carries `SharedTokenCount`
   and `LeftoverTokenCount`, which order candidates and are never shown:

**Accepting a suggestion closes the lookup gap, per mapping.** `BuildGameIndex`
also builds `_decidedListingGames` (`BuildDecidedListingIndex`): the
**Accepted** decisions indexed by listing (`sourceId||identity` → the game
ids somebody confirmed for that listing — the decision key already carries
both halves, so this is that key cut at its last `||`). `FindGamesByIndex`
consults it first, through `StoredListingKeys`, which tries both shapes
a stored listing half can have (a stable identity today, a bare display
name for the keys written before listings carried one). A library game
stored under *…Morrowind GOTY Edition* therefore becomes a match for a
listing called *Morrowind* on every later scan, whatever either is called
afterwards, because the lookup is keyed by listing identity and game id
rather than by the two name strings. Scope is exactly the mapping the user
accepted: *Age of Wonders 4* staying Rejected does not make *Age of Wonders
3* a match, and only Accepted decisions index at all — a Rejected one
is a refusal and a Pending one is a question. Decision keys are built by
`VrModNameMatcher.MakeDecisionKey`, so a decision written from a suggestion row
and one written from a real candidate are the same record with the same key.

**What a suggestion is never allowed to do.** No scan applies it: it writes
no tags, no links and no decision, and the entry loop `continue`s past the
matched path before any auto-apply code runs. It is excluded from the match
counts, from changed-tag reporting and from link reconciliation. Every scan
collects them into `_lastSuggestions` (readable as `LastSuggestions`) and
`LogScanSummary` prints the count plus the first ten pairings, so a user who
never opens a dialog still hears that these pairings exist. They become review
rows only in the review-everything pass (`reviewAll`) — the pending-match dialog
is a dialog about matches and its Bulk Accept acts on every row in it, so a
row the rules merely suspect is not put under a button that means "this is the
game". In the grid a row is marked **Suggested** with the reason as the status
cell's tooltip; accepting it there goes through the ordinary `ApplyDecisions`
path like any other row, which is the only way a suggestion becomes a match.

---

## Decisions & persistence

- **Key**: `VrModEntry.MakeDecisionKey(sourceId, gameId)` →
  `VrModNameMatcher.MakeDecisionKey` → `"{sourceId}||{identity}||{gameId:D}"`
  (`VrModEntry.cs:488-489`, `VrModNameMatcher.cs:714-718`). In the service
  every read, write and clear of a mapping goes through one funnel,
  `EntryDecisionKey` (`VrModTagService.cs:2523`). The middle component is
  the listing's **identity** (`VrModEntry.DecisionKeyComponent`, computed
  at `VrModEntry.cs:451`, documented at `:418-450`): `steam:<App ID>`,
  else `url:<host><path>`, else the name. So a listing that keeps its
  App ID or its page URL keeps its decision across a site rename, and
  a name-shaped key only happens when the source names listings; the
  listing's display name is what the review surface shows, never the key.
  Because the key is identity, a rename does not resurrect an answered
question: `TryRekeyDecision` (`VrModTagSettings.cs:965`) moves the
decision, its timestamp and its tag baseline to the new key on the scan
that first sees the listing, and legacy name-shaped keys are migrated
  once (`RemoveLegacyNameKeyedDecisions`, `:1178`). Identity changes the
  **key**, not how a listing is **found**: an App-ID listing still goes
  through name matching when the library has no Steam link for it (see
  **Matching**). A source that only names listings keeps a name-shaped
  key **on purpose**: with no identity to key on, a rename is a new
  question. The decision is **per mapping** (source, entry, game) — **not
  per category**: a mod that yields several categories is still one yes/no
  ("is this source's game the same as this Playnite game?"), so a single
  decision covers all its categories. A user can still reject a title for
  one source and accept it for another with no cross-source interference.
- **Stored** in `config.json` as **three flat maps of strings**,
  never a per-key object: `MatchDecisions` (key → decision status
  string), `SourceTagsByDecision` (key → the newline-joined tag names
  that decision recorded; only an **Accepted** decision carries this
  baseline), and `DecisionTimestamps` (key → ISO 8601 UTC stamp). All
three are published copy-on-write on every change (`SetDecisionByKey`
`VrModTagSettings.cs:833`, `ClearDecisionByKey` `:868`) so a walker
  never sees a half-written map; code that enumerates decisions
  while a scan may write takes `SnapshotMatchDecisions` (`:709`).
- **The stamp** is created on first record of the pair
  (`EnsureDecisionTimestampUtc`, `VrModTagSettings.cs:1556`) and
  feeds the dialog's `Saved at` column. Every decision write
**overwrites** it with the write time (`SetDecisionByKey`,
`VrModTagSettings.cs:833-861`, stamp written at `:836`), so for
  a decided pair it is the last decision time, not the discovery
  time. There is no 5-minute first-seen rule anywhere in the code.
- **Tag presence** ⟺ an Accepted decision, **or** a Pending match a scan
  auto-applied (new-game scan, or any scan with no review callback — see
  "Auto-applied, precisely" above). An Accepted decision adds the umbrella +
  category (+ facet) tags; reverting to Pending clears the decision and
  removes the tags; Rejected removes the tags and clears the decision.
  Scans never write a Pending decision — the only decision writes in the
  codebase are the review dialog's Save (`VrModReviewDialog.xaml.cs:470`).
- **What does NOT persist:** the review dialog's in-memory `Status`
  edits are only persisted when the user clicks **Save** in the dialog.
  A pending auto-apply (no review callback) applies tags but stores no
  decision, so the match re-appears next scan until the user decides it.

---

## The review dialog

`VrModReviewDialog` (WPF window) is the decision surface. Rows
are `VrModReviewMatchEntry`, **one per mapping** (source, entry,
game) — a single mod shows once with **all** its categories
(not one row per category), so a game in several sources
shows once per source — plus **one line per blocked listing**
(`IsBlockRow`), which is not a mapping and names no game.
The model is text-only, not checkboxes:

- **`Status`** (`Pending`/`Accepted`/`Rejected`) is the single source of truth.
- **`DisplayStatusText`** (`VrModReviewMatchEntry.cs:571`) is what the user
  sees, derived from `Status` × `PersistedDecision` (the decision that was
  saved when the dialog opened) × `IsSuggestion` × `IsBlockRow`:
  `Saved` / `New` (accepted), `Rejected` / `Rejected (new)`,
  `Pending` / `Suggested`, and on a listing's own line
  `Blocked` / `Blocked (new)` / `Unblocked`. `New` and `(new)` mean the same
  thing — decided this session, so still the user's to cancel — and
  `Suggested` is spelled out rather than folded into `Pending` because a
  Pending row is a fit the rules are confident about while a Suggested row
  is a pairing they will not call a fit at all.
- **`IsUnsaved`** (italic styling) = a decided row
  whose `Status` differs from `PersistedDecision`.
- **Three block members, and they mean different things.** `IsBlockRow`
  marks the listing's own line. `ListingIsBlocked` is a fact about the
  listing and is what makes the **Status** filter answer `Blocked` with the
  listing's line *and* its surviving pairings. `BlockState` means only
  "this row carries a block change to the next Save" — so blocking from a
  pairing row marks that row **and** creates the listing's line at once,
  which keeps the grid reading the same before Save as after it. Nothing
  about presentation may key on `BlockState`: a pairing row keeps its own
  state and its own look, because one status cell can speak one fact.
- **Double-click** cycles `Pending → Accepted → Rejected → Pending`
  (row-level, not cell-level).
- **Save** applies every row: Accepted → add tags, Rejected → remove
  tags, Pending → clear decision. **Reset all decisions** (a destructive
  button) opens a dialog that clears every decision so all matches are
  re-reviewed; it can also remove the tags that were already applied.
- A filter box (Playnite-style, with a clear button)
  filters by text; a **time** combo filters by when the decision was saved
  (All times / Last hour / Last day / Last week / Last month);
  **Status** is a ticking filter over the states; **Changed only** is a
  discrete toggle. The grid sorts on `RowStatus` + `StatusSortRank`, which
  is why setting `Status` raises change notifications for both: a row whose
  state moved has to leave or enter the filter *and* move in the grid.
  Blocked lines take part in whichever sort is chosen and are grouped only
  by **Status**, where they rank last. The **Columns…** menu shows/hides
  columns (**Saved at** is the one hidden by default); a column is
  reordered by dragging its header.
- **Changed tags**: an accepted match whose source tags changed since
  the last accept is flagged three ways — a **Changed** column shows the
  added/removed tags (e.g. `+ VRMod 6DOF`), the **Tags** cell goes italic
  with a trailing "↑" marker (hover shows the same delta), and a **Changed
  only** checkbox filters to just those rows. The delta is computed against
  the tag set stored when the match was accepted (`SourceTagsByDecision`).
- The "↗" button opens the entry's per-game page (or the source website).

```mermaid
flowchart TD
    A[Open with matches] --> B[Rows deduped per mapping (source, entry, game) + one line per blocked listing]
    B --> C[Render: text status, Saved at, Columns menu]
    C --> D{User double-clicks a row?}
    D -->|cycle Pending/Accepted/Rejected| E[Update Status, IsUnsaved]
    E --> D
    D -->|Block / Unblock in the row menu| I[BlockState on the selected rows + the listing's own line added or lifted]
    I --> D
    D -->|Save| F[Apply every row: Accepted add / Rejected remove / Pending clear]
    F --> G[Commit decisions + block entries]
    D -->|Reset all decisions| H[All rows Pending; blocks cleared; optionally also remove tags]
```

---

## Staying up to date

Playnite does check for add-on updates, and this plugin cannot use it.
`Addons.CheckAddonUpdates()` asks `api.playnite.link` for every installed
add-on id, and an id it does not know comes back empty — at which point the
add-on is skipped without a word. That database is the only source the
notification has, submissions of new plugins to it are on hold, and there is
no hook by which a plugin could register itself. So the built-in "some
add-ons have updates" list will not show this plugin, and no code in this
repository can change that.

What the plugin does instead, in `VrModUpdateChecker`:

- **Ask its own publisher.** One request to the GitHub Releases API for this
  repository. A release counts when it is published (not draft, not
  prerelease), its tag parses as a three-part version, and it carries a
  `.pext` asset the plugin is allowed to fetch.
- **Compare with what is installed.** The installed version is the assembly's
  own, rounded to three parts. Only a strictly higher version is an update.
- **Say so, quietly.** A notification in Playnite's bell, under one fixed id,
  so repeated scans do not stack copies of the same news. It carries no
  download and no install — its only action opens the update window.
- **Show what changed, then ask.** The window lists the release notes of every
  version since the installed one and offers the download as its single
  button.

The install itself is Playnite's. The downloaded package is opened with the
shell, which is the same path a double-clicked `.pext` takes: Playnite shows
its own confirmation, queues the install, and applies it on the next start.
The plugin never replaces its own files, and cannot restart Playnite.

Because the download comes from the network and the resulting file is handed
to a program that loads it as code, the rules on the way there are strict:
https only; hosts pinned to GitHub's API and release hosts; a URL carrying
credentials is refused; a redirect is re-checked host by host; the listing
and each file have byte ceilings; and the asset name is reduced to a file
name before it is ever used to build a path. `SECURITY.md` states the same
gates from the threat side.

The downloaded package lands in the plugin's own data directory
(`ExtensionsData/<plugin id>/updates/`), not in Playnite's temp folder,
which has one consequence the cleanup has to respect: handing a package to
Playnite only queues it, and the install on the next start reads **that
exact path**. So the cleanup at startup removes a package only once its
version is installed, or once a newer download has superseded it — and never
the file the current session handed over.

## Uninstall cleanup

Playnite has no uninstall hook for extensions, so a clean uninstall is
*detected*, not invoked. Removing the plugin from Add-ons makes Playnite write
the plugin's install directory into an uninstall queue (`extinstalls.json`
in the app directory); the queued files are deleted at the *next* Playnite
startup — after the running app has already unloaded the extension. The only
window where the plugin itself can still act is the shutdown in between.

`VrModTagPlugin.OnApplicationStopped` checks the queue for its own directory. If
an uninstall is pending, it runs `VrModTagService.UninstallCleanup()` **before**
`_tagService.Dispose()` (the cleanup needs the live database handles):

1. `ClearAllDecisions()` — drop every saved match decision.
2. `RemoveAllVrModTags()` — strip every `VRMod*` tag from every game and remove
   the plugin-owned source links from matched games (one buffered update pass).
3. Remove every `VRMod*` tag definition from the Tag collection.
4. Delete the plugin's settings file (and its settings directory).

After that, Playnite's own startup deletes the queued plugin directory, so
nothing the plugin wrote is left behind. If the app is killed before shutdown
(cleanup never runs), Playnite still deletes the plugin files — the library
tags simply stay, which is the same state as a manual "Reset and remove tags".

---

## Object model

A map of how the pieces relate — **not** a complete API listing
(read the code for method bodies). Grouped by responsibility:

```mermaid
classDiagram
    class IVrModSource {
        +SourceId : string
        +DisplayName : string
        +WebsiteUrl : string
        +IsEnabled : bool
        +ChangeIdentifier : string?
        +FetchEntriesAsync() : IEnumerable~VrModEntry~
        +GetCanonicalName(entry) : string?
    }

    class BaseVrModParser {
        <<abstract>>
        #SharedHttp : HttpClient
        #FetchStringAsync(url) : string
        #NormalizeForMatch(name) : string
        #StripVrSuffixes(name) : string
    }

    class VrModEntry {
        +GameName : string
        +Categories : List~string~
        +Category : string  (legacy alias)
        +Is6DOF : bool?
        +Quality : string?
        +SteamAppId : string?
        +SourceId : string?
        +SourceUrl : string?
        +Author : string?
    }

    class VrModNameMatcher {
        <<static>>
        +Normalize(name) : string
        +StripVrSuffixes(name) : string
        +ComputeSimilarity(a, b) : float
        +LevenshteinDistance(s, t) : int
        +GetMatchScore(src, game, threshold) : float
        +MakeDecisionKey(srcId, srcGame, gameId) : string
    }

    class VrModSourceRegistry {
        -_sources : List~IVrModSource~
        +Register(source) : void
        +GetSource(id) : IVrModSource
        +GetEnabledSources() : IVrModSource[]
    }

    class VrModTagService {
        -_sourceCache : ConcurrentDictionary~string, (DateTime, List~VrModEntry~)~
        +RunFullScanAsync(Action, reviewAll) : Task
        +ScanGamesAsync(IEnumerable~Game~) : Task~bool~
        +ScanGameAsync(Game, Action) : Task
        +SeedKnownGames() : void
        +NotifyLibraryUpdated() : void
        +ComputeTagsForGame(Game) : List~MetadataNameProperty~
        +GetVrTagsForGame(Game) : List~MetadataNameProperty~
        +RemoveTagsForSource(sourceId) : int
        -FetchAllEnabledSourcesAsync() : ...
        -ApplyEntryTags(Game, entry) : List~Guid~
        -ReconcileMatchedGameTags(...) : void
        -RemoveStaleTags(HashSet~Guid~) : void
    }

    class VrModTagPlugin {
        +GetMetadataProvider(options) : OnDemandMetadataProvider
        +GetSettings / GetSettingsView
        +OnApplicationStarted
        +OnLibraryUpdated
        +RunScanWithProgress(autoScan) : void
        +RunShowGamesScan() : void
        +RunFullScanApplyOnly() : void
        -RunScanWithProgressCore(reviewAll, autoScan) : void
        -RunScheduledScan() : void
    }

    class VrModMetadataProvider {
        <<OnDemandMetadataProvider>>
        +GetTags(args) : IEnumerable~MetadataNameProperty~
        +GetLinks(args) : IEnumerable~Link~
    }

    class VrModSettingsViewModel {
        <<ISettings, ObservableObject>>
        +SourceRows : ObservableCollection~SourceRow~
        +AcceptedCount : int
        +FullScanCommand : ICommand
        +ReviewCommand : ICommand
        +HelpCommand : ICommand
        +BeginEdit / CancelEdit / EndEdit : void
        +VerifySettings(errors) : bool
    }

    class VrModReviewMatchEntry {
        +GameName : string
        +Categories : List~string~
        +Category : string  (legacy alias)
        +Status : MatchDecision
        +PersistedDecision : MatchDecision?
        +IsUnsaved : bool
        +DisplayStatusText : string
        +SavedAtDisplay : string
    }

    class VrModTagSettings {
        +FuzzyMatchThreshold : float
        +ScanIntervalMinutes : int
        +CacheDurationMinutes : int
        +GetDecision(srcId, srcGame, gameId) : MatchDecision
        +SetDecision(srcId, srcGame, gameId, d, tags) : void
        +ClearDecision(srcId, srcGame, gameId) : void
    }

    IVrModSource <|.. BaseVrModParser
    BaseVrModParser <|.. RototRobotVrModParser
    BaseVrModParser <|.. Flat2VrParser
    BaseVrModParser <|.. UeVrProfilesParser
    BaseVrModParser <|.. ReFrameworkParser
    BaseVrModParser <|.. PcvrCentralParser
    BaseVrModParser <|.. MrNlceHubParser
    BaseVrModParser <|.. MrSurvivorHubParser
    VrModSourceRegistry o-- IVrModSource
    VrModTagService --> VrModSourceRegistry
    VrModTagService --> VrModNameMatcher
    VrModTagService --> VrModEntry
    VrModTagService --> VrModTagSettings
    VrModTagPlugin --> VrModTagService
    VrModTagPlugin --> VrModMetadataProvider
    VrModTagPlugin --> VrModSettingsViewModel
    VrModSettingsViewModel --> VrModTagSettings
    VrModSettingsViewModel --> VrModTagPlugin
    VrModReviewMatchEntry --> MatchDecision
```

Fifteen parser classes extend `BaseVrModParser` and differ only in
how they fetch and parse; the diagram draws the base once rather
than fifteen times. What the diagram deliberately does **not**
draw: the fifteen parsers (see **Source implementations** below),
`VrModSourceRowViewModel` (one settings-grid row per source, held by
`VrModSettingsViewModel.SourceRows`), the `VrModSettingsView` UserControl,
`VrModSourceLogDialog`, and the two network classes `HttpHostGate` and
`RobotsPolicy`, which are used by `BaseVrModParser` rather than by the service.

---

## Unusual things to know

These are the project-specific behaviours that are not
obvious from the code and that have caused bugs before.

- **No substring matching, ever.** A plain substring returns `-1`. This
  is a deliberate policy to kill sequel false positives (`hl`, `doom`,
  `fallout`, …). Don't "simplify" the matcher back to substring search.
- **Two name normalizers, test-locked (don't merge them).**
  `VrModNameMatcher.Normalize` is the canonical one
  (whole-string `ToLowerInvariant`; used by `GetMatchScore`).
  `VrModTagService.NormalizeForMatchFast` is a deliberate single-pass
  StringBuilder fast path for the hot loops (`BuildGameIndex`,
  `FindGamesByIndex`). They must agree on every realistic name, accented
  or plain — not ASCII only, which is all the lock used to cover. They
  differ in allocation count and in Unicode lowercasing, so merging them
  into one method would either add allocations to the hot path or change
  the matcher's behavior. One thing exists purely to keep them equal: the
  fast path folds accents *after* its single pass, so it re-collapses
  spaces the fold un-separated (a combining mark standing between two
  spaces). The differential test
  `NormalizeForMatchFast_MatchesCanonicalNormalize` locks them to
  identical output — if one changes, the test fails.
- **Rules from the comparison plugin that were measured and deliberately not
  copied.** An out-of-repo A/B harness (not part of this repo) compiles this
  repo's `VrModNameMatcher` and `VrModTokenRun` next
  to the other plugin's `TitleNormalizer` and runs both over 2 520 real library
  names against 695 catalog headings. Measured 2026-11-02 against this history:
  **144 pairs match under our rules, 110 under theirs, 95 under both, 49 match
  only for us, 15 only for them** (of those 15: 6 edition-suffix removal, 4
  year-separated, 3 mod-word peel, 2 roman-to-digit). Four refusals follow,
  and none of them is an oversight to be "fixed" by copying the other side:
  - **Their normalizer as a whole.** They keep `by Author` inside the
    exact key; we peel it. All 49 ours-only pairings have a ` by `
    on the listing side (`Mass Effect Legendary Edition by Halycon` →
    *Mass Effect Legendary Edition*, `BioShock Remastered by BioVRDev`
    → *BioShock Remastered*), so their scheme matches 34 fewer pairs
    on this data. Their multi-key scheme also assumes a library game
    is never named with an edition suffix — **150 of 2 520** names
    here carry one, which is what the re-release lookup key is for.
  - **Roman numerals converted to digits.** Their `II → 2` accounts
    for **2 of the 15** theirs-only pairings (`Quake II VR` ~
    `Quake II (Original)`, `Star Wars Battlefront II (PSP) VR` ~
    `STAR WARS Battlefront II (Classic, 2005)`). Our token run treats
    a numeral disagreement as `DifferentProduct` on purpose, because
    `II`/`2` is exactly where a sequel or a remaster hides. Do not
    confuse that with `ParseRomanNumeral` (`VrModNameMatcher.cs:666`,
    used at `:632`): that is what *recognises* a numeral as an identifier
    so the run can split on it — it never makes `II` and `2` equal.
  - **A stricter author peel.** Their rule peels the author tail only when
    the tail looks like a handle. On this data that stops peeling **157 of the
    267** ` by ` headings and drops **17 correct pairings while adding none**,
    and the collision it exists to prevent — two different products collapsing
    onto one key — occurred **0 times** across all 2 520 names. Not copied.
  - **`mod` added to `PackagingWords`** (`VrModNameMatcher.cs:856` — the
    set that lets a leftover word count as agreed wording rather than a
    second title). Measured the same day: the seven words the re-release tail
    strips (`edition`, `editions`, `goty`, `complete`, `gold`, `vanilla`,
    `directorial`) and its four fillers (`the`, `of`, `game`, `year`) are
    **already** in that set, so the stated reason for the change is already
    met. `mod` is not in it, and adding it would not change any match:
    `VrModTagService.cs:1605` admits `SameProduct` **and** `NeedsALook`
    as candidates, so a verdict only re-ranks a candidate (`:1522`) and
    rewords the reason shown to the user (`:1582`). On this library a
    standalone `mod` token appears in **6 of 2 520** names and every one of
    them is a real mod product (`Half-Life 2: VR Mod` and its two Episodes,
    `Just Cause 2: Multiplayer Mod`, `Killing Floor Mod: Defence Alliance 2`,
    `Conan Exiles Mod Dev Kit Test Live`); the pairs it would relabel
    are those products measured against their base game, which is the
    mislabeling the set's own comment warns about. Not added. The principle
    behind those four, recorded 2026-11-02: a wrong suggestion costs the
    user one click in the review dialog, a missing suggestion costs a
    match they never learn exists, so the name rules should surface more
    rather than fewer — and the safety net is the Pending row plus the
    App-ID conflict guard refusing a candidate, not a stricter normalizer.
- **Per-source isolation + the data-loss gate.** Each source is fetched
  in its own try/catch so one failure can't cancel the others. Crucially,
  **stale-tag removal is skipped if ANY enabled source failed** — otherwise a
  transient fetch failure would look like "every game from that source is now
  unmatched" and delete real tags. `failedSources` is incremented only on a
  fetch exception and on a cancellation (`VrModTagService.cs:584`, `:592`, in
  `FetchAllEnabledSourcesAsync`), and `RunFullScanAsync` then skips stale-tag
  removal, feature reconciliation and source-link reconciliation for the
  whole run (`:1734-1744`, links at `:1875`). A **disabled** source is not
  fetched and is not counted. A source that returns **zero entries** is
  a success and gates nothing: its empty listing is cached like any other
  (`:345`) and it is surfaced as the `No data` health state in the settings
  grid and the last-run dialog (see **Per-source status**). What protects a
  whole-site outage is that a failed source never writes to `_sourceCache` —
  only a completed fetch does (`GetEntriesAsync`, `:313-349`), so the listing
  from the last good run is still there for the next scan. (`RefreshCache`
  `:537` and `ClearSourceCache` `:544` are the opposite lever: an explicit
  user action that drops cached listings, all of them or per source.)
- **Scans never run concurrently.** Every tag-mutating scan path (startup,
  the timer, the **Full Scan** button, the review-from-cache cold-start
  fallback, and the single-game scan on game install) goes through one
  `TryBeginScan` lease (`VrModTagService.cs:254`) in `VrModTagService`: an
  `Interlocked.Exchange` flag (`_scanInFlight`) and a disposable lease —
  deliberately **no monitor**, because a held monitor would block a second
  caller and a second caller must return immediately. A coinciding trigger is
  *skipped* (logged as "a scan is already in progress; skipping this one") — it
  is not queued and not run in parallel — because `_settings.SourceStatuses`
  is a plain non-concurrent `Dictionary` and interleaved tag add/remove
  across two scans would flap tags. Work is not lost: new games detected while
  the gate is held stay queued and are drained when the lease is released
  (`ReleaseScanGate`, `:254`). The read-only `BuildReviewMatchesFromCache`
  (the **Review VR Mods** button on a warm cache) is deliberately
  NOT gated, so that dialog always opens without waiting on a scan.
- **A decision key is a listing identity, not a name.**
  `MakeDecisionKey(sourceId, listingIdentity, gameId)` embeds the
  listing's App ID, else its page URL, and only a name when the
  source names listings (`DecisionKeyComponent`, `VrModEntry.cs:451`,
  funnelled through `EntryDecisionKey`, `VrModTagService.cs:2523`)
  plus the Playnite game's stable Id. So a source renaming a listing
does **not** resurrect an answered question: `TryRekeyDecision`
(`VrModTagSettings.cs:907`) moves the decision, its timestamp
  and its tag baseline to the new key on the scan that first sees the
  listing. A source that only names listings keeps a name-shaped key
  **on purpose** — with no identity to key on, a rename *is* a new
  question and the match re-appears as Pending. Renaming a Playnite game
  does NOT invalidate decisions (the Id is stable), and neither does
  importing the same title from several stores: a store duplicate is
  several Game rows with distinct Ids, and each carries its own decision
  (the review grid shows `Name (Store)` — and only for a name shared by
  more than one game, `GetGameDisplayName`, `VrModTagService.cs:893`).
- **The review dialog is row-level, not cell-level.** `DataGridCell.ColumnIndex`
  does not exist in this WPF version, so double-click handling is on
  the `DataGrid` (row). Rows are **one per mapping** — (source, listing
  identity, game Id) — and **category is in no key anywhere**: an entry
  with three categories is one row and one decision (`MakeReviewMatch`,
  `VrModTagService.cs:2600`). The one row that is not a mapping is a
  **blocked listing's own line** (`IsBlockRow`): a block is a fact about a
  listing, not about a pairing, and a status cell can speak one fact — so
  the block gets a line, and the listing's pairing rows keep their own
  lines and their own states, which is why blocking from a `Suggested` row
  leaves that row reading `Suggested`. Store duplicates (same name,
  different Id) stay separate rows. `Status` is the single source of truth;
  `PersistedDecision`/`SavedAtUtc` are set once at construction.
- **The settings ViewModel is not in its own file.** `VrModSettingsViewModel`
  lives in `source/VrModTagSettings.cs` alongside the `VrModTagSettings`
  data class. The data class is *not* `ISettings`; the ViewModel is.
- **The metadata provider re-derives tags.** `VrModMetadataProvider`
  is on-demand and, when the service has no tags for a game,
  re-fetches/re-matches entries itself as a fallback — so tag computation
  has two code paths (service and provider) that must stay consistent.
- **Two parsers are "temporary" by design.** UeVR scrapes its Firebase
  web API key from the site's JS bundle each fetch (with a hardcoded
  fallback); PCVR Central decodes the server-rendered Next.js RSC
  payload (no stable API). Both may need rework if the upstream changes —
  they are the first things to check when a source returns no data.
- **WPF net462 quirks** (why the test suite is the way it
  is): no `string.Contains(string, StringComparison)` /
  `StartsWith(char)` / `EndsWith(char)` in .NET 4.6.2; tests
  run single-threaded STA and must call `Application.Shutdown()`
  in a finally; `InternalsVisibleTo("Playnite.VRMods.Tests")`
  is declared so tests can reach `internal` members.
- **All colour comes from the active theme.** Every themeable visual
  property in the settings view and the review dialog resolves through
  `{DynamicResource}` — 96 references across the five XAML files, and not
  one static colour binding in the plugin. The places that colour a value
  XAML cannot express (the source-status dots, the review grid's status
  word, the source-log and update dialogs' status lines) go through
  `ThemeBrushes.Find` (`source/ThemeBrushes.cs:39`), which resolves the key
  per call and takes a literal brush only for the case where the theme has
  nothing to say: no application at all (a unit test) or a theme that omits
  that key. Those sites are `ErrorToBrushConverter`
  (`ErrorToBrushConverter.cs:25`) and `VrModReviewRowStatusToBrushConverter.BrushFor`
  in `VrModReviewDialog.xaml.cs` — cited by name, because a citation checker
  resolves no member inside a XAML code-behind, so a line there would drift
  unseen — plus the two dialogs. The keys are
  Playnite's own — `PositiveRatingBrush`, `NegativeRatingBrush`,
  `MixedRatingBrush`, `TextBrush` / `TextBrushDarker` — so a colour used
  here means the same thing it means in the rest of the app, which is the
  reason they were chosen over a private palette. A literal `Brushes.Gray`
  is not a harmless default: the dark theme writes near-white text, so a
  grey picked to read as "muted" against it lands as unreadable beige on a
  light theme's white, and only the user knows which theme is running.
  One limit, stated precisely: a `DynamicResource` repaints when the theme
  changes, a converter's binding does not — so a converted value catches up
  on the next refresh of its data (scrolling recycles grid rows, the
  settings line updates on the next scan, the dialogs on reopen). The
  plugin subscribes to nothing for this, because the SDK exposes no
  theme-change event; there is no `ApplicationEvents` member for it and
  `IPlayniteSettingsAPI` only reports the theme's name (`DesktopTheme`,
  `FullscreenTheme`). An earlier round of this document excused hardcoded
  decision colours as a "deliberate exception"; that converter is gone and
  no exception is left.
- **Defensive HTTP limits** (see Constraints): 16 MB per response,
  30 s timeout, 500 ms politeness delay between network sources, TLS
  left to Playnite's process-wide setting (the plugin never assigns
  `ServicePointManager.SecurityProtocol`), 50-page cap on Firestore pagination.

---

## Reference

### Interface — `IVrModSource`

```csharp
public interface IVrModSource
{
    string SourceId { get; }            // unique id, cache key + decision key
    string DisplayName { get; }        // shown in settings
    // human-readable source page (settings link)
    string WebsiteUrl { get; }
    bool IsEnabled { get; set; }       // user toggle; false => skipped
    string? ChangeIdentifier { get; }  // content hash; used for caching

    Task<IEnumerable<VrModEntry>> FetchEntriesAsync();
    string? GetCanonicalName(VrModEntry entry);

    // Link rows an earlier plugin version wrote through this source and never
    // writes again, so the games still holding them lose them. Empty by default
    // (`BaseVrModParser`); non-empty today only for the two curator lists, which
    // used to link each game's Steam store page. See "Source links" below.
    IReadOnlyList<RetiredLinkRule> RetiredLinks { get; }
}
```

### Base parser — `BaseVrModParser`

```csharp
public abstract class BaseVrModParser : IVrModSource, IDisposable
{
    protected BaseVrModParser(
        string sourceId,
        string displayName,
        string websiteUrl);
    public string WebsiteUrl { get; }
    // shared handler, 30 s timeout
    protected static HttpClient SharedHttp { get; }

    public const int MaxResponseBytes = 16 * 1024 * 1024;  // bounded reads
    // bounded retries (1 s / 2 s backoff)
    internal const int MaxHttpAttempts = 3;
    protected Task<string> FetchStringAsync(string url);

    public static string NormalizeForMatch(string name)
        => VrModNameMatcher.Normalize(name);
    public static string StripVrSuffixes(string name)
        => VrModNameMatcher.StripVrSuffixes(name);
}
```

All fetches go through `FetchStringAsync`: bounded (16 MB, checked from
`Content-Length` and on every read), always UTF-8. The bound is what the
site *claims* first and what arrives second: a response that exceeds it is
aborted mid-read rather than buffered. 16 MB is a guess about the data, not a
measurement — no page here is a 10 MB page. What actually limits simultaneous
buffering is `HttpHostGate.Shared`: **4 requests in flight overall, 1 per
host** (`HttpHostGate.cs:56`, `:50`), so at most ~4 × 16 MB of response text
exists at once — the service fans out over enabled sources, but every request
queues behind that gate. A non-success HTTP status (4xx/5xx) is a failure, and
the thrown message carries the status code with its reason text ("HTTP 404 (Not
Found)") so the settings "Last run" view shows WHY a source failed instead of
a generic message; a transport failure (timeout, DNS, refused/reset connection)
is rethrown with the concrete cause described (`DescribeHttpFailure`). A
genuine "no data" is a success status whose page parsed to zero entries.

Transient failures are RETRIED, bounded by `MaxHttpAttempts` (3) with
a doubling backoff (1 s, 2 s — `ComputeRetryDelay`, overridable via
the virtual `RetryDelay` for tests): a transport failure (no HTTP
response at all) and a 5xx / 429 status are transient; a definitive
4xx (404, 403, 400, …) is NOT retried and fails on the first attempt
(`IsTransientHttpFailure`, `BaseVrModParser.cs:512`). Every fetch shares
one ceiling, `MaxHttpAttempts = 3` (`BaseVrModParser.cs:213`): one initial
try plus two retries, so a persistently failing URL costs at most three
30 s timeouts plus 1 s + 2 s of backoff. A server-requested wait outranks
the local schedule — `RetryDelayFor(failedAttempt, serverRequested)` is
virtual (`BaseVrModParser.cs:435`) and reads the response's `Retry-After`
(`:463-470`); no parser overrides the delay today. Each retry is logged
on the run log ("attempt N of M failed: …; retrying in … s"); a URL
that exhausts all attempts names it in the thrown message and the
final FAILED log line ("(still failing after N attempts)"), so the
"Last run" view shows the retry was tried before giving up. A success
on a later attempt is indistinguishable from one on the first (the run
log shows the earlier failed attempts plus the final success line).

#### Redirects, hosts, and robots (`HttpHostGate.cs`, `RobotsPolicy.cs`)

Two files the rest of this document used to omit; both exist purely
because the URLs come from websites the plugin does not control.

- **`AllowAutoRedirect = false`** on the shared handler
  (`BaseVrModParser.cs:47`): every hop is a decision in code.
  `MaxRedirectHops = 5` (`:223`); a hop must stay on the host asked
  for (host equality accepts the `www.` variant, `:386-388`) or a
  host the parser declares as its own mirror (`AllowedRedirectHosts`,
  `:235`); the port must match (`:333-346`); http→https is the one
  allowed scheme change (`:340-342`). A refused hop names the host
  it tried to move to in both the run log and the thrown message.
- **`HttpHostGate`**: a FIFO per-host semaphore plus the global cap, so one
  site never gets hammered and one slow site cannot starve the rest. A host's
  requests are spaced by the `Crawl-delay` that host asked for, capped at
  30 s (`MaxCrawlDelay`, `HttpHostGate.cs:63`, applied by `SetCrawlDelay`
  `:180`); a cancelled waiter releases the global slot it already took
  (`:127-155`), which is what keeps a scan cancellation from leaking capacity.
- **`RobotsPolicy`**: one robots.txt per host per process, read with a **64
  KB** cap (`MaxRobotsBytes`, `RobotsPolicy.cs:46`). `Crawl-delay` is honoured;
  **`Disallow` is deliberately not enforced** — the file says why: interpreting
  it would silently switch sources off and the user would see an empty tag
  set with no idea why (`:14-21`). Requests carry no `User-Agent`, so per RFC
  9309 only `User-agent: *` records apply and only those are parsed; where
  applicable records disagree the largest delay wins (`:32-35`). Fetching
  robots.txt is not gate-routed, on purpose (`BaseVrModParser.cs:852-860`).

### Data model — `VrModEntry`

```csharp
public class VrModEntry
{
    // may include suffixes; truncated to 200 chars
    public string GameName { get; set; }
    // normalized once at parse; feeds matching and the decision key
    public string? SourceGameNameNormalized { get; set; }
    // source of truth: a mod yields a SET of categories
    public List<string> Categories { get; set; }
    // legacy single-value alias (writing appends to Categories)
    public string Category { get; set; }
    // null = not declared; true => + "VRMod 6DOF"
    public bool?  Is6DOF   { get; set; }
    // + "VRMod First Person" when true
    public bool?  IsFirstPerson { get; set; }
    // + "VRMod Third Person" when true
    public bool?  IsThirdPerson { get; set; }
    // legacy single-value alias of Qualities (first entry)
    public string? Quality { get; set; }
    // every quality grade this listing claims (plural)
    public List<string> Qualities { get; set; }
    // legacy single-value alias of Motions (first entry)
    public string? Motion { get; set; }
    // motion levels claimed: Full / Partial / Gamepad Only / No Motion
    public List<string> Motions { get; set; }
    // what each source says about the mod: Active / Update Detected / Outdated
    // Broken / Abandoned
    public List<string> Statuses { get; set; }
    public string? SteamAppId { get; set; }
    // set by the service after fetch
    public string? SourceId   { get; set; }
    // per-entry deep link, if the source has one
    public string? SourceUrl  { get; set; }
    public string? Author     { get; set; }
    public string? AdditionalInfo { get; set; }
}
```

### Source registry — `VrModSourceRegistry`

```csharp
public class VrModSourceRegistry
{
    // read-only wrapper, enumeration only
    public ObservableCollection<IVrModSource> Sources { get; }
    public void Register(IVrModSource source);
    // pre-filtered by IsEnabled
    public IEnumerable<IVrModSource> GetEnabledSources();
}
```

There is **no `CreateDefault(...)` factory and no `GetSource(sourceId)`**:
`VrModTagPlugin` constructs and registers all sixteen sources itself
(`VrModTagPlugin.cs:127-148`; that order is what a scan walks — the settings
page sorts its rows, so it is not what the user sees). Anything that needs one
source filters the enabled list.

`GetEnabledSources()` **already** filters by `IsEnabled` —
never add a second `.Where(s => s.IsEnabled)` in the service.

**The only fetch seam is `FetchEntriesAsync()`.** The service's one call site
is `GetEntriesAsync` (`VrModTagService.cs:391`), which calls it at `:402` once
per enabled source per scan and owns the cache and the per-source error
isolation around it. A source that needs a *second* request per item —
UnflatVR's phase 2 — pages inside its own `ParseEntries`, under the base
parser's delay and that same isolation. Adding a second fetch method to the
interface is a trap: nothing in the service would call it, so it reads as a
seam and never runs.

### Service — `VrModTagService`

```csharp
public async Task RunFullScanAsync(
    Action<List<VrModReviewMatchEntry>>? reviewCallback = null,
    bool reviewAll = false);
// batch new-game scan (OnLibraryUpdated)
public async Task<bool> ScanGamesAsync(IEnumerable<Game> games);
// one-game case
public async Task ScanGameAsync(
    Game game,
    Action<List<VrModReviewMatchEntry>>? reviewCallback = null);
// OnApplicationStarted: baseline for new-game detection
public void SeedKnownGames();
// OnLibraryUpdated: diff + queue + drain new games
public void NotifyLibraryUpdated();
// service path
public List<MetadataNameProperty> ComputeTagsForGame(Game game);
// provider path
public List<MetadataNameProperty> GetVrTagsForGame(Game game);
// source-disable cleanup
public int RemoveTagsForSource(string sourceId);
// clean-uninstall: decisions + tags + links + defs + settings
public void UninstallCleanup();
private (Dictionary Entries, int FailedSources) FetchAllEnabledSourcesAsync();
private List<Guid> ApplyEntryTags(Game game, VrModEntry entry);
private void ReconcileMatchedGameTags(
    Dictionary<Guid, HashSet<Guid>> expectedTagsByGame);
private void RemoveStaleTags(HashSet<Guid> currentMatches);
```

- `RunFullScanAsync` is the full-scan path (both auto and
  manual). `reviewAll: true` hands the review callback
  *every* matched game; `false` hands it pending only.
- `ScanGamesAsync` is the new-game path (OnLibraryUpdated): ONE gated
  scan, sources fetched (or cache-served) once, the per-game core
  run for every new game — so each game gets its tags (a per-game
  `ScanGameAsync` loop would be gate-skipped after the first).
  `ScanGameAsync` is the one-game case. New games detected while a
  scan holds the gate are kept pending and drained when that scan
  completes (never lost). `SeedKnownGames`/`NotifyLibraryUpdated`
  implement the known-game baseline + diff.
- `ApplyEntryTags` adds the umbrella + all the entry's
  category (+ facet) tags and returns the tag IDs so the
  caller can register them for stale-removal/reconciliation.
- `ReconcileMatchedGameTags` removes facet/umbrella tags a game no
  longer expects (feature-change reconciliation); `RemoveStaleTags`
  removes unmatched category tags. Both — and the source-link
  reconciliation — are gated behind "no enabled source failed"
  (see the data-loss gate under *Unusual things to know*).
- `RemoveTagsForSource` is the source-disable cleanup
  (called from settings when a source is turned off).
- `UninstallCleanup` is the clean-uninstall path (called from
  `OnApplicationStopped` when Playnite's uninstall queue names
  this plugin): clears decisions, removes all `VRMod*` tags and
  source links, and deletes the `VRMod*` tag definitions. The
  **settings file is deleted by the plugin**, in the statement right
  after (`DeletePluginSettingsFile()`, `VrModTagPlugin.cs:2074`) —
  the service never touches it. See **Uninstall cleanup** above.

### Plugin — `VrModTagPlugin`

```csharp
public override OnDemandMetadataProvider GetMetadataProvider(
    MetadataRequestOptions options);
public override ISettings GetSettings(bool firstRunSettings);
public override UserControl GetSettingsView(bool firstRunView);
public override void OnApplicationStarted(OnApplicationStartedEventArgs args);
public override void OnApplicationStopped(OnApplicationStoppedEventArgs args);
public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args);

// timer + startup auto-scan (progress window)
public void RunScanWithProgress(bool autoScan = false);
// "Review VR Mods" button (no scan; scan only when the cache is cold)
public void RunReviewFromCache();
// cold-start fallback of RunReviewFromCache (full, dialog)
public void RunShowGamesScan();
// "Full Scan" button (full, auto-apply, no dialog)
public void RunFullScanApplyOnly();
private void RunScanWithProgressCore(bool reviewAll, bool autoScan);
private void RunScheduledScan();                         // timer tick
```

**Fullscreen mode.** `Playnite.FullscreenApp` loads add-ons exactly as the
 desktop app does — it raises the same application and library events, and it
 fills its menus from both menu providers — but it renders no tags, so anything
 this plugin does there is invisible to the user. There is no manifest-level
 opt-out: `PluginProperties` carries a single field, `HasSettings`, and only
 themes have desktop/fullscreen variants. So the plugin declines at each entry
 point fullscreen can reach — `OnApplicationStarted`, `OnLibraryUpdated`,
 `GetMainMenuItems`, `GetGameMenuItems` — all behind `IsFullscreenMode`
 (`VrModTagPlugin.cs:289`), counted from Playnite's source rather than guessed.
 `VrModFullscreenGuardTests` pins both halves: that those four decline, and that
 `GetSettingsView` / `GetMetadataProvider` stay **unguarded**, since they are
 reachable only from `DesktopAppViewModel` / `MetadataDownloader` — a guard on a
 call that cannot arrive would hide a wrong assumption about Playnite.

- `OnApplicationStarted` seeds the known-game baseline (`SeedKnownGames`),
  starts the scan timer, and kicks off the startup full scan.
- `OnApplicationStopped` first checks Playnite's uninstall queue: if
  this plugin's directory is queued, it runs `UninstallCleanup()` before
  disposing the tag service. On a normal shutdown it does nothing.
- `OnLibraryUpdated` (Playnite fires it after a library update added
  games **and** their metadata) calls `NotifyLibraryUpdated`: the service
  diffs the library against the known-game baseline and batch-scans
  only the new games (`ScanGamesAsync`). It is the reliable event
  for **store/source** adds — `OnGameInstalled` fires only for the
  interactive install flow — but it is **not** the only add-game path:
  a game added through "Add game → Manually…" never raises it, and the
  service's own `Database.Games.ItemCollectionChanged` / `ItemUpdated`
  subscriptions (`VrModTagService.cs:3214-3215`) are what catch those.
- The timer tick (`RunScheduledScan`) runs a background auto-scan
  (no progress window, notification only). The **Review VR Mods**
  button runs `RunReviewFromCache`: the review dialog opens straight
  from the cache (no progress window), and only when no source has
  cached data does it fall back to `RunShowGamesScan` (progress
  window, then the review dialog); the **Full Scan** button runs
  `RunFullScanApplyOnly` (progress window, auto-applies the matches, no dialog).

### Metadata provider — `VrModMetadataProvider`

```csharp
public override List<MetadataField> AvailableFields => new() { Tags, Links };
public override IEnumerable<MetadataNameProperty> GetTags(GetMetadataFieldArgs args);
public override IEnumerable<Link> GetLinks(GetMetadataFieldArgs args);
```

`GetTags` asks the service for the game's VR tags and, if none,
re-fetches/re-matches entries itself (the fallback path — must stay
consistent with the service). `GetLinks` builds deduplicated **source
links** from matched entries (this plugin creates no Steam links): a
**source link** is emitted **only when the user has saved an accepted
decision for that match** (`GetDecision == Accepted`) **and links are
enabled for the source** (`Settings.IsSourceLinksEnabled(sourceId)` — the
per-source "Links" checkbox; the setting is a `DisabledLinkSources`
list, empty by default, i.e. every source starts enabled). A pending
match (auto-applied by a scan but never confirmed) or a rejected
match gets **no** source link, so only confirmed matches contribute
one. The link target is the per-entry deep link (`entry.SourceUrl`) **only when
it lives on the site of the source that published it** (`WebUrl.IsSameSiteHost`:
apex and `www.` are one site, an explicit port must match); a deep link from
anywhere else — a game's store page, an original publisher's home — is not a
page the source publishes, so the **source's own website**
(`IVrModSource.WebsiteUrl`) is used instead. Every source therefore offers at
least a link to itself, and every link the plugin writes is a page its own
source owns. Every URL is deduped and skipped if already in `_game.Links`;
the collection is null-safe (`!(_game.Links?.Any(...) ?? false)`).

Note: `GetLinks` runs under Playnite's **"Download Metadata"**
(on-demand) workflow, which *replaces* `game.Links` with its output — so
it is the authoritative source of the game's VR links, and the
saved-match gate is what keeps rejected/pending links out of it.

#### Source-link lifecycle (reconciliation)

`GetLinks` computes the *desired* links at "Download Metadata" time; the
*actual* links in `game.Links` are maintained by the service's reconciliation,
which runs whenever a decision can change: after a scan (per matched
game), on review-dialog save (per touched game), when a source is disabled
(`RemoveTagsForSource`), on full reset (`RemoveAllVrModTags`), and in
stale-tag cleanup — always in the same transaction as the tag changes. When
the per-source **Links** toggle changes, `ReconcileSourceLinksForSource`
reconciles just that source across the library: unchecking removes the
source's links (website link plus any cached per-game deep links); checking
restores links for saved accepted matches (only when the source's entries
are cached — a cold cache restores nothing; the next scan adds the links).

Per game, reconciliation computes three sets and one rule list:

- **desired** — links for entries that currently match the game, whose source
  is enabled, whose match is saved-accepted, and whose source has links enabled;
- **owned** — the (name, url) pairs this plugin could have generated: deep
  links from entries that currently match the game or have an Accepted/Rejected
  decision recorded for it, plus the website link of every registered source,
  **plus every row the ledger records for the game** (below);
- **recorded** — `VrModTagSettings.AddedLinksByGame`: one entry per game, listing
  the (sourceId, name, url) rows this plugin wrote there. Written when a link is
  added, dropped when the row is removed or the user deletes it. The first two
  inputs answer "what would we write today"; the ledger answers "what did we
  write", which is not the same question and is the one that survives a listing
  disappearing upstream, a decision being cleared, and the tag going with it.
- **retired** — the `RetiredLinkRule`s declared by registered sources
  (`IVrModSource.RetiredLinks`; empty except for the two curator lists, which
  used to link each game's Steam store page). A retired row is one an older
  version wrote from data that no longer exists, so it is deliberately *not*
  expected to appear in **owned** — not being able to re-derive it is precisely
  why it has to be declared. A rule matches the link name the old version wrote
  plus the URL shape it wrote (neither half alone is authorship evidence), and
  fires whether or not the source is enabled or has links on, because removing
  a row we wrote is not authoring a new one.

It then removes retired links, then owned-but-not-desired links, and adds
desired-but-missing links (deduped by URL); retirement runs first, so a row is
never retired and re-derived in the same pass. A link that is neither retired
nor owned (a foreign name/URL pair) is never touched. Persistence is batched:
`ReconcileSourceLinksCore` mutates in place and returns a bool;
the caller persists the game (the scan/remove paths batch many
games, the dialog-save and toggle paths persist immediately).

Two consequences of the ledger are worth stating, because both were bugs
before it existed:

- **A row stays removable.** A game we linked in an older version, which no
  longer matches anything, holds no tag (so stale-tag cleanup, which walks
  tagged games, skips it) and no decision (cleared on the way out), so the
  match-driven loops above never look at its Links again, and the row is
  permanent. `ReconcileLedgeredGames` runs after the scan's per-game pass over
  the games the ledger names — the index of what we touched, not the library —
  and reconciles the ones nothing else reached.
- **Two claimants, one row.** Two sources wanting the same URL keep one row and
  two claims. Before the ledger the losing claimant's key read owned-but-not-
  desired, so the row was removed and re-added inside a single pass. A claim is
  dropped when its row goes, never merely because a source stopped wanting the
  URL: the claim is what makes the row recognisably ours, and dropping it early
  is how a row becomes unremovable litter again.

Rows written before the ledger existed are adopted once at startup
(`AdoptExistingSourceLinks`, stamped in settings as `SourceLinkLedgerVersion`).
Adoption requires both halves of the authorship pair — the row's name is exactly
that source's display name and the URL is on that source's own site — and skips
any row a retirement rule matches, so retire stays ahead of adopt. Adoption
removes nothing; it only lets the next reconcile see rows it could not see.

The ledger is persisted state, and nothing else writes it: Playnite does not
rewrite an extension's `config.json` on exit, and a scan is not a settings edit,
so the service raises `SettingsPersistRequested` at the end of any operation that
mutated links, and only then — the file is ~480 KB and scans run on a timer.

`FlushLedgerChanges` belongs to the operation that moved the ledger, not to its
caller, and that placement is the lesson of two bugs rather than a style choice.
The first version of the ledger wrote it in memory only, so the claims dropped
with their rows came back from the stale file at the next start. Then two
cleanup operations — `RemoveAllVrModTags` and `RemoveTagsForSource` — were found
reaching the reconcile through `ReconcileOwnedTagsAndLinks` with no write behind
them at all, one of them because its caller saves settings *before* it asks for
the removal, so no caller-side write could ever have covered it. A claim whose
row is gone is the state this whole ledger exists to prevent, so every path that
can drop one asks for the write itself: the full scan, a single-game scan, the
per-source links toggle, and the four user-triggered cleanups (reset a game's
decisions, remove a disabled source's tags, remove all tags, reject the assigned
mods). Each call is a no-op when the ledger did not move.

### Settings data class — `VrModTagSettings`

```csharp
public class VrModTagSettings
{
    // validated 0.50–1.00
    public float FuzzyMatchThreshold { get; set; } = 0.8f;
    public int ScanIntervalMinutes { get; set; } = 1440;         // 24 h
    public int CacheDurationMinutes { get; set; } = 360;         // 6 h
    public bool AreSourceLinksEnabled { get; set; } = true;
    public bool IsGlobalMetadataEnabled { get; set; } = true;
    // unused by today's scan paths
    public bool AutoApplyPendingMatches { get; set; } = true;
    public bool AutoScanOnStartup { get; set; } = true;
    public int ScanOnStartupDelay { get; set; } = 30;
    // watchdog, default-on
    public int MaxScanDurationMs { get; set; } = 15 * 60 * 1000;
    public bool AutoScanNotify { get; set; } = true;
    // per-source "Links" opt-out
    public List<string> DisabledLinkSources { get; set; } = new();
    // for uninstall cleanup
    public List<Guid> PreviouslyTaggedGames { get; set; } = new();
    public Dictionary<string, SourceStatus> SourceStatuses { get; set; } = new();
    // key -> "Accepted"/"Rejected"
    public Dictionary<string, string> MatchDecisions { get; set; } = new();
    // key -> ISO-8601 UTC
    public Dictionary<string, string> DecisionTimestamps { get; set; } = new();
    // key -> tags it applied
    public Dictionary<string, string> SourceTagsByDecision { get; set; }
        = new();

    public MatchDecision GetDecisionByKey(string key);
    public bool TryGetDecisionByKey(string key, out MatchDecision decision);
    public void SetDecisionByKey(
        string key,
        MatchDecision decision,
        string? sourceTags = null);
    public void ClearDecisionByKey(string key);
    public bool TryRekeyDecision(string legacyKey, string identityKey);
    public int RemoveLegacyNameKeyedDecisions();
    // copy for safe enumeration
    public Dictionary<string, string> SnapshotMatchDecisions();
    public DateTime? GetDecisionTimestampUtc(string key);
    public DateTime EnsureDecisionTimestampUtc(string key, DateTime nowUtc);
    public List<string>? GetSourceTags(string key);
    public void ClearAllDecisions();
    public void ClearDecisionsForGame(Guid gameId);
    public List<(string SourceId, string SourceGame, MatchDecision Decision)>
        GetDecisionsForGame(Guid gameId);
}
```

Every accessor is `*ByKey` — from `GetDecisionByKey` (`VrModTagSettings.cs:804`)
to `ClearDecisionsByKey` (`:933`). Callers build the key with
`VrModNameMatcher.MakeDecisionKey(sourceId, listingIdentity, gameId)` and pass it
in. There is no
`(sourceId, sourceGame, gameId)` overload, no `DecisionEntry` type, and no
`sourceGame` parameter on the decision APIs. The three dictionaries are the
storage: **three flat maps**, not a per-key object, and each write replaces
the map instance (copy-on-write under `_decisionSync`) so Playnite's
serializer and the settings page never enumerate a half-written map.

Persisted to Playnite's `config.json` (`System.Text.Json`, `v1.*`
namespace) by the ViewModel. The data class itself is **not** `ISettings`.

### Settings ViewModel — `VrModSettingsViewModel`

```csharp
public class VrModSettingsViewModel : ObservableObject, ISettings
{
    public ObservableCollection<VrModSourceRowViewModel> SourceRows { get; }
    // per-source Last scan / Lists / Matched
    public ObservableCollection<SourceStatusItem> SourceStatuses { get; }
    public int AcceptedCount { get; private set; }
    // "Full Scan" (auto-apply, no dialog)
    public ICommand FullScanCommand { get; }
    // "Review VR Mods" (review from cache; scan only when the cache is cold)
    public ICommand ReviewCommand { get; }
    public ICommand HelpCommand { get; }     // opens the shipped README
    public void BeginEdit();
    public void CancelEdit();
    public void EndEdit();
    public bool VerifySettings(out List<string> errors);
    // Save -> restarts the scan timer
    public void OnSettingsChanged(string settingName);
    // after the review dialog writes decisions
    public void RefreshAfterDecisionsChanged();
}
```

- Implements `ISettings` (the Playnite settings contract), not the data class.
- `SourceRows` is one row per registered source: enable
  checkbox, website link, a **Links** checkbox (per-source
  source-links toggle, see `DisabledLinkSources`), last-scan
  status (dot + text), and coverage ("lists N · matched M").
- `DisabledLinkSources` (a list of source IDs, empty by
  default) drives the per-source **Links** checkbox: unchecking
  "Links" for a source adds its ID; checking it removes it.
  `IsSourceLinksEnabled(sourceId)` is the accessor `GetLinks` uses.
- Turning a source **off** raises a `MessageBox` asking whether to also
  remove that source's tags from the games (`RemoveTagsForSource`).

### Review dialog data model — `VrModReviewMatchEntry`

```csharp
public class VrModReviewMatchEntry : INotifyPropertyChanged
{
    public string GameName { get; }
    // source of truth: all the mod's categories
    public List<string> Categories { get; }
    // legacy alias (first category, or "")
    public string Category { get; }
    public MatchDecision Status { get; set; }          // single source of truth
    // decision at dialog-open time
    public MatchDecision? PersistedDecision { get; }
    public DateTime? SavedAtUtc { get; }
    // decided AND != PersistedDecision
    public bool IsUnsaved { get; }
    // Saved/New/Rejected/Rejected (new)/Pending
    public string DisplayStatusText { get; }
    // formatted SavedAtUtc or "—"
    public string SavedAtDisplay { get; }
    public string? SourceUrl { get; }
}
```

### Source implementations

| Parser | Fetch | Category | Notes |
| --- | --- | --- | --- |
| `RototRobotVrModParser` | `rototrobot.github.io/VRMods-List` (HTML, raw-md fallback) | Full Motion Controls, UEVR, Motion Gesture, Head Tracked, Dedicated | name `Game [VR mod by Author] [Fork by Author]` |
| `Flat2VrParser` | `flat2vrstudios.com` HTML grid (game cards) | Flat2VR Port | per-game deep link + Steam App ID from game cards (legacy loose scan fallback, names only) |
| `UeVrProfilesParser` | Firebase Firestore REST (web API key scraped from JS bundle; hardcoded fallback) | UEVR | includes Steam App IDs |
| `ReFrameworkParser` | `raw.githubusercontent.com/praydog/REFramework/master/README.md` | REFramework | `Is6DOF = true` while README advertises 6DOF |
| `PcvrCentralParser` | `pcvrcentral.com/mods` — decodes Next.js RSC payload (**temporary**, no stable API) | PCVR Central | per-game deep link in `SourceUrl`, Steam App ID |
| `MrNlceHubParser` | README catalog plus install-script enrichment: API git tree, then the web tree page's JSON island, then README-only (tasks 224/225) | PCVR Mods Hub | "Supported games" list; the scripts carry Steam App IDs and titles the README lacks; pairing attaches them under three gates - exact, forced plus in-scan corroboration, contested/uncorroborated audited (task 230) |
| `MrSurvivorHubParser` | `mrsurvivor-installers.com` catalog `<table>` | Mr Survivor | — |
| `CompoundVrParser` | `compoundvr.com/games/` (flat-to-VR intelligence catalog) | CompoundVR (catalog) | per-game deep link `compoundvr.com/<slug>` |
| `UnflatVrParser` | `unflatvr.com/steam-library-check/` — the whole catalogue arrives as one inline JSON island in that page | UnflatVR (catalog) + Quest / SteamFrame | one request for 715 hubs; Steam App ID on 602 of them; per-mod grade and platform shown in `AdditionalInfo`, never as a tag |
| `SteamCuratorParser` | `store.steampowered.com/curator/{id}/ajaxgetcuratorrecommendations/render/` | per registration: UEVR / VorpX | **registered twice** (`SteamCuratorUEVR` curator 44946997, `SteamCuratorVorpX` curator 38688993); `SourceUrl` = the game's Steam app page, Steam App ID carried; **`SteamCuratorVorpX` is disabled by default** (opt-in since 2026-12-06 — it restates `VorpXParser`) |
| `MyUevrParser` | `myuevr-api.utopland.net/api/games` — the site's own unauthenticated client endpoint, one GET | UEVR | emits only games carrying ≥ 1 community profile; reads 6DOF and camera perspective into the existing facets; quotes the site's compatibility verdict in the info line rather than mapping it onto PCVR Central's quality scale |
| `UevrHubParser` | `raw.githubusercontent.com/uevr-profiles/repo/main/repo.json` | UEVR | one versioned JSON index, the cheapest access in the plugin; folded to one entry per game (the files are profiles, the plugin tags games); publishes no Steam App ID, so every match is by name |
| `PcvrGamerHubParser` | `pcvrgamer.net/wp-json/wp/v2/posts` + one taxonomy call | PCVR Gamer (catalog) | WordPress REST API; a post linking several Steam apps gets no App ID rather than a guessed one; the site's three editorial labels are quoted into the info line, never mapped onto the plugin's facets |
| `VorpXParser` | `vorpx.com/supported-games/` | VorpX | **disabled by default** (opt-in capability list) |
| `LukeRossParser` | `patreon.com/realvr` (R.E.A.L. VR) | LukeRoss | **disabled by default** (opt-in author list) |

Sixteen registrations from these fifteen classes, in the order of
`VrModTagPlugin`'s constructor (`VrModTagPlugin.cs:127-148`): PCVR Central,
UeVR Profiles, MyUEVR, UEVR Hub, PCVR Gamer, RototRobot, UnflatVR, Mr Nlce,
CompoundVR, Mr Survivor, Steam Curator UEVR, Steam Curator VorpX, REFramework,
Flat2VR, VorpX, Luke Ross. The list was roughly best-source-first when it was
written; the three sources added 2026-12-05 were inserted after UeVR Profiles,
so it no longer ranks. The two opt-in author/product lists sit last by design;
the third opt-in source, Steam Curator "VorpX Games", stays where it always
sat, twelfth.

This is **scan** order, not display order: the settings grid builds its rows from
`VrModSourceRegistry.Sources` and then orders them through
`VrModSourceRowComparer` — enabled sources first, catalogue size second, and a
clicked header takes the first key while the size still breaks ties. A source
that is disabled is simply never fetched, so it keeps `Never scanned` in the
Last-scan column until it is switched on and a scan runs.

`GetCanonicalName()` on each parser delegates
to `VrModNameMatcher.StripVrSuffixes()`.

**RototRobot multi-category fix:** the RototRobot parser yields a *set*
of categories per mod (`MapTagsToCategories`), not a single first-match
category. A mod whose tags include both a motion token and a UEVR token
(e.g. tags "motion 1st uevr") yields **both** `Full Motion Controls` **and**
`UEVR` — previously the first matching token won and the rest were dropped
(the first-match-wins bug). Each yielded category contributes its own
`VRMod {category}` tag, so the matched game gets all of them (union-all).

### Cross-source overlap & conflict handling

A single Playnite game can match **several** enabled sources at once
(e.g. *Resident Evil* spans PCVR Central + REFramework + RototRobot;
*Cyberpunk 2077* spans Mr Nlce + Mr Survivor + RototRobot). Tags are
the **union** of every matching source's category tag, deduplicated
by tag *name* (case-insensitive), so two sources that map to the
same category (RototRobot "UEVR Profiles" **and** the UeVR source →
`VRMod UEVR`) produce the same tag, applied once (idempotent, no conflict).

- **Framework/injector** categories (UEVR, REFramework, Flat2VR Port, Dedicated,
  VorpX, LukeRoss) are **meaningful** — they tell the user *which tool* enables
  VR, so a game tagged both `VRMod UEVR` and `VRMod REFramework` is useful.
- **Catalog** categories (PCVR Central, PCVR Mods Hub, Mr Survivor, CompoundVR,
  UnflatVR — `VrModCategories.IsCatalogCategory`) are **coverage-only** — a catalog
  entry asserts "VR mods exist for this game" but does not name a tool, so it
  contributes **no category tag** of its own: the game just gets the umbrella
  `VRMod` tag, and the source name + deep-link on the review row carry the
  provenance. This keeps a game that's in all four catalogs from accumulating
  four near-identical `VRMod <source>` tags while still being discoverable as
  "has VR mods". PCVR Central is the exception that proves the rule: its own
  catalog category stays tag-free, but the frameworks named by its per-mod
  data *are* tagged (see **PCVR Central enrichment** under *Per-source notes*).

Decisions are per (source, entry, game) — per mapping, not per
category — so rejecting a title for one source never affects another.

### Settings view — `VrModSettingsView.xaml`

Shown by Playnite under **Settings → Add-ons → VRMod Tags**:
a `ScrollViewer` wrapping a `StackPanel MaxWidth="980"`.

```xml
<!-- Title + [Help] (HelpCommand -> the README/docs shipped inside the installed .pext)
     + subtitle: "Tag the games that have VR mods, ports, or conversions from community sources." -->
<DockPanel>   <!-- the two scan buttons + the library counter -->
  [Full Scan] [Review VR Mods]   "Games with VR mods: {AcceptedCount}"
</DockPanel>
<!-- one line under the buttons saying what each one does (Full Scan applies without a
     dialog; Review VR Mods reviews from the last scan's data and only rescans on a cold cache) -->

<GroupBox Header="Sources">
  <DataGrid ItemsSource="{Binding SourceRows}" CanUserSortColumns="False" ...>
    Active | Source | Links | Last scan | Lists | Matched | Log
    <!-- checkbox   website    per-source  status dot   cached  accepted   "Last run"
                   Hyperlink  source-link  + StatusShort  entries  matches   button -->
  </DataGrid>
  <!-- legend: what the columns mean; "Matched" counts accepted matches only -->
</GroupBox>

<GroupBox Header="Scan settings">
  Fuzzy match threshold    Slider 0.5–1.0 (tooltip explains the 50% floor)
  Scan interval            preset ComboBox: 15 minutes · 30 min · 1 h · 6 h · 12 h ·
                           1 day · 3 days · 7 days · 14 days · 30 days · Never
  Cache duration (minutes) TextBox
</GroupBox>
```

- That is the whole page: three scan settings plus the two per-source
  checkboxes. No tuning knob is hidden in `config.json` either — what is
  not on the page is **code, not a setting**: the scan's wall-clock budget
  (`ScanWallClockBudget`, default 10 minutes, `VrModTagService.cs:62`),
  the per-host politeness pause, the new-game debounce and batch
  size (`DefaultNewGameDebounceMs` `:224` 5 s, `MaxPerGameScanBatch` `:238` 20),
  and the Playnite notification an automatic scan leaves
  behind (`ShowAutoScanNotification`, `VrModTagPlugin.cs:1125`).
- **Per-source status.** `SourceStatuses` is a
  `Dictionary<string, SourceStatus>` keyed by the lowercased source Id
(`VrModTagSettings.cs:458`, keyed at `VrModTagService.cs:652`);
`SourceStatus` (`VrModTagSettings.cs:1735`) carries `LastScanTime`,
  `LastResult`, `LastEntryCount`, `LastError`, `LastChangeId`, `LastTagCount`
  / `LastTagCountApplied`, `LastLinkCount` / `LastLinkCountApplied`,
  `LastRunLog`. The whole record is `[DontSerialize]`: it lives
  in memory only, so "Never scanned" after a Playnite restart does
not mean the source was never scanned. `VrModSourceRowViewModel`
(`VrModSourceRowViewModel.cs:54`; the strings it exposes are
`:167-205`) renders it as two strings: `StatusText` — `Never scanned`
  / `Error: {message}` / `No data: last scan {time} returned 0 entries`
  / `Last scan: {time}` — used as the cell tooltip and as the input to the
  dot's colour; and `StatusShort` — `Never scanned` / `Error` / `No data`
  / the local last-scan time — shown in the cell. A **successful** fetch
  that returned zero entries is its own health state (`No data`,
  orange-ish), deliberately neither the success nor the failure colour.
- **The Log column** opens a per-source last-run
  dialog (`VrModSourceLogDialog.xaml(.cs)`, opened by
  `VrModSettingsView.xaml.cs:178-204`, modal, owned by Playnite's window):
  scan time, result, entries, tags found/applied, links found/applied,
  the parser's run log (capped at `BaseVrModParser.MaxRunLogLines = 10000`),
  the error message, and a "not scanned yet" state. It exists so a failed
  or empty source is readable on demand instead of only in a log file.

Theme: every visual property is a `DynamicResource` theme key. The
only hardcoded colours are the review dialog's decision colours and
the status dot's fallback brushes — see *Theming is `DynamicResource`,
with two deliberate exceptions* under **Unusual things to know**.

### Playnite database structure (summary)

Playnite uses **LiteDB v4.1.4**. The plugin only reads games and writes tags:

```csharp
var games = api.Database.Games;                       // IItemCollection<Game>
var tags  = api.Database.Tags;                        // IItemCollection<Tag>
var tag   = tags.FirstOrDefault(t => t.Name == name) ?? tags.Add(name);
game.TagIds ??= new List<Guid>();
game.TagIds.Add(tag.Id);
using var buffer = api.Database.BufferedUpdate();      // batched writes
```

Full layout (games, tags, links, genres, `config.json`) is in `database.md`.

### Plugin manifest — `extension.yaml`

```yaml
Id: E4A2F8D1-3B5C-4E9A-A7D6-8F1C0E2B4A6D
Name: VRMod Tags
Author: PlayniteVRmods
Version: 1.0.0
Module: Playnite.VRMods.dll
Type: MetadataProvider
Icon: icon.png
```

### Build configuration

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net462</TargetFramework>
    <UseWPF>true</UseWPF>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <!-- Roslyn analyzers are OFF by default on a net462 target (the SDK turns them on for
         net5+ only), so none of the framework's own rules ever ran on a codebase that parses
         sixteen attacker-chosen websites and writes into the Playnite library. The posture is
         "every family on unless a family has been judged and excluded with a written reason":
         AnalysisMode=All enables all of them and .editorconfig carries the exclusions, each
         with why. Adding a new exclusion needs a reason at the exclusion site. -->
    <EnableNETAnalyzers>true</EnableNETAnalyzers>
    <AnalysisLevel>latest</AnalysisLevel>
    <AnalysisMode>All</AnalysisMode>
    <PlatformTarget>AnyCPU</PlatformTarget>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup><Reference Include="System.Net.Http" /></ItemGroup>
  <ItemGroup>
    <!-- icon.png and extension.yaml are copied next to the DLL, plus ..\README.md and the whole
         ..\docs\ tree (user manual) so the installed extension's Help button opens the docs that
         match the installed version; VrModHelp resolves them relative to the loaded assembly. -->
  </ItemGroup>
  <ItemGroup>
    <!-- Version comes from the git tag (see GitVersion.yml); the release workflow creates the tag
         when a release is run. -->
    <PackageReference Include="GitVersion.MsBuild" Version="6.8.2" PrivateAssets="all" />
    <PackageReference Include="PlayniteSDK" Version="6.18.0" />
    <PackageReference Include="System.Text.Json" Version="8.0.5" />
    <PackageReference Include="System.ValueTuple" Version="4.5.0" />
  </ItemGroup>
</Project>
```

### Constraints & preferences

#### SDK / runtime

- `Game` constructor is `Game(string name)` only — no Guid overload.
- `MetadataField` enum: `Tags=5`, `Links=7`, `Genres=1`,
  `Description=6`, `Platforms=10`, `ReleaseDate=2`.
- `OnDemandMetadataProvider.GetLinks` returns
  `IEnumerable<Link>` (not `MetadataProperty`).
- `_game.Links` can be null (non-Steam) — always null-coalesce.
- `System.ValueTuple` NuGet is required for tuple syntax on net462.
- The SDK is not fully thread-safe — marshal UI access to
  `PlayniteApi.MainView.UIDispatcher` from background threads.
- HttpClient 30 s timeout; 16 MB per response; 50-page cap on Firestore
  pagination; TLS protocol is Playnite's process-wide setting (the plugin
  does not assign `ServicePointManager.SecurityProtocol`); 200-char game-name
  cap; 200-char Levenshtein cap (returns 0.0 beyond); 500 ms politeness
  delay between network sources; scan interval max 525600 min (365 days, 0
  = never, though the shipped presets stop at 30 days); cache duration max
  43200 min (30 days); fuzzy threshold default 0.8f, validated 0.50–1.00.
- **Network shape** (all three exist purely because the URLs come from
  sites the plugin does not control): at most 4 HTTP requests in flight
  overall and 1 per host (`HttpHostGate.Shared`, `HttpHostGate.cs:66`; the
  limits are `DefaultPerHostConcurrency` `:50` and
  `DefaultMaxConcurrentRequests` `:56`), a host's requests spaced by that
  host's `Crawl-delay` up to 30 s, robots.txt read under a byte cap of
  `MaxRobotsBytes` (`RobotsPolicy.cs:46`) with `Disallow` read but
  deliberately not enforced — that scope decision is argued in the class
  comment of `RobotsPolicy` — and redirects decided in code,
  `AllowAutoRedirect = false` on `_sharedHandler` (`BaseVrModParser.cs:47`),
  at most 5 hops (`MaxRedirectHops`, `:223`), host
  equality (accepting the `www.` variant) plus port, `AllowedRedirectHosts`
  as the only opt-out (`:235`, applied by `ClassifyRedirectTarget`
  `:269-321`) — and 3 attempts per request (`MaxHttpAttempts`,
  `:213`), with a server-requested wait outranking the local backoff.

#### Key architectural decisions

- `VrModTagSettings` is a data class;
  `VrModSettingsViewModel` implements `ISettings`.
- Per-source cache: `_sourceCache` is
  `ConcurrentDictionary<string, (DateTime, List<VrModEntry>)>`.
- Umbrella `VRMod` tag is always added to every matched game
  — alongside the category tag for framework sources, and
  alone for catalog sources (which carry no category tag).
- Stale removal / reconciliation only touch `VRMod`-prefixed
  tags (non-VR tags preserved), and only run when no enabled
  source failed — a source that returns zero entries is a success
  (see the data-loss gate under *Unusual things to know*).
- A category/quality/motion value that is not in
  `VrModCategories.KnownTagValues` (`VrModCategories.cs:168`)
  never becomes a tag: it is dropped from the entry and
reported in the source's run log (`UnknownTagValues`, `:198`).
Tag names are additionally length- and character-checked
(`IsValidTagName`, `:220`) because they embed text a website wrote.
- Removing a `VRMod*` tag manually from a game clears the associated decision.
- Pending matches auto-apply when there is no review callback
  (single-game scan): their tags are written now, but the decision
  stays **Pending** (not accepted) and no source link is added,
  so the match reappears as Pending in the next full-scan review.
- No indeterminate decision state — `Status` is exactly
  Pending/Accepted/Rejected; "not yet saved" is the separate `IsUnsaved` flag.

### File structure

```text
source/
├── Playnite.VRMods.csproj
├── VrModTagPlugin.cs              # MetadataPlugin: lifecycle + scan orchestration
├── VrModMetadataProvider.cs       # OnDemandMetadataProvider (GetTags + GetLinks)
├── IVrModSource.cs                # source interface
├── BaseVrModParser.cs             # abstract base (shared Http + name helpers)
├── HttpHostGate.cs                # per-host + global request gate, crawl-delay spacing
├── RobotsPolicy.cs                # robots.txt: Crawl-delay honoured, Disallow not enforced
├── VrModEntry.cs                  # data model (name, categories, facets, decision key)
├── VrModSourceRegistry.cs         # source registration (sixteen registrations, fifteen classes)
├── VrModSourceSettings.cs         # the one source id → Enable* setting mapping + apply step
├── VrModTagService.cs             # core: decision-aware scan, tag apply/reconcile/remove
├── VrModNameMatcher.cs            # shared matching utility (Levenshtein + decision keys)
├── MatchDecision.cs               # Pending / Accepted / Rejected
├── VrModCategories.cs             # category + tag-name constants
├── VrModReviewMatchEntry.cs       # review-dialog data model
├── VrModReviewDialog.xaml(.cs)    # review dialog (window + code-behind)
├── VrModSourceRowViewModel.cs     # one settings-grid row per source (status text/dot input)
├── VrModSourceLogDialog.xaml(.cs) # per-source "Last run" dialog
├── VrModTagSettings.cs            # VrModTagSettings data class + VrModSettingsViewModel
├── ErrorToBrushConverter.cs       # WPF status-dot converter (theme keys + fallbacks)
├── VrModHelp.cs                   # resolves the shipped README/docs path
├── VrModUpdateChecker.cs           # own update check: releases -> update, changelog, package rules
├── VrModUpdateDialog.xaml(.cs)     # update window: versions, changelog, download, Playnite hand-off
├── WebUrl.cs                      # small URL helper
├── Properties/AssemblyInfo.cs
├── Parsers/                       # 12 parser classes for 13 registrations
│   ├── PcvrCentralParser.cs
│   ├── UeVrProfilesParser.cs
│   ├── RototRobotVrModParser.cs
│   ├── UnflatVrParser.cs          # one page, one inline JSON island, the whole catalogue
│   ├── MrNlceHubParser.cs
│   ├── CompoundVrParser.cs
│   ├── MrSurvivorHubParser.cs
│   ├── SteamCuratorParser.cs      # one class, registered twice (UEVR curator, VorpX curator)
│   ├── ReFrameworkParser.cs
│   ├── Flat2VrParser.cs
│   ├── VorpXParser.cs
│   └── LukeRossParser.cs
├── Settings/
│   └── VrModSettingsView.xaml(.cs)# settings UI (sources grid + scan settings + plugin updates)
├── icon.png
└── extension.yaml

tests/
├── Playnite.VRMods.Tests.csproj
├── TestHelpers/
│   ├── DecisionKeyShim.cs
│   └── FakeItemCollection.cs
├── Unit/          # 58 files: 700 [Test] methods + 519 [TestCase] cases
│   ├── ...        #   service, settings, settings-VM + view, provider, matcher, registry, entry,
│   │              #   categories, help, WebUrl, converters, auto-scan messages/notifications,
│   │              #   review-dialog suites (apply, dedupe, filter, reset, empty state, columns
│   │              #   menu, status menu, right-click, hotkeys, window chrome), match entry,
│   │              #   review-from-cache, catalog index, duplicate games, changed tags,
│   │              #   listing identity, source-link reconciliation, run log, scan cancellation,
│   │              #   settings decision-sync + lifecycle + publication, threshold validation,
│   │              #   uninstall cleanup, source-log dialog, new-game events, progress outcome,
│   │              #   parser fetch-failure/fetch behaviour, UeVR firebase config
│   └── ...        #   network trust boundary: RobotsPolicyTests, HttpHostGateTests,
│                  #   RedirectPolicyTests, RedirectHostConfusionTests, ScannedRegexTests,
│                  #   ScannedTagVocabularyTests, CatchVocabularyTests,
│                  #   PcvrCentralParseResilienceTests, VrModThreadingContractTests,
│                  #   VrModUiHopGuardTests
├── Parsers/       # 12 files, 197 tests: one per parser + fixture snapshots + UeVR page-token
└── Integration/
    └── IntegrationTests.cs        # 47 tests against Playnite's real types
```

`dotnet test` executes 1,478 cases across those three folders (0 skipped).

---

## Follow-on (designed, partly implemented)

**PCVR Central enrichment - Phases 1, 2 and 3 are shipped**, and this entry
exists so the *rest* of the plan stays visible. The parser reads each game's
`mods[]` array and emits **one "meta-mod" entry per game** carrying the
union of its mods' features: `framework` → framework categories (these *do*
become tags), `qualityLabel` → `Qualities`, `motionControls` → `Motions`,
`status` → `Statuses`, through the pure mappers `MapFramework` / `MapQuality`
/ `MapMotion` / `MapStatus` (`Parsers/PcvrCentralParser.cs`). The source's
own `PcvrCentral` catalog category is kept for discovery and still adds no
tag. That is what turned PCVR Central from catalog-only (zero tags applied)
into a real tag source while keeping one review row and one decision per game,
and it is what the quality/motion facet vocabulary exists for. Live data,
the normalized mapping, the decided framework labels and the phased plan:
[external-references.md](external-references.md), "PCVR Central per-mod data".

Open:

- **Per-mod rows**, the heavier alternative to the meta-mod: one entry per
  mod, flip `IsCatalogCategory`, migrate decisions, per-mod review rows with a
  quality/motion preview. Kept as the fallback if per-mod granularity is ever
  wanted; the meta-mod delivers the user-facing value with far less change.
- **Motion vocabulary:** whether motion/quality facet
  tags stay Playnite tags or become metadata only.

Everything else in this document describes code that is in the tree.
