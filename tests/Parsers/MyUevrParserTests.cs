using System;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Parsers
{
    [TestFixture]
    public class MyUevrParserTests
    {
        // A realistic slice of GET https://myuevr-api.utopland.net/api/games: one game with two
        // profiles, an App ID, a verdict, 6DOF and a first-person perspective; one game with a
        // profile but no resolved App ID; one Unreal game with no profile at all (which must not
        // be emitted, because "is an Unreal game" is not the claim this plugin tags on); a
        // duplicate App ID (the payload has ~30 of them); and a record with no game name.
        private const string SampleJson = """
            [
              {
                "appID": 1059220,
                "gameName": "'83",
                "tags": ["Works Well", "6DOF Motion Controls", "Profile"],
                "perspectives": ["First-Person (FPS)"],
                "profiles": [
                  { "author": "pande4360", "creationDate": "2026-06-04T23:58:11Z", "likes": 0 },
                  { "author": "madmatt", "creationDate": "2026-06-14T15:03:04Z", "likes": 3 }
                ]
              },
              {
                "appID": 0,
                "gameName": "Indie Without An App Id",
                "tags": ["Works Okay"],
                "perspectives": ["Third-Person"],
                "profiles": [ { "author": "someone", "creationDate": "2025-11-01T10:00:00Z" } ]
              },
              {
                "appID": 999999,
                "gameName": "Unreal Game Nobody Profiled",
                "tags": ["No Profile"],
                "perspectives": ["First-Person (FPS)"],
                "profiles": []
              },
              {
                "appID": 1059220,
                "gameName": "Duplicate App Id Record",
                "tags": ["Works Well"],
                "profiles": [ { "author": "other", "creationDate": "2026-01-01T00:00:00Z" } ]
              },
              {
                "appID": 222222,
                "tags": ["Works Well"],
                "profiles": [ { "author": "nameless" } ]
              }
            ]
            """;

        private static System.Collections.Generic.List<VrModEntry> Parse(string json, out int total, out int profiled, out int noName)
            => MyUevrParser.ParseGames(json, out total, out profiled, out noName);

        [Test]
        public void SourceId_ReturnsMyUevr()
        {
            Assert.That(new MyUevrParser().SourceId, Is.EqualTo("MyUevr"));
        }

        [Test]
        public void DisplayName_ReturnsMyUEVR()
        {
            Assert.That(new MyUevrParser().DisplayName, Is.EqualTo("MyUEVR"));
        }

        [Test]
        public void IsEnabled_DefaultsToTrue()
        {
            Assert.That(new MyUevrParser().IsEnabled, Is.True);
        }

        [Test]
        public void ChangeIdentifier_IsNullBeforeTheFirstFetch()
        {
            Assert.That(new MyUevrParser().ChangeIdentifier, Is.Null);
        }

        [Test]
        public void Counts_AreReportedSeparatelyFromWhatIsEmitted()
        {
            var entries = Parse(SampleJson, out var total, out var profiled, out var noName);

            Assert.Multiple(() =>
            {
                Assert.That(total, Is.EqualTo(5), "five records arrived");
                Assert.That(profiled, Is.EqualTo(3), "three of them carry a profile");
                Assert.That(noName, Is.EqualTo(1), "one has no game name");
                Assert.That(entries, Has.Count.EqualTo(2), "one of the profiled ones is a duplicate App ID");
            });
        }

        [Test]
        public void Entry_WithProfile_CarriesTheUevrCategoryAndItsAppId()
        {
            var entries = Parse(SampleJson, out _, out _, out _);
            var entry = entries.Single(e => e.GameName == "'83");

            Assert.Multiple(() =>
            {
                Assert.That(entry.Categories, Is.EquivalentTo(new[] { VrModCategories.UeVr }));
                Assert.That(entry.SteamAppId, Is.EqualTo("1059220"));
                Assert.That(entry.SteamAppIdForMatch, Is.EqualTo("1059220"));
            });
        }

        [Test]
        public void Entry_UnrealGameWithoutAProfile_IsNotEmitted()
        {
            var entries = Parse(SampleJson, out _, out _, out _);

            // "No Profile" means MyUEVR only knows the game is Unreal. Tagging it would tell the
            // user a VR mod exists when the source says nothing of the kind.
            Assert.That(entries, Has.None.Property("GameName").EqualTo("Unreal Game Nobody Profiled"));
        }

        [Test]
        public void Entry_WithoutAnAppId_IsStillEmittedAndMatchesByName()
        {
            var entries = Parse(SampleJson, out _, out _, out _);
            var entry = entries.Single(e => e.GameName == "Indie Without An App Id");

            Assert.Multiple(() =>
            {
                Assert.That(entry.SteamAppId, Is.Null);
                Assert.That(entry.SteamAppIdForMatch, Is.Null);
                Assert.That(entry.IsThirdPerson, Is.True);
            });
        }

        [Test]
        public void Entry_UnparsableRecordWithoutName_IsSkippedAndCounted()
        {
            Parse(SampleJson, out _, out _, out var noName);

            Assert.That(noName, Is.EqualTo(1));
        }

        [Test]
        public void DuplicateAppId_IsEmittedOnce()
        {
            var entries = Parse(SampleJson, out _, out _, out _);

            Assert.Multiple(() =>
            {
                Assert.That(entries, Has.None.Property("GameName").EqualTo("Duplicate App Id Record"));
                Assert.That(entries.Count(e => e.SteamAppId == "1059220"), Is.EqualTo(1));
            });
        }

        [Test]
        public void DuplicateName_WithoutAppId_IsEmittedOnce()
        {
            var json = """
                [
                  { "gameName": "Same Game", "profiles": [ { "author": "a" } ] },
                  { "gameName": "same game ", "profiles": [ { "author": "b" } ] }
                ]
                """;

            var entries = Parse(json, out _, out _, out _);

            Assert.That(entries, Has.Count.EqualTo(1));
        }

        [Test]
        public void Facets_AreTakenFromTheSourcesOwnVocabulary()
        {
            var entries = Parse(SampleJson, out _, out _, out _);
            var entry = entries.Single(e => e.GameName == "'83");

            Assert.Multiple(() =>
            {
                Assert.That(entry.Is6DOF, Is.True);
                Assert.That(entry.IsFirstPerson, Is.True);
                Assert.That(entry.IsThirdPerson, Is.Null, "the source never claimed third person here");
            });
        }

        [Test]
        public void Facets_AreNeverSetToFalse()
        {
            var json = """
                [
                  { "gameName": "Gamepad Game", "tags": ["Works Well"], "perspectives": [],
                    "profiles": [ { "author": "a" } ] }
                ]
                """;

            var entry = Parse(json, out _, out _, out _).Single();

            Assert.Multiple(() =>
            {
                Assert.That(entry.Is6DOF, Is.Null, "absence of a claim is not a claim of the opposite");
                Assert.That(entry.IsFirstPerson, Is.Null);
                Assert.That(entry.IsThirdPerson, Is.Null);
            });
        }

        [Test]
        public void AdditionalInfo_CarriesVerdictProfileCountAndNewestDate()
        {
            var entries = Parse(SampleJson, out _, out _, out _);
            var info = entries.Single(e => e.GameName == "'83").AdditionalInfo;

            Assert.Multiple(() =>
            {
                Assert.That(info, Does.Contain("Works Well"));
                Assert.That(info, Does.Contain("2 UEVR profiles"));
                Assert.That(info, Does.Contain("newest 2026-06-14"), "the newest of the two profile dates");
            });
        }

        [Test]
        public void AdditionalInfo_PrefersTheStrongestVerdict()
        {
            var json = """
                [
                  { "gameName": "Two Verdicts", "tags": ["Works Well", "Works Perfectly"],
                    "profiles": [ { "author": "a" } ] }
                ]
                """;

            var info = Parse(json, out _, out _, out _).Single().AdditionalInfo;

            Assert.That(info, Does.StartWith("Works Perfectly"));
        }

        [Test]
        public void AdditionalInfo_WarnsWhenTheGameHasAntiCheat()
        {
            var json = """
                [
                  { "gameName": "Online Game", "tags": ["Works Well", "Anti-Cheat"],
                    "profiles": [ { "author": "a" } ] }
                ]
                """;

            var info = Parse(json, out _, out _, out _).Single().AdditionalInfo;

            Assert.That(info, Does.Contain("anti-cheat"), "injecting a profile into an anti-cheat game can get a user banned");
        }

        [Test]
        public void AdditionalInfo_SurvivesAnUnparsableProfileDate()
        {
            var json = """
                [
                  { "gameName": "Odd Date", "profiles": [ { "author": "a", "creationDate": "sometime in 2026" } ] }
                ]
                """;

            var entry = Parse(json, out _, out _, out _).Single();

            Assert.Multiple(() =>
            {
                Assert.That(entry, Is.Not.Null, "a weird date costs the date, not the entry");
                Assert.That(entry.AdditionalInfo, Does.Contain("1 UEVR profile"));
                Assert.That(entry.AdditionalInfo, Does.Not.Contain("newest"));
            });
        }

        [Test]
        public void AppId_AsAJsonString_IsStillTreatedAsAnAppId()
        {
            var json = """
                [
                  { "appID": "1817070", "gameName": "String Id Game", "profiles": [ { "author": "a" } ] }
                ]
                """;

            Assert.That(Parse(json, out _, out _, out _).Single().SteamAppIdForMatch, Is.EqualTo("1817070"));
        }

        [Test]
        public void AppId_ZeroOrNegativeOrGarbage_IsNotTreatedAsAnAppId()
        {
            var json = """
                [
                  { "appID": 0, "gameName": "Zero", "profiles": [ { "author": "a" } ] },
                  { "appID": -7, "gameName": "Negative", "profiles": [ { "author": "a" } ] },
                  { "appID": "n/a", "gameName": "Garbage", "profiles": [ { "author": "a" } ] }
                ]
                """;

            var entries = Parse(json, out _, out _, out _);
            Assert.That(entries, Has.Count.EqualTo(3));
            foreach (var raw in entries)
            {
                Assert.That(raw.SteamAppIdForMatch, Is.Null);
            }
        }

        [Test]
        public void ProfileDates_AreComparedOnOneTimelineWhateverTheOffsetStyle()
        {
            // Regression: DateTime.TryParse rejects RoundtripKind combined with
            // AssumeUniversal/AdjustToUniversal (ArgumentException at runtime), and every record
            // this source publishes carries a Z-suffixed date - so the bad flag mix failed the
            // whole source on live data while compiling cleanly. A date without the Z is
            // unspecified, and this source publishes UTC, so it has to land on the same timeline.
            var json = """
                [
                  { "gameName": "Mixed Dates",
                    "profiles": [
                      { "author": "a", "creationDate": "2026-06-14T15:03:04Z" },
                      { "author": "b", "creationDate": "2026-06-20 10:00:00" }
                    ] }
                ]
                """;

            var info = Parse(json, out _, out _, out _).Single().AdditionalInfo;

            Assert.That(info, Does.Contain("newest 2026-06-20"));
        }

        [Test]
        public void EmptyArray_IsReportedAsABrokenSource()
        {
            Assert.Throws<InvalidOperationException>(() => Parse("[]", out _, out _, out _));
        }

        [Test]
        public void BlankPayload_IsReportedAsABrokenSource()
        {
            Assert.Throws<InvalidOperationException>(() => Parse("   ", out _, out _, out _));
            Assert.Throws<InvalidOperationException>(() => MyUevrParser.ParseGames(null!, out _, out _, out _));
        }

        [Test]
        public void ObjectInsteadOfAnArray_IsReportedAsABrokenSource()
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => Parse("""{ "games": [] }""", out _, out _, out _));

            Assert.That(ex!.Message, Does.Contain("array"));
        }

        [Test]
        public void RecordsWithNoProfilesAnywhere_IsReportedAsAShapeChange()
        {
            // Not "the source found nothing": every record lost its profiles field at once,
            // which is the shape moving underneath us.
            var json = """
                [
                  { "appID": 1, "gameName": "A", "tags": ["Works Well"] },
                  { "appID": 2, "gameName": "B", "profiles": [] }
                ]
                """;

            var profiled = 0;
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(json, out _, out profiled, out _));

            Assert.Multiple(() =>
            {
                Assert.That(profiled, Is.EqualTo(0));
                Assert.That(ex!.Message, Does.Contain("shape"));
            });
        }

        [Test]
        public void GetCanonicalName_StripsTheTrailingVrSuffix()
        {
            var parser = new MyUevrParser();
            var entry = new VrModEntry { GameName = "Half-Life 2 VR" };

            Assert.That(parser.GetCanonicalName(entry), Is.EqualTo("Half-Life 2"));
        }

        [Test]
        public void Category_MintsTheExistingUevrTagAndNotANewOne()
        {
            // One fact, one tag: MyUEVR's claim is the same claim the UEVR tag already carries.
            var entries = Parse(SampleJson, out _, out _, out _);

            Assert.That(VrModCategories.TagNamesFor(entries[0]), Does.Contain("VRMod UEVR"));
        }
    }
}
