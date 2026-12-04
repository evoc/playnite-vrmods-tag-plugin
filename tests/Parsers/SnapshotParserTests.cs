using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Parsers
{
    /// <summary>
    /// Integration tests that parse actual snapshot files from the source websites.
    /// These verify that the parsers work against real-world HTML content.
    ///
    /// Snapshot files are stored in tests/Parsers/snapshots/ and should be refreshed
    /// when the source website structure changes.
    /// </summary>
    [TestFixture]
    public class SnapshotParserTests
    {
        private string GetSnapshotPath(string fileName)
        {
            var assemblyDir = Path.GetDirectoryName(typeof(SnapshotParserTests).Assembly.Location);
            return Path.GetFullPath(Path.Combine(assemblyDir!, "..", "..", "..", "Parsers", "snapshots", fileName));
        }

        [Test]
        public void RototRobot_ParseRenderedHtml_ProducesValidEntries()
        {
            var snapshotPath = GetSnapshotPath("rototrobot-rendered-v2.html");
            Assert.That(File.Exists(snapshotPath), Is.True, "Snapshot file not found");

            var html = File.ReadAllText(snapshotPath);
            var parser = new RototRobotVrModParser();
            var entries = parser.ParseRenderedHtml(html);

            Assert.That(entries, Is.Not.Empty, "Should parse at least one entry from snapshot");
            Assert.That(entries, Has.Count.GreaterThanOrEqualTo(100), $"Expected 100+ entries, got {entries.Count}");

            // Verify all entries have valid data
            var validCategories = new[] { "Full Motion Controls", "UEVR", "Motion Gesture", "Head Tracked", "Dedicated", "Dedicated" };
            foreach (var entry in entries)
            {
                Assert.That(entry.GameName, Is.Not.Empty, "Every entry should have a game name");
                Assert.That(entry.Category, Is.Not.Empty, "Every entry should have a category");
                Assert.That(validCategories, Does.Contain(entry.Category), $"Unexpected category: {entry.Category}");
            }

            // Verify category distribution makes sense
            var motionEntries = entries.Count(e => e.Category == "Full Motion Controls");
            Assert.That(motionEntries, Is.GreaterThan(50), $"Expected 50+ Full Motion Controls entries, got {motionEntries}");
        }

        [Test]
        public void RototRobot_ParseRenderedHtml_OneEntryPerGameAfterDuplicateMerge()
        {
            // The live site lists some games in several categories; the parser must merge the
            // duplicates so the result is exactly one entry per game (grouped by name).
            var snapshotPath = GetSnapshotPath("rototrobot-rendered-v2.html");
            Assert.That(File.Exists(snapshotPath), Is.True, "Snapshot file not found");

            var html = File.ReadAllText(snapshotPath);
            var parser = new RototRobotVrModParser();
            var entries = parser.ParseRenderedHtml(html);

            var keys = entries.Select(e => BaseVrModParser.DuplicateGroupKey(e.GameName)).ToList();
            Assert.That(keys.Distinct().Count(), Is.EqualTo(keys.Count()),
                "Parser output must be one entry per game (duplicate listings merged)");
        }

        [Test]
        public void RototRobot_ParseRenderedHtml_ExtractsSteamAppIds_WhenAvailable()
        {
            var snapshotPath = GetSnapshotPath("rototrobot-rendered-v2.html");
            Assert.That(File.Exists(snapshotPath), Is.True, "Snapshot file not found");

            var html = File.ReadAllText(snapshotPath);
            var parser = new RototRobotVrModParser();
            var entries = parser.ParseRenderedHtml(html);

            var withSteamId = entries.Where(e => e.SteamAppId != null).ToList();
            Assert.That(withSteamId, Is.Not.Empty, "Should extract at least some Steam App IDs");

            // Verify Steam App IDs are numeric
            foreach (var entry in withSteamId)
            {
                Assert.That(entry.SteamAppId, Does.Match(@"^\d+$"), $"Steam App ID should be numeric: {entry.SteamAppId}");
            }
        }

        [Test]
        public void Flat2VR_ParseHtml_ProducesValidEntries()
        {
            var snapshotPath = GetSnapshotPath("flat2vr.html");
            Assert.That(File.Exists(snapshotPath), Is.True, "Snapshot file not found");

            var html = File.ReadAllText(snapshotPath);
            var parser = new Flat2VrParser();
            var entries = parser.ParseHtml(html);

            Assert.That(entries, Is.Not.Empty, "Should parse at least one entry from snapshot");

            // All entries should be categorized as Flat2VR Port
            foreach (var entry in entries)
            {
                Assert.That(entry.Category, Is.EqualTo("Flat2VR Port"), $"Entry {entry.GameName} should be Flat2VR Port, got {entry.Category}");
                Assert.That(entry.GameName, Does.EndWith(" VR"), $"Flat2VR entries should end with ' VR': {entry.GameName}");
            }
        }

        [Test]
        public void UeVr_ParseFirestore_ReturnsEntries()
        {
            // Test the UeVR parser against live Firestore API
            // This requires network access
            var parser = new UeVrProfilesParser();
            var entries = parser.FetchEntriesAsync().Result;

            Assert.That(entries, Is.Not.Empty, "Should parse at least one entry from Firestore");
            Assert.That(entries.Count, Is.GreaterThanOrEqualTo(50), "Expected 50+ entries");

            // All entries should be UEVR category
            foreach (var entry in entries)
            {
                Assert.That(entry.Category, Is.EqualTo("UEVR"));
                Assert.That(entry.GameName, Is.Not.Empty);
            }

            // Many should have Steam App IDs
            var withSteamId = entries.Where(e => e.SteamAppId != null).ToList();
            Assert.That(withSteamId, Is.Not.Empty, "Should have at least some Steam App IDs");
        }

        [Test]
        public void MrNlceHub_ParseReadmeSnapshot_ProducesValidEntries()
        {
            var snapshotPath = GetSnapshotPath("mrnlcehub-readme.md");
            Assert.That(File.Exists(snapshotPath), Is.True, "Snapshot file not found");

            var readme = File.ReadAllText(snapshotPath);
            var parser = new MrNlceHubParser();
            parser.RunLog = new List<string>();
            var entries = parser.ParseSupportedGames(readme);

            // Captured 2026-12-04 from the repo's main README (sha256 9fdcd49b4535c54f...). The
            // collapsible block declares 375 titles: 375 bullets, 4 of them wholly parenthesised
            // modlists, and one pair that cleans to the same name. Before this snapshot existed,
            // upstream renaming the summary produced zero entries, the settings dialog read
            // "No data", and no gate noticed - so the count is asserted, not just "not empty".
            Assert.That(entries, Has.Count.EqualTo(370),
                "375 bullets - 4 modlists - 1 duplicate; refresh the snapshot when upstream moves");
            Assert.That(parser.RunLog,
                Does.Contain("Parsed 370 supported titles (4 bullets skipped)"));

            // The summary declares 375 and 375 bullets were read, so the drift line stays out of
            // the log. It appears the day the list is silently truncated or extended.
            Assert.That(parser.RunLog.Any(l => l.StartsWith("Supported-games list:")), Is.False);

            foreach (var entry in entries)
            {
                Assert.That(entry.GameName, Is.Not.Empty);
                Assert.That(entry.Category, Is.EqualTo("PCVR Mods Hub"));
            }

            var names = entries.Select(e => e.GameName).ToList();
            Assert.That(names.Any(n => n.StartsWith("(") && n.EndsWith(")")), Is.False,
                "a tool or modlist must not reach the entry list");
            Assert.That(names.Any(n => n.EndsWith(" VR")), Is.False,
                "the trailing VR suffix is stripped so names match the user's library");
            Assert.That(names.Any(n => n.Contains("motion controls")), Is.False,
                "annotations must be stripped, not carried into a game name");
            Assert.That(names, Does.Contain("(Super) Mario Kart 64"));
            Assert.That(names, Does.Contain("7 Days to Die"));
        }
    }
}
