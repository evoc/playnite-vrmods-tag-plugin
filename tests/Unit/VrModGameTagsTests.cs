using NUnit.Framework;
using Playnite.SDK.Models;
using Playnite.VRMods;
using System;
using System.Collections.Generic;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// VrModGameTags is the one way this plugin changes a game's tags, and its two promises are
    /// structural: the list handed to Playnite is always a fresh one (a caller that edits the list
    /// it passed must not be able to "change" the game afterwards), and null means an empty list
    /// rather than null (Playnite's views and serializer both treat those differently).
    /// </summary>
    [TestFixture]
    public class VrModGameTagsTests
    {
        [Test]
        public void SetTags_ReplacesTheListInOrderAndCopiesIt()
        {
            var game = new Game("Left 4 Dead 2");
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var caller = new List<Guid> { first, second };

            VrModGameTags.SetTags(game, caller);

            Assert.That(game.TagIds, Is.EqualTo(new List<Guid> { first, second }), "the order given");
            Assert.That(game.TagIds, Is.Not.SameAs(caller), "the game holds a copy, not the caller's list");

            caller.Add(Guid.NewGuid());
            Assert.That(game.TagIds.Count, Is.EqualTo(2),
                "editing the caller's own list after the write changes nothing on the game");
        }

        [Test]
        public void SetTags_WritesNullAsAnEmptyListNotEmptyHandedNull()
        {
            var game = new Game("Minecraft");

            VrModGameTags.SetTags(game, null);

            Assert.That(game.TagIds, Is.Not.Null);
            Assert.That(game.TagIds, Is.Empty);
        }
    }
}
