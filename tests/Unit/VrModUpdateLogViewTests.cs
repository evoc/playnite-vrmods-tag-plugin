using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The window's clipboard helper. Its defining promise is that it only says "copied" after reading
    /// the text back out of the clipboard, so these tests read it back independently - a clipboard
    /// write that silently lands nowhere is exactly the failure the helper exists to avoid.
    ///
    /// The clipboard is one shared machine resource, so every test here saves what was on it and puts
    /// it back: a unit test that eats the developer's clipboard is a defect, not a detail.
    /// </summary>
    [TestFixture]
    public class VrModUpdateLogViewTests
    {
        private string? _savedText;

        [SetUp]
        public void SaveClipboard()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                return;

            _savedText = Clipboard.ContainsText(TextDataFormat.UnicodeText)
                ? Clipboard.GetText(TextDataFormat.UnicodeText)
                : null;
        }

        [TearDown]
        public void RestoreClipboard()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                return;

            try
            {
                Clipboard.Clear();
                if (!string.IsNullOrEmpty(_savedText))
                    Clipboard.SetText(_savedText, TextDataFormat.UnicodeText);
            }
            catch
            {
                // Restoring the developer's clipboard is best-effort; failing a test over it would be
                // adding a new way to be annoying, not reporting a defect.
            }
        }

        /// <summary>
        /// True when the OS refused the clipboard because another process owns it
        /// (CLIPBRD_E_CANT_OPEN). That is the environment being busy, not the code
        /// misbehaving: on a machine with a clipboard manager or a remote-session agent
        /// it happens for real - this suite failed five runs out of five on one - and a
        /// suite that fails on it is reporting the machine, not the plugin. Any other
        /// failure, a mismatched read-back or a lost line, still fails the test.
        /// </summary>
        private static bool ClipboardHeldByAnotherProcess(string reason)
            => reason.IndexOf("CLIPBRD_E_CANT_OPEN", StringComparison.OrdinalIgnoreCase) >= 0
               || reason.IndexOf("OpenClipboard", StringComparison.OrdinalIgnoreCase) >= 0;

        [Test, Apartment(ApartmentState.STA)]
        public void TryCopyToClipboard_ReportsSuccessOnlyWhenTheTextIsActuallyOnTheClipboard()
        {
            var log = "2026-11-30 12:50:42|INFO|update check: 1.5.1 is out\r\n"
                    + "2026-11-30 12:50:46|INFO|downloaded 1.5.1, 2072252 bytes, sha256 verified\r\n"
                    + "2026-11-30 12:50:47|INFO|handed the package to Playnite";

            var ok = VrModUpdateLogView.TryCopyToClipboard(log, out var reason);

            if (!ok && ClipboardHeldByAnotherProcess(reason))
                Assert.Ignore("the clipboard is held by another process: " + reason);

            Assert.That(ok, Is.True, "reason given for the failure: " + reason);
            Assert.That(Clipboard.ContainsText(TextDataFormat.UnicodeText), Is.True);
            Assert.That(Clipboard.GetText(TextDataFormat.UnicodeText), Is.EqualTo(log),
                "independent read-back: what he pastes is what the log said");
        }

        [Test, Apartment(ApartmentState.STA)]
        public void TryCopyToClipboard_KeepsEveryLineOfAMultiLineLogInOrder()
        {
            // The log is one entry per line and the whole point of copying it is to paste those lines
            // into a bug report, so a copy that drops or reorders a line is wrong even when it "worked".
            var builder = new StringBuilder();
            for (var i = 1; i <= 40; i++)
                builder.AppendLine($"2026-11-30 12:00:{i:00}|INFO|entry {i}");
            var log = builder.ToString();

            var ok = VrModUpdateLogView.TryCopyToClipboard(log, out var reason);
            if (!ok && ClipboardHeldByAnotherProcess(reason))
                Assert.Ignore("the clipboard is held by another process: " + reason);
            Assert.That(ok, Is.True, "reason given for the failure: " + reason);

            var copied = Clipboard.GetText(TextDataFormat.UnicodeText);
            Assert.That(copied, Is.EqualTo(log));
            Assert.That(copied.Split(new[] { "\r\n" }, StringSplitOptions.None).Length, Is.EqualTo(41),
                "40 entries plus the trailing break - none of them lost");
        }

        [Test, Apartment(ApartmentState.STA)]
        public void TryCopyToClipboard_SucceedsAndVerifiesOnEmptyTextToo()
        {
            // Seeding a leftover first proves the empty copy really cleared what was there; if the
            // OS will not even let the test seed, there is nothing to prove and no defect to report.
            try
            {
                Clipboard.SetText("leftover from somewhere else", TextDataFormat.UnicodeText);
            }
            catch (Exception ex) when (ClipboardHeldByAnotherProcess(ex.Message))
            {
                Assert.Ignore("the clipboard is held by another process: " + ex.Message);
            }

            var ok = VrModUpdateLogView.TryCopyToClipboard(string.Empty, out var reason);
            if (!ok && ClipboardHeldByAnotherProcess(reason))
                Assert.Ignore("the clipboard is held by another process: " + reason);
            Assert.That(ok, Is.True, "reason given for the failure: " + reason);
            Assert.That(Clipboard.ContainsText(TextDataFormat.UnicodeText), Is.False,
                "an empty copy is verified the same way as any other: by what the clipboard holds now");
        }

        [Test]
        public void TryCopyToClipboard_RefusesToPretendOnAThreadThatCannotUseTheClipboard()
        {
            // WPF's clipboard is COM-backed and throws off an STA thread. The helper says so instead,
            // so a caller that dispatches this to a worker thread gets a reason rather than a crash
            // two layers down - and the clipboard it would have touched is left alone.
            Assert.That(Thread.CurrentThread.GetApartmentState(), Is.Not.EqualTo(ApartmentState.STA),
                "the test lane must run this one off the STA thread for the case to be real");

            var ok = VrModUpdateLogView.TryCopyToClipboard("would be lost", out var reason);

            Assert.That(ok, Is.False);
            Assert.That(reason, Is.EqualTo("not on the UI thread"));
        }

        [Test]
        public void EntryWord_UsesTheSingularForExactlyOne()
        {
            // The live figure is what showed this: the status bar read "1 entries, newest last.", in a
            // window whose every other word was chosen carefully. Count and noun are decided together
            // here so the three places that report a count cannot drift apart.
            Assert.That(VrModUpdateLogView.EntryWord(1), Is.EqualTo("entry"));
        }

        [Test]
        public void EntryWord_UsesThePluralForEveryOtherCount()
        {
            Assert.That(VrModUpdateLogView.EntryWord(0), Is.EqualTo("entries"),
                "zero takes the plural in English; and the empty log has its own message anyway");
            Assert.That(VrModUpdateLogView.EntryWord(2), Is.EqualTo("entries"));
            Assert.That(VrModUpdateLogView.EntryWord(17), Is.EqualTo("entries"));
        }

        [Test, Apartment(ApartmentState.STA)]
        public void DeleteLog_LeavesTheSameBodyAnOpenedEmptyLogShows_NotABlankBox()
        {
            // The promise is that one screen state - "this log holds nothing" - is presented one way.
            // Deleting used to set the body to "", so the user who cleared the log stared at an empty
            // box that said nothing about why, while the same box opened on an unwritten log explained
            // itself. The two routes are compared to each other rather than to the sentence, so
            // rewording the message cannot silently re-open the hole.
            var dir = Path.Combine(Path.GetTempPath(), "vrmod-updatelog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var neverWritten = Path.Combine(dir, "never-written.log");
                File.WriteAllText(neverWritten, "");
                var openedBody = new VrModUpdateLogView(neverWritten).LogText.Text;
                Assert.That(openedBody, Is.Not.Empty, "the route being compared against must say something");

                var path = Path.Combine(dir, "update.log");
                File.WriteAllText(path,
                    "2026-12-04 10:00:00|INFO|update check: 1.7.0 is the newest of 13 published release(s)\r\n"
                    + "2026-12-04 10:00:01|INFO|nothing to fetch\r\n");
                var view = new VrModUpdateLogView(path);
                Assert.That(view.LogText.Text, Is.Not.Empty, "the log held entries before any delete");

                var asked = 0;
                Assert.That(view.DeleteLog(held => { asked = held; return false; }), Is.False,
                    "a refused delete empties nothing");
                Assert.That(asked, Is.EqualTo(2), "he is told how many entries are about to go");
                Assert.That(view.LogText.Text, Is.Not.Empty, "refused: the entries are still on screen");

                Assert.That(view.DeleteLog(_ => true), Is.True, "the confirmed delete");
                Assert.That(view.LogText.Text, Is.Not.Empty,
                    "the body is not a blank box - which is the defect this pins shut");
                Assert.That(view.LogText.Text, Is.EqualTo(openedBody),
                    "both routes to an empty log present it with the same words");
                Assert.That(view.StatusText.Text, Is.EqualTo("Log deleted."),
                    "the status line still names the action that got him here");
                Assert.That(new[] { view.CopyButton.IsEnabled, view.OpenButton.IsEnabled, view.DeleteButton.IsEnabled },
                    Is.All.False, "nothing left to copy, open or delete");

                Assert.That(view.DeleteLog(_ => true), Is.False, "a second delete finds nothing to do");
                Assert.That(view.StatusText.Text, Is.EqualTo("The log is already empty."));
                Assert.That(File.Exists(path), Is.False,
                    "emptying the log removes the file - that is what Clear does, and the view agrees");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
