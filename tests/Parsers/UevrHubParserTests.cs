using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Playnite.VRMods.Tests.Parsers
{
    [TestFixture]
    public class UevrHubParserTests
    {
        // One profile per object, several profiles for "1348 Ex Voto", one profile whose game
        // name is blank. Shaped from the live repo.json on 2026-12-05, trimmed to the fields
        // the parser reads.
        private const string RepoJson = @"[
          {
            ""ID"": ""4b96fbe6-917b-9167-7cf6-8d7ea0e56df8"",
            ""exeName"": ""P1348-Win64-Shipping"",
            ""gameName"": ""1348 Ex Voto"",
            ""authorName"": ""madmatt1983"",
            ""createdDate"": ""2026-03-13T05:25:19Z"",
            ""sourceName"": ""discord.gg/flat2vr"",
            ""sourceUrl"": ""https://discord.com/channels/712223199077154857/1481990776239329464"",
            ""downloadUrl"": ""https://github.com/uevr-profiles/profiles/raw/main/1348%20Ex%20Voto/1348ExVoto.uevr_profile"",
            ""description"": ""a working profile""
          },
          {
            ""ID"": ""159b2146-219c-1800-4738-054913813202"",
            ""exeName"": ""P1348-Win64-Shipping"",
            ""gameName"": ""1348 Ex Voto"",
            ""authorName"": ""guitarrapc"",
            ""createdDate"": ""2026-05-02T19:03:00Z"",
            ""sourceName"": ""discord.gg/flat2vr""
          },
          {
            ""ID"": ""6a9a714c-5281-2290-0a4a-12f60a670317"",
            ""exeName"": ""SinglePlayer"",
            ""gameName"": ""   1348   ex   VOTO  "",
            ""authorName"": ""madmatt1983"",
            ""createdDate"": ""not a date""
          },
          {
            ""ID"": ""f531e12f-c75d-11ed-bffa-1f47ee7d85ef"",
            ""exeName"": ""SystemRAW9_dx12"",
            ""gameName"": """",
            ""authorName"": ""sharfness""
          }
        ]";

        [Test]
        public void SourceIds_AreUevrHub()
        {
            var parser = new UevrHubParser();
            Assert.That(parser.SourceId, Is.EqualTo("UevrHub"));
            Assert.That(parser.DisplayName, Is.EqualTo("UEVR Hub"));
        }

        [Test]
        public void IsEnabled_DefaultsToTrue()
        {
            Assert.That(new VrModTagSettings().EnableUevrHub, Is.True, "UEVR Hub is the plugin's UEVR fallback and must be on by default");
        }

        [Test]
        public void ChangeIdentifier_IsNullBeforeFetch()
        {
            Assert.That(new UevrHubParser().ChangeIdentifier, Is.Null);
        }

        [Test]
        public void ParseRepo_FoldsProfilesToOneEntryPerGame()
        {
            var entries = UevrHubParser.ParseRepo(RepoJson, out var profiles, out var noName);

            Assert.Multiple(() =>
            {
                // 3 of the 4 records name a game; "1348 Ex Voto" in three spellings is one game.
                Assert.That(profiles, Is.EqualTo(4));
                Assert.That(noName, Is.EqualTo(1));
                Assert.That(entries, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void ParseRepo_GroupsNamesCaseAndWhitespaceInsensitively()
        {
            // The third record is "   1348   ex   VOTO  ": the same game, differently spelled.
            var entries = UevrHubParser.ParseRepo(RepoJson, out _, out _);
            var entry = entries.Single();

            Assert.That(entry.GameName, Is.EqualTo("1348 Ex Voto"), "the first raw spelling seen is what the user reads");
        }

        [Test]
        public void ParseRepo_ReportsProfileCountAuthorsAndNewestDate()
        {
            var entry = UevrHubParser.ParseRepo(RepoJson, out _, out _).Single();

            Assert.That(entry.AdditionalInfo, Is.EqualTo("3 UEVR profiles by 2 authors, newest 2026-05-02"),
                "count of files, distinct humans, and the date that actually decides staleness");
        }

        [Test]
        public void ParseRepo_OmitsTheDateWhenNoProfileCarriesOne()
        {
            var json = @"[{ ""gameName"": ""Silent Hill 3"", ""authorName"": ""sharfness"", ""createdDate"": ""nonsense"" }]";
            var entry = UevrHubParser.ParseRepo(json, out _, out _).Single();

            Assert.That(entry.AdditionalInfo, Is.EqualTo("1 UEVR profile by 1 author"),
                "an unparsable date is left out of the sentence rather than printed as a blank");
        }

        [Test]
        public void ParseRepo_ProducesTheUevrTagOnly()
        {
            foreach (var entry in UevrHubParser.ParseRepo(RepoJson, out _, out _))
                Assert.That(VrModCategories.TagNamesFor(entry), Is.EquivalentTo(new[] { "VRMod UEVR" }));
        }

        [Test]
        public void ParseRepo_PublishesNoSteamAppId()
        {
            // Worth pinning: this source can only ever be name-matched, which is why it is the
            // fallback for MyUEVR and not a replacement for it.
            var entries = UevrHubParser.ParseRepo(RepoJson, out _, out _);

            Assert.That(entries, Is.All.Property("SteamAppId").Null);
        }

        [Test]
        public void ParseRepo_DoesNotUseADiscordLinkAsASourceLink()
        {
            var entry = UevrHubParser.ParseRepo(RepoJson, out _, out _).Single();

            Assert.That(entry.SourceUrl, Is.Null);
        }

        [Test]
        public void ParseRepo_BlankInput_Throws()
        {
            Assert.That(
                () => UevrHubParser.ParseRepo("   ", out _, out _),
                Throws.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void ParseRepo_NonArrayRoot_Throws()
        {
            Assert.That(
                () => UevrHubParser.ParseRepo(@"{ ""profiles"": [] }", out _, out _),
                Throws.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void ParseRepo_EmptyArray_ThrowsInsteadOfLookingHealthy()
        {
            // repo.json is the whole index; a [] answer means the repository is broken, and a
            // source that returns zero entries is reported as working.
            Assert.That(
                () => UevrHubParser.ParseRepo("[]", out _, out _),
                Throws.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void ParseRepo_NoUsableGameNameAmongProfiles_Throws()
        {
            int profiles = 0;
            int noName = 0;
            Assert.That(
                () => UevrHubParser.ParseRepo(@"[{ ""exeName"": ""game.exe"", ""authorName"": ""someone"" }]", out profiles, out noName),
                Throws.TypeOf<InvalidOperationException>());

            Assert.Multiple(() =>
            {
                Assert.That(profiles, Is.EqualTo(1));
                Assert.That(noName, Is.EqualTo(1));
            });
        }

        [Test]
        public void GetCanonicalName_StripsTrailingVrSuffixes()
        {
            var parser = new UevrHubParser();
            Assert.That(
                parser.GetCanonicalName(new VrModEntry { GameName = "Half-Life 2 VR" }),
                Is.EqualTo("Half-Life 2"));
        }

        [Test]
        public void ParseRepo_KeepsProfilesInOrderOfFirstAppearance()
        {
            // The settings grid and the review list show games in the order a source returns
            // them; reordering them per run makes the list jump around between scans.
            var json = @"[
              { ""gameName"": ""Zork VR"", ""authorName"": ""a"" },
              { ""gameName"": ""A Fisherman's Tale"", ""authorName"": ""b"" },
              { ""gameName"": ""Zork VR"", ""authorName"": ""c"" }
            ]";
            var entries = UevrHubParser.ParseRepo(json, out _, out _);

            Assert.That(entries.Select(e => e.GameName), Is.EqualTo(new[] { "Zork VR", "A Fisherman's Tale" }));
        }
    }
}
