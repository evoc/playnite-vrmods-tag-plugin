using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// The plugin's own update log: where the file goes, what one line looks like, that every update
    /// extends the same file rather than replacing it, and that the file stays bounded.
    ///
    /// The point of this file being ours (rather than reading Playnite's <c>extensions.log</c>) is
    /// exactly what these tests pin: it holds only the update's own lines, it is small enough to show
    /// in a window, it can be deleted without touching any other extension's history, and it is still
    /// there because we decide its size - none of which is true of the shared log, where a full scan
    /// writes a few hundred kilobytes a minute and Playnite rotates the whole window away.
    /// </summary>
    [TestFixture]
    public class VrModUpdateLogTests
    {
        private static readonly DateTime Stamp = new DateTime(2026, 11, 30, 12, 50, 42);

        private string _root = null!;
        private string _path = null!;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "vrmod-updatelog-" + Guid.NewGuid().ToString("N"));
            _path = VrModUpdateLog.PathFor(_root, new Guid("11111111-2222-3333-4444-555555555555"));
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, true);
            }
            catch
            {
                // A leftover temp folder is not a test failure.
            }
        }

        #region where the file lives

        [Test]
        public void PathFor_PutsTheLogInsideThePluginsOwnDataFolder()
        {
            var path = VrModUpdateLog.PathFor(@"C:\Playnite\ExtensionsData", new Guid("9a8b7c6d-5e4f-4a3b-2c1d-0e9f8a7b6c5d"));

            Assert.That(path, Is.EqualTo(Path.Combine(@"C:\Playnite\ExtensionsData", "9a8b7c6d-5e4f-4a3b-2c1d-0e9f8a7b6c5d", "update.log")),
                "the folder the plugin already owns, and already deletes on uninstall");
        }

        [Test]
        public void PathFor_ReadsAsOneWindowsPathEvenWhenTheHostMixedItsSeparators()
        {
            // A live install showed the log window's header as "...\e4a2f8d1-3b5c-.../update.log" - one
            // slash among backslashes. The path is quoted straight back to the user (the window's header,
            // and "could not delete it - it is <path>"), so it has to read as one Windows path whatever
            // the host happened to report for its data folder.
            var mixed = @"C:\Users\lw\Downloads\Playnite810/ExtensionsData";
            var id = new Guid("e4a2f8d1-3b5c-4e9a-a7d6-8f1c0e2b4a6d");

            var path = VrModUpdateLog.PathFor(mixed, id);

            Assert.That(path, Does.Not.Contain("/"), "no forward slash survives into a path we show a user");
            Assert.That(path, Is.EqualTo(Path.Combine(mixed.Replace('/', '\\'), id.ToString("D"), "update.log")));
            Assert.That(Path.GetFileName(path), Is.EqualTo("update.log"));
        }

        [Test]
        public void PathFor_RefusesAFolderItWasNotGiven()
        {
            Assert.That(() => VrModUpdateLog.PathFor(null, Guid.Empty), Throws.TypeOf<ArgumentException>());
            Assert.That(() => VrModUpdateLog.PathFor("", Guid.Empty), Throws.TypeOf<ArgumentException>());
        }

        #endregion

        #region the shape of one line

        [Test]
        public void FormatLine_WritesTimestampSeverityAndMessage_SeparatedByPipes()
        {
            var line = VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Info, "update check: 1.5.1 is out");

            Assert.That(line, Is.EqualTo("2026-11-30 12:50:42|INFO|update check: 1.5.1 is out"));
        }

        [Test]
        public void FormatLine_NamesTheThreeSeveritiesTheUpdateProcessCanReport()
        {
            Assert.That(LevelOf(VrModUpdateLog.UpdateLogLevel.Info), Is.EqualTo("INFO"));
            Assert.That(LevelOf(VrModUpdateLog.UpdateLogLevel.Warn), Is.EqualTo("WARN"));
            Assert.That(LevelOf(VrModUpdateLog.UpdateLogLevel.Error), Is.EqualTo("ERROR"));
        }

        [Test]
        public void FormatLine_DoesNotLetTheMachineCultureChangeTheStamp()
        {
            // A German or Hungarian install formats dates as 30.11.2026 and uses a comma decimal
            // separator; the file would then sort and grep differently on two machines owned by the
            // same person. The stamp is fixed, so it reads the same everywhere.
            var original = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                Assert.That(VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Info, "x"),
                    Is.EqualTo("2026-11-30 12:50:42|INFO|x"));

                Thread.CurrentThread.CurrentCulture = new CultureInfo("hu-HU");
                Assert.That(VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Info, "x"),
                    Is.EqualTo("2026-11-30 12:50:42|INFO|x"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = original;
            }
        }

        [Test]
        public void FormatLine_KeepsOneEntryOnOneLine_EvenForAnExceptionText()
        {
            // The viewer, the trim and a grep all count on one entry per line. The message that
            // actually arrives here on a failure carries an exception, whose ToString is a wall of
            // lines and stack frames.
            var line = VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Error,
                "download failed: HttpRequestException\n   at System.Net.Http...\n\tat Program.Main()");

            Assert.That(line, Does.Not.Contain("\n"), "a line break would scatter one step over fifty lines");
            Assert.That(line, Does.Not.Contain("\t"));
            Assert.That(line, Does.Not.Contain("  "), "runs of whitespace collapse, so the text stays readable");
            Assert.That(line, Does.Contain("at System.Net.Http... at Program.Main()"));
        }

        [Test]
        public void FormatLine_TruncatesAMessageThatCouldEatTheWholeFile()
        {
            var line = VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Error,
                new string('x', 20_000) + " tail that did not fit");

            var message = line.Substring(line.LastIndexOf('|') + 1);
            Assert.That(message.Length, Is.LessThanOrEqualTo(VrModUpdateLog.MaxMessageChars),
                "one pathological entry must not push every earlier update out of the file");
            Assert.That(message, Does.EndWith("…"), "a cut is shown as a cut, not passed off as the whole message");
        }

        [Test]
        public void FormatLine_WritesADashWhenThereIsNoMessage()
        {
            Assert.That(VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Info, null),
                Is.EqualTo("2026-11-30 12:50:42|INFO|-"));
            Assert.That(VrModUpdateLog.FormatLine(Stamp, VrModUpdateLog.UpdateLogLevel.Info, "   "),
                Is.EqualTo("2026-11-30 12:50:42|INFO|-"),
                "a line with no message reads like a broken writer, so it says it has nothing");
        }

        private static string LevelOf(VrModUpdateLog.UpdateLogLevel level)
        {
            return VrModUpdateLog.FormatLine(Stamp, level, "m").Split('|')[1];
        }

        #endregion

        #region every update extends the same file

        [Test]
        public void Append_CreatesTheFolderAndTheFile_AndWritesOneEntry()
        {
            Assert.That(Directory.Exists(_root), Is.False, "the plugin does not create its data folder for this test");

            Assert.That(VrModUpdateLog.Append(_path, Stamp, VrModUpdateLog.UpdateLogLevel.Info, "update check: up to date"), Is.True);

            Assert.That(File.Exists(_path), Is.True);
            Assert.That(VrModUpdateLog.ReadAll(_path), Is.EqualTo("2026-11-30 12:50:42|INFO|update check: up to date"));
        }

        [Test]
        public void Append_ExtendsTheFileSoALaterUpdateReadsWithTheEarlierOnes()
        {
            // This is the behaviour the user asked about: the log is a history, not the last run.
            // Each entry gets its own timestamp, so the order is visible without reading the text.
            Assert.That(VrModUpdateLog.Append(_path, Stamp, VrModUpdateLog.UpdateLogLevel.Info, "check: 1.5.1 is out"), Is.True);
            Assert.That(VrModUpdateLog.Append(_path, Stamp.AddSeconds(4), VrModUpdateLog.UpdateLogLevel.Info, "downloaded 1.5.1, sha256 verified"), Is.True);
            Assert.That(VrModUpdateLog.Append(_path, Stamp.AddMinutes(2), VrModUpdateLog.UpdateLogLevel.Error, "Playnite did not install 1.5.1"), Is.True);

            var lines = File.ReadAllLines(_path);
            Assert.That(lines.Length, Is.EqualTo(3));
            Assert.That(lines[0], Does.Contain("check: 1.5.1 is out"));
            Assert.That(lines[1], Does.Contain("sha256 verified"));
            Assert.That(lines[2], Does.Contain("Playnite did not install 1.5.1"));
        }

        [Test]
        public void ReadAll_IsEmptyWhenNoUpdateHasBeenAttemptedYet()
        {
            // The normal state on a fresh install: the viewer must be able to say "nothing yet"
            // rather than show an empty box or throw.
            Assert.That(VrModUpdateLog.ReadAll(_path), Is.EqualTo(string.Empty));
            Assert.That(VrModUpdateLog.ReadAll(null), Is.EqualTo(string.Empty));
        }

        [Test]
        public void ReadAll_SurvivesAPathThatIsNotAFile()
        {
            Directory.CreateDirectory(_path);

            Assert.That(VrModUpdateLog.ReadAll(_path), Is.EqualTo(string.Empty),
                "an unreadable log reads as empty; the viewer still opens with its buttons");
        }

        #endregion

        #region the file stays bounded

        [Test]
        public void LinesAfterAppend_KeepsEverythingWhileBothBudgetsHold()
        {
            var existing = new List<string> { "a", "b" };

            var kept = VrModUpdateLog.LinesAfterAppend(existing, "c");

            Assert.That(kept, Is.EquivalentTo(new[] { "a", "b", "c" }).And.Ordered,
                "history is never rewritten while there is room, and stays oldest-first");
        }

        [Test]
        public void LinesAfterAppend_DropsTheOldestWhenTheLineCountIsFull()
        {
            var existing = Enumerable.Range(1, VrModUpdateLog.MaxLinesKept)
                .Select(i => "entry " + i)
                .ToList();

            var kept = VrModUpdateLog.LinesAfterAppend(existing, "newest");

            Assert.That(kept.Count, Is.EqualTo(VrModUpdateLog.MaxLinesKept));
            Assert.That(kept[kept.Count - 1], Is.EqualTo("newest"), "the entry just written is always kept");
            Assert.That(kept[0], Is.EqualTo("entry 2"), "the oldest goes, in order");
        }

        [Test]
        public void LinesAfterAppend_EnforcesTheByteBudgetEvenUnderTheLineCount()
        {
            // The two budgets are independent: a few hundred long entries are under the line count and
            // over the byte cap. Honouring only the line cap here decided nothing at all, and the file
            // then sat over its cap while being rewritten on every append.
            var fatLine = new string('x', 700);
            var existing = Enumerable.Range(1, 400).Select(_ => fatLine).ToList();
            Assert.That(VrModUpdateLog.LinesAfterAppend(existing, fatLine).Count, Is.LessThan(401),
                "the byte cap must be able to cut on its own");

            var kept = VrModUpdateLog.LinesAfterAppend(existing, "newest");
            Assert.That(kept[kept.Count - 1], Is.EqualTo("newest"));
            Assert.That(kept.Count, Is.LessThan(401));
            Assert.That(kept.Sum(l => l.Length + Environment.NewLine.Length),
                Is.LessThanOrEqualTo(VrModUpdateLog.MaxFileBytes + fatLine.Length),
                "at most one entry's worth over the cap, never unbounded");
        }

        [Test]
        public void Append_TrimsTheFileInsteadOfGrowingItForever()
        {
            // Fill past both budgets by appending in a loop, then check the file on disk: bounded in
            // size, still readable, and ending on the entry that triggered the trim.
            var fatLine = new string('y', 700);
            for (var i = 0; i < 420; i++)
                Assert.That(VrModUpdateLog.Append(_path, Stamp.AddSeconds(i), VrModUpdateLog.UpdateLogLevel.Info, fatLine + i), Is.True);

            var bytes = new FileInfo(_path).Length;
            Assert.That(bytes, Is.LessThanOrEqualTo(VrModUpdateLog.MaxFileBytes + 2_000),
                "the log is a bounded window, not a file that grows with every update forever");
            Assert.That(File.ReadLines(_path).Count(), Is.LessThanOrEqualTo(VrModUpdateLog.MaxLinesKept));

            var last = File.ReadAllLines(_path).Last();
            Assert.That(last, Does.Contain(fatLine + 419), "the entry the user just caused survives the trim");
        }

        #endregion

        #region clearing

        [Test]
        public void Clear_RemovesTheLogFileAndNothingElse()
        {
            VrModUpdateLog.Append(_path, Stamp, VrModUpdateLog.UpdateLogLevel.Info, "check: up to date");
            var keep = Path.Combine(_root, "config.json");
            File.WriteAllText(keep, "{}");

            Assert.That(VrModUpdateLog.Clear(_path), Is.True);

            Assert.That(File.Exists(_path), Is.False);
            Assert.That(File.Exists(keep), Is.True, "the plugin's settings are not the log");
            Assert.That(Directory.Exists(_root), Is.True, "the folder stays: it holds settings and any queued package");
        }

        [Test]
        public void Clear_OnAnAlreadyEmptyLogSucceeds()
        {
            Assert.That(VrModUpdateLog.Clear(_path), Is.True, "already deleted is deleted");
            Assert.That(VrModUpdateLog.Clear(null), Is.True);
        }

        #endregion

        #region a log that cannot be written never fails an update

        [Test]
        public void Append_ReportsFailureInsteadOfThrowing()
        {
            // A path whose parent is a regular file cannot hold a log. The update that is being
            // described here must not die because the record of it could not be kept.
            var blocker = Path.Combine(_root, "blocker");
            Directory.CreateDirectory(_root);
            File.WriteAllText(blocker, "not a folder");
            var impossible = Path.Combine(blocker, "sub", "update.log");

            Assert.That(VrModUpdateLog.Append(impossible, Stamp, VrModUpdateLog.UpdateLogLevel.Info, "x"), Is.False);
            Assert.That(VrModUpdateLog.Append(null, Stamp, VrModUpdateLog.UpdateLogLevel.Info, "x"), Is.False);
        }

        #endregion
    }
}
