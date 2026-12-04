using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Parsers
{
    [TestFixture]
    public class MrNlceHubParserTests
    {
        // The hub's root README as it read until 2026-12, when its collapsible summary counted
        // "listed titles". Kept because the parser anchors on either wording: this is the sample
        // that proves the old layout still parses. Six titles in the form the repo used (a "VR"
        // suffix and a "(motion controls)" / "[EARLY WIP]" annotation on many), plus a seventh
        // bullet after the closing </details> that proves the parse is scoped to the block.
        private const string SampleReadme =
            "# PCVR Mods Installer Hub\n" +
            "\n" +
            "# Overview\n" +
            "Some intro text that is not a game list.\n" +
            "\n" +
            "## Supported games\n" +
            "\n" +
            "<details>\n" +
            "<summary>Show all currently listed titles (6)</summary>\n" +
            "\n" +
            "* 7 Days to Die VR (motion controls)\n" +
            "* Cyberpunk 2077 VR (motion controls)\n" +
            "* Assassin's Creed Mirage\n" +
            "* ARMA 3 [EARLY WIP]\n" +
            "* Call of Duty 4: Modern Warfare (2007) (motion controls)\n" +
            "* Alba VR\n" +
            "\n" +
            "</details>\n" +
            "\n" +
            "## Other\n" +
            "* Trailing Bullet Should Be Ignored\n" +
            "Trailing text.\n";

        // The layout upstream moved to in 2026-12: a summary that counts "supported games"
        // instead of "listed titles". The two parenthesised bullets that look alike are the
        // point of this sample - one is a title that merely starts with a parenthesis, the
        // other is a modlist. ASCII here on purpose: the real README's emoji headings are
        // pinned by the snapshot test in SnapshotParserTests.
        private const string CurrentLayoutReadme =
            "# PCVR Mods Installer Hub\n" +
            "\n" +
            "# Overview\n" +
            "Intro prose that is not a game list.\n" +
            "\n" +
            "## Supported games\n" +
            "\n" +
            "<details>\n" +
            "<summary>Show supported games (4)</summary>\n" +
            "\n" +
            "* 7 Days to Die VR (motion controls)\n" +
            "* (Super) Mario Kart 64 VR\n" +
            "* Among the Sleep [WIP]\n" +
            "* (Dolphin VR + Redux)\n" +
            "\n" +
            "</details>\n";

        [Test]
        public void SourceId_ReturnsMrNlceHub()
        {
            var parser = new MrNlceHubParser();
            Assert.That(parser.SourceId, Is.EqualTo("MrNlceHub"));
        }

        [Test]
        public void DisplayName_ReturnsCorrectName()
        {
            var parser = new MrNlceHubParser();
            Assert.That(parser.DisplayName, Is.EqualTo("PCVR Mods Installer Hub"));
        }

        [Test]
        public void IsEnabled_DefaultsToTrue()
        {
            var parser = new MrNlceHubParser();
            Assert.That(parser.IsEnabled, Is.True);
        }

        [Test]
        public void ChangeIdentifier_ReturnsNullWhenNotFetched()
        {
            var parser = new MrNlceHubParser();
            Assert.That(parser.ChangeIdentifier, Is.Null);
        }

        [Test]
        public void GetCanonicalName_ReturnsGameName()
        {
            var parser = new MrNlceHubParser();
            var entry = new VrModEntry { GameName = "Cyberpunk 2077" };
            Assert.That(parser.GetCanonicalName(entry), Is.EqualTo("Cyberpunk 2077"));
        }

        [Test]
        public void ParseSupportedGames_ExtractsAndCleansNames()
        {
            var parser = new MrNlceHubParser();
            var result = parser.ParseSupportedGames(SampleReadme);

            Assert.That(result, Has.Count.EqualTo(6));
            Assert.That(result[0].GameName, Is.EqualTo("7 Days to Die"));
            Assert.That(result[1].GameName, Is.EqualTo("Cyberpunk 2077"));
            Assert.That(result[2].GameName, Is.EqualTo("Assassin's Creed Mirage"));
            Assert.That(result[3].GameName, Is.EqualTo("ARMA 3"));
            Assert.That(result[4].GameName, Is.EqualTo("Call of Duty 4: Modern Warfare (2007)"));
            Assert.That(result[5].GameName, Is.EqualTo("Alba"));
        }

        [Test]
        public void ParseSupportedGames_SetsMrNlceHubCategory()
        {
            var parser = new MrNlceHubParser();
            var result = parser.ParseSupportedGames(SampleReadme);

            foreach (var entry in result)
                Assert.That(entry.Category, Is.EqualTo("PCVR Mods Hub"));
        }

        [Test]
        public void ParseSupportedGames_ExcludesBulletsOutsideTheDetailsBlock()
        {
            var parser = new MrNlceHubParser();
            var result = parser.ParseSupportedGames(SampleReadme);

            // The "## Other" bullet after </details> must not appear; the sample has seven
            // bullets total, so exactly six entries proves the trailing one was excluded.
            Assert.That(result, Has.Count.EqualTo(6));
            foreach (var entry in result)
                Assert.That(entry.GameName, Is.Not.EqualTo("Trailing Bullet Should Be Ignored"));
        }

        [Test]
        public void ParseSupportedGames_DropsWhollyParenthesizedBullets()
        {
            var parser = new MrNlceHubParser();
            var readme =
                "<details>\n" +
                "<summary>Show all currently listed titles (2)</summary>\n" +
                "* Dolphin\n" +
                "* (Dolphin VR + Redux)\n" +
                "</details>\n";

            var result = parser.ParseSupportedGames(readme);

            // A bullet that is one parenthesised group and nothing else is one of the tools and
            // modlists the hub ships, not a title.
            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].GameName, Is.EqualTo("Dolphin"));
        }

        [Test]
        public void ParseSupportedGames_CurrentLayout_AnchorsOnTheSupportedGamesSummary()
        {
            var parser = new MrNlceHubParser();
            var result = parser.ParseSupportedGames(CurrentLayoutReadme);

            // Four bullets, one of them a modlist. This is the layout that made the source read
            // "No data": the summary no longer says "listed titles", and the old anchor gave up.
            Assert.That(result, Has.Count.EqualTo(3));
            Assert.That(result.Select(e => e.GameName), Is.EquivalentTo(new[]
                { "7 Days to Die", "(Super) Mario Kart 64", "Among the Sleep" }));
        }

        [Test]
        public void ParseSupportedGames_KeepsATitleThatMerelyStartsWithAParenthesis()
        {
            var parser = new MrNlceHubParser();
            var result = parser.ParseSupportedGames(CurrentLayoutReadme);
            var names = result.Select(e => e.GameName).ToList();

            // "(Super) Mario Kart 64 VR" is a title; "(Dolphin VR + Redux)" is a modlist. The
            // difference is text after the closing parenthesis, and the old rule - starts with
            // "(" - silently dropped both of them.
            Assert.That(names, Does.Contain("(Super) Mario Kart 64"));
            Assert.That(names.Any(n => n.StartsWith("(") && n.EndsWith(")")), Is.False);
        }

        [Test]
        public void ParseSupportedGames_FallsBackToTheHeadingWhenNoSummaryExists()
        {
            var parser = new MrNlceHubParser();
            var readme =
                "# Hub\n\n" +
                "## Supported games\n\n" +
                "Prose between the heading and its list, which must not become a game name.\n\n" +
                "* Hades II\n* Alan Wake (motion controls)\n\n" +
                "## Setup\n* This bullet belongs to a different section\n";

            var result = parser.ParseSupportedGames(readme);

            // No <details> and no <summary> anywhere: the heading anchors, the list ends at the
            // next heading, and a non-bullet line is never a title.
            Assert.That(result.Select(e => e.GameName),
                Is.EquivalentTo(new[] { "Hades II", "Alan Wake" }));
        }

        [Test]
        public void ParseSupportedGames_LogsWhenTheDeclaredCountDisagreesWithTheBullets()
        {
            var parser = new MrNlceHubParser();
            parser.RunLog = new List<string>();

            // The summary promises four titles; the block holds two bullets.
            var readme =
                "<details>\n<summary>Show supported games (4)</summary>\n\n" +
                "* Hades II\n* Alan Wake\n\n</details>\n";
            parser.ParseSupportedGames(readme);

            // The README counts its own list, so a disagreement is upstream drift, and it has to
            // surface in the run log rather than as a silently shorter source.
            Assert.That(parser.RunLog, Does.Contain(
                "Supported-games list: the README declares 4 titles, 2 bullets were read"));
        }

        [Test]
        public void ParseSupportedGames_NoAnchorAtAll_ReturnsEmpty()
        {
            var parser = new MrNlceHubParser();
            // Bullets exist, but neither the summary nor a "Supported games" heading does, so
            // nothing is parsed instead of guessing which of the README's lists was meant.
            var readme = "# Hub\n\n## Games\n\n* Some Game\n* Another\n";
            Assert.That(parser.ParseSupportedGames(readme), Is.Empty);
        }

        [Test]
        public void ParseSupportedGames_DeduplicatesByName()
        {
            var parser = new MrNlceHubParser();
            // "Alba VR" and "Alba" clean to the same name and must not duplicate.
            var readme =
                "<details>\n" +
                "<summary>Show all currently listed titles (2)</summary>\n" +
                "* Alba VR\n" +
                "* Alba\n" +
                "</details>\n";

            var result = parser.ParseSupportedGames(readme);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].GameName, Is.EqualTo("Alba"));
        }

        [Test]
        public void ParseSupportedGames_EmptyOrBlank_ReturnsEmpty()
        {
            var parser = new MrNlceHubParser();
            Assert.That(parser.ParseSupportedGames(""), Is.Empty);
            Assert.That(parser.ParseSupportedGames(null), Is.Empty);
            Assert.That(parser.ParseSupportedGames("   "), Is.Empty);
        }
    }
}
