using System;
using System.Linq;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The update dialog's decisions: what its one button says, when it can be pressed, and how a
    /// download reports progress. The window itself is not constructed here — this suite has never
    /// run XAML, and the compile is what guarantees a named element in the code-behind exists in the
    /// markup. What is worth pinning instead is the state machine behind the button, because a wrong
    /// answer there is a user pressing "Download" twice, or staring at a disabled button that was his
    /// only way forward.
    /// </summary>
    [TestFixture]
    public class VrModUpdateDialogTests
    {
        /// <summary>
        /// The default size is this plugin's real package size (2,072,252 bytes, read off the
        /// published v1.5.1 asset), so the captions are asserted against the numbers a user sees.
        /// </summary>
        private static VrModReleaseInfo Release(string version, long? size = 2_072_252) => new VrModReleaseInfo
        {
            Version = Version.Parse(version),
            TagName = "v" + version,
            ReleasePageUrl = "https://github.com/evoc/playnite-vrmods-tag-plugin/releases/tag/v" + version,
            PackageUrl = "https://objects.githubusercontent.com/x/VRMod.Tags-" + version + ".pext",
            PackageFileName = "VRMod.Tags-" + version + ".pext",
            PackageSize = size,
        };

        /// <summary>
        /// Every state must produce a caption. This is the one test that keeps the switch total: a
        /// state added to the enum without a caption would otherwise reach the dialog and throw while
        /// it was rendering, which is the worst possible moment for an update check to fail.
        /// </summary>
        [Test]
        public void PrimaryButtonCaption_HasWordsForEveryState()
        {
            foreach (VrModUpdateDialog.UpdateState state in Enum.GetValues(typeof(VrModUpdateDialog.UpdateState)))
            {
                var caption = VrModUpdateDialog.PrimaryButtonCaption(state, Release("1.6.0"), hasDownloadedPackage: false);

                Assert.That(caption, Is.Not.Null.And.Not.Empty, $"{state} would render a blank button");
            }
        }

        [Test]
        public void PrimaryButtonCaption_NamesWhatIsBeingDownloaded_WhenAnUpdateIsOffered()
        {
            var caption = VrModUpdateDialog.PrimaryButtonCaption(
                VrModUpdateDialog.UpdateState.UpdateAvailable, Release("1.6.0"), hasDownloadedPackage: false);

            Assert.That(caption, Does.Contain("1.6.0"), "the user should see which version he is fetching");
            Assert.That(caption, Does.StartWith("Download"));
            Assert.That(caption, Does.Contain("2.0 MB"), "and roughly what it will cost him");
        }

        /// <summary>
        /// Rounding a small file to megabytes used to produce "Download 1.6.0 (0.0 MB)", which reads as
        /// a broken dialog rather than as a small package. Below a megabyte the caption counts
        /// kilobytes.
        /// </summary>
        [Test]
        public void PrimaryButtonCaption_CountsKilobytes_RatherThanZeroMegabytes()
        {
            var caption = VrModUpdateDialog.PrimaryButtonCaption(
                VrModUpdateDialog.UpdateState.UpdateAvailable, Release("1.6.0", size: 42112), hasDownloadedPackage: false);

            Assert.That(caption, Is.EqualTo("Download 1.6.0 (41 KB)"));
        }

        /// <summary>
        /// GitHub's <c>size</c> is absent for some assets, and the checker keeps that as no value at
        /// all. The caption must not invent one - "(0.0 MB)" or "(1 KB)" would both be a promise about
        /// a download that is not true.
        /// </summary>
        [Test]
        public void PrimaryButtonCaption_LeavesOutTheSize_WhenTheReleaseDoesNotKnowIt()
        {
            var caption = VrModUpdateDialog.PrimaryButtonCaption(
                VrModUpdateDialog.UpdateState.UpdateAvailable, Release("1.6.0", size: null), hasDownloadedPackage: false);

            Assert.That(caption, Is.EqualTo("Download 1.6.0"));
        }

        [Test]
        public void PrimaryButtonCaption_FallsBackToAGenericOffer_WithoutARelease()
        {
            var caption = VrModUpdateDialog.PrimaryButtonCaption(
                VrModUpdateDialog.UpdateState.UpdateAvailable, update: null, hasDownloadedPackage: false);

            Assert.That(caption, Is.EqualTo("Download update"));
        }

        /// <summary>
        /// "Failed" covers two situations the user cannot tell apart from the status line alone, and
        /// the button has to tell them: nothing was fetched, so the answer is to look again — unless a
        /// package is already sitting on disk, in which case the answer is to hand it over again
        /// rather than download it a second time.
        /// </summary>
        [Test]
        public void PrimaryButtonCaption_OffersToRetryOrToReInstallDependingOnWhatIsOnDisk()
        {
            var failed = VrModUpdateDialog.UpdateState.Failed;

            Assert.Multiple(() =>
            {
                Assert.That(
                    VrModUpdateDialog.PrimaryButtonCaption(failed, update: null, hasDownloadedPackage: false),
                    Is.EqualTo("Check again"));
                Assert.That(
                    VrModUpdateDialog.PrimaryButtonCaption(failed, update: null, hasDownloadedPackage: true),
                    Is.EqualTo("Try installing again"));
            });
        }

        [Test]
        public void PrimaryButtonCaption_DescribesTheWorkInProgress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateDialog.PrimaryButtonCaption(VrModUpdateDialog.UpdateState.Checking, null, false),
                    Is.EqualTo("Checking…"));
                Assert.That(VrModUpdateDialog.PrimaryButtonCaption(VrModUpdateDialog.UpdateState.Downloading, Release("1.6.0"), false),
                    Is.EqualTo("Downloading…"));
                Assert.That(VrModUpdateDialog.PrimaryButtonCaption(VrModUpdateDialog.UpdateState.Downloaded, Release("1.6.0"), false),
                    Is.EqualTo("Opening Playnite…"));
                Assert.That(VrModUpdateDialog.PrimaryButtonCaption(VrModUpdateDialog.UpdateState.UpToDate, null, false),
                    Is.EqualTo("Up to date"));
            });
        }

        /// <summary>
        /// Only two states may be pressed. The rest matter as much: "Checking" and "Downloading" must
        /// not be pressable or the user starts a second request while one is running; "Downloaded"
        /// must not be pressable twice, because the hand-off queues an install with Playnite and a
        /// second call would queue it again.
        /// </summary>
        [Test]
        public void PrimaryButtonEnabled_AllowsOnlyTheStatesWithAnActionLeftToDo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.Failed), Is.True);
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.UpdateAvailable), Is.True);

                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.Checking), Is.False);
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.UpToDate), Is.False);
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.Downloading), Is.False);
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(VrModUpdateDialog.UpdateState.Downloaded), Is.False);
            });
        }

        /// <summary>
        /// Disabling the one action while a request runs is right, and it is also a door shut with no
        /// other way out — which is what Cancel is for. It therefore has to appear in exactly the
        /// states where something is in flight, and be absent where there is nothing to stop (offering
        /// "Cancel" on a dialog that just said "you are up to date" invites the user to undo that).
        /// </summary>
        [Test]
        public void CancelAppearsOnlyWhileARequestIsInFlight()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.Checking), Is.True);
                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.Downloading), Is.True);

                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.UpToDate), Is.False);
                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.UpdateAvailable), Is.False);
                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.Failed), Is.False);
                Assert.That(VrModUpdateDialog.CancelApplies(VrModUpdateDialog.UpdateState.Downloaded), Is.False,
                    "the package is already handed over; there is nothing left to stop");
            });
        }

        /// <summary>
        /// The pair's one real safety rule: no state may offer both. "Download" and "Cancel" live in
        /// the same moment, and a user who pressed them in that order started a download he had just
        /// cancelled. ("Downloaded" is the one state offering neither: the hand-off is already under
        /// way, and pressing it twice would queue the install twice.)
        /// </summary>
        [Test]
        public void NoStateOffersTheActionAndTheCancelAtOnce()
        {
            foreach (var state in (VrModUpdateDialog.UpdateState[])Enum.GetValues(typeof(VrModUpdateDialog.UpdateState)))
            {
                Assert.That(VrModUpdateDialog.PrimaryButtonEnabled(state) && VrModUpdateDialog.CancelApplies(state),
                    Is.False, $"{state} offers both buttons");
            }
        }

        /// <summary>
        /// A caption that invites an action must be pressable, and one that does not must not be.
        /// Stated across the whole state space, because the two functions are written separately and
        /// can drift apart — and a disabled button reading "Download 1.6.0" is a dead end the user
        /// cannot explain to himself.
        /// </summary>
        [Test]
        public void CaptionAndEnabledStateAgree_AcrossTheWholeStateSpace()
        {
            foreach (VrModUpdateDialog.UpdateState state in Enum.GetValues(typeof(VrModUpdateDialog.UpdateState)))
            {
                foreach (var hasPackage in new[] { false, true })
                {
                    var caption = VrModUpdateDialog.PrimaryButtonCaption(state, Release("1.6.0"), hasPackage);
                    var enabled = VrModUpdateDialog.PrimaryButtonEnabled(state);

                    // Written as the set of offers rather than as a loose prefix test: "Checking…" and
                    // "Downloading…" share their beginnings with "Check again" and "Download 1.6.0", but
                    // report work already under way — and the button is right to be disabled while it is.
                    // The space is what separates an imperative from a participle.
                    bool offersAnAction = caption.StartsWith("Download ")
                        || caption.StartsWith("Try ")
                        || caption == "Check again";

                    Assert.That(enabled, Is.EqualTo(offersAnAction), $"{state}/{hasPackage}: \"{caption}\" and the enabled flag disagree");
                }
            }
        }

        [Test]
        public void DownloadingCaption_ReportsProgress_WhenTheServerDeclaredASize()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VrModUpdateDialog.DownloadingCaption(0, 1000), Is.EqualTo("Downloading… 0%"));
                Assert.That(VrModUpdateDialog.DownloadingCaption(500, 1000), Is.EqualTo("Downloading… 50%"));
                Assert.That(VrModUpdateDialog.DownloadingCaption(1000, 1000), Is.EqualTo("Downloading… 100%"));
            });
        }

        /// <summary>
        /// Two ways the percentage would say something false. A server that declares one size and sends
        /// more is a real thing (a redirect to a newer asset), and a negative count is what an
        /// arithmetic slip in a caller produces; either way a caption of "118%" or "-3%" makes the
        /// progress bar, and the plugin, look broken.
        /// </summary>
        [Test]
        public void DownloadingCaption_NeverClaimsMoreThanDoneNorLessThanZero()
        {
            Assert.That(VrModUpdateDialog.DownloadingCaption(5000, 1000), Is.EqualTo("Downloading… 100%"));
            Assert.That(VrModUpdateDialog.DownloadingCaption(-10, 1000), Is.EqualTo("Downloading… 0%"));
        }

        /// <summary>
        /// A size of zero is not a denominator. It arrives from a server that sends
        /// <c>Content-Length: 0</c>, and dividing by it would give infinity or NaN in the caption.
        /// </summary>
        [Test]
        public void DownloadingCaption_DoesNotDivideByADeclaredSizeOfZero()
        {
            var caption = VrModUpdateDialog.DownloadingCaption(1024, 0);

            Assert.That(caption, Does.StartWith("Downloading… "));
            Assert.That(caption, Does.Not.Contain("NaN"), "invariant culture, so this is one spelling");
            Assert.That(caption, Does.Not.Contain("%"), "no meaningful percentage exists here");
        }

        [Test]
        public void DownloadingCaption_FallsBackToBytesDone_WhenTheSizeIsUnknown()
        {
            var caption = VrModUpdateDialog.DownloadingCaption(1024 * 1024, null);

            Assert.That(caption, Does.StartWith("Downloading… "));
            Assert.That(caption, Does.Not.Contain("%"), "nothing to be a percentage of");
            Assert.That(caption, Does.Contain("1.0 MB"));
        }

        [Test]
        public void DownloadingCaption_SaysSomething_WhenNothingHasArrivedAndNoSizeIsKnown()
        {
            // The first paint of a download lands here. A caption of "Downloading… " with nothing after
            // it reads as a bug in the dialog rather than as a download that has not moved yet.
            Assert.That(VrModUpdateDialog.DownloadingCaption(0, null), Is.EqualTo("Downloading… 0 KB"));
        }

        /// <summary>
        /// The caption is written into a TextBlock on Playnite's UI. A trailing newline from any of
        /// these strings would shift the layout of a dialog that is sized for one line.
        /// </summary>
        [Test]
        public void EveryCaptionIsSingleLine()
        {
            var captions = Enum.GetValues(typeof(VrModUpdateDialog.UpdateState))
                .Cast<VrModUpdateDialog.UpdateState>()
                .SelectMany(s => new[]
                {
                    VrModUpdateDialog.PrimaryButtonCaption(s, Release("1.6.0"), false),
                    VrModUpdateDialog.PrimaryButtonCaption(s, update: null, true),
                    VrModUpdateDialog.DownloadingCaption(1, 2),
                    VrModUpdateDialog.DownloadingCaption(1, null),
                });

            Assert.That(captions, Has.None.Contains("\n"));
            Assert.That(captions, Has.None.Contains("\r"));
        }
    }
}
