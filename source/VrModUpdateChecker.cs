using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.VRMods
{
    /// <summary>
    /// One published release of this plugin, as read from the GitHub Releases API by
    /// <see cref="VrModUpdateChecker"/>. Only the fields the update dialog and the install
    /// hand-off need are kept; the rest of GitHub's response is ignored.
    ///
    /// Mutable properties rather than <c>init</c>: <c>init</c> accessors and records need the
    /// compiler-generated <c>IsExternalInit</c> type, which the net462 target does not ship (the
    /// same reason this codebase avoids records elsewhere).
    /// </summary>
    public sealed class VrModReleaseInfo
    {
        /// <summary>The release version, parsed from the tag (a tag that is not <c>vX.Y.Z</c> never reaches this class).</summary>
        public Version Version { get; set; } = new Version(0, 0, 0);

        /// <summary>The git tag exactly as GitHub reports it (e.g. <c>v1.5.1</c>), for the log.</summary>
        public string TagName { get; set; } = string.Empty;

        /// <summary>The release's web page, offered as "Open releases page" in the dialog.</summary>
        public string ReleasePageUrl { get; set; } = string.Empty;

        /// <summary>Direct download URL of the <c>.pext</c> asset for this release.</summary>
        public string PackageUrl { get; set; } = string.Empty;

        /// <summary>The asset's file name, reduced to a file name (see <see cref="VrModUpdateChecker.BuildPackageFileName"/>).</summary>
        public string PackageFileName { get; set; } = string.Empty;

        /// <summary>Declared asset size in bytes, or -1 when GitHub reported none. Used for the progress line only.</summary>
        public long? PackageSize { get; set; }

        /// <summary>
        /// The release notes, reduced to change lines and length-capped (they arrive as untrusted text).
        /// Structured — headings stay headings, bullets stay bullets — because that is the form the
        /// dialog renders. Markdown is never evaluated as markup; the filter recognises only the shapes
        /// GitHub writes, and everything else stays text. Internal along with the line type it carries;
        /// the public surface of this class stays the flat <see cref="Changelog"/> projection.
        /// </summary>
        internal IReadOnlyList<VrModChangelogLine> ChangelogLines { get; set; } = Array.Empty<VrModChangelogLine>();

        /// <summary>
        /// The flat-text projection of <see cref="ChangelogLines"/>: one line per changelog line, no
        /// markers re-added. This is what the length caps measure and what a plain-text reader wants.
        /// </summary>
        public string Changelog => string.Join("\n", ChangelogLines.Select(l => l.Text));

        /// <summary>
        /// The SHA-256 the release publishes for its package (lower-case hex), or null when the notes
        /// carry none. Read from the body before display filtering, which drops the lines it sits on.
        /// An integrity check, not a signature - see <see cref="ExtractPublishedDigest"/>.
        /// </summary>
        public string? PublishedSha256 { get; set; }

        /// <summary>When GitHub says the release was published (UTC), or null when the field was absent or unreadable.</summary>
        public DateTime? PublishedAtUtc { get; set; }
    }

    /// <summary>
    /// Checks this plugin's GitHub Releases for a newer version, and hands a downloaded package
    /// to Playnite's own installer.
    ///
    /// Why this exists: Playnite's built-in "One or more add-on updates are available"
    /// notification reads exactly one list — the official add-on database behind
    /// <c>api.playnite.link</c> (<c>Addons.CheckAddonUpdates</c> calls
    /// <c>ServicesClient.GetAddon(id)</c> per installed manifest and silently skips the ones the
    /// service does not know). Submissions of new plugins to that database are on hold until the
    /// Playnite 11 portal ships, so this plugin is not in it and cannot join that notification:
    /// a plugin has no hook into that list. This is the closest reachable — its own check, its
    /// own bell item, and Playnite's own dialogs for the update itself.
    ///
    /// What it does NOT do: install anything by itself. Nothing reaches the library without the
    /// user clicking twice — once to open the dialog, once on Playnite's own install prompt. The
    /// hand-off is the same code path as double-clicking a downloaded <c>.pext</c>: the shell
    /// association runs <c>Playnite.DesktopApp.exe --installext "&lt;file&gt;"</c>, and a running
    /// Playnite receives that over its named pipe and verifies the package before touching
    /// anything.
    ///
    /// The pure members (parsing, selection, changelog, cleanup decisions) are deliberately
    /// separated from the I/O members and take their input as arguments, so the
    /// security-relevant decisions — what counts as a release, which host may serve the bytes,
    /// which file may be deleted — are all covered by unit tests without a network or a Playnite
    /// instance.
    /// </summary>
    internal static class VrModUpdateChecker
    {
        /// <summary>
        /// The repository releases are read from. A fork that publishes its own builds changes
        /// these two constants — there is deliberately no setting for it, because a setting would
        /// be a switch for anyone who can edit the settings file to point the plugin's download
        /// at their own server.
        /// </summary>
        internal const string ReleaseOwner = "evoc";

        /// <summary>See <see cref="ReleaseOwner"/>.</summary>
        internal const string ReleaseRepository = "playnite-vrmods-tag-plugin";

        /// <summary>The only host a version check may talk to.</summary>
        internal const string ApiHost = "api.github.com";

        /// <summary>
        /// Hosts a package's bytes may come from, checked hop by hop. Measured against this
        /// repository's own releases rather than guessed (2026-11-28, 12 releases): the API publishes
        /// <c>browser_download_url</c> on <c>github.com</c>, which answers <c>302</c> to a signed URL
        /// on <c>release-assets.githubusercontent.com</c>. Getting this list wrong is not a theoretical
        /// problem - a host missing from it fails the download with "not configured for", which is
        /// exactly what an earlier draft of this list did (it predated GitHub's move off
        /// <c>objects.githubusercontent.com</c>, which stays listed because a long-cached asset URL can
        /// still answer with it).
        ///
        /// Two hosts an earlier draft also carried are deliberately gone: <c>codeload.github.com</c>
        /// serves <c>/archive/</c> tarballs, which are never a <c>.pext</c> asset, and
        /// <c>github-releases.githubusercontent.com</c>, for which there is no evidence in any real
        /// response. An allow-list entry nobody can point at is reach an attacker is given, not
        /// resilience bought.
        /// </summary>
        internal static readonly string[] AllowedDownloadHosts =
        {
            "github.com",
            "release-assets.githubusercontent.com",
            "objects.githubusercontent.com",
        };

        /// <summary>The one host the release listing comes from, as a set (a host pinned per request).</summary>
        internal static readonly string[] ApiHosts = { ApiHost };

        /// <summary>Cap on the release-listing body. 100 releases of metadata sit far below this.</summary>
        internal const int MaxListingJsonBytes = 1_024_000;

        /// <summary>
        /// Cap on a downloaded package. Measured on the shipped releases: the largest
        /// <c>.pext</c> so far is a little over 2 MB (most of it the shipped <c>docs/img/</c>
        /// figures). Anything past this cap is not our package.
        /// </summary>
        internal const long MaxPackageBytes = 64L * 1024 * 1024;

        /// <summary>Cap on one release's notes after sanitizing, marker included. GitHub allows 125 KB per release body.</summary>
        internal const int MaxChangelogCharsPerRelease = 4_000;

        /// <summary>
        /// Ceiling on a prose field read from the response, before <see cref="SanitizeChangelog"/>
        /// bounds it for display. Set well above the display cap on purpose: the ceiling here is only
        /// to stop an absurd payload from being held in memory, and the cut a user can see is the
        /// sanitizer's. Two ceilings in a row, where the outer one is silent, is how a changelog ends
        /// mid-sentence with nothing on screen to say so.
        /// </summary>
        internal const int MaxUntrustedTextChars = 64 * 1024;

        /// <summary>
        /// Ceiling on a file name read from the response. Windows' path ceiling is the reason it exists
        /// at all: a longer asset name could not be written to disk, and the value is used to build a
        /// path. Truncating it would be worse than refusing it, so <see cref="FindPackageAsset"/> gets
        /// the short form and the download name is rebuilt from the version when it is not ours.
        /// </summary>
        internal const int MaxFileNameChars = 260;

        /// <summary>Cap on the whole changelog the dialog shows (every release since the installed one).</summary>
        internal const int MaxChangelogChars = 20_000;

        /// <summary>Cap on redirect hops followed for one request. GitHub uses one.</summary>
        internal const int MaxRedirectHops = 3;

        /// <summary>How many releases the listing asks for: the newest N, covering every plausible "since your version".</summary>
        internal const int ListingPageSize = 100;

        /// <summary>Chunk size of the package download; progress is reported per chunk.</summary>
        internal const int DownloadChunkBytes = 8192;

        /// <summary>Prefix of the package file names this plugin produces (<c>VRMod.Tags-1.5.1.pext</c>).</summary>
        internal const string PackageFilePrefix = "VRMod.Tags-";

        /// <summary>The package extension Playnite's installer expects.</summary>
        internal const string PackageFileExtension = ".pext";

        /// <summary>Request timeout for the version check and the download, matching the source fetches.</summary>
        internal const int HttpTimeoutSeconds = 30;

        /// <summary>
        /// Cap on one URL taken from GitHub's response — the same ceiling as scraped links
        /// (<see cref="WebUrl.MaxUrlLength"/>): a longer "URL" is a payload, not a link.
        /// </summary>
        internal const int MaxUrlLength = 2048;

        /// <summary>
        /// Handler for the updater's requests, created once for the process — the same shape
        /// <c>BaseVrModParser</c> uses for the source fetches, for the same reason.
        /// <c>AllowAutoRedirect</c> is off so <see cref="GetWithAllowedRedirectsAsync"/> can check
        /// every hop's host before requesting it: a redirect is a host change, and on this path a
        /// host change we did not approve is where a package stops being ours.
        /// </summary>
        private static readonly HttpClientHandler HttpHandler = new HttpClientHandler { AllowAutoRedirect = false };

        private static readonly HttpClient Http = CreateClient();

        /// <summary>
        /// The version this plugin was built as, normalized to three parts so it compares
        /// correctly against a release tag.
        ///
        /// The assembly version is what GitVersion stamped at build time, and
        /// <c>tools/Build-Release.ps1</c> rewrites the packaged <c>extension.yaml</c>
        /// <c>Version:</c> from that same stamp — so "the version Playnite shows in its add-on
        /// list" and "the version this returns" agree by construction, which is the property the
        /// whole comparison depends on.
        /// </summary>
        internal static Version InstalledVersion => Normalize(GetExecutingAssemblyVersion());

        /// <summary>The releases API URL for this repository, newest first (GitHub's own order).</summary>
        internal static string ReleasesApiUrl =>
            $"https://{ApiHost}/repos/{ReleaseOwner}/{ReleaseRepository}/releases?per_page={ListingPageSize.ToString(CultureInfo.InvariantCulture)}";

        /// <summary>
        /// The human-facing releases page, offered by the dialog's "Open releases page" button when
        /// the check found no release of its own to link to.
        /// </summary>
        internal static string ReleasesPageUrl =>
            $"https://{AllowedDownloadHosts[0]}/{ReleaseOwner}/{ReleaseRepository}/releases";

        /// <summary>
        /// Normalizes a version to <c>major.minor.patch</c> so a 4-part assembly version and a
        /// 3-part release tag are comparable. A missing component becomes 0 rather than
        /// <see cref="Version"/>'s <c>-1</c>: unnormalized, an installed 1.5.1.0 versus a release
        /// 1.5.1 reads as "the release is older", and the other way round reads as an update that
        /// does not exist.
        /// </summary>
        internal static Version Normalize(Version version) =>
            new Version(version.Major, version.Minor, Math.Max(version.Build, 0));

        /// <summary>Formats a version the way the user reads it (<c>1.5.1</c>, never <c>1.5.1.0</c>).</summary>
        internal static string FormatVersion(Version version) =>
            string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", version.Major, version.Minor, Math.Max(version.Build, 0));

        /// <summary>
        /// Reads a release version out of a tag name. Accepts <c>1.2.3</c> and <c>v1.2.3</c>
        /// only: a 2-part, 4-part or suffixed tag (<c>1.2.3-beta</c>) is rejected, because
        /// <see cref="Version"/> cannot carry a prerelease label and a plugin that cannot tell
        /// "1.7.0-alpha" from "1.7.0" would offer an alpha build as an update and then call it up
        /// to date forever.
        /// </summary>
        /// <param name="tagName">The tag as GitHub reports it. Null is simply "not a version".</param>
        /// <param name="version">The parsed version, or 0.0.0 when the answer is false.</param>
        /// <returns>True only for a three-part non-negative numeric tag.</returns>
        internal static bool TryParseReleaseVersion(string? tagName, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(tagName))
                return false;

            var text = tagName!.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(1);

            // Split('.') is not a validator on its own; int.TryParse with NumberStyles.None is,
            // because it rejects signs, spaces and "3-beta" alike. That makes this the whole
            // check — no regex to get wrong, no backtracking to bound.
            var parts = text.Split('.');
            if (parts.Length != 3)
                return false;

            var numbers = new int[3];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])
                    || numbers[i] < 0)
                {
                    return false;
                }
            }

            version = new Version(numbers[0], numbers[1], numbers[2]);
            return true;
        }

        /// <summary>
        /// Parses GitHub's release-listing array into the releases this plugin could install.
        /// Entries are skipped, never fatal, when they are not objects, are drafts, are marked
        /// prerelease, carry a tag that is not <c>vX.Y.Z</c>, or publish no <c>.pext</c> asset from
        /// an allowed host: a release this plugin cannot install is not an update, and announcing
        /// "1.6.0 is available" for something it then cannot download is worse than silence.
        ///
        /// Malformed JSON is NOT swallowed: it propagates as <see cref="JsonException"/>, because
        /// a body that is not the array GitHub was asked for is not a "no updates" answer.
        /// </summary>
        /// <param name="json">The response body of <see cref="ReleasesApiUrl"/>.</param>
        /// <returns>The installable releases, in the order GitHub listed them.</returns>
        internal static List<VrModReleaseInfo> ParseReleases(string json)
        {
            var releases = new List<VrModReleaseInfo>();
            if (string.IsNullOrWhiteSpace(json))
                return releases;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return releases;

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var release = ParseRelease(element);
                if (release != null)
                    releases.Add(release);
            }

            return releases;
        }

        /// <summary>
        /// The newest release strictly newer than <paramref name="installed"/>, or null when the
        /// user is up to date. Sorted rather than trusting GitHub's order, so an out-of-order
        /// listing cannot make an older build look like the update.
        /// </summary>
        internal static VrModReleaseInfo? SelectUpdate(IReadOnlyList<VrModReleaseInfo>? releases, Version installed)
        {
            if (releases == null || releases.Count == 0)
                return null;

            return releases
                .Where(r => r != null && r.Version > installed)
                .OrderByDescending(r => r.Version)
                .FirstOrDefault();
        }

        /// <summary>
        /// Every release strictly newer than <paramref name="installed"/>, newest first — the set
        /// the changelog is built from, and whose count is worth showing ("3 updates since 1.5.1").
        /// </summary>
        internal static List<VrModReleaseInfo> ReleasesSince(IReadOnlyList<VrModReleaseInfo>? releases, Version installed)
        {
            if (releases == null || releases.Count == 0)
                return new List<VrModReleaseInfo>();

            return releases
                .Where(r => r != null && r.Version > installed)
                .OrderByDescending(r => r.Version)
                .ToList();
        }

        /// <summary>
        /// Builds the dialog's changelog: one block per release newer than the installed version,
        /// newest first, each starting with a level-1 heading carrying its version (and publish date
        /// when GitHub reported one), followed by that release's own filtered lines in the shape they
        /// were written in — headings as headings, bullets as bullets — which the dialog renders the
        /// way GitHub does (see <see cref="VrModChangelogRenderer"/>).
        ///
        /// The total is capped, and cut at a whole release rather than mid-sentence: a changelog
        /// that stops in the middle of a line reads like the plugin lost the rest of its own notes.
        /// </summary>
        internal static IReadOnlyList<VrModChangelogLine> BuildChangelogBlocks(IReadOnlyList<VrModReleaseInfo>? releasesSinceInstalled)
        {
            if (releasesSinceInstalled == null || releasesSinceInstalled.Count == 0)
                return Array.Empty<VrModChangelogLine>();

            var blocks = new List<VrModChangelogLine>();
            var usedChars = 0;
            var shown = 0;
            foreach (var release in releasesSinceInstalled)
            {
                var block = FormatChangelogBlock(release);
                var blockChars = ProjectedChars(block);
                if (usedChars + blockChars + 2 > MaxChangelogChars)
                {
                    // Say how much is missing and where the rest lives: the dialog already carries a
                    // button that opens the releases page, so this is a pointer and not an apology.
                    var missing = releasesSinceInstalled.Count - shown;
                    blocks.Add(new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0,
                        "… " + missing + (missing == 1 ? " older release cut short here" : " older releases cut short here") +
                        ". \"Open releases page\" below lists all of them."));
                    break;
                }

                usedChars += blockChars + 2;
                shown++;
                blocks.AddRange(block);
            }

            return blocks;
        }

        /// <summary>
        /// One release's block: a level-1 heading with the version and publish date, then the release's
        /// own lines — or a single paragraph saying there are no notes, because an empty block under a
        /// version header reads as a rendering bug.
        /// </summary>
        private static List<VrModChangelogLine> FormatChangelogBlock(VrModReleaseInfo release)
        {
            string header;
            if (release.PublishedAtUtc.HasValue)
            {
                // An explicit invariant format, not a locale's date pattern (CA1305): this line is
                // one row of a changelog and it should scan and sort the same on every machine.
                header = FormatVersion(release.Version) + " — " +
                    release.PublishedAtUtc.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            else
            {
                header = FormatVersion(release.Version);
            }

            var block = new List<VrModChangelogLine>
            {
                new VrModChangelogLine(VrModChangelogLineKind.Heading, 1, header),
            };

            if (release.ChangelogLines.Count > 0)
                block.AddRange(release.ChangelogLines);
            else
                block.Add(new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, "(no release notes)"));

            return block;
        }

        /// <summary>What a block will count against the cap: every line's text, plus a newline after each.</summary>
        private static int ProjectedChars(IReadOnlyList<VrModChangelogLine> block)
        {
            var total = 0;
            foreach (var line in block)
                total += line.Text.Length + 1;

            return total;
        }

        /// <summary>
        /// The automatic check's bell message, or null when there is nothing to say.
        ///
        /// It names the plugin, both versions, and what clicking does. A bell item reading just
        /// "VRMod Tags update" — no version, no action — does not survive contact with the rest of
        /// Playnite's notification list.
        /// </summary>
        internal static string? BuildUpdateNotificationMessage(Version installed, VrModReleaseInfo? update)
        {
            if (update == null)
                return null;

            return $"VRMod Tags {FormatVersion(update.Version)} is available — you have {FormatVersion(installed)}. Click to install.";
        }

        /// <summary>
        /// The name a release's package is stored under.
        ///
        /// The asset name comes from GitHub, so it is treated as input: reduced to a file name,
        /// and it must match this plugin's own package pattern and name this release's version, or
        /// the name is synthesized from the version. A response naming
        /// <c>..\..\startup.exe</c> — or anything else — therefore cannot choose where or under
        /// what name the download lands.
        /// </summary>
        internal static string BuildPackageFileName(VrModReleaseInfo release)
        {
            var name = Path.GetFileName(release?.PackageFileName ?? string.Empty);
            if (IsPluginPackageName(name)
                && TryParsePackageVersion(name, out var assetVersion)
                && assetVersion == release!.Version)
            {
                return name;
            }

            return PackageFilePrefix + FormatVersion(release!.Version) + PackageFileExtension;
        }

        /// <summary>
        /// True for the package names this plugin produces (<c>VRMod.Tags-1.5.1.pext</c>) and nothing
        /// else: our prefix, our extension — and both, because this predicate is the guard in front of
        /// every delete <see cref="SelectPackagesToDelete"/> makes. Testing only the version half (as
        /// an earlier draft here did) would let any other add-on's package that happened to sit in the
        /// folder, or any file whose name happens to parse as a version, look like one of ours and get
        /// pruned. Prefix + extension is what says the file came from us; the version half is read
        /// separately by <see cref="TryParsePackageVersion"/>, and a name we own with an unreadable
        /// version is still ours (a half-written download), so it is deliberately not rejected here.
        /// </summary>
        internal static bool IsPluginPackageName(string? fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            return fileName!.StartsWith(PackageFilePrefix, StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(PackageFileExtension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The version carried in a package file name, or false when the name is not of this
        /// plugin's package shape.
        /// </summary>
        internal static bool TryParsePackageVersion(string? fileName, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrEmpty(fileName))
                return false;

            var name = Path.GetFileName(fileName!);
            if (!name.StartsWith(PackageFilePrefix, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var versionPart = name.Substring(PackageFilePrefix.Length,
                name.Length - PackageFilePrefix.Length - PackageFileExtension.Length);
            return TryParseReleaseVersion(versionPart, out version);
        }

        /// <summary>
        /// Decides which downloaded packages may be deleted. Pure over paths, so the rule is
        /// testable without a disk.
        ///
        /// The rule has to respect one thing Playnite never tells us: handing a package to
        /// Playnite queues it (<c>extinstalls.json</c>) and the install happens on the next start,
        /// from that exact path. Deleting a queued package would leave Playnite logging "Cannot
        /// install extension, file doesn't exists" and the user on the old version. So:
        ///
        /// - <paramref name="keepPath"/> is never deleted — it is the file just handed over, and it
        ///   may be sitting in that queue right now.
        /// - A file at or below the installed version is deleted: the install it was queued for has
        ///   landed, which is exactly the leftover "clean up after install" asks for. (Playnite
        ///   deletes such a file itself only when it sat in Playnite's own temp directory; ours is
        ///   in the plugin's data directory, so nobody else would.)
        /// - A file older than the newest file in the folder is deleted: the user downloaded past it.
        /// - A file whose name we own but whose version we cannot read is deleted — a half-written
        ///   download of ours that nothing can install.
        /// - A file we did not name is never touched.
        /// </summary>
        internal static List<string> SelectPackagesToDelete(
            IEnumerable<string>? packageFilePaths,
            Version installed,
            string? keepPath)
        {
            var owned = (packageFilePaths ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrEmpty(p) && IsPluginPackageName(Path.GetFileName(p)))
                .ToList();

            Version? newest = null;
            foreach (var path in owned)
            {
                if (TryParsePackageVersion(Path.GetFileName(path), out var v)
                    && (newest == null || v > newest))
                {
                    newest = v;
                }
            }

            var delete = new List<string>();
            foreach (var path in owned)
            {
                if (keepPath != null && SamePath(path, keepPath))
                    continue;

                if (!TryParsePackageVersion(Path.GetFileName(path), out var version)
                    || version <= installed
                    || (newest != null && version < newest))
                {
                    delete.Add(path);
                }
            }

            return delete;
        }

        /// <summary>
        /// Deletes the packages <see cref="SelectPackagesToDelete"/> chose and reports what it
        /// removed. A file that cannot be deleted (locked, or gone already) shows up as absent from
        /// the result rather than as a throw: cleanup is best-effort, and startup must not fail
        /// over a leftover.
        /// </summary>
        /// <param name="packageDirectory">The plugin's download folder; absent means nothing to do.</param>
        /// <param name="installed">The installed version (see <see cref="InstalledVersion"/>).</param>
        /// <param name="keepPath">A path to leave alone, or null.</param>
        /// <returns>The paths actually deleted, in folder order.</returns>
        internal static List<string> CleanupSupersededPackages(string packageDirectory, Version installed, string? keepPath)
        {
            var deleted = new List<string>();
            if (string.IsNullOrEmpty(packageDirectory) || !Directory.Exists(packageDirectory))
                return deleted;

            var found = new List<string>();
            try
            {
                found.AddRange(Directory.GetFiles(packageDirectory, "*" + PackageFileExtension));
            }
            catch (IOException) { return deleted; }
            catch (UnauthorizedAccessException) { return deleted; }

            foreach (var path in SelectPackagesToDelete(found, installed, keepPath))
            {
                try
                {
                    File.Delete(path);
                    deleted.Add(path);
                }
                catch (IOException) { /* locked or already gone: nothing this call can do */ }
                catch (UnauthorizedAccessException) { /* read-only or locked: same */ }
            }

            return deleted;
        }

        /// <summary>
        /// True when <paramref name="url"/> is an <c>https</c> URL on one of
        /// <see cref="AllowedDownloadHosts"/>, within <see cref="MaxUrlLength"/> and without URL
        /// credentials.
        ///
        /// https rather than the http-or-https rule <see cref="WebUrl"/> applies to scraped links:
        /// this URL carries executable content into the extension directory, so a plain-HTTP step
        /// is not acceptable even toward a host we trust. Credentials
        /// (<c>https://label@github.com/</c>) are refused for the same host-confusion reason
        /// <see cref="WebUrl"/> refuses them for Links.
        /// </summary>
        internal static bool IsAllowedPackageUrl(string? url) => IsAllowedUrl(url, AllowedDownloadHosts);

        /// <summary>True when <paramref name="url"/> is an https URL on <see cref="ApiHost"/>.</summary>
        internal static bool IsAllowedApiUrl(string? url) => IsAllowedUrl(url, ApiHosts);

        private static bool IsAllowedUrl(string? url, string[] allowedHosts)
        {
            if (string.IsNullOrEmpty(url) || url!.Length > MaxUrlLength)
                return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return false;
            if (uri.Scheme != Uri.UriSchemeHttps)
                return false;
            if (!string.IsNullOrEmpty(uri.UserInfo))
                return false;

            foreach (var allowed in allowedHosts)
            {
                if (string.Equals(uri.Host, allowed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // ---------------------------------------------------------------------------------
        // I/O. Everything above is a decision; everything below touches the network or the disk.
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Fetches the release listing. Throws on a non-success status (GitHub's rate-limit answer
        /// included, whose own text is folded into the message so the dialog can say something
        /// true), on an oversize body, on a redirect off the allowed hosts, and on a body that is
        /// not JSON. The caller turns any of those into "the check failed".
        /// </summary>
        internal static async Task<List<VrModReleaseInfo>> FetchReleasesAsync(CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            try
            {
                response = await GetWithAllowedRedirectsAsync(
                    ReleasesApiUrl, ApiHosts, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                throw DescribeTransportFailure(ex, ApiHost, HttpTimeoutSeconds,
                    cancellationToken.IsCancellationRequested, "update check");
            }

            using var _ = response;
            var body = await ReadBodyAsTextAsync(response, MaxListingJsonBytes, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(DescribeHttpFailure(response.StatusCode, body));

            return ParseReleases(body);
        }

        /// <summary>
        /// Downloads a release's <c>.pext</c> to <paramref name="targetPath"/>.
        ///
        /// Every hop of the redirect chain is checked against <see cref="AllowedDownloadHosts"/>
        /// (a GitHub asset URL is a signed redirect, so the chain is real, not a formality). The
        /// declared length and the bytes actually read are BOTH capped — the same two-sided check
        /// the source fetchers use, because a <c>Content-Length</c> is a claim, not a fact.
        ///
        /// A failed download leaves nothing behind: the partial file is deleted before the
        /// exception propagates, so a half-written package can never become the file a later
        /// hand-off offers to Playnite.
        /// </summary>
        /// <param name="release">The release to download.</param>
        /// <param name="targetPath">Full path of the file to write.</param>
        /// <param name="progress">Optional per-chunk progress: bytes read, and the total when the server declared one.</param>
        /// <param name="cancellationToken">Cancellation.</param>
        /// <returns><paramref name="targetPath"/>, once the file is complete on disk.</returns>
        internal static async Task<string> DownloadPackageAsync(
            VrModReleaseInfo release,
            string targetPath,
            IProgress<(long BytesRead, long? TotalBytes)>? progress,
            CancellationToken cancellationToken)
        {
            if (release == null)
                throw new ArgumentNullException(nameof(release));
            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("A target path is required.", nameof(targetPath));
            if (!IsAllowedPackageUrl(release.PackageUrl))
                throw new InvalidOperationException($"Refusing to download from {HostOf(release.PackageUrl)}.");

            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            try
            {
                using var response = await GetWithAllowedRedirectsAsync(
                    release.PackageUrl, AllowedDownloadHosts, cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(
                        $"The download failed: HTTP {(int)response.StatusCode} ({response.StatusCode})".Trim());

                var declared = response.Content.Headers.ContentLength;
                if (declared.HasValue && declared.Value > MaxPackageBytes)
                {
                    throw new InvalidOperationException(
                        $"The package is larger than this plugin accepts ({declared.Value} bytes; the limit is {MaxPackageBytes}).");
                }

                using var contentStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                // ReadWrite, not Write: the verification below hashes the bytes back off the disk and
                // FileShare.None forbids a second handle to do it with. FileAccess.Write here threw
                // "Stream does not support reading" out of ComputeHash - i.e. every release that
                // publishes a digest failed its own download, and the handler deleted the file.
                using var file = new FileStream(targetPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, DownloadChunkBytes);

                var buffer = new byte[DownloadChunkBytes];
                long total = 0;
                int read;
                while ((read = await contentStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxPackageBytes)
                    {
                        throw new InvalidOperationException(
                            $"The package exceeded the {MaxPackageBytes}-byte limit while downloading.");
                    }

                    await file.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                    progress?.Report((total, declared));
                }

                VerifyDownloadedPackage(release, file, total);
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                throw DescribeTransportFailure(ex, HostOf(release.PackageUrl), HttpTimeoutSeconds,
                    cancellationToken.IsCancellationRequested, "download");
            }
            catch (Exception ex) when (IsPackageFailure(ex))
            {
                // Whatever it was — transport, a refused host, an oversize body, the disk — the
                // partial file must not outlive the attempt that failed.
                TryDelete(targetPath);
                throw;
            }

            return targetPath;
        }

        /// <summary>
        /// Checks the bytes that just landed against everything this plugin knows about the asset: the
        /// size GitHub's API declared for it, and the SHA-256 its release notes publish for it. Both
        /// throw, so the caller's handler deletes the partial file - an unverified package must never
        /// reach the shell association that installs it.
        ///
        /// No published digest is not a failure: it is "nothing to check", and the caller says so out
        /// loud rather than logging a verification that never happened.
        ///
        /// Internal so the test assembly can drive both refusals with bytes on disk; the only production
        /// caller is <see cref="DownloadUpdate"/>, which is what wires it in.
        /// </summary>
        internal static void VerifyDownloadedPackage(VrModReleaseInfo release, FileStream packageFile, long bytes)
        {
            if (release.PackageSize.HasValue && release.PackageSize.Value > 0
                && bytes != release.PackageSize.Value)
            {
                throw new InvalidOperationException(
                    $"The download is {bytes} bytes but GitHub says this package is {release.PackageSize.Value}; the file has been thrown away.");
            }

            if (string.IsNullOrEmpty(release.PublishedSha256))
                return;

            packageFile.Flush(true);
            packageFile.Position = 0;

            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var actual = BitConverter.ToString(sha.ComputeHash(packageFile)).Replace("-", string.Empty).ToLowerInvariant();
                if (!string.Equals(actual, release.PublishedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"The downloaded package does not match the checksum this release publishes (got {actual.Substring(0, 12)}…, expected {release.PublishedSha256!.Substring(0, 12)}…). The file has been thrown away.");
                }
            }
        }

        /// <summary>
        /// Hands a downloaded package to Playnite's installer — the equivalent of double-clicking
        /// it. The shell association Playnite registers runs
        /// <c>Playnite.DesktopApp.exe --installext "&lt;file&gt;"</c>; a running Playnite owns the
        /// single-instance mutex, so the new process forwards the request over its named pipe and
        /// the running instance verifies the package and asks the user before installing anything.
        ///
        /// True means the launch attempt succeeded, NOT that the extension was installed: whether
        /// the user accepts Playnite's prompt, and the restart, are outside this plugin from here.
        /// </summary>
        internal static bool TryOpenInstaller(string packagePath, out string? error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath))
                {
                    error = "The downloaded package is gone. Download it again.";
                    return false;
                }

                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = packagePath,
                    UseShellExecute = true,
                });
                return true;
            }
            catch (Exception ex) when (IsHandoffFailure(ex))
            {
                // This vocabulary is the shell's, not the network's: nothing is associated with
                // .pext, a launch policy refused, or the path could not be resolved. All three
                // mean "the double-click equivalent did not work", which is what the caller says.
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Sends one GET, following redirects by hand (the handler has <c>AllowAutoRedirect</c>
        /// off, as the source fetchers do) and checking every hop's host against
        /// <paramref name="allowedHosts"/> BEFORE requesting it. A redirect is a host change; on
        /// the download path an unapproved host change is where a package stops being ours.
        /// </summary>
        private static async Task<HttpResponseMessage> GetWithAllowedRedirectsAsync(
            string url,
            string[] allowedHosts,
            CancellationToken cancellationToken)
        {
            var current = url;
            for (int hop = 0; hop <= MaxRedirectHops; hop++)
            {
                if (!IsAllowedUrl(current, allowedHosts))
                {
                    throw new InvalidOperationException(
                        $"Refusing to fetch from a host this plugin's updater is not configured for: {HostOf(current)}");
                }

                // IsAllowedUrl has already accepted this string; re-creating the Uri here is what
                // lets the request take the Uri overload (CA2234) instead of re-parsing per attempt.
                if (!Uri.TryCreate(current, UriKind.Absolute, out var requestUri))
                    throw new InvalidOperationException($"The update server's URL could not be resolved: {HostOf(current)}");

                var response = await Http.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (!IsRedirect(response))
                    return response;

                var location = response.Headers.Location;
                response.Dispose();
                if (location == null)
                    throw new InvalidOperationException("The update server redirected without saying where to.");

                current = location.IsAbsoluteUri
                    ? location.ToString()
                    : new Uri(new Uri(current, UriKind.Absolute), location).ToString();
            }

            throw new InvalidOperationException($"More than {MaxRedirectHops} redirects while contacting the update server.");
        }

        /// <summary>
        /// Reads a response body as text with the declared length and the actual byte count both
        /// capped, so neither an inflated <c>Content-Length</c> nor an unbounded stream decides how
        /// much memory this takes.
        /// </summary>
        private static async Task<string> ReadBodyAsTextAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
        {
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var declared = response.Content.Headers.ContentLength;
            if (declared.HasValue && declared.Value > maxBytes)
                throw new InvalidOperationException($"The update server sent more data than expected ({declared.Value} bytes).");

            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                    throw new InvalidOperationException($"The update server sent more data than expected (more than {maxBytes} bytes).");
                await buffer.WriteAsync(chunk, 0, read, cancellationToken).ConfigureAwait(false);
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>
        /// Turns a failing status into one line the dialog can show. GitHub answers a rate limit
        /// with a JSON <c>message</c>; without lifting it out, the user reads "HTTP 403" for a
        /// condition that resolves itself within the hour.
        /// </summary>
        internal static string DescribeHttpFailure(HttpStatusCode status, string body)
        {
            // Task 221 F2: the enum name printed bare ("HTTP 404 NotFound") reads like an
            // identifier, not a sentence. The status goes in parentheses, and GitHub's own
            // message - "Not Found" - fills them when the answer carries one.
            var message = $"The update check failed: HTTP {(int)status}";
            var githubMessage = TryReadJsonMessage(body);
            message += string.IsNullOrWhiteSpace(githubMessage) ? $" ({status})" : $" ({githubMessage})";
            return message;
        }

        /// <summary>
        /// The transport half of <see cref="IsUpdateRequestFailure"/>: the exceptions a request
        /// raises before any answer exists. Kept separate because the refusals this class throws
        /// itself are InvalidOperationExceptions, and those must never be re-wrapped.
        /// </summary>
        internal static bool IsTransportFailure(Exception ex) =>
            ex is HttpRequestException || ex is OperationCanceledException;

        /// <summary>
        /// Turns a transport failure into a sentence a person can triage (task 221 F1). The bare
        /// HttpRequestException message is "An error occurred while sending the request." for DNS
        /// failure, a refused connection and a TLS problem alike, and the real cause sits one level
        /// down: this names the host and appends it. A timeout is called a timeout rather than an
        /// unreachable host, and a cancellation the caller asked for is not described as a fault at
        /// all.
        /// </summary>
        internal static InvalidOperationException DescribeTransportFailure(
            Exception ex, string host, int timeoutSeconds, bool userCancelled, string action)
        {
            if (userCancelled)
                return new InvalidOperationException($"The {action} was cancelled.");
            if (ex is OperationCanceledException)
                return new InvalidOperationException($"The {action} timed out after {timeoutSeconds} s waiting for {host}.");
            var cause = ex.InnerException?.Message ?? ex.Message;
            return new InvalidOperationException($"The {action} could not reach {host} - {cause}");
        }

        /// <summary>
        /// Reads the top-level <c>message</c> of a JSON object for error reporting. Anything that is
        /// not JSON yields null — an error path must not itself become a failure.
        /// </summary>
        private static string? TryReadJsonMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return null;
                return ReadString(doc.RootElement, "message", MaxChangelogCharsPerRelease);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// The updater's own client, deliberately NOT the parsers' shared one: the source pipeline
        /// is paced per host by <c>HttpHostGate</c> and <c>RobotsPolicy</c> for the mod-catalogue
        /// sites it visits, and a version check is neither traffic those sites asked to be paced
        /// against nor traffic that should queue behind them. Lives for the process (the house
        /// HttpClient guidance; the shared parser client is a different case because its Dispose
        /// is tied to source lifetime).
        /// </summary>
        private static HttpClient CreateClient()
        {
            // The handler is a process-lifetime field (see HttpHandler) and ownership stays with
            // this class, so the client must not dispose it — the identical arrangement to the
            // parsers' shared client/handler pair.
            var client = new HttpClient(HttpHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(HttpTimeoutSeconds),
            };

            // GitHub's API answers 403 to a request without a User-Agent. This one is fixed and
            // carries no machine data: it names the plugin, nothing about the user or the library.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VRMod-Tags-plugin");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        private static VrModReleaseInfo? ParseRelease(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;

            // Drafts are not published; prereleases carry a label Version cannot express and are
            // builds the author is still testing. Neither is an update for a user.
            if (ReadBool(element, "draft") || ReadBool(element, "prerelease"))
                return null;

            var tagName = ReadString(element, "tag_name", MaxUrlLength);
            if (!TryParseReleaseVersion(tagName, out var version))
                return null;

            var package = FindPackageAsset(element);
            if (package == null)
                return null;

            var body = ReadString(element, "body", MaxUntrustedTextChars);

            return new VrModReleaseInfo
            {
                Version = version,
                TagName = tagName!,
                ReleasePageUrl = ReadString(element, "html_url", MaxUrlLength) ?? string.Empty,
                PackageUrl = package.Value.Url,
                PackageFileName = package.Value.Name,
                PackageSize = package.Value.Size,
                ChangelogLines = SanitizeChangelogLines(body),
                // From the raw body, not the filtered one: the digest is something to check, not something
                // to show, and the display filter removes exactly the lines the digest is written on.
                PublishedSha256 = ExtractPublishedDigest(body, package.Value.Name),
                PublishedAtUtc = ParsePublishedAt(ReadString(element, "published_at", 64)),
            };
        }

        /// <summary>One installable asset of a release, as far as this plugin trusts it.</summary>
        private readonly struct PackageAsset
        {
            public PackageAsset(string url, string name, long? size)
            {
                Url = url;
                Name = name;
                Size = size;
            }

            public string Url { get; }
            public string Name { get; }
            public long? Size { get; }
        }

        /// <summary>
        /// The release's installable asset: the first <c>.pext</c> whose download URL is an allowed
        /// https host. Null means the release offers nothing this plugin can install.
        /// </summary>
        private static PackageAsset? FindPackageAsset(JsonElement release)
        {
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;

                var name = ReadString(asset, "name", MaxFileNameChars);
                if (name == null || !name.EndsWith(PackageFileExtension, StringComparison.OrdinalIgnoreCase))
                    continue;

                var url = ReadString(asset, "browser_download_url", MaxUrlLength);
                if (!IsAllowedPackageUrl(url))
                    continue;

                long? size = null;
                if (asset.TryGetProperty("size", out var sizeElement)
                    && sizeElement.ValueKind == JsonValueKind.Number
                    && sizeElement.TryGetInt64(out var sizeValue))
                {
                    size = sizeValue;
                }

                // Path.GetFileName here, before anything else touches the name: the value comes
                // from the response, and it later becomes part of a file path.
                return new PackageAsset(url!, Path.GetFileName(name), size);
            }

            return null;
        }

        /// <summary>
        /// Reads a string property, capping its length. A JSON payload from any API is untrusted
        /// input under the same rule as a scraped page: bounded before it reaches a log line, a
        /// dialog, or a file name.
        ///
        /// The cap is a parameter, deliberately. It exists to bound untrusted data, but a field is
        /// bounded at what it is: a URL has a length a browser agrees to, prose does not. Truncating
        /// the release notes at the URL cap (as an earlier draft here did) cut a long changelog
        /// mid-word at 2048 characters with nothing to show for it, and did so before
        /// <see cref="SanitizeChangelog"/> could see the text and mark its own, visible cut.
        /// </summary>
        private static string? ReadString(JsonElement element, string propertyName, int maxLength)
        {
            if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
                return null;

            var text = value.GetString();
            if (string.IsNullOrEmpty(text))
                return null;

            return text!.Length > maxLength ? text.Substring(0, maxLength) : text;
        }

        private static bool ReadBool(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;

        private static DateTime? ParsePublishedAt(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            // RoundtripKind keeps GitHub's trailing "Z" a UTC instant instead of quietly
            // re-labelling it local, which would shift every date the changelog prints.
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed.ToUniversalTime()
                : (DateTime?)null;
        }

        /// <summary>
        /// Sanitizes release notes for display: line endings normalized to <c>\n</c>, tabs replaced
        /// (a pasted table must not spread text across a log column), outer blank lines trimmed,
        /// invisible characters removed, reduced to change lines, length capped.
        /// </summary>
        private static IReadOnlyList<VrModChangelogLine> SanitizeChangelogLines(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return Array.Empty<VrModChangelogLine>();

            var text = body!.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');

            // Copy-paste from a web editor carries characters that render as nothing and survive into
            // the text: a no-break space (which a user reads as a space he cannot select or search
            // past) and the zero-width joiners and BOM (which split a word so that searching it in the
            // dialog finds nothing). None of them are wanted in a changelog; all of them are invisible,
            // so the place to remove them is here rather than in the text.
            text = RemoveInvisibleText(text).Replace('\u00A0', ' ').Trim();
            var lines = ToChangeLines(text);

            // The cap is on the joined text the projection produces, and the cut lands on a whole
            // line: the last line that fits is truncated and marked with an ellipsis, and everything
            // after it is dropped. A caller that fits the lines into a box should not have to know
            // about an ellipsis added on top of the limit.
            var budget = MaxChangelogCharsPerRelease;
            var kept = new List<VrModChangelogLine>(lines.Count);
            foreach (var line in lines)
            {
                var cost = line.Text.Length + 1;
                if (budget - cost < 0)
                {
                    var room = budget - 1; // the ellipsis takes one character of the budget
                    if (room > 0)
                        kept.Add(new VrModChangelogLine(line.Kind, line.Level,
                            line.Text.Substring(0, Math.Min(room, line.Text.Length)).TrimEnd() + "…"));
                    break;
                }

                budget -= cost;
                kept.Add(line);
            }

            return kept;
        }

        /// <summary>
        /// Drops the characters that take no width: zero-width space, non-joiner, joiner, and the BOM
        /// a hand-made release body sometimes starts with. Hand-built array rather than a regex: the
        /// set is four characters, and a character class is a thing to get wrong for this little work.
        /// </summary>
        private static string RemoveInvisibleText(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (ch == '\u200B' || ch == '\u200C' || ch == '\u200D' || ch == '\uFEFF')
                    continue;

                sb.Append(ch);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Reduces a release body to what the dialog is for: the version and the change messages, in
        /// the shape they were written in.
        ///
        /// A body from GitHub is markdown written by two authors - the release notes a human typed and
        /// the list GitHub generates from the merged PRs - plus the digest block this plugin's release
        /// process appends. Shown as-is, that is roughly a third boilerplate: fenced code, 64-character
        /// hex, `**Full Changelog**: <compare URL>` links. All of it pushed the actual sentences off screen.
        ///
        /// Kept: every line that is a change message or a section heading, with its list marker, emphasis
        /// markers, trailing "by @author in <url>" tail and bare URLs removed. Headings keep their depth so
        /// the dialog can render "New features" the way GitHub does; the one exception is GitHub's own
        /// auto-generated "What's Changed" section, whose bullets restate the human lines above and whose
        /// heading says how the notes were filed, not what changed. A message contained in another is kept
        /// only as the longer one, which is how the conventional-commit line wins ("fix(matching): close the
        /// name key…" over the human bullet it repeats). Order is never changed and nothing is invented:
        /// a body that is prose stays prose, so a release without bullets loses nothing.
        /// </summary>
        private static List<VrModChangelogLine> ToChangeLines(string text)
        {
            var kept = new List<VrModChangelogLine>();
            var lines = text.Split('\n');
            var inFence = false;

            for (int i = 0; i < lines.Length; i++)
            {
                var raw = lines[i];
                var line = raw.Trim();

                if (line.Length == 0)
                    continue;

                if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
                {
                    inFence = !inFence;
                    continue;
                }

                // A fenced block is a checksum or a transcript. It is never the sentence the user came
                // to read, and it is the single largest block of noise in every body published so far.
                if (inFence)
                    continue;

                // A heading keeps its shape - the dialog renders it the way GitHub does - unless it is
                // GitHub's own "What's Changed" filing label (see ToChangeLines' remarks).
                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    var level = 0;
                    while (level < line.Length && line[level] == '#')
                        level++;

                    var heading = line.Substring(level).Trim();
                    if (heading.Length > 0 && !IsBoilerplateHeading(heading))
                        AddUnlessDuplicate(kept, new VrModChangelogLine(VrModChangelogLineKind.Heading, level, heading));
                    continue;
                }

                if (IsChecksumNoise(line) || IsContributionCredit(line) || IsBareLink(line))
                    continue;

                if (IsListMarker(line))
                {
                    var bullet = CleanBullet(line);
                    if (bullet.Length > 0)
                        AddUnlessDuplicate(kept, new VrModChangelogLine(VrModChangelogLineKind.Bullet, 0, bullet));
                }
                else
                {
                    AddUnlessDuplicate(kept, new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, raw.TrimEnd()));
                }

                // Stop once the body has contributed more than the box can show. Nothing past the cap
                // below is ever displayed, and the collapse in AddUnlessDuplicate compares every message
                // against everything kept so far - quadratic, on text that arrives over the network. A
                // body written fat therefore cost seconds per release to compute a string that was then
                // trimmed (measured: 76 s for the largest listing this plugin's own caps accept). The
                // accepted consequence: a duplicate arriving after this point no longer upgrades the
                // wording of an earlier line, and the line it would have upgraded is already past the
                // trim - so what changes is text nobody reads.
                if (kept.Count % KeepLengthCheckStride == 0 && KeptLength(kept) >= MaxChangelogCharsPerRelease)
                    break;
            }

            return kept;
        }

        /// <summary>How often the filter measures what it has kept: the overshoot past the cap is a stride of lines.</summary>
        private const int KeepLengthCheckStride = 16;

        /// <summary>The length the flat projection will produce for what has been kept, newlines counted.</summary>
        private static int KeptLength(List<VrModChangelogLine> kept)
        {
            var total = 0;
            foreach (var line in kept)
                total += line.Text.Length + 1;

            return total;
        }

        /// <summary>
        /// GitHub's auto-generated section label ("## What's Changed"). The bullets under it restate the
        /// human lines above, and the heading itself says how the notes were filed rather than what
        /// changed - so it is the one heading the filter drops. The curly apostrophe a hand-written
        /// body sometimes carries counts as the straight one.
        /// </summary>
        private static bool IsBoilerplateHeading(string heading)
        {
            var text = heading.TrimEnd(':').Trim().Replace('\u2019', '\'');
            return text.Equals("what's changed", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The checksum block's two shapes: a bare run of 64 hex characters, and its label, which ends in
        /// a colon and names the digest ("SHA-256 of VRMod.Tags-1.5.1.pext:"). Requiring the colon keeps
        /// a real change message that happens to mention a hash.
        /// </summary>
        private static bool IsChecksumNoise(string line)
        {
            if (line.Length == 64 && IsHexRun(line))
                return true;

            return line.EndsWith(":", StringComparison.Ordinal)
                && line.IndexOf("sha", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsContributionCredit(string line)
            => line.IndexOf("made their first contribution", StringComparison.OrdinalIgnoreCase) >= 0
                || line.StartsWith("@", StringComparison.Ordinal);

        private static bool IsBareLink(string line)
            => line.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("<", StringComparison.Ordinal)
                || line.IndexOf("**Full Changelog", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsListMarker(string line)
        {
            if (line.StartsWith("- ", StringComparison.Ordinal)
                || line.StartsWith("* ", StringComparison.Ordinal)
                || line.StartsWith("+ ", StringComparison.Ordinal))
                return true;

            // "1. something" / "2) something": scan digits, then accept ". " or ") " after them.
            int p = 0;
            while (p < line.Length && char.IsDigit(line[p]))
                p++;

            return p > 0 && p + 1 < line.Length
                && (line[p] == '.' || line[p] == ')')
                && line[p + 1] == ' ';
        }

        /// <summary>A bullet as a sentence: marker, emphasis and the generated author/PR tail removed.</summary>
        private static string CleanBullet(string line)
        {
            var text = line.TrimStart();
            if (text.StartsWith("- ", StringComparison.Ordinal)
                || text.StartsWith("* ", StringComparison.Ordinal)
                || text.StartsWith("+ ", StringComparison.Ordinal))
            {
                text = text.Substring(2);
            }
            else
            {
                int p = 0;
                while (p < text.Length && char.IsDigit(text[p]))
                    p++;
                if (p > 0 && p + 1 < text.Length && (text[p] == '.' || text[p] == ')') && text[p + 1] == ' ')
                    text = text.Substring(p + 2);
            }

            text = text.Replace("**", string.Empty).Replace("`", string.Empty).Trim();

            // GitHub ends every generated entry with its author and pull request:
            // "… by @evoc in https://github.com/owner/repo/pull/7". The change is the part worth the box.
            var byAt = text.IndexOf(" by @", StringComparison.OrdinalIgnoreCase);
            if (byAt > 0)
                text = text.Substring(0, byAt);

            // And a link here is a wrapped 60-character URL where the release page, one click away in the
            // dialog's own button, shows it properly.
            var url = text.IndexOf("http", StringComparison.OrdinalIgnoreCase);
            if (url >= 0)
                text = text.Substring(0, url);

            return text.Trim();
        }

        /// <summary>
        /// Adds a line unless one already kept says the same or more, and replaces a kept line this one
        /// says more of. Comparison is punctuation- and case-insensitive, and (see
        /// <see cref="CompareForm"/>) blind to the conventional-commit prefix and the "(#123)" tail, so
        /// the human bullet and GitHub's rewrite of it collapse into the one that carries the type. The
        /// line's shape (heading, bullet, paragraph) rides along with whichever wording wins.
        /// </summary>
        private static void AddUnlessDuplicate(List<VrModChangelogLine> kept, VrModChangelogLine message)
        {
            var normalized = CompareForm(message.Text);
            if (normalized.Length == 0)
                return;

            for (int i = 0; i < kept.Count; i++)
            {
                var existing = CompareForm(kept[i].Text);
                if (existing.Length == 0)
                    continue;

                if (existing == normalized)
                {
                    // The same sentence twice: keep the wording that carries more, which in practice is
                    // GitHub's "docs: …" form over the hand-written line without the type.
                    if (message.Text.Length > kept[i].Text.Length)
                        kept[i] = message;
                    return;
                }

                if (ContainsWholeWords(existing, normalized))
                    return;               // the kept line already says all of this, and more

                if (ContainsWholeWords(normalized, existing))
                {
                    kept[i] = message;    // this line says all of that, and more
                    return;
                }
            }

            kept.Add(message);
        }

        /// <summary>
        /// The shape two wordings of the same change are compared in: lower case, letters and digits
        /// only, with a leading conventional-commit prefix ("fix(matching): ", "docs: ") and a trailing
        /// pull-request reference (" (#4)") removed. Those two are the only differences between the line
        /// a human typed and the line GitHub generated from the merged PR, and leaving them in made the
        /// pair show up twice in the box.
        /// </summary>
        private static string CompareForm(string text)
        {
            var t = text.Trim();

            var colon = t.IndexOf(':');
            if (colon > 0 && colon <= 24)
            {
                var head = new string(t.Substring(0, colon).Where(char.IsLetterOrDigit).ToArray());
                if (head.Length > 0 && head.Length <= 20 && t.Substring(0, colon).All(c => char.IsLetterOrDigit(c) || c == '(' || c == ')' || c == '-' || c == '_'))
                    t = t.Substring(colon + 1);
            }

            // "… (#4)" - GitHub's habit when the notes come from a pull request.
            var open = t.LastIndexOf("(#", StringComparison.Ordinal);
            if (open > 0 && t.TrimEnd().EndsWith(")", StringComparison.Ordinal))
                t = t.Substring(0, open);

            var sb = new StringBuilder(t.Length);
            foreach (var ch in t)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    continue;
                }

                // Space, punctuation, dash, newline: all of them become exactly one space. They are
                // not thrown away, because dropping them glues words together and "change number 1"
                // ends up inside "change number 10" - see ContainsWholeWords.
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    sb.Append(' ');
            }

            return sb.ToString().Trim();
        }

        /// <summary>
        /// True when <paramref name="needle"/> occurs in <paramref name="haystack"/> as whole words.
        /// The collapse rule may only fire where one real wording contains another; plain substring
        /// containment also fires where a word merely ends inside a longer one, which swallowed
        /// unrelated change messages ("change number 1" was thrown away because a later message said
        /// "change number 10").
        /// </summary>
        private static bool ContainsWholeWords(string haystack, string needle)
        {
            if (needle.Length == 0 || haystack.Length < needle.Length)
                return false;

            for (var at = haystack.IndexOf(needle, StringComparison.Ordinal);
                 at >= 0;
                 at = haystack.IndexOf(needle, at + 1, StringComparison.Ordinal))
            {
                var startsAWord = at == 0 || haystack[at - 1] == ' ';
                var endsAWord = at + needle.Length == haystack.Length || haystack[at + needle.Length] == ' ';
                if (startsAWord && endsAWord)
                    return true;
            }

            return false;
        }

        private static bool IsHexRun(string text)
        {
            foreach (var ch in text)
            {
                if (!Uri.IsHexDigit(ch))
                    return false;
            }

            return text.Length > 0;
        }

        /// <summary>
        /// Finds the SHA-256 this release publishes for <paramref name="packageFileName"/>.
        ///
        /// The release process writes it into the body as a label naming the file, then the hex, fenced.
        /// Reading it out of prose is deliberately narrow: a line whose label names "sha" or the package
        /// file authorizes the next 64-hex token, and a body with exactly one such token and no label
        /// uses it. Anything ambiguous - two labelled digests, a hex token belonging to no file - answers
        /// null, which means "nothing to verify against" and never "verified".
        ///
        /// What this catches: a download truncated in transit, an asset swapped under a URL that still
        /// resolves on an allowed host, a partial file the size check happened to miss. What it does NOT
        /// catch: a release an attacker controls, which carries whatever digest they wrote. That needs a
        /// signature, and this plugin does not have one.
        /// </summary>
        internal static string? ExtractPublishedDigest(string? body, string packageFileName)
        {
            if (string.IsNullOrEmpty(body))
                return null;

            var lines = body!.Split('\n');
            string? labelled = null;
            var unlabelled = new List<string>();
            var awaitingValue = false;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0)
                    continue;

                var namesDigest = line.IndexOf("sha", StringComparison.OrdinalIgnoreCase) >= 0
                    || (!string.IsNullOrEmpty(packageFileName)
                        && line.IndexOf(packageFileName, StringComparison.OrdinalIgnoreCase) >= 0);

                var token = FindHexToken(line);
                if (token == null)
                {
                    // A label with no value on the same line: the digest is the next hex we meet.
                    awaitingValue = awaitingValue || namesDigest;
                    continue;
                }

                // A hex token on a line that names one of our package files but not *this* release's is
                // the digest of a different build - the cumulative bodies this plugin publishes carry
                // the previous release's block. Trusting it would reject (or, worse, wave through) the
                // wrong bytes, so the whole body stops being a source of truth here.
                if (!string.IsNullOrEmpty(packageFileName)
                    && line.IndexOf(".pext", StringComparison.OrdinalIgnoreCase) >= 0
                    && line.IndexOf(packageFileName!, StringComparison.OrdinalIgnoreCase) < 0)
                    return null;

                if (awaitingValue || namesDigest)
                {
                    if (labelled == null)
                        labelled = token;
                    else
                        return null;        // two digests for one package: no trustworthy answer

                    awaitingValue = false;
                }
                else
                {
                    unlabelled.Add(token);
                }
            }

            if (labelled != null)
                return labelled;

            return unlabelled.Count == 1 ? unlabelled[0] : null;
        }

        /// <summary>The first run of exactly 64 hex characters in a line, lower-cased; null when there is none.</summary>
        private static string? FindHexToken(string line)
        {
            var run = new StringBuilder(64);
            for (int i = 0; i <= line.Length; i++)
            {
                if (i < line.Length && Uri.IsHexDigit(line[i]))
                {
                    run.Append(line[i]);
                    continue;
                }

                if (run.Length == 64)
                    return run.ToString().ToLowerInvariant();

                run.Clear();
            }

            return run.Length == 64 ? run.ToString().ToLowerInvariant() : null;
        }

        private static Version GetExecutingAssemblyVersion() =>
            System.Reflection.Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

        private static bool IsRedirect(HttpResponseMessage response)
        {
            var code = (int)response.StatusCode;
            return code is 301 or 302 or 303 or 307 or 308;
        }

        private static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(unreadable URL)";

        private static bool SamePath(string a, string b)
        {
            try
            {
                a = Path.GetFullPath(a);
                b = Path.GetFullPath(b);
            }
            catch (Exception ex) when (IsPathFailure(ex))
            {
                // A path this stack cannot resolve: comparing the raw strings is the weaker check
                // the caller still wants an answer from.
            }

            return string.Equals(
                a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex) when (IsPathFailure(ex))
            {
                // Nothing left to do: the caller is already reporting the download failure, and a
                // leftover partial file is caught by the next startup's cleanup.
            }
        }

        /// <summary>The path-and-file failures the cleanup and the delete-best-effort paths absorb.</summary>
        private static bool IsPathFailure(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException;

        /// <summary>
        /// What <see cref="DownloadPackageAsync"/> absorbs before deleting the partial file: the
        /// request vocabulary (transport, DNS, timeout surfacing as a cancellation), the JSON-shape
        /// and size refusals this class throws as <see cref="InvalidOperationException"/>, and the
        /// file vocabulary of writing the package out.
        /// </summary>
        /// <summary>
        /// The vocabulary of a failed update <b>request</b>, and now the only such list in the plugin:
        /// the dialog and the automatic check used to carry near-identical copies of it, which is a
        /// drift waiting to happen - one copy gaining a type while the other silently turned a real
        /// fault into an unobserved exception. Transport failures, the refusals this class raises
        /// itself, and a payload that is not the JSON it asked for.
        /// </summary>
        internal static bool IsUpdateRequestFailure(Exception ex) =>
            ex is HttpRequestException
                || ex is TaskCanceledException
                || ex is OperationCanceledException
                || ex is InvalidOperationException
                || ex is JsonException
                || ex is UriFormatException;

        /// <summary>
        /// A failed request plus everything the disk can say no to: what a package download, or a
        /// sweep of the folder holding one, absorbs.
        /// </summary>
        internal static bool IsPackageFailure(Exception ex) => IsUpdateRequestFailure(ex) || IsPathFailure(ex);

        /// <summary>What <see cref="TryOpenInstaller"/> absorbs: everything the shell can say no to.</summary>
        private static bool IsHandoffFailure(Exception ex) =>
            ex is System.ComponentModel.Win32Exception
                || IsPathFailure(ex)
                || ex is InvalidOperationException;
    }
}
