using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;

namespace Playnite.VRMods.Tests.Parsers
{
    [TestFixture]
    public class PcvrGamerHubParserTests
    {
        // Shaped from the live WordPress feed on 2026-12-05, trimmed to the fields the parser
        // reads. Note what the live data actually does, because the tests exist to pin it:
        //   - "date" carries no offset (so it is site-local and must not be read as UTC), while
        //     "modified_gmt" is UTC;
        //   - a title arrives as "Hogwart&#8217;s Legacy", with a numeric entity;
        //   - the Steam App ID is only ever inside the article body.
        private const string PostsJson = @"[
          {
            ""id"": 5231,
            ""date"": ""2026-12-04T13:13:26"",
            ""date_gmt"": ""2026-12-04T18:13:26"",
            ""modified_gmt"": ""2026-12-04T18:13:27"",
            ""slug"": ""gears-of-war-reloaded"",
            ""link"": ""https://pcvrgamer.net/gears-of-war-reloaded/"",
            ""title"": { ""rendered"": ""Gears Of War Reloaded"" },
            ""excerpt"": { ""rendered"": ""<p>[&#8230;]</p>"" },
            ""content"": { ""rendered"": ""<p>A full conversion. <a href=\""https://store.steampowered.com/app/2523720/\"">Steam</a> page.</p>"" },
            ""categories"": [ 26, 33 ]
          },
          {
            ""id"": 4102,
            ""date"": ""2026-11-02T09:00:00"",
            ""date_gmt"": ""2026-11-02T14:00:00"",
            ""modified_gmt"": ""2026-11-05T10:30:00"",
            ""slug"": ""hogwarts-legacy"",
            ""link"": ""https://pcvrgamer.net/hogwarts-legacy/"",
            ""title"": { ""rendered"": ""Hogwart&#8217;s Legacy"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p>Two projects covered here, see <a href=\""https://store.steampowered.com/app/1234/\"">one</a> and <a href=\""https://store.steampowered.com/app/9876/\"">the other</a>.</p>"" },
            ""categories"": [ 26, 31, 32 ]
          },
          {
            ""id"": 3980,
            ""date"": ""2026-10-01T08:00:00"",
            ""date_gmt"": ""2026-10-01T13:00:00"",
            ""modified_gmt"": ""2026-10-01T13:00:00"",
            ""slug"": ""cloudpunk-2"",
            ""link"": ""https://pcvrgamer.net/cloudpunk-2/"",
            ""title"": { ""rendered"": ""  Cloudpunk&nbsp;&nbsp;2 "" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p><a href=\""https://store.steampowered.com/app/746850/\"">Steam</a> twice: <a href=\""https://store.steampowered.com/app/746850/\"">again</a></p>"" },
            ""categories"": [ 26, 99 ]
          },
          {
            ""id"": 3011,
            ""date"": ""2026-09-01T08:00:00"",
            ""date_gmt"": ""2026-09-01T13:00:00"",
            ""modified_gmt"": ""2026-09-01T13:00:00"",
            ""slug"": ""gears-of-war-reloaded-old"",
            ""link"": ""https://pcvrgamer.net/gears-of-war-reloaded-old/"",
            ""title"": { ""rendered"": ""gears  of  war reloaded"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p>No link here at all.</p>"" },
            ""categories"": [ 26 ]
          },
          {
            ""id"": 2001,
            ""date"": ""2026-08-01T08:00:00"",
            ""date_gmt"": ""2026-08-01T13:00:00"",
            ""modified_gmt"": ""2026-08-01T13:00:00"",
            ""slug"": ""untitled-scratch"",
            ""link"": ""https://pcvrgamer.net/untitled-scratch/"",
            ""title"": { ""rendered"": ""   "" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p>A draft with no name.</p>"" },
            ""categories"": [ 26 ]
          }
        ]";

        // What the taxonomy call answers for the ids used in PostsJson. WordPress serves a
        // post's categories as numbers, so the parser can only label them through this map.
        private static readonly Dictionary<int, string> Taxonomy = new Dictionary<int, string>
        {
            [26] = "pcvr-mods",
            [31] = "mrsurviv0r-compatible",
            [32] = "hall-of-fame",
            [33] = "official-left-handed-support",
            [99] = "a-label-the-plugin-does-not-know",
        };

        private static List<JsonElement> Posts(string json = PostsJson)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
        }

        private static List<VrModEntry> Parse(out int titles, out int noTitle, out int appIds, out int ambiguous, string json = PostsJson)
            => PcvrGamerHubParser.ParsePosts(Posts(json), Taxonomy, out titles, out noTitle, out appIds, out ambiguous);

        [Test]
        public void SourceIds_ArePcvrGamerHub()
        {
            var parser = new PcvrGamerHubParser();
            Assert.That(parser.SourceId, Is.EqualTo("PcvrGamerHub"));
            Assert.That(parser.DisplayName, Is.EqualTo("PCVR Gamer"));
        }

        [Test]
        public void IsEnabled_DefaultsToTrue()
        {
            Assert.That(new VrModTagSettings().EnablePcvrGamer, Is.True, "the hub is a normal source and must be on by default");
        }

        [Test]
        public void ChangeIdentifier_IsNullBeforeFetch()
        {
            Assert.That(new PcvrGamerHubParser().ChangeIdentifier, Is.Null);
        }

        [Test]
        public void ParsePosts_CountsWhatItSaw()
        {
            var entries = Parse(out var titles, out var noTitle, out var appIds, out var ambiguous);

            Assert.Multiple(() =>
            {
                // 5 posts: one is a name-duplicate of the first, one has no title.
                Assert.That(titles, Is.EqualTo(4));
                Assert.That(noTitle, Is.EqualTo(1));
                Assert.That(entries, Has.Count.EqualTo(3));
                Assert.That(appIds, Is.EqualTo(2), "the post linking two different apps contributes none");
                Assert.That(ambiguous, Is.EqualTo(1));
            });
        }

        [Test]
        public void ParsePosts_DecodesNumericEntitiesAndCollapsesWhitespace()
        {
            // The live feed really does send "Hogwart&#8217;s Legacy": an undecoded entity in
            // the middle of a name is a name no matcher will ever line up with a library entry.
            var entries = Parse(out _, out _, out _, out _);

            Assert.That(entries.Select(e => e.GameName), Contains.Item("Hogwart’s Legacy"));
            Assert.That(entries.Select(e => e.GameName), Contains.Item("Cloudpunk 2"), "&nbsp; entities and the padding around the title are gone");
        }

        [Test]
        public void ParsePosts_KeepsTheFeedSpellingOfADuplicateButNotASecondEntry()
        {
            var entries = Parse(out _, out _, out _, out _);

            Assert.That(entries.Count(e => e.GameName.Equals("gears of war reloaded", StringComparison.OrdinalIgnoreCase)), Is.EqualTo(1),
                "case and spacing differences are the same listing, and a duplicate would show the user two rows for one game");
        }

        [Test]
        public void ParsePosts_TakesTheAppIdWhenThePostLinksExactlyOneGame()
        {
            var entries = Parse(out _, out _, out _, out _);
            var gears = entries.Single(e => e.GameName == "Gears Of War Reloaded");

            Assert.That(gears.SteamAppIdForMatch, Is.EqualTo("2523720"));
        }

        [Test]
        public void ParsePosts_DoesNotPickAnAppIdWhenThePostLinksTwoGames()
        {
            // The post's title names one game; its body links two. Nothing proves which link is
            // the game, and an exact-looking wrong App ID tags the wrong library entry.
            var entries = Parse(out _, out _, out _, out _);
            var hogwarts = entries.Single(e => e.GameName.StartsWith("Hogwart", StringComparison.Ordinal));

            Assert.That(hogwarts.SteamAppIdForMatch, Is.Null);
        }

        [Test]
        public void ParsePosts_AcceptsAnAppIdRepeatedInTheSamePost()
        {
            var entries = Parse(out _, out _, out _, out var ambiguous);
            var cloudpunk = entries.Single(e => e.GameName == "Cloudpunk 2");

            Assert.That(cloudpunk.SteamAppIdForMatch, Is.EqualTo("746850"));
            Assert.That(ambiguous, Is.EqualTo(1), "only the two-game post counts as ambiguous");
        }

        [Test]
        public void ParsePosts_RescuesAnAppIdFromADuplicateListing()
        {
            // The duplicate above has no link at all; the first has the App ID. Merging must not
            // throw the exact match away, or dedup would make matching worse than not doing it.
            var entries = Parse(out _, out _, out _, out _);
            var gears = entries.Single(e => e.GameName == "Gears Of War Reloaded");

            Assert.That(gears.SteamAppIdForMatch, Is.EqualTo("2523720"));
            Assert.That(gears.SourceUrl, Is.EqualTo("https://pcvrgamer.net/gears-of-war-reloaded/"),
                "the page the user is sent to is the first one, not the stale duplicate");
        }

        [Test]
        public void ParsePosts_ReportsTheUtcEditDateAndTheSitesOwnLabels()
        {
            var entries = Parse(out _, out _, out _, out _);
            var gears = entries.Single(e => e.GameName == "Gears Of War Reloaded");

            // modified_gmt, not date: "date" has no offset and is site-local.
            Assert.That(gears.AdditionalInfo, Is.EqualTo("mod page updated 2026-12-04 · PCVR Gamer says: official left-handed support"));
        }

        [Test]
        public void ParsePosts_QuotesEveryKnownLabelInItsOwnWords()
        {
            var entries = Parse(out _, out _, out _, out _);
            var hogwarts = entries.Single(e => e.GameName.StartsWith("Hogwart", StringComparison.Ordinal));

            Assert.That(hogwarts.AdditionalInfo, Does.Contain("PCVR Gamer says: MrSurviv0r-compatible installer, hall of fame"),
                "these are the site's editorial labels, carried as quotes rather than promoted into the plugin's facets");
        }

        [Test]
        public void ParsePosts_IgnoresALabelItDoesNotKnow()
        {
            var entries = Parse(out _, out _, out _, out _);
            var cloudpunk = entries.Single(e => e.GameName == "Cloudpunk 2");

            Assert.That(cloudpunk.AdditionalInfo, Does.Not.Contain("PCVR Gamer says"),
                "an unrecognised category id must not become an invented claim");
        }

        [Test]
        public void ParsePosts_WithoutATaxonomyMap_StillReturnsTheGames()
        {
            // The labels are a bonus; a hub whose taxonomy call came back empty must not lose
            // the listings themselves.
            var entries = PcvrGamerHubParser.ParsePosts(Posts(), null, out var titles, out _, out var appIds, out _);

            Assert.Multiple(() =>
            {
                Assert.That(titles, Is.EqualTo(4));
                Assert.That(entries, Has.Count.EqualTo(3));
                Assert.That(appIds, Is.EqualTo(2));
                Assert.That(entries[0].AdditionalInfo, Is.EqualTo("mod page updated 2026-12-04"));
            });
        }

        [Test]
        public void ParsePosts_KeepsFeedOrder()
        {
            var entries = Parse(out _, out _, out _, out _);

            Assert.That(entries.Select(e => e.GameName), Is.EqualTo(new[] { "Gears Of War Reloaded", "Hogwart’s Legacy", "Cloudpunk 2" }),
                "the review list follows the feed, so it does not reshuffle between scans");
        }

        [Test]
        public void ParsePosts_ACodePointThatIsNotACharacter_LeavesTheSourceAlive()
        {
            // The entity decoder turns &#NNN; into a character arithmetically. U+D800 is not a
            // character - it is a lone surrogate half, and char.ConvertFromUtf32 throws on it. A
            // feed that serves one in a title must not take the whole source down with it, so the
            // entity is left exactly as it arrived, the same way an unknown named entity is.
            const string Hostile = @"[
          {
            ""id"": 3001,
            ""modified_gmt"": ""2026-12-01T10:00:00"",
            ""slug"": ""hogwarts-legacy"",
            ""link"": ""https://pcvrgamer.net/hogwarts-legacy/"",
            ""title"": { ""rendered"": ""Hogwart&#55296;s Legacy"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p>A VR mod.</p>"" },
            ""categories"": [ 26 ]
          }
        ]";

            List<VrModEntry> entries = new List<VrModEntry>();
            Assert.DoesNotThrow(() =>
            {
                entries = Parse(out var titles, out var noTitle, out _, out _, Hostile);
                Assert.That(titles, Is.EqualTo(1));
                Assert.That(noTitle, Is.EqualTo(0));
            }, "a code point with no character behind it must not fail the source");

            Assert.That(entries, Has.Count.EqualTo(1));
            Assert.That(entries[0].GameName, Is.EqualTo("Hogwart&#55296;s Legacy"));
        }

        [Test]
        public void ParsePosts_ACategoryNumberTooBigForAnInt_LeavesTheSourceAlive()
        {
            // Category ids are scraped. GetInt32() throws OverflowException on a value outside
            // Int32, which would fail every listing in the feed because of one field on one post.
            const string Hostile = @"[
          {
            ""id"": 3002,
            ""modified_gmt"": ""2026-12-01T10:00:00"",
            ""slug"": ""doom-3-vr"",
            ""link"": ""https://pcvrgamer.net/doom-3-vr/"",
            ""title"": { ""rendered"": ""DOOM 3 VR"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<p>A VR mod.</p>"" },
            ""categories"": [ 99999999999, 31 ]
          }
        ]";

            List<VrModEntry> entries = new List<VrModEntry>();
            Assert.DoesNotThrow(() => entries = Parse(out var titles, out _, out _, out _, Hostile),
                "a category id the plugin cannot hold must not fail the source");

            Assert.That(entries, Has.Count.EqualTo(1));
            // The oversized id contributes nothing; the readable one beside it still labels.
            Assert.That(entries[0].AdditionalInfo, Does.Contain("MrSurviv0r-compatible installer"));
        }

        [Test]
        public void ParsePosts_ReadsAnAppIdFromEveryShapeTheLinkArrivesIn()
        {
            // These links are hand-written. The canonical form with a trailing slash is the least
            // of them, and a run of digits too long to be an App ID must still be refused outright
            // rather than answered with its leading ten digits.
            const string Shapes = @"[
          {
            ""id"": 4001,
            ""modified_gmt"": ""2026-12-01T10:00:00"",
            ""slug"": ""one"",
            ""link"": ""https://pcvrgamer.net/one/"",
            ""title"": { ""rendered"": ""Half-Life 2 VR"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""<a href='https://store.steampowered.com/app/1234/Half_Life_2/'>Steam</a>"" },
            ""categories"": [ 26 ]
          },
          {
            ""id"": 4002,
            ""modified_gmt"": ""2026-12-01T10:00:00"",
            ""slug"": ""two"",
            ""link"": ""https://pcvrgamer.net/two/"",
            ""title"": { ""rendered"": ""Portal 2 VR"" },
            ""excerpt"": { ""rendered"": ""see https://store.steampowered.com/app/5678 for the product"" },
            ""content"": { ""rendered"": ""<p>A VR mod.</p>"" },
            ""categories"": [ 26 ]
          },
          {
            ""id"": 4003,
            ""modified_gmt"": ""2026-12-01T10:00:00"",
            ""slug"": ""three"",
            ""link"": ""https://pcvrgamer.net/three/"",
            ""title"": { ""rendered"": ""Not A Real App"" },
            ""excerpt"": { ""rendered"": """" },
            ""content"": { ""rendered"": ""https://store.steampowered.com/app/12345678901234/"" },
            ""categories"": [ 26 ]
          }
        ]";

            var entries = Parse(out var titles, out _, out var appIds, out var ambiguous, Shapes);

            Assert.That(titles, Is.EqualTo(3), "all three carry a usable title");
            Assert.That(ambiguous, Is.EqualTo(0), "none of these links several games");
            Assert.That(entries[0].SteamAppId, Is.EqualTo("1234"), "the canonical form");
            Assert.That(entries[1].SteamAppId, Is.EqualTo("5678"), "written without the trailing slash");
            Assert.That(entries[2].SteamAppId, Is.Null, "too many digits to be an App ID is not an App ID");
            Assert.That(appIds, Is.EqualTo(2));
        }

        [Test]
        public void ParsePosts_NoUsableTitle_IsCountedAndSkipped()
        {
            var json = @"[{ ""id"": 1, ""slug"": ""draft"", ""link"": ""https://pcvrgamer.net/draft/"",
                            ""title"": { ""rendered"": ""&nbsp;"" }, ""content"": { ""rendered"": ""<p>x</p>"" }, ""categories"": [26] }]";
            var entries = Parse(out var titles, out var noTitle, out _, out _, json);

            Assert.Multiple(() =>
            {
                Assert.That(entries, Is.Empty);
                Assert.That(titles, Is.EqualTo(0));
                Assert.That(noTitle, Is.EqualTo(1));
            });
        }

        [Test]
        public void ParsePosts_EmptyFeed_ReturnsNothingForTheCallerToJudge()
        {
            // The judgement that a whole catalogue answering zero is broken lives in
            // FetchEntriesAsync, which owns the fetch; this parses what it was handed.
            var entries = Parse(out var titles, out _, out _, out _, "[]");

            Assert.Multiple(() =>
            {
                Assert.That(entries, Is.Empty);
                Assert.That(titles, Is.EqualTo(0));
            });
        }

        [Test]
        public void Category_IsACatalogCategorySoItMintsNoFrameworkTag()
        {
            // The hub says "a VR mod exists for this game". It does not say which injector, so
            // promoting it to a framework tag would fabricate a claim the source never made.
            var entries = Parse(out _, out _, out _, out _);

            foreach (var entry in entries)
            {
                Assert.That(VrModCategories.IsCatalogCategory(entry.Category), Is.True);
                Assert.That(VrModCategories.TagNamesFor(entry.Categories, entry.Is6DOF, entry.IsFirstPerson, entry.IsThirdPerson),
                    Is.Empty, "a catalog entry contributes only the umbrella VRMod tag, applied at the game level");
            }
        }

        [Test]
        public void GetCanonicalName_StripsTrailingVrSuffixes()
        {
            var parser = new PcvrGamerHubParser();
            Assert.That(
                parser.GetCanonicalName(new VrModEntry { GameName = "Half-Life 2 VR" }),
                Is.EqualTo("Half-Life 2"));
        }
    }
}
