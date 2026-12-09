# Security Policy

## What this plugin does with untrusted input

The VRMod Tags plugin reads sixteen third-party sources on a schedule
(`BaseVrModParser.FetchStringAsync` is the only HTTP entry point for scraped
source data — the plugin's own update check is a second, separate one, and
`VrModUpdateChecker` is documented on its own below) and turns what
it reads into Playnite library data: tags, game Links, and matching decisions.
That input is not trusted, and the threat model the code is written against:

- **A hostile or compromised source site** can return any
  markup, any JSON, any status code, and any `Location` header.
- **Anything written into the library is executable later**: Playnite opens
  a game's Link with the shell, so a Link is the dangerous write surface.
  Scraped text is gated by `WebUrl.IsSafeLinkUrl` at every point where a
  Link is created or merged (`VrModEntry.Link`, `VrModMetadataProvider`,
  `VrModTagService`), so `file:`, `javascript:`, app-URI schemes, `search-ms:`,
  credentials in the URL, and over-long URLs never reach the library.
- **A redirect is a host change.** The shared handler has
  `AllowAutoRedirect = false`; hops are followed explicitly, capped at
  `BaseVrModParser.MaxRedirectHops`, and only onto the host the plugin asked
  for (or a mirror host a parser declares). A hop off-site fails the source and
  is written to the run log instead of being parsed.
- **Volume and pace are capped**: response size (`MaxResponseBytes`;
  a robots file gets its own 64 KB cap), entry counts, scraped field
  lengths on `VrModEntry` (name 200, author 100, additional info 400,
  Steam App ID 32), curator pagination, per-host request serialization
  and a global in-flight cap (`HttpHostGate`), a 60 s ceiling on a
  `Retry-After` the plugin will sit through (`MaxServerRequestedWait`),
  a 30 s ceiling on a `Crawl-delay` (`HttpHostGate.MaxCrawlDelay`),
  and a wall-clock scan budget with a Cancel button. A site that asks
  for longer than one of those ceilings gets a source that failed this
  run — not a stalled scan, and not a retry it asked us not to do.
- **robots.txt is read for its pace, not its rules.** `RobotsPolicy`
  fetches one robots file per host per run and honours the `Crawl-delay`
  written for `User-agent: *` (the plugin sends no User-Agent, so
  records naming some other bot say nothing about it). `Disallow` is
  **deliberately not enforced**: a large share of mod-catalogue sites
  disallow generic crawlers on precisely the pages this plugin has to read,
  and honouring that would silently switch sources off and leave the user
  with an empty tag set and no explanation. Reading the file for its load
  request and not the path rules is a stated position, not an oversight.
- **One bundled third-party credential, stated as a stopgap.**
  `UeVrProfilesParser` carries a Firebase web API key as a hardcoded fallback
  for the briefly-unreachable case where the source's own bundle will not
  answer. A Firebase web key is public by design: it identifies the Google
  project, not a user, and grants nothing beyond what the site's own page
  already exposes to every browser that loads it. The live bundle wins
  whenever it answers, and the parser says all of this in its own header. It
  is not a secret being kept, and it is not a control being claimed.

## The plugin's own update check

The updater is a second network surface, and it is deliberately not built
like the scrapers. The scrapers talk to attacker-chosen sites; this one has
exactly one peer, GitHub, on a host the code names. So the interesting
adversary here is not "a hostile website" but a network attacker, or a
compromised release on this repository.

**What it sends.** One unauthenticated `GET` to
`api.github.com/repos/evoc/playnite-vrmods-tag-plugin/releases`, with a fixed
`User-Agent` that names the plugin and nothing else. No library data, no game
names, no plugin settings, no machine identifier leaves the machine. What the
request does reveal is that this plugin is installed, and — because the
request is what it is — which GitHub repository it belongs to. The check is
switched off in the settings for anyone who does not want that, and switching
it off does not disable the manual check, which he starts himself.

**What it accepts.** A response is only used when every one of these holds:

- **https, and only the host the code asked for.** `AllowAutoRedirect` is
  `false` on the updater's own `HttpClient`; hops are followed explicitly,
  capped at `MaxRedirectHops`, and each hop's host is re-checked against a
  pinned list before the next request. The listing may come only from
  `api.github.com`; a package's bytes only from `github.com` or
  `release-assets.githubusercontent.com` (measured against this repository's
  own releases: the API's `browser_download_url` is on `github.com`, which
  answers `302` to a signed URL on the second) plus the legacy
  `objects.githubusercontent.com`. A URL carrying credentials
  (`https://api.github.com@host/`) is refused, and so is any non-https scheme.
- **Volume is capped, and enforced while streaming, not only from the header**:
  1 MB for the listing body (`MaxListingJsonBytes`) and 64 MB for a package
  (`MaxPackageBytes`), the latter checked against the declared length *and*
  again on every chunk read — a server that declares one size and sends more is
  stopped, not trusted. A package that trips the limit is deleted.
- **Untrusted fields are bounded at what each one is** (a URL, a file name, a
  date, prose), release notes are sanitised for `TextBlock` (newlines folded,
  tabs and no-break spaces to spaces, zero-width characters dropped) and capped
  per release and in total.
- **A release counts as an update only** when it is published (not draft, not
  prerelease), its tag parses as a three-part version, and it carries a `.pext`
  asset whose download URL passes the host list. A higher version than the
  installed one is required; a lower or equal one is not an update.
- **The asset's name never decides where a file goes.** It is reduced with
  `Path.GetFileName` before it is used, and the download target is built by the
  plugin inside its own data directory (`ExtensionsData/<plugin id>/updates/`).

**What it does with the package.** It hands the file to the OS shell, which is
the same path a double-clicked `.pext` takes: Playnite shows its own
confirmation and installs on the next start. The plugin never replaces its own
files, never writes into the extension directory, and cannot restart Playnite.
A download the user never handed over is deleted; the one queued for install is
kept until the install has landed, because that is the exact path Playnite
installs from.

**The residual risk, stated plainly.** There is no code signing and no
checksum verification on the package. The trust anchor is TLS to GitHub plus
the user's own confirmation in Playnite's dialog. So:

- a **network attacker who has broken TLS** (a rogue certificate, not a
  man-in-the-middle against a correct one) can serve a package — and Playnite
  will still ask before installing it;
- **whoever controls releases on this repository** can ship whatever the plugin
  will install, which is true of every add-on in this ecosystem.

A digest published on the same repository would not defend against either:
the same hand that replaces the release replaces the digest. It is not
implemented rather than pretending to be a control.

## Supported versions

| Version | Supported |
| --- | --- |
| The latest release tag (`vX.Y.Z`) on this repository | ✅ |
| Anything older | ❌ (upgrade; older builds are not reviewed or patched) |

## Reporting a vulnerability

Report privately instead of opening a public issue: a public issue tells every
user of the plugin that a machine-as-code path exists before it is fixed, and
this plugin runs on user machines against attacker-chosen websites.

- GitHub security advisory: **Security → Report a vulnerability** on this
  repository (private to the maintainers), or
  `https://github.com/evoc/playnite-vrmods-tag-plugin/security/advisories/new`.
- What helps: which source URL / fixture reproduces it, the Playnite version,
  and what the plugin wrote into the library as a result.

Expected handling: an acknowledgement within a week, and a fixed release (a
patch bump, released the same way as everything else: a manual run of the
release workflow) as soon as the fix is verified. Fixes for anything that
 can write into the library are shipped without waiting for the next feature
 round.

## Scope of "secure" here

The plugin does not run a browser, does not execute page scripts, does not
deserialize untyped JSON, and renders scraped text as plain `TextBlock` text.
What it cannot promise: the *content* of a mod list is only as truthful as the
site it came from — a source that lies about which games have mods produces
wrong tags, and matching a mod entry to the wrong game row is a correctness
problem, not a security boundary. Tag and Link writes always go through the
review dialog unless auto-tagging is enabled explicitly in the settings.
