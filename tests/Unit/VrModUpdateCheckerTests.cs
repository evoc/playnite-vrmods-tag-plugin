using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The decision half of the plugin's own update check: what counts as a release, which one is an
    /// update, what the user is told, and which downloaded packages may be deleted. No network and no
    /// Playnite API — the point of splitting those from the decisions in VrModUpdateChecker is that
    /// everything here runs, and fails visibly, in the offline test lane.
    ///
    /// The real GitHub payload shape is written out literally in BuildReleaseJson rather than
    /// generated, so a release that would parse against a fabricated field name but not against
    /// GitHub's actual response fails here (the same reason the source-listing tests keep their
    /// fixtures literal).
    /// </summary>
    [TestFixture]
    public class VrModUpdateCheckerTests
    {
        #region version parsing and formatting

        [Test]
        public void TryParseReleaseVersion_AcceptsAVersionTag_WithAndWithoutTheLeadingV()
        {
            Version version;

            Assert.That(VrModUpdateChecker.TryParseReleaseVersion("v1.5.1", out version), Is.True);
            Assert.That(version, Is.EqualTo(new Version(1, 5, 1)));

            Assert.That(VrModUpdateChecker.TryParseReleaseVersion("1.5.1", out version), Is.True);
            Assert.That(version, Is.EqualTo(new Version(1, 5, 1)));

            // Surrounding whitespace is what a hand-typed tag actually looks like.
            Assert.That(VrModUpdateChecker.TryParseReleaseVersion("  v1.5.1  ", out version), Is.True);
            Assert.That(version, Is.EqualTo(new Version(1, 5, 1)));
        }

        /// <summary>
        /// Everything a release manager might plausibly tag, and what each one must do: refuse. The
        /// comparison against the installed assembly version is three-part, so a tag that is not
        /// exactly that is not comparable — guessing at it would be a false "you are up to date".
        /// </summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("1.5")]                  // two parts
        [TestCase("1.5.1.0")]              // four parts
        [TestCase("v1.5.1-beta")]          // a suffix we would have to invent an ordering for
        [TestCase("v1.5.1+build7")]
        [TestCase("ver-1.5.1")]
        [TestCase("v1.5.-1")]              // Version would accept this; it is not a version a human tagged
        [TestCase("v-1.5.1")]
        [TestCase("vv1.5.1")]
        [TestCase("latest")]
        public void TryParseReleaseVersion_RefusesAnythingThatIsNotThreeWholeParts(string? tagName)
        {
            // Only the verdict is asserted. On refusal the out parameter carries a zero Version rather
            // than null — Version is a non-nullable type here, so null would be a caller trap in the
            // production call sites, which all read the value only after a true.
            Version version;

            Assert.That(VrModUpdateChecker.TryParseReleaseVersion(tagName, out version), Is.False);
        }

        [Test]
        public void Normalize_RoundsAVersionToTheThreePartsWeCompareOn()
        {
            Assert.That(VrModUpdateChecker.Normalize(new Version(1, 5, 1, 0)), Is.EqualTo(new Version(1, 5, 1)));
            Assert.That(VrModUpdateChecker.Normalize(new Version(1, 5, 1, 7)), Is.EqualTo(new Version(1, 5, 1)));

            // An AssemblyVersion with Build = -1 (assemblyFileVersion not set) still compares as a
            // three-part version rather than throwing or comparing as "1.5".
            Assert.That(VrModUpdateChecker.Normalize(new Version(1, 5)), Is.EqualTo(new Version(1, 5, 0)));
        }

        [Test]
        public void FormatVersion_AlwaysWritesThreeParts()
        {
            Assert.That(VrModUpdateChecker.FormatVersion(new Version(1, 5, 1, 4)), Is.EqualTo("1.5.1"));
            Assert.That(VrModUpdateChecker.FormatVersion(new Version(1, 5)), Is.EqualTo("1.5.0"));
        }

        /// <summary>
        /// The value every comparison in the plugin is anchored to. Asserted as invariants rather than
        /// a literal, because the literal is the assembly's version and would have to be edited with
        /// every release — what must never change is that it is a clean three-part number.
        /// </summary>
        [Test]
        public void InstalledVersion_IsACleanThreePartNumber()
        {
            var installed = VrModUpdateChecker.InstalledVersion;

            Assert.That(installed, Is.Not.Null);
            Assert.That(installed.Major, Is.GreaterThan(0));
            Assert.That(installed.Build, Is.GreaterThanOrEqualTo(0));
            Assert.That(installed.Revision, Is.EqualTo(-1), "rounded to three parts, so no fourth part survives");
            Assert.That(VrModUpdateChecker.Normalize(installed), Is.EqualTo(installed), "already normalized");
        }

        [Test]
        public void ReleasesApiUrl_IsTheGitHubReleasesEndpoint_ForThisRepository()
        {
            var url = VrModUpdateChecker.ReleasesApiUrl;

            Assert.That(url, Does.Contain("api.github.com"));
            Assert.That(url, Does.Contain("evoc"));
            Assert.That(url, Does.Contain("playnite-vrmods-tag-plugin"));
            Assert.That(url, Does.Contain("/releases"));
            Assert.That(VrModUpdateChecker.IsAllowedApiUrl(url), Is.True);
        }

        #endregion

        #region parsing the release listing

        /// <summary>
        /// A release written the way GitHub's <c>/repos/{owner}/{repo}/releases</c> answers it. Literal
        /// rather than generated on purpose: a parser written against an invented field name passes
        /// against a fixture that shares that name and fails in the field. Every string value goes
        /// through the serializer (the house rule for JSON fixtures) - the interesting bodies carry tabs,
        /// backslashes and invisible spaces, and hand-escaped JSON rejects those before the parser under
        /// test ever sees them, which is a broken fixture masquerading as a finding.
        /// </summary>
        private static string Json(string value) => JsonSerializer.Serialize(value);

        private static string BuildReleaseJson(
            string tagName = "v1.6.0",
            bool draft = false,
            bool prerelease = false,
            string body = "## What's new\r\n- something users care about",
            string publishedAt = "2026-02-14T10:20:30Z",
            params string[] assetNames)
        {
            var assets = string.Join(",", (assetNames ?? new string[0]).Select(name =>
                "{" +
                "\"name\": " + Json(name) + "," +
                "\"size\": 42112," +
                "\"browser_download_url\": " + Json("https://objects.githubusercontent.com/vrmods/x/" + name) +
                "}"));

            return "[" +
                "{" +
                "\"tag_name\": " + Json(tagName) + "," +
                "\"name\": " + Json(tagName) + "," +
                "\"html_url\": " + Json("https://github.com/evoc/playnite-vrmods-tag-plugin/releases/tag/" + tagName) + "," +
                "\"draft\": " + (draft ? "true" : "false") + "," +
                "\"prerelease\": " + (prerelease ? "true" : "false") + "," +
                "\"published_at\": " + Json(publishedAt) + "," +
                "\"body\": " + Json(body) + "," +
                "\"assets\": [" + assets + "]" +
                "}]";
        }

        private static readonly string[] DefaultAssets = { "VRMod.Tags-1.6.0.pext" };

        [Test]
        public void ParseReleases_ReadsEveryFieldTheDialogAndTheDownloadNeed()
        {
            var releases = VrModUpdateChecker.ParseReleases(BuildReleaseJson(assetNames: DefaultAssets));

            Assert.That(releases, Has.Count.EqualTo(1));
            var release = releases[0];

            Assert.That(release.Version, Is.EqualTo(new Version(1, 6, 0)));
            Assert.That(release.TagName, Is.EqualTo("v1.6.0"));
            Assert.That(release.ReleasePageUrl, Is.EqualTo("https://github.com/evoc/playnite-vrmods-tag-plugin/releases/tag/v1.6.0"));
            Assert.That(release.PackageUrl, Does.StartWith("https://objects.githubusercontent.com/"));
            Assert.That(release.PackageFileName, Is.EqualTo("VRMod.Tags-1.6.0.pext"));
            Assert.That(release.PackageSize, Is.EqualTo(42112));
            Assert.That(release.Changelog, Does.Contain("something users care about"));

            // The dialog prints the date; an unspecified DateTime would print in local terms and the
            // changelog would disagree with GitHub's page depending on the machine.
            var published = release.PublishedAtUtc.GetValueOrDefault();
            Assert.That(release.PublishedAtUtc.HasValue, Is.True);
            Assert.That(published.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(published.Date, Is.EqualTo(new DateTime(2026, 2, 14)), "the day GitHub says");
        }

        [Test]
        public void ParseReleases_SkipsDrafts_Prereleases_AndTagsThatAreNotVersions()
        {
            // One draft and one prerelease are deliberately kept out: a draft is a release the author
            // has not published, and offering a prerelease to a user running a stable build would be a
            // decision the plugin is not entitled to make on its own.
            var json = "[" +
                BuildReleaseJson(tagName: "v1.7.0", draft: true, assetNames: DefaultAssets).TrimStart('[').TrimEnd(']') + "," +
                BuildReleaseJson(tagName: "v1.8.0", prerelease: true, assetNames: DefaultAssets).TrimStart('[').TrimEnd(']') + "," +
                BuildReleaseJson(tagName: "latest", assetNames: DefaultAssets).TrimStart('[').TrimEnd(']') + "," +
                BuildReleaseJson(tagName: "v1.9.0", assetNames: DefaultAssets).TrimStart('[').TrimEnd(']') +
                "]";

            var releases = VrModUpdateChecker.ParseReleases(json);

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].TagName, Is.EqualTo("v1.9.0"));
        }

        /// <summary>
        /// A release with nothing installable is not an offer. The asset is the whole point: without a
        /// downloadable package the dialog would promise a download it cannot make.
        /// </summary>
        [Test]
        public void ParseReleases_SkipsAReleaseWithNoPackageItCouldFetch()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.ParseReleases(BuildReleaseJson(assetNames: new string[0])), Has.Count.EqualTo(0), "no assets");
                Assert.That(VrModUpdateChecker.ParseReleases(BuildReleaseJson(assetNames: new[] { "source.zip" })), Has.Count.EqualTo(0), "no .pext asset");
                Assert.That(VrModUpdateChecker.ParseReleases(
                    BuildReleaseJson(assetNames: new[] { "VRMod.Tags-1.6.0.pext" }).Replace(
                        "https://objects.githubusercontent.com/", "http://objects.githubusercontent.com/")),
                    Has.Count.EqualTo(0), "http is not a package transport");
                Assert.That(VrModUpdateChecker.ParseReleases(
                    BuildReleaseJson(assetNames: new[] { "VRMod.Tags-1.6.0.pext" }).Replace(
                        "objects.githubusercontent.com", "evil.example")),
                    Has.Count.EqualTo(0), "a host we did not allow is not the release host");
            });
        }

        [Test]
        public void ParseReleases_ReturnsNothingForABodyThatIsNotAListOfReleases()
        {
            // An error body or an API-shape change arrives as JSON too. Empty list, not an exception:
            // the caller then says "no update available" rather than dying over the payload.
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.ParseReleases(""), Has.Count.EqualTo(0));
                Assert.That(VrModUpdateChecker.ParseReleases("   "), Has.Count.EqualTo(0));
                Assert.That(VrModUpdateChecker.ParseReleases("{}"), Has.Count.EqualTo(0));
                Assert.That(VrModUpdateChecker.ParseReleases("null"), Has.Count.EqualTo(0));
                Assert.That(VrModUpdateChecker.ParseReleases("[]"), Has.Count.EqualTo(0));
            });
        }

        [Test]
        public void ParseReleases_TurnsTheReleaseNotesIntoTextTheWPFBoxCanRender()
        {
            // GitHub stores the body with CRLF, and a WPF TextBlock turns a carriage return into a box.
            // Zero-width spaces and no-break spaces survive copy-paste from a web editor and make the
            // text look padded without anyone being able to see why. Written as real characters here,
            // not escapes, because this is what the payload actually contains.
            var body = "line one\r\n\tline two\u00A0\u200Bend  ";
            var releases = VrModUpdateChecker.ParseReleases(BuildReleaseJson(body: body, assetNames: DefaultAssets));

            var changelog = releases[0].Changelog;

            Assert.That(changelog, Does.Not.Contain("\r"), "carriage return would render as a box in TextBlock");

            // The tab becomes a space (which is what keeps two words apart), so the line break is
            // followed by that space — asserted literally, because the exact bytes are the contract
            // with the TextBlock.
            Assert.That(changelog, Is.EqualTo("line one\n line two end"),
                "newline kept, tab and no-break space folded to spaces, zero-width space gone, trailing space trimmed");
            Assert.That(changelog, Does.Not.Contain("\u00A0"));
            Assert.That(changelog, Does.Not.Contain("\u200B"));
            Assert.That(changelog, Is.EqualTo(changelog.Trim()));
        }

        [Test]
        public void ParseReleases_CutsReleaseNotesThatWouldRunOnForever()
        {
            var huge = new string('x', VrModUpdateChecker.MaxChangelogCharsPerRelease * 3);
            var releases = VrModUpdateChecker.ParseReleases(BuildReleaseJson(body: huge, assetNames: DefaultAssets));

            Assert.That(releases[0].Changelog.Length, Is.LessThanOrEqualTo(VrModUpdateChecker.MaxChangelogCharsPerRelease));
            Assert.That(releases[0].Changelog, Does.EndWith("…"), "so the cut is visible rather than a truncated word");
        }

        [Test]
        public void ParseReleases_KeepsOnlyTheFileName_FromAnAssetNameThatCarriesAPath()
        {
            // Path.GetFileName is not paranoia here: the name is used to build a file path, and an
            // asset name is data from the server.
            var json = BuildReleaseJson(assetNames: new[] { @"..\..\evil\VRMod.Tags-1.6.0.pext" });
            var releases = VrModUpdateChecker.ParseReleases(json);

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].PackageFileName, Is.EqualTo("VRMod.Tags-1.6.0.pext"));
            Assert.That(releases[0].PackageFileName, Does.Not.Contain(".."));
        }

        #endregion

        #region which release is the update, and what to say about it

        private static VrModReleaseInfo Release(string version, string notes = "notes", long? size = 42112) => new VrModReleaseInfo
        {
            Version = Version.Parse(version),
            TagName = "v" + version,
            ReleasePageUrl = "https://github.com/evoc/playnite-vrmods-tag-plugin/releases/tag/v" + version,
            PackageUrl = "https://objects.githubusercontent.com/x/VRMod.Tags-" + version + ".pext",
            PackageFileName = "VRMod.Tags-" + version + ".pext",
            PackageSize = size,
            ChangelogLines = notes.Length == 0
                ? Array.Empty<VrModChangelogLine>()
                : new[] { new VrModChangelogLine(VrModChangelogLineKind.Paragraph, 0, notes) },
            PublishedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };

        [Test]
        public void SelectUpdate_PicksTheHighestReleaseNewerThanInstalled_EvenFromAnUnorderedListing()
        {
            // GitHub answers newest-first, but the listing is data, not a contract — and picking the
            // first "newer" entry out of an unordered list would offer an update behind a newer one.
            var releases = new List<VrModReleaseInfo> { Release("1.5.1"), Release("1.7.0"), Release("1.6.0") };

            var update = VrModUpdateChecker.SelectUpdate(releases, new Version(1, 5, 1));

            Assert.That(update, Is.Not.Null);
            Assert.That(update!.Version, Is.EqualTo(new Version(1, 7, 0)));
        }

        [Test]
        public void SelectUpdate_SaysNothingWhenTheInstalledVersionIsAlreadyTheNewest()
        {
            var releases = new List<VrModReleaseInfo> { Release("1.5.1"), Release("1.4.0") };

            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.SelectUpdate(releases, new Version(1, 5, 1)), Is.Null, "equal is not an update");
                Assert.That(VrModUpdateChecker.SelectUpdate(releases, new Version(2, 0, 0)), Is.Null, "the user is ahead");
                Assert.That(VrModUpdateChecker.SelectUpdate(new List<VrModReleaseInfo>(), new Version(1, 0, 0)), Is.Null);
                Assert.That(VrModUpdateChecker.SelectUpdate(null, new Version(1, 0, 0)), Is.Null);
            });
        }

        [Test]
        public void ReleasesSince_ListsEverythingTheUserHasMissed_NewestFirst()
        {
            var releases = new List<VrModReleaseInfo> { Release("1.4.0"), Release("1.6.0"), Release("1.5.1") };

            var since = VrModUpdateChecker.ReleasesSince(releases, new Version(1, 4, 0));

            Assert.That(since.Select(r => r.Version), Is.EqualTo(new[] { new Version(1, 6, 0), new Version(1, 5, 1) }));
        }

        /// <summary>The flat text of a block list — what the lines' projection reads as, for assertions about wording.</summary>
        private static string Project(IReadOnlyList<VrModChangelogLine> blocks) =>
            string.Join("\n", blocks.Select(b => b.Text));

        [Test]
        public void BuildChangelogBlocks_WritesEveryReleaseInBetween_NewestFirst_WithItsDate()
        {
            var older = Release("1.5.1", "fixed the tagger");
            var newer = Release("1.6.0", "added the scan timer");
            newer.PublishedAtUtc = new DateTime(2026, 2, 14, 8, 0, 0, DateTimeKind.Utc);

            var blocks = VrModUpdateChecker.BuildChangelogBlocks(new List<VrModReleaseInfo> { newer, older });
            var text = Project(blocks);

            Assert.That(blocks[0].Kind, Is.EqualTo(VrModChangelogLineKind.Heading),
                "each release block starts with its version header");
            Assert.That(text, Does.Contain("1.6.0"));
            Assert.That(text, Does.Contain("1.5.1"));
            Assert.That(text, Does.Contain("added the scan timer"));
            Assert.That(text, Does.Contain("fixed the tagger"));
            Assert.That(text.IndexOf("1.6.0", StringComparison.Ordinal),
                Is.LessThan(text.IndexOf("1.5.1", StringComparison.Ordinal)), "newest first");
            Assert.That(text, Does.Contain("2026-02-14"), "a date the user can match against the releases page");
        }

        [Test]
        public void BuildChangelogBlocks_IsEmptyWhenTheUserHasMissedNothing()
        {
            Assert.That(VrModUpdateChecker.BuildChangelogBlocks(new List<VrModReleaseInfo>()), Is.Empty);
            Assert.That(VrModUpdateChecker.BuildChangelogBlocks(null), Is.Empty);
        }

        [Test]
        public void BuildChangelogBlocks_SaysTheReleaseHasNoNotes_InsteadOfPrintingNothing()
        {
            // An empty block under a version header reads as a rendering bug. Say what is true.
            var blocks = VrModUpdateChecker.BuildChangelogBlocks(new List<VrModReleaseInfo> { Release("1.6.0", "") });
            var text = Project(blocks);

            Assert.That(text, Does.Contain("1.6.0"));
            Assert.That(text, Does.Contain("(no release notes)"));
        }

        [Test]
        public void BuildChangelogBlocks_CutsOffRatherThanGrowingForever()
        {
            // A release train the user skipped for a year would otherwise produce a dialog taller than
            // his screen. The cut has to be a sentence, so he knows there is more to read elsewhere.
            var releases = Enumerable.Range(0, 60)
                .Select(i => Release("1." + i + ".0", new string('x', 900)))
                .ToList();

            var text = Project(VrModUpdateChecker.BuildChangelogBlocks(releases));

            Assert.That(text.Length, Is.LessThanOrEqualTo(VrModUpdateChecker.MaxChangelogChars + 200));
            Assert.That(text, Does.Contain("cut"), "so the user knows there is more, rather than a mid-sentence stop");
            Assert.That(text, Does.Contain("releases page"), "and where to read it");
        }

        [Test]
        public void BuildUpdateNotificationMessage_SaysOldVersion_NewVersion_AndThatClickingOpensTheUpdate()
        {
            // The bell item has to carry the whole decision in one line: what I have, what exists, and
            // that clicking it does something (it is the only affordance).
            var message = VrModUpdateChecker.BuildUpdateNotificationMessage(new Version(1, 5, 1), Release("1.6.0"));

            Assert.That(message, Is.Not.Null);
            Assert.That(message, Does.Contain("1.5.1"));
            Assert.That(message, Does.Contain("1.6.0"));
            Assert.That(message, Does.Contain("Click"), "a bell item that does nothing on click is a dead end");
        }

        [Test]
        public void BuildUpdateNotificationMessage_IsNullWhenThereIsNothingToAnnounce()
        {
            Assert.That(VrModUpdateChecker.BuildUpdateNotificationMessage(new Version(1, 6, 0), null), Is.Null);
        }

        #endregion

        #region the text the dialog shows

        /// <summary>
        /// A release body in the shape the release process publishes today: the human's line, GitHub's
        /// generated list of it, the compare footer, and the checksum block - fences and all. Nothing
        /// here is invented; each construct is in a published body between v0.3.1 and v1.5.1.
        /// </summary>
        private const string PublishedBody =
            "## What's Changed\r\n" +
            "\r\n" +
            "* fix(matching): close the name key on save by @evoc in https://github.com/evoc/playnite-vrmods-tag-plugin/pull/18\r\n" +
            "* Update the scan timer\r\n" +
            "\r\n" +
            "**Full Changelog**: https://github.com/evoc/playnite-vrmods-tag-plugin/compare/v1.5.0...v1.5.1\r\n" +
            "\r\n" +
            "SHA-256 of VRMod.Tags-1.5.1.pext:\r\n" +
            "```\r\n" +
            "02C2444C58F36B9E848498A44B81C9974284292F68B0B604F54D67431512B23D  VRMod.Tags-1.5.1.pext\r\n" +
            "```\r\n";

        private const string PublishedHex = "02c2444c58f36b9e848498a44b81c9974284292f68b0b604f54d67431512b23d";

        private static readonly string[] AssetFor151 = { "VRMod.Tags-1.5.1.pext" };

        /// <summary>How many times <paramref name="needle"/> occurs in <paramref name="text"/>.</summary>
        private static int CountIn(string text, string needle)
        {
            var count = 0;
            for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + 1, StringComparison.Ordinal))
                count++;

            return count;
        }

        [Test]
        public void ParseReleases_ReducesARealReleaseBodyToItsChangeMessages()
        {
            var releases = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: PublishedBody, assetNames: AssetFor151));

            var changelog = releases[0].Changelog;

            Assert.That(changelog, Does.Contain("fix(matching): close the name key on save"), "the message, scope and type included");
            Assert.That(changelog, Does.Contain("Update the scan timer"));
            Assert.Multiple(() =>
            {
                Assert.That(changelog, Does.Not.Contain("```"), "the fenced block is bytes, not something to read");
                Assert.That(changelog, Does.Not.Contain(PublishedHex), "and 64 characters of it pushed the sentences off screen");
                Assert.That(changelog, Does.Not.Contain("Full Changelog"), "a compare link the dialog's own button gives properly");
                Assert.That(changelog, Does.Not.Contain("http"), "a wrapped URL is the least useful text in the box");
                Assert.That(changelog, Does.Not.Contain("by @"), "the credit GitHub writes for itself");
                Assert.That(changelog, Does.Not.Contain("#"), "the section labels say how the notes were filed, not what changed");
            });
        }

        [Test]
        public void ParseReleases_ShowsAChangeThatIsListedTwiceOnce_AndKeepsTheWordingWithTheType()
        {
            // The pair is real: the maintainer writes "Fixed the name key on save", GitHub appends its
            // own "fix(matching): Fixed the name key on save (#18)" for the merged pull request, and the
            // user read the same sentence twice in a box the size of a postcard.
            var body =
                "## What's Changed\r\n" +
                "- Fixed the name key on save\r\n" +
                "* fix(matching): Fixed the name key on save (#18) by @evoc in https://github.com/evoc/x/pull/18\r\n";

            var changelog = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].Changelog;

            Assert.That(CountIn(changelog, "Fixed the name key on save"), Is.EqualTo(1));
            Assert.That(changelog, Does.Contain("fix(matching):"), "the half that says what kind of change it was is the one kept");
        }

        [Test]
        public void ParseReleases_LeavesProseAlone_TheFilterOnlyRemovesWhatGeneratedTheNoise()
        {
            // The filter is a noise filter, not a rewriter: a body that is two sentences of a human
            // talking to users has nothing in it to remove, and must come back whole.
            var body = "We rebuilt the matching engine over two weekends.\r\nIt is faster, and it no longer hangs on large libraries.\r\n";

            var changelog = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].Changelog;

            Assert.That(changelog, Is.EqualTo(
                "We rebuilt the matching engine over two weekends.\nIt is faster, and it no longer hangs on large libraries."));
        }

        [Test]
        public void ParseReleases_KeepsAChangeMessageThatHappensToMentionAChecksum()
        {
            // The checksum rule has to be narrow or it eats the release that talks about checksums.
            var body = "- the installer now checks the sha256 of the package before it runs\r\n";

            var changelog = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].Changelog;

            Assert.That(changelog, Is.EqualTo("the installer now checks the sha256 of the package before it runs"));
        }

        [Test]
        public void ParseReleases_StopsReadingABodyItCouldNeverShowWhole()
        {
            // Collapsing two wordings of one change is quadratic in the messages kept, on text that
            // arrives over the network - so a body written fat has to be bounded by what the dialog can
            // display (measured before the bound: 76 s for the largest listing this plugin's own caps
            // accept). Asserted on the result, not on the clock: the suite has no wall-clock assertions.
            var body = string.Concat(Enumerable.Range(1, 4000)
                .Select(i => "- fix(scope" + i.ToString("D4") + "): change number " + i + "\r\n"));

            var changelog = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].Changelog;

            Assert.Multiple(() =>
            {
                Assert.That(changelog.Length, Is.LessThanOrEqualTo(VrModUpdateChecker.MaxChangelogCharsPerRelease),
                    "the cap holds whether the text is trimmed at the end or never read past it");
                Assert.That(changelog, Does.Contain("change number 1\n"), "it starts where the body starts");
                Assert.That(changelog, Does.Not.Contain("change number 4000"),
                    "and it stops where the display cap makes the rest unreachable");
            });
        }

        [Test]
        public void ParseReleases_KeepsTwoChangesWhereOneStartsWithTheOthersWords()
        {
            // The collapse rule is for the human bullet and GitHub's rewrite of the same change - not
            // for two changes that merely begin alike. This is the case the word-boundary rule caught:
            // a plain substring test threw one of these away.
            var body = "- enable the Quest tag\r\n- enable the Quest tags page\r\n";

            var changelog = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].Changelog;

            Assert.That(changelog, Is.EqualTo("enable the Quest tag\nenable the Quest tags page"),
                "two changes, two lines");
        }

        [Test]
        public void ParseReleases_ReadsTheDigestOutOfTheBodyTheFilterThrewAway()
        {
            // The two readings have opposite goals: the dialog must not show the block, the download must
            // check against it. Reading one from the other would silently disable verification.
            var release = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: PublishedBody, assetNames: AssetFor151))[0];

            Assert.That(release.PublishedSha256, Is.EqualTo(PublishedHex), "lower-cased, so the download compares without case games");
            Assert.That(release.Changelog, Does.Not.Contain(PublishedHex), "and still nowhere in what the user reads");
        }

        [Test]
        public void BuildChangelogBlocks_CountsWhatItCutShort_AndPointsAtTheReleasesPage()
        {
            // "…" alone reads like the plugin lost its own notes. The number has to be the number, and
            // the pointer has to name the button that is already below the box.
            var releases = Enumerable.Range(0, 60)
                .Select(i => Release("1." + i + ".0", new string('x', 900)))
                .ToList();

            var blocks = VrModUpdateChecker.BuildChangelogBlocks(releases);
            var text = Project(blocks);

            var match = System.Text.RegularExpressions.Regex.Match(text, @"(\d+) older releases? cut short here");
            Assert.That(match.Success, Is.True, "a counted notice rather than an ellipsis");
            Assert.That(text, Does.Contain("Open releases page"), "where the rest is, in the dialog itself");

            var shown = blocks.Count(b => b.Kind == VrModChangelogLineKind.Heading && b.Level == 1);
            Assert.That(int.Parse(match.Groups[1].Value) + shown, Is.EqualTo(releases.Count),
                "the notice counts exactly the releases the box left out");
            Assert.That(text, Does.Not.EndWith("…"), "a whole sentence, not a mid-sentence stop");
        }

        [Test]
        public void ParseReleases_KeepsSectionHeadings_AsHeadings_And_DropsGitHubFilingLabels()
        {
            // The dialog renders "New features" the way the releases page does, so the heading has to
            // survive the filter with its depth. GitHub's own "What's Changed" is the exception: its
            // bullets restate the human lines above it, and the label says how the notes were filed.
            var body =
                "### New features\r\n" +
                "- added the scan timer\r\n" +
                "\r\n" +
                "## What's Changed\r\n" +
                "- a restated change\r\n";

            var lines = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].ChangelogLines;

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => (l.Kind, l.Level, l.Text)), Is.EqualTo(new[]
                {
                    (VrModChangelogLineKind.Heading, 3, "New features"),
                    (VrModChangelogLineKind.Bullet, 0, "added the scan timer"),
                    (VrModChangelogLineKind.Bullet, 0, "a restated change"),
                }), "the section heading keeps its depth, the filing label is gone, both bullets stay");
                Assert.That(Project(lines), Does.Not.Contain("What's Changed"));
            });
        }

        [Test]
        public void ParseReleases_RecordsTheShapeEachLineWasWrittenIn()
        {
            // Heading, bullet, prose: the filter records which shape each kept line had, because the
            // renderer shows them differently and the flat projection alone cannot say.
            var body = "Some prose first.\r\n- a bullet\r\n#### A deep heading\r\n";

            var lines = VrModUpdateChecker.ParseReleases(
                BuildReleaseJson(tagName: "v1.5.1", body: body, assetNames: AssetFor151))[0].ChangelogLines;

            Assert.That(lines.Select(l => l.Kind), Is.EqualTo(new[]
            {
                VrModChangelogLineKind.Paragraph,
                VrModChangelogLineKind.Bullet,
                VrModChangelogLineKind.Heading,
            }));
            Assert.That(lines[2].Level, Is.EqualTo(4));
        }

        #endregion

        #region what the release promises about its package

        [Test]
        public void ExtractPublishedDigest_ReadsTheLabelTheReleaseProcessWrites()
        {
            var body = "SHA-256 of VRMod.Tags-1.5.1.pext:\r\n```\r\n" +
                       PublishedHex.ToUpperInvariant() + "  VRMod.Tags-1.5.1.pext\r\n```\r\n";

            Assert.That(VrModUpdateChecker.ExtractPublishedDigest(body, "VRMod.Tags-1.5.1.pext"), Is.EqualTo(PublishedHex));
        }

        [Test]
        public void ExtractPublishedDigest_TakesTheOnlyDigestWhenNothingLabelsIt()
        {
            var body = "```\r\n" + PublishedHex + "\r\n```\r\n";

            Assert.That(VrModUpdateChecker.ExtractPublishedDigest(body, "VRMod.Tags-1.5.1.pext"), Is.EqualTo(PublishedHex));
        }

        [Test]
        public void ExtractPublishedDigest_RefusesToGuess_WhenMoreThanOneDigestCouldBeIt()
        {
            var twoUnlabelled = "```\r\n" + PublishedHex + "\r\n" + PublishedHex.Replace('0', '9') + "\r\n```\r\n";
            var twoLabelled =
                "sha256: \r\n" + PublishedHex + "\r\n" +
                "sha256: \r\n" + PublishedHex.Replace('0', '9') + "\r\n";

            Assert.Multiple(() =>
            {
                // "nothing to verify against" is a safe answer; picking one of two is not.
                Assert.That(VrModUpdateChecker.ExtractPublishedDigest(twoUnlabelled, "VRMod.Tags-1.5.1.pext"), Is.Null);
                Assert.That(VrModUpdateChecker.ExtractPublishedDigest(twoLabelled, "VRMod.Tags-1.5.1.pext"), Is.Null);
                Assert.That(VrModUpdateChecker.ExtractPublishedDigest(null, "VRMod.Tags-1.5.1.pext"), Is.Null);
                Assert.That(VrModUpdateChecker.ExtractPublishedDigest("nothing here", "VRMod.Tags-1.5.1.pext"), Is.Null);
                Assert.That(VrModUpdateChecker.ExtractPublishedDigest(PublishedHex.Substring(0, 63), "VRMod.Tags-1.5.1.pext"), Is.Null,
                    "63 hex characters is a truncated value, not a digest");
            });
        }

        [Test]
        public void ExtractPublishedDigest_IgnoresADigestWrittenForADifferentBuild()
        {
            // Cumulative bodies carry the previous release's block. Verifying this release's bytes
            // against the previous package's digest would be worse than not verifying at all.
            var body = "```\r\n" + PublishedHex + "  VRMod.Tags-1.5.0.pext\r\n```\r\n";

            Assert.That(VrModUpdateChecker.ExtractPublishedDigest(body, "VRMod.Tags-1.5.1.pext"), Is.Null);
        }

        // ---- the check on the bytes that just landed ----

        private static string HexOf(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
            }
        }

        /// <summary>Opens a package the way the download leaves it: its own read/write handle, positioned at the end.</summary>
        private FileStream OpenDownloadedPackage(byte[] payload, out string path)
        {
            path = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");
            File.WriteAllBytes(path, payload);

            // The same access the download opens with (see DownloadPackageAsync): a write-only handle
            // cannot be hashed back, which is the bug that made these tests fail the first time.
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        [Test]
        public void VerifyDownloadedPackage_AcceptsBytesThatMatchEverythingTheReleaseSays()
        {
            var payload = new byte[2048];
            new Random(20260709).NextBytes(payload);

            var release = Release("1.6.0");
            release.PackageSize = payload.Length;
            release.PublishedSha256 = HexOf(payload);

            using (var file = OpenDownloadedPackage(payload, out _))
            {
                Assert.That(() => VrModUpdateChecker.VerifyDownloadedPackage(release, file, payload.Length), Throws.Nothing);
            }
        }

        [Test]
        public void VerifyDownloadedPackage_RefusesAFileShorterThanGitHubSaid()
        {
            var payload = new byte[2048];

            var release = Release("1.6.0");
            release.PackageSize = payload.Length + 1;

            using (var file = OpenDownloadedPackage(payload, out _))
            {
                var ex = Assert.Throws<InvalidOperationException>(
                    () => VrModUpdateChecker.VerifyDownloadedPackage(release, file, payload.Length));

                Assert.That(ex!.Message, Does.Contain("2048").And.Contain("2049"), "both numbers, so the log says what happened");
            }
        }

        [Test]
        public void VerifyDownloadedPackage_RefusesBytesThatAreNotTheDigestThisReleasePublishes()
        {
            var payload = new byte[1024];
            new Random(1).NextBytes(payload);

            var release = Release("1.6.0");
            release.PackageSize = payload.Length;                 // the size check passes; the digest must not
            release.PublishedSha256 = new string('a', 64);

            using (var file = OpenDownloadedPackage(payload, out _))
            {
                var ex = Assert.Throws<InvalidOperationException>(
                    () => VrModUpdateChecker.VerifyDownloadedPackage(release, file, payload.Length));

                Assert.That(ex!.Message, Does.Contain("checksum"));
                Assert.That(ex.Message, Does.Not.Contain(HexOf(payload)), "the log quotes both sides, but not in full");
            }
        }

        [Test]
        public void VerifyDownloadedPackage_DoesNotClaimACheckItCouldNotMake()
        {
            // A release that publishes no digest is not a failed download: it is nothing to compare
            // against, and the caller logs that difference out loud.
            var payload = new byte[512];

            var release = Release("1.6.0");
            release.PackageSize = null;
            release.PublishedSha256 = null;

            using (var file = OpenDownloadedPackage(payload, out _))
            {
                Assert.That(() => VrModUpdateChecker.VerifyDownloadedPackage(release, file, payload.Length), Throws.Nothing);
            }
        }

        #endregion

        #region package file names: what we download, and what we may delete

        [Test]
        public void BuildPackageFileName_KeepsTheAssetName_WhenTheReleaseManagerNamedItInOurConvention()
        {
            var name = VrModUpdateChecker.BuildPackageFileName(Release("1.6.0"));

            Assert.That(name, Is.EqualTo("VRMod.Tags-1.6.0.pext"));
        }

        [Test]
        public void BuildPackageFileName_FallsBackToOurOwnName_WhenTheAssetIsNotOurs()
        {
            // The downloaded file's name is what the next start's cleanup reads back as a version, so
            // an asset named anything else has to be renamed rather than trusted.
            var release = Release("1.6.0");

            Assert.Multiple(() =>
            {
                release.PackageFileName = "vrmods.zip";
                Assert.That(VrModUpdateChecker.BuildPackageFileName(release), Is.EqualTo("VRMod.Tags-1.6.0.pext"), "not a .pext");

                release.PackageFileName = @"sub\dir\VRMod.Tags-1.6.0.pext";
                Assert.That(VrModUpdateChecker.BuildPackageFileName(release), Is.EqualTo("VRMod.Tags-1.6.0.pext"), "path stripped by ParseReleases, but a direct call must not write outside either");

                release.PackageFileName = "VRMod.Tags-9.9.9.pext";
                Assert.That(VrModUpdateChecker.BuildPackageFileName(release), Is.EqualTo("VRMod.Tags-1.6.0.pext"), "a version half that contradicts the release cannot be kept");
            });
        }

        /// <summary>
        /// The guard in front of every delete. A file counts as ours on prefix and extension alone:
        /// that is what says we wrote it, and the version half is deliberately not required — a
        /// half-written download of ours is still ours to remove. Anything else in the folder is
        /// somebody else's file and stays.
        /// </summary>
        [TestCase("VRMod.Tags-1.5.1.pext", true)]
        [TestCase("vrmod.tags-1.5.1.PEXT", true)]
        [TestCase("VRMod.Tags-broken.pext", true)]
        [TestCase("Other.Plugin-1.5.1.pext", false)]
        [TestCase("VRMod.Tags-1.5.1.zip", false)]
        [TestCase("1.5.1.pext", false)]
        [TestCase("VRMod.Tags-1.5.1", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsPluginPackageName_AcceptsOnlyFilesThisPluginCouldHaveWritten(string? fileName, bool expected)
        {
            Assert.That(VrModUpdateChecker.IsPluginPackageName(fileName), Is.EqualTo(expected));
        }

        [Test]
        public void TryParsePackageVersion_RoundTripsOurOwnName()
        {
            Version version;

            Assert.That(VrModUpdateChecker.TryParsePackageVersion("VRMod.Tags-1.5.1.pext", out version), Is.True);
            Assert.That(version, Is.EqualTo(new Version(1, 5, 1)));

            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.TryParsePackageVersion("VRMod.Tags-abc.pext", out version), Is.False, "no version to read");
                Assert.That(VrModUpdateChecker.TryParsePackageVersion("VRMod.Tags-.pext", out version), Is.False, "empty version half");
                Assert.That(VrModUpdateChecker.TryParsePackageVersion("Other-1.5.1.pext", out version), Is.False, "not ours");
                Assert.That(VrModUpdateChecker.TryParsePackageVersion(null, out version), Is.False);
            });
        }

        /// <summary>
        /// The delete rule, and why it has to be this careful: handing a package to Playnite queues it
        /// and the install happens on the next start, from that exact path. A test here is a promise
        /// that a user's pending install is not deleted by the plugin that made it.
        /// </summary>
        [Test]
        public void SelectPackagesToDelete_NeverDeletesTheFileJustHandedToPlaynite()
        {
            var keep = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");
            var files = new[] { keep };

            // Installed is still the old version: the new package is sitting in Playnite's queue right
            // now, and deleting it would leave "Cannot install extension, file doesn't exists".
            var delete = VrModUpdateChecker.SelectPackagesToDelete(files, new Version(1, 5, 1), keep);

            Assert.That(delete, Is.Empty);
        }

        [Test]
        public void SelectPackagesToDelete_DeletesThePackageWhoseInstallHasLanded()
        {
            // This is the leftover the feature is about: 1.6.0 was handed over, Playnite installed it
            // on the next start, and the file is now worthless.
            var installed = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");

            var delete = VrModUpdateChecker.SelectPackagesToDelete(
                new[] { installed }, new Version(1, 6, 0), keepPath: null);

            Assert.That(delete, Is.EquivalentTo(new[] { installed }));
        }

        [Test]
        public void SelectPackagesToDelete_DeletesDownloadsTheUserHasDownloadedPast()
        {
            var old1 = Path.Combine(dir, "VRMod.Tags-1.5.0.pext");
            var old2 = Path.Combine(dir, "VRMod.Tags-1.5.1.pext");
            var newest = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");

            var delete = VrModUpdateChecker.SelectPackagesToDelete(
                new[] { old1, old2, newest }, new Version(1, 4, 0), keepPath: null);

            Assert.That(delete, Is.EquivalentTo(new[] { old1, old2 }));
        }

        [Test]
        public void SelectPackagesToDelete_KeepsAFileItCannotReadTheVersionOf_WhileItIsStillTheNewest()
        {
            // Two readings were possible for an unreadable name: junk to remove, or unknown to leave
            // alone. It is ours by prefix, so it can never be installed, so it is junk — unless it is
            // the only file there, in which case removing it would leave nothing and prove nothing.
            var broken = Path.Combine(dir, "VRMod.Tags-broken.pext");
            var newest = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");

            var delete = VrModUpdateChecker.SelectPackagesToDelete(
                new[] { broken, newest }, new Version(1, 4, 0), keepPath: null);

            Assert.That(delete, Is.EquivalentTo(new[] { broken }));
        }

        [Test]
        public void SelectPackagesToDelete_LeavesEveryFileItDidNotName_Alone()
        {
            var foreign = new[]
            {
                Path.Combine(dir, "Notes.txt"),
                Path.Combine(dir, "Other.Plugin-9.9.9.pext"),
                Path.Combine(dir, "1.2.3.pext"),
                Path.Combine(dir, "VRMod.Tags.pext"),
            };

            var delete = VrModUpdateChecker.SelectPackagesToDelete(
                foreign, new Version(1, 0, 0), keepPath: null);

            Assert.That(delete, Is.Empty, "the folder is the plugin's data directory, not a sandbox");
        }

        [Test]
        public void SelectPackagesToDelete_ToleratesAnAbsentOrEmptyListing()
        {
            Assert.That(VrModUpdateChecker.SelectPackagesToDelete(null, new Version(1, 0, 0), null), Is.Empty);
            Assert.That(VrModUpdateChecker.SelectPackagesToDelete(new string[0], new Version(1, 0, 0), null), Is.Empty);
        }

        // ---- the same rule, with a real disk under it ----

        private string dir = string.Empty;

        [SetUp]
        public void MakePackageDirectory()
        {
            dir = Path.Combine(Path.GetTempPath(), "vrmod-update-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        [TearDown]
        public void RemovePackageDirectory()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        [Test]
        public void CleanupSupersededPackages_RemovesTheInstalledLeftoverFromDisk_AndTouchesNothingElse()
        {
            var installedPackage = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");
            var superseded = Path.Combine(dir, "VRMod.Tags-1.5.1.pext");
            var foreign = Path.Combine(dir, "keep-me.txt");
            var foreignPackage = Path.Combine(dir, "Other.Plugin-9.9.9.pext");
            foreach (var path in new[] { installedPackage, superseded, foreign, foreignPackage })
                File.WriteAllText(path, "x");

            var deleted = VrModUpdateChecker.CleanupSupersededPackages(dir, new Version(1, 6, 0), keepPath: null);

            Assert.That(deleted, Is.EquivalentTo(new[] { installedPackage, superseded }));
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(installedPackage), Is.False, "installed: worthless");
                Assert.That(File.Exists(superseded), Is.False, "downloaded past");
                Assert.That(File.Exists(foreign), Is.True, "not ours");
                Assert.That(File.Exists(foreignPackage), Is.True, "ours by extension only, and that is not enough");
            });
        }

        [Test]
        public void CleanupSupersededPackages_KeepsTheQueuedPackage_OnDisk()
        {
            var queued = Path.Combine(dir, "VRMod.Tags-1.6.0.pext");
            File.WriteAllText(queued, "x");

            var deleted = VrModUpdateChecker.CleanupSupersededPackages(dir, new Version(1, 5, 1), keepPath: queued);

            Assert.That(deleted, Is.Empty);
            Assert.That(File.Exists(queued), Is.True, "Playnite installs from this path on the next start");
        }

        [Test]
        public void CleanupSupersededPackages_SaysNothingAboutADirectoryThatIsNotThere()
        {
            // First run after install, before anyone has downloaded anything: not an error, and the
            // plugin calls this on every startup.
            Assert.That(
                VrModUpdateChecker.CleanupSupersededPackages(
                    Path.Combine(dir, "does-not-exist"), new Version(1, 0, 0), null),
                Is.Empty);
        }

        #endregion

        #region url allow-list

        [Test]
        public void IsAllowedPackageUrl_AcceptsHttpsOnTheReleaseHostsOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://objects.githubusercontent.com/x/VRMod.Tags-1.6.0.pext"), Is.True);

                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "http://objects.githubusercontent.com/x/p.pext"), Is.False, "plain http");
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://objects.githubusercontent.com.evil.example/x.pext"), Is.False, "suffix attack");
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://evil.example/x.pext"), Is.False, "not GitHub");
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://api.github.com/x.pext"), Is.False, "the api host serves json, not packages");
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(null), Is.False);
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(""), Is.False);
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl("not a url"), Is.False);
            });
        }

        /// <summary>
        /// The two hops a real download walks through, pinned with the URLs this repository's own
        /// releases actually publish (measured 2026-11-28: <c>browser_download_url</c> sits on
        /// <c>github.com</c>, which answers 302 with a signed URL on
        /// <c>release-assets.githubusercontent.com</c>). An allow-list without that second host fails
        /// no unit test at all - it fails in the user's hands, with "not configured for", which is
        /// exactly what the first version of this list did.
        /// </summary>
        [Test]
        public void IsAllowedPackageUrl_CoversBothHopsOfARealReleaseDownload()
        {
            const string firstHop =
                "https://github.com/evoc/playnite-vrmods-tag-plugin/releases/download/v1.5.1/VRMod.Tags-1.5.1.pext";
            const string secondHop =
                "https://release-assets.githubusercontent.com/github-production-release-asset/1438903968/04a8e2f7"
                + "?sp=r&sv=2018-11-09&se=2026-11-28T13%3A19%3A03Z&sig=YbkCtY1XYzW2hmaqi1S7anjQ5R6QH8Fm";

            Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(firstHop), Is.True, "the URL the API publishes");
            Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(secondHop), Is.True, "where GitHub redirects to");
        }

        /// <summary>
        /// Two hosts an earlier draft of the allow-list carried and measurement removed. Kept tested as
        /// refused so they cannot come back on the strength of a guess: codeload serves <c>/archive/</c>
        /// tarballs, never a <c>.pext</c>, and the other host appears in no real response. A host nobody
        /// has seen is reach handed out, not resilience bought.
        /// </summary>
        [Test]
        public void IsAllowedPackageUrl_RefusesHostsNoRealResponseHasEverUsed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://codeload.github.com/evoc/playnite-vrmods-tag-plugin/tar.gz/v1.5.1"), Is.False);
                Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                    "https://github-releases.githubusercontent.com/x/y.pext"), Is.False);
            });
        }

        [Test]
        public void IsAllowedPackageUrl_RefusesCredentialsHiddenInAuthority()
        {
            // The host parses as the allowed one and the credentials carry the real destination in
            // some clients' reading of the URL. Nothing legitimate needs them, so they are refused.
            Assert.That(VrModUpdateChecker.IsAllowedPackageUrl(
                "https://objects.githubusercontent.com@evil.example/x.pext"), Is.False);
        }

        [Test]
        public void IsAllowedApiUrl_AcceptsTheApiHost_WhereThePackageList_WouldNot()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateChecker.IsAllowedApiUrl("https://api.github.com/repos/x/releases"), Is.True);
                Assert.That(VrModUpdateChecker.IsAllowedApiUrl("https://github.com/x/releases"), Is.False, "the web host is not the api host");
                Assert.That(VrModUpdateChecker.IsAllowedApiUrl("http://api.github.com/x"), Is.False, "plain http");
            });
        }

        #endregion

        #region Failure wording (task 221 F1/F2)

        [Test]
        public void DescribeHttpFailure_PutsTheStatusInParenthesesAndPrefersGithubsOwnMessage()
        {
            // F2: the enum name printed bare read like an identifier ("HTTP 404 NotFound"). The
            // status now sits in parentheses, and GitHub's own message fills them when it answers
            // with one - "Not Found", which is a sentence.
            var withGithubMessage = VrModUpdateChecker.DescribeHttpFailure(
                (HttpStatusCode)404, "{\"message\":\"Not Found\"}");
            Assert.That(withGithubMessage, Does.Contain("HTTP 404 (Not Found)"));

            var without = VrModUpdateChecker.DescribeHttpFailure((HttpStatusCode)404, "not json at all");
            Assert.That(without, Does.Contain("HTTP 404 (NotFound)"));
        }

        [Test]
        public void DescribeTransportFailure_NamesTheHostAndTheRealCause()
        {
            // F1: the bare HttpRequestException message is the same for DNS failure, a refused
            // connection and a TLS problem. The triage sentence names the host and appends the
            // cause from the level below.
            var dns = new HttpRequestException(
                "An error occurred while sending the request.",
                new Exception("No such host is known. (api.github.com:443)"));
            var described = VrModUpdateChecker.DescribeTransportFailure(
                dns, "api.github.com", 30, false, "update check").Message;
            Assert.That(described, Does.Contain("api.github.com"));
            Assert.That(described, Does.Contain("No such host is known"));

            // A timeout is called a timeout, not an unreachable host.
            var timeout = VrModUpdateChecker.DescribeTransportFailure(
                new OperationCanceledException(), "api.github.com", 30, false, "update check").Message;
            Assert.That(timeout, Does.Contain("timed out after 30 s"));

            // A cancellation the caller asked for is not a fault and is not described as one.
            var cancelled = VrModUpdateChecker.DescribeTransportFailure(
                new OperationCanceledException(), "api.github.com", 30, true, "download").Message;
            Assert.That(cancelled, Does.Contain("cancelled"));
        }

        #endregion
    }
}
