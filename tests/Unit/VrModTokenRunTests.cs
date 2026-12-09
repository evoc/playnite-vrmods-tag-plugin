using NUnit.Framework;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    /// <summary>
    /// Pins the verdicts <see cref="VrModNameMatcher.CompareTokenRuns"/> gives to the cases its
    /// own rule document names. The matcher had tests for its score, not for this verdict: a
    /// regression here silently reclassifies sequels as the same product (or editions as different
    /// ones), and the score tests would not notice.
    /// </summary>
    [TestFixture]
    public class VrModTokenRunTests
    {
        [TestCase("Portal", "Portal 2", TokenRunKind.DifferentProduct,
            Description = "a sequel ordinal the other name does not carry")]
        [TestCase("Resident Evil 2", "Resident Evil 3", TokenRunKind.DifferentProduct,
            Description = "two entries of the same series, not one product written twice")]
        [TestCase("Alan Wake 2", "Alan Wake II", TokenRunKind.SameProduct,
            Description = "the ordinal the other name carries as a roman numeral")]
        [TestCase("Portal 2", "Portal 2 GOTY Edition", TokenRunKind.SameProduct,
            Description = "edition wording on the carrying side, no ordinal disagreement")]
        [TestCase("Portal 2", "Portal 2 Legends", TokenRunKind.NeedsALook,
            Description = "leftover wording a name rule cannot decide the meaning of")]
        [TestCase("Doom", "Skyrim", TokenRunKind.Unrelated,
            Description = "no shared run at all")]
        [TestCase("2", "Borderlands 2", TokenRunKind.Unrelated,
            Description = "a run made only of ordinals proves nothing")]
        public void CompareTokenRuns_GivesTheVerdictTheRuleNames(
            string sourceName, string gameName, TokenRunKind expected)
        {
            var result = VrModNameMatcher.CompareTokenRuns(sourceName, gameName);

            Assert.That(result.Kind, Is.EqualTo(expected), $"{sourceName} vs {gameName}");
        }

        [Test]
        public void CompareTokenRuns_NamesTheLeftoversSoAReasonCan()
        {
            // The verdict alone is half the answer: the dialog explains a rejection with the tokens
            // that disagreed, so both sides' extras must be carried on the result.
            var result = VrModNameMatcher.CompareTokenRuns("Resident Evil 2", "Resident Evil 3");

            Assert.That(result.SharedTokenCount, Is.EqualTo(2), "resident, evil");
            Assert.That(result.ExtraSourceTokens, Is.EqualTo(new[] { "2" }));
            Assert.That(result.ExtraGameTokens, Is.EqualTo(new[] { "3" }));
        }
    }
}
