using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Parsers
{
    // Task 224: the install-script side of the Mr. Nlce hub. Every function under test is
    // offline by construction - the fetching lives in MrNlceHubParser, the facts in
    // MrNlceHubScriptFacts - so this fixture pins the whole enrichment without a network.
    [TestFixture]
    public class MrNlceHubScriptFactsTests
    {
        // A tree response in the shape api.github.com returns: one object per file with a
        // path. The paths are chosen to prove the script matcher is exact - the hub's
        // Core/<folder>/<folder>-core.ps1 convention and nothing else.
        private const string TreeJson =
            "{\n" +
            "  \"sha\": \"abc123\",\n" +
            "  \"tree\": [\n" +
            "    { \"path\": \"README.md\", \"type\": \"blob\" },\n" +
            "    { \"path\": \"Core/AlienIsolationVR/AlienIsolationVR-core.ps1\", \"type\": \"blob\" },\n" +
            "    { \"path\": \"Core/AlienIsolationVR/extra.ps1\", \"type\": \"blob\" },\n" +
            "    { \"path\": \"Core/BeatSaber/BeatSaber-core.ps1\", \"type\": \"blob\" },\n" +
            "    { \"path\": \"Core/nested/deep/deep-core.ps1\", \"type\": \"blob\" },\n" +
            "    { \"path\": \"docs/readme.md\", \"type\": \"blob\" }\n" +
            "  ]\n" +
            "}";

        // A README in the layout the parser anchors on: two titles, the first with the " VR"
        // suffix the script titles will not carry.
        private const string Readme =
            "## Supported games\n" +
            "\n" +
            "<details>\n" +
            "<summary>Show supported games (2)</summary>\n" +
            "\n" +
            "* 7 Days to Die VR\n" +
            "* Alba VR\n" +
            "\n" +
            "</details>\n";

        [Test]
        public void ScriptPaths_KeepsOnlyCoreFolderPairScripts_InTreeOrder()
        {
            var paths = MrNlceHubScriptFacts.ScriptPaths(TreeJson);
            Assert.That(paths, Is.EqualTo(new[]
            {
                "Core/AlienIsolationVR/AlienIsolationVR-core.ps1",
                "Core/BeatSaber/BeatSaber-core.ps1",
            }));
        }

        [Test]
        public void ScriptPaths_ReturnsEmptyForBrokenTree()
        {
            Assert.That(MrNlceHubScriptFacts.ScriptPaths("{ not json"), Is.Empty);
            Assert.That(MrNlceHubScriptFacts.ScriptPaths("{\"message\": \"Not Found\"}"), Is.Empty);
            Assert.That(MrNlceHubScriptFacts.ScriptPaths(""), Is.Empty);
        }

        [Test]
        public void TreeSha_ReadsTheReposOwnStateIdentifier()
        {
            Assert.That(MrNlceHubScriptFacts.TreeSha(TreeJson), Is.EqualTo("abc123"));
            Assert.That(MrNlceHubScriptFacts.TreeSha("{\"tree\": []}"), Is.Empty);
            Assert.That(MrNlceHubScriptFacts.TreeSha("{ broken"), Is.Empty);
        }

        [Test]
        public void Extract_ReadsAppIdAndTitle_StripInstallerSuffix()
        {
            var fact = MrNlceHubScriptFacts.Extract("Halo2VR",
                "$app_id = \"2358720\"\n$WindowTitle = \"Halo 2 Installer\"\n");
            Assert.That(fact.AppId, Is.EqualTo("2358720"));
            Assert.That(fact.Title, Is.EqualTo("Halo 2"));
        }

        [Test]
        public void Extract_FallsBackToManifestAndLauncherSwitch()
        {
            var fact = MrNlceHubScriptFacts.Extract("HalfLife2",
                "Start-Process steam://rungameid/391220\n" +
                "Copy-Item appmanifest_391220.acf $path\n" +
                "-GameName 'Half-Life 2'\n");
            Assert.That(fact.AppId, Is.EqualTo("391220"));
            Assert.That(fact.Title, Is.EqualTo("Half-Life 2"));
        }

        [Test]
        public void Extract_WithoutAppId_KeepsTitleOnly()
        {
            var fact = MrNlceHubScriptFacts.Extract("NoId", "-Title \"Alba\"\n");
            Assert.That(fact.AppId, Is.Null);
            Assert.That(fact.Title, Is.EqualTo("Alba"));
        }

        [Test]
        public void Extract_ReadsMixedCaseAssignmentAndSwitchForms()
        {
            // The repo writes the variable in mixed cases and passes the ID as a launcher
            // switch; both shapes are common enough (198 of 358 scripts carry some form).
            var assigned = MrNlceHubScriptFacts.Extract("ACMirageVR",
                "$STEAM_APPID       = \"3035570\"\n");
            Assert.That(assigned.AppId, Is.EqualTo("3035570"));

            var switched = MrNlceHubScriptFacts.Extract("7DaysVR",
                "$gamePath = Find-SteamGameFolder -AppId '251570' -SteamFolderNames @('x')\n");
            Assert.That(switched.AppId, Is.EqualTo("251570"));
        }

        [Test]
        public void Extract_IgnoresAppIdMentionsThatAreNotAssignmentsOrSwitches()
        {
            // A comment naming the App ID is prose, not data: without =/: or a dash there is
            // nothing to anchor on, and guessing from prose is how wrong IDs arrive.
            var fact = MrNlceHubScriptFacts.Extract("AmnesiaVR",
                "# Dark Descent on Steam (AppID 57300) to be in the library\n");
            Assert.That(fact.AppId, Is.Null);
        }

        [Test]
        public void Extract_StripsTheWholeSelfNamingSuffixFromTheWindowTitle()
        {
            var fact = MrNlceHubScriptFacts.Extract("7DaysVR",
                "$Host.UI.RawUI.WindowTitle = \"7 Days to Die VR Mod Installer\"\n");
            Assert.That(fact.Title, Is.EqualTo("7 Days to Die"));
        }

        [Test]
        public void Extract_RejectsBareQuotedNumbers_AsAppId()
        {
            // A version string or a folder number must not become an App ID: only the
            // key-anchored and manifest patterns count.
            var fact = MrNlceHubScriptFacts.Extract("Versioned",
                "$Version = \"1234567\"\n$WindowTitle = \"Some Game\"\n");
            Assert.That(fact.AppId, Is.Null);
            Assert.That(fact.Title, Is.EqualTo("Some Game"));
        }

        [Test]
        public void Extract_EmptyScript_YieldsNoFacts()
        {
            var fact = MrNlceHubScriptFacts.Extract("Empty", "");
            Assert.That(fact.AppId, Is.Null);
            Assert.That(fact.Title, Is.Null);
            Assert.That(fact.Folder, Is.EqualTo("Empty"));
        }

        [Test]
        public void NormalizeKey_LowercasesStripsPunctuationAndTrailingVr()
        {
            Assert.That(
                MrNlceHubScriptFacts.NormalizeKey("7 Days to Die VR"),
                Is.EqualTo(MrNlceHubScriptFacts.NormalizeKey("7 Days to Die")));
            Assert.That(MrNlceHubScriptFacts.NormalizeKey("Alba VR"), Is.EqualTo("alba"));
            Assert.That(
                MrNlceHubScriptFacts.NormalizeKey("Call of Duty 4: Modern Warfare (2007)"),
                Is.EqualTo("callofduty4modernwarfare2007"));
            // A two-letter key is not stripped: "VR" on its own is still a key.
            Assert.That(MrNlceHubScriptFacts.NormalizeKey("VR"), Is.EqualTo("vr"));
        }

        [Test]
        public void MergeScriptFacts_AttachesAppIdToNormalizedTitleMatch_Only()
        {
            var parser = new MrNlceHubParser();
            var entries = parser.ParseSupportedGames(Readme);
            Assert.That(entries.Count, Is.EqualTo(2));

            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                new MrNlceHubScriptFacts.Fact { Folder = "7DaystoDie", AppId = "41230", Title = "7 Days to Die" },
                new MrNlceHubScriptFacts.Fact { Folder = "Ghost", AppId = "1", Title = "A Game Not Listed" },
                new MrNlceHubScriptFacts.Fact { Folder = "AlbaVR", AppId = null, Title = "Alba" },
            };

            var matched = parser.MergeScriptFacts(entries, facts);

            Assert.That(matched.Matched, Is.EqualTo(1));
            Assert.That(entries[0].SteamAppId, Is.EqualTo("41230"));
            Assert.That(entries[1].SteamAppId, Is.Null);
        }

        [Test]
        public void MergeScriptFacts_WithoutFacts_ChangesNothing()
        {
            var parser = new MrNlceHubParser();
            var entries = parser.ParseSupportedGames(Readme);
            Assert.That(parser.MergeScriptFacts(entries, new List<MrNlceHubScriptFacts.Fact>()).Matched,
                Is.EqualTo(0));
            Assert.That(entries.All(e => e.SteamAppId is null), Is.True);
        }

        [Test]
        public void MergeScriptFacts_MatchedWithoutAppId_IsNotAnUnmatchedTitle()
        {
            // Owner report, 2026-12-09: a script whose title matches a listed title but carries
            // no App ID was logged as "matched no listed title". "A Kingdom for Keflings VR"
            // matches "A Kingdom for Keflings"; it is counted, not named.
            var parser = new MrNlceHubParser { RunLog = new List<string>() };
            var entries = parser.ParseSupportedGames(Readme);
            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                new MrNlceHubScriptFacts.Fact { Folder = "AlbaVR", AppId = null, Title = "Alba" },
            };

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Matched, Is.EqualTo(0));
            Assert.That(result.NoIdMatches, Is.EqualTo(1));
            Assert.That(result.LostAppId, Is.EqualTo(0));
            Assert.That(parser.RunLog.Any(l => l.Contains("matched no listed title")), Is.False);
        }

        [Test]
        public void MergeScriptFacts_EntryAlreadyCarriesAppId_CountsNoIdMatch()
        {
            var parser = new MrNlceHubParser { RunLog = new List<string>() };
            var entries = parser.ParseSupportedGames(Readme);
            entries[0].SteamAppId = "999";
            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                new MrNlceHubScriptFacts.Fact { Folder = "7DaysVR", AppId = "41230", Title = "7 Days to Die" },
            };

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Matched, Is.EqualTo(0));
            Assert.That(result.NoIdMatches, Is.EqualTo(1));
            Assert.That(entries[0].SteamAppId, Is.EqualTo("999"));
        }

        [Test]
        public void Extract_KeepsApostrophesInsideTitles()
        {
            // The old character-class pattern cut "Assassin's Creed Mirage" at the apostrophe.
            // Double-quoted titles allow apostrophes; single-quoted ones take the last quote
            // on the line, so internal apostrophes survive.
            var doubleQuoted = MrNlceHubScriptFacts.Extract("ACMirageVR",
                "$GAME_TITLE_UNUSED = 1\n-GameTitle \"Assassin's Creed Mirage\"\n");
            Assert.That(doubleQuoted.Title, Is.EqualTo("Assassin's Creed Mirage"));

            var singleQuoted = MrNlceHubScriptFacts.Extract("ACMirageVR",
                "-GameName 'Assassin's Creed Mirage'\n");
            Assert.That(singleQuoted.Title, Is.EqualTo("Assassin's Creed Mirage"));

            // And the closing quote ends at the title, not at the last quote on the line:
            // switches that follow belong to neither the title nor the App ID.
            var withTrailingSwitches = MrNlceHubScriptFacts.Extract("ArxVR",
                "-Title 'Arx Fatalis' -ProbeFile 'data.pak' -ManualUrl 'https://x/app/1700/'\n");
            Assert.That(withTrailingSwitches.Title, Is.EqualTo("Arx Fatalis"));
        }

        // The web tree page's embedded JSON island (task 225), trimmed to what the route reads:
        // directories and one file, plus the commit the page was rendered at.
        private const string IslandHtml =
            "<html><head><script type=\"application/json\" data-target=\"react-app.embeddedData\">" +
            "{\"payload\":{\"codeViewTreeRoute\":{\"refInfo\":{\"currentOid\":\"abc123\"}," +
            "\"tree\":{\"items\":[" +
            "{\"name\":\"7DaysVR\",\"path\":\"Core/7DaysVR\",\"contentType\":\"directory\"}," +
            "{\"name\":\"README.md\",\"path\":\"Core/README.md\",\"contentType\":\"file\"}," +
            "{\"name\":\"BeatSaber\",\"path\":\"Core/BeatSaber\",\"contentType\":\"directory\"}" +
            "]}}}}</script></head><body></body></html>";

        [Test]
        public void FoldersFromIsland_KeepsDirectoriesOnly_InPageOrder()
        {
            var folders = MrNlceHubScriptFacts.FoldersFromIsland(IslandHtml);
            Assert.That(folders, Is.EqualTo(new[] { "7DaysVR", "BeatSaber" }));
        }

        [Test]
        public void FoldersFromIsland_EmptyForMissingOrBrokenIsland()
        {
            Assert.That(MrNlceHubScriptFacts.FoldersFromIsland("<html>no island</html>"), Is.Empty);
            Assert.That(MrNlceHubScriptFacts.FoldersFromIsland(
                "<script type=\"application/json\" data-target=\"react-app.embeddedData\">{ broken</script>"),
                Is.Empty);
            Assert.That(MrNlceHubScriptFacts.FoldersFromIsland(
                "<script type=\"application/json\" data-target=\"react-app.embeddedData\">" +
                "{\"payload\":{}}</script>"),
                Is.Empty);
        }

        [Test]
        public void RefShaFromIsland_ReadsTheRenderedCommitOid()
        {
            Assert.That(MrNlceHubScriptFacts.RefShaFromIsland(IslandHtml), Is.EqualTo("abc123"));
            Assert.That(MrNlceHubScriptFacts.RefShaFromIsland("<html></html>"), Is.Empty);
        }

        [Test]
        public void MergeScriptFacts_LogsEveryUnmatchedTitleWithItsAppId()
        {
            // Owner request, 2026-12-09: the run log is where the matching is judged against the
            // repo, so every unmatched script is logged by name with the App ID it carries -
            // the log now runs to 10000 lines, so the names cost nothing.
            var parser = new MrNlceHubParser { RunLog = new List<string>() };
            var entries = parser.ParseSupportedGames(Readme);
            var facts = new List<MrNlceHubScriptFacts.Fact>();
            for (int i = 0; i < 30; i++)
                facts.Add(new MrNlceHubScriptFacts.Fact { Folder = $"F{i}", AppId = "1", Title = $"Ghost {i}" });

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Matched, Is.EqualTo(0));
            Assert.That(result.LostAppId, Is.EqualTo(30));
            int named = parser.RunLog.Count(l => l.Contains("matched no listed title"));
            Assert.That(named, Is.EqualTo(30));
            Assert.That(parser.RunLog.Any(l => l.Contains("(carries App ID 1)")), Is.True);
        }

        [Test]
        public void ConventionPaths_BuildsTheReposOwnScriptNaming()
        {
            var paths = MrNlceHubScriptFacts.ConventionPaths(new[] { "7DaysVR", "BeatSaber" });
            Assert.That(paths, Is.EqualTo(new[]
            {
                "Core/7DaysVR/7DaysVR-core.ps1",
                "Core/BeatSaber/BeatSaber-core.ps1",
            }));
        }
    }
}