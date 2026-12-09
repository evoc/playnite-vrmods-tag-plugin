using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    // Task 230: the three gates of MrNlce script-to-README pairing. Gate 1 (exact normalized
    // match) attaches as before; gate 2 attaches a forced loose pair only when the script's App
    // ID is corroborated by an in-scan name for that id; gate 3 refuses everything contested or
    // uncorroborated, naming it in the run log instead. The oracle is injected here as a lambda,
    // exactly as the plugin injects the service's in-scan union.
    [TestFixture]
    public class MrNlcePairingTests
    {
        private static VrModEntry Entry(string name) =>
            new VrModEntry { GameName = name, Category = VrModCategories.MrNlceHub };

        private static MrNlceHubScriptFacts.Fact Fact(string? title, string folder, string? appId) =>
            new MrNlceHubScriptFacts.Fact { Folder = folder, Title = title, AppId = appId };

        [Test]
        public void ExactMatch_StillAttachesWithoutPairing()
        {
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry> { Entry("7 Days to Die") };
            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                Fact("7 Days to Die VR", "7DaysVR", "41230"),
            };
            // No CorroborationLookup at all: gate 1 must not depend on it.
            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Matched, Is.EqualTo(1));
            Assert.That(result.Paired, Is.EqualTo(0));
            Assert.That(result.Audited, Is.EqualTo(0));
            Assert.That(entries[0].SteamAppId, Is.EqualTo("41230"));
        }

        [Test]
        public void ForcedCorroboratedPair_AttachesTheScriptAppId()
        {
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry>
            {
                Entry("Deus Ex: Human Revolution - Director's Cut"),
            };
            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                Fact("Deus Ex: Human Revolution Director's Cut (Steam)",
                    "DeusExHumanRevolutionDirectorSCut", "238010"),
            };
            parser.CorroborationLookup = id =>
                id == "238010" ? new[] { "DEUS EX: HUMAN REVOLUTION" } : new string[0];

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Matched, Is.EqualTo(0));
            Assert.That(result.Paired, Is.EqualTo(1));
            Assert.That(result.Audited, Is.EqualTo(0));
            Assert.That(entries[0].SteamAppId, Is.EqualTo("238010"));
        }

        [Test]
        public void ForcedUncorroboratedPair_IsAuditedNeverAttached()
        {
            // The mouse case: the script's App ID names a different game (Astrodogs, per Steam),
            // so no in-scan name for that id pairs with the README title.
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry> { Entry("MOUSE: P.I. For Hire") };
            var facts = new List<MrNlceHubScriptFacts.Fact> { Fact("Mouse", "Mouse", "1301230") };
            parser.CorroborationLookup = id =>
                id == "1301230" ? new[] { "Astrodogs" } : new string[0];

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Paired, Is.EqualTo(0));
            Assert.That(result.Audited, Is.EqualTo(1));
            Assert.That(entries[0].SteamAppId, Is.Null);
        }

        [Test]
        public void ForcedPairWithoutOracle_IsAuditedNeverAttached()
        {
            // An unwired plugin (no oracle) must never attach: uncorroborated by definition.
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry> { Entry("Alba") };
            var facts = new List<MrNlceHubScriptFacts.Fact>
            {
                Fact("Alba - A Wildlife Adventure", "AlbaVR", "123456"),
            };

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Paired, Is.EqualTo(0));
            Assert.That(result.Audited, Is.EqualTo(1));
            Assert.That(entries[0].SteamAppId, Is.Null);
        }

        [Test]
        public void ContestedPair_IsAuditedEvenWhenCorroborated()
        {
            // "Blood" has two README candidates (Blood West, Blood 2): the unique-pairs rule has
            // nothing to exclude, so the pair is contested and never attached - however the
            // tie-break falls.
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry> { Entry("Blood West"), Entry("Blood 2") };
            var facts = new List<MrNlceHubScriptFacts.Fact> { Fact("Blood", "Blood", "690") };
            parser.CorroborationLookup = id => new[] { "Blood" };

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Paired, Is.EqualTo(0));
            Assert.That(result.Audited, Is.EqualTo(1));
            Assert.That(entries.All(e => e.SteamAppId is null), Is.True);
        }

        [Test]
        public void SlugOnlyScript_PairsThroughSlugTokens()
        {
            // A title-less script falls back to its folder's slug tokens: Agent64VR becomes
            // agent + 64, which prefix-matches the README title's first tokens.
            var parser = new MrNlceHubParser();
            var entries = new List<VrModEntry> { Entry("Agent 64: Spies Never Die") };
            var facts = new List<MrNlceHubScriptFacts.Fact> { Fact(null, "Agent64VR", "214490") };
            parser.CorroborationLookup = id =>
                id == "214490" ? new[] { "Agent 64: Spies Never Die" } : new string[0];

            var result = parser.MergeScriptFacts(entries, facts);

            Assert.That(result.Paired, Is.EqualTo(1));
            Assert.That(entries[0].SteamAppId, Is.EqualTo("214490"));
        }
    }
}