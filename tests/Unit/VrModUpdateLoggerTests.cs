using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Playnite.VRMods;

namespace Playnite.VRMods.Tests.Unit
{
    /// <summary>
    /// What the plugin decides, and what it records, about the update it could not watch happen.
    ///
    /// Playnite applies the install queue while the plugin's process is stopped, so at the next start
    /// the only evidence is the files left in the package folder. These tests pin the reading of that
    /// evidence (landed / still waiting / nothing to say) and the logger wrapper that copies the
    /// update dialog's lines into the plugin's own log while Playnite's log keeps them too.
    /// </summary>
    [TestFixture]
    public class VrModUpdateLoggerTests
    {
        #region the startup outcome, read from the leftover packages

        [Test]
        public void ClassifyUpdateRun_SaysNothingWhenNoPackageIsLeft()
        {
            Assert.That(VrModTagPlugin.ClassifyUpdateRun(new Version(1, 5, 1), new List<Version>()),
                Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.NothingToReport),
                "every ordinary start runs this code, and on most of them it has nothing to say");

            Assert.That(VrModTagPlugin.ClassifyUpdateRun(new Version(1, 5, 1), null),
                Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.NothingToReport));
        }

        [Test]
        public void ClassifyUpdateRun_CallsAPackageOfTheRunningVersionALandedUpdate()
        {
            var outcome = VrModTagPlugin.ClassifyUpdateRun(new Version(1, 5, 1), new List<Version> { new Version(1, 5, 1) });

            Assert.That(outcome, Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.Landed),
                "the package Playnite installed from is still on disk, and this is the first run of the version it carried");
        }

        [Test]
        public void ClassifyUpdateRun_CallsANewerPackageThanTheRunningVersionStillWaiting()
        {
            var outcome = VrModTagPlugin.ClassifyUpdateRun(new Version(1, 5, 1), new List<Version> { new Version(1, 6, 0) });

            Assert.That(outcome, Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.StillWaiting),
                "the download finished and was queued, but Playnite is not running it - declined restart, or the installer refused it");
        }

        [Test]
        public void ClassifyUpdateRun_IgnoresLeftoversOlderThanTheRunningVersion()
        {
            var outcome = VrModTagPlugin.ClassifyUpdateRun(new Version(1, 5, 1), new List<Version> { new Version(1, 2, 0) });

            Assert.That(outcome, Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.NothingToReport),
                "an old package nobody deleted is disk space, not an outcome to report");
        }

        [Test]
        public void ClassifyUpdateRun_PrefersGoodNewsWhenBothALandedAndANewerPackageAreLeft()
        {
            // The question at startup is "did my update happen". Answering it with "still waiting"
            // because a second, newer download also happens to be on disk would be the wrong answer
            // to the question actually asked.
            var outcome = VrModTagPlugin.ClassifyUpdateRun(
                new Version(1, 5, 1),
                new List<Version> { new Version(1, 6, 0), new Version(1, 5, 1) });

            Assert.That(outcome, Is.EqualTo(VrModTagPlugin.UpdateRunOutcome.Landed));
        }

        #endregion

        #region the logger wrapper: Playnite's log keeps everything, ours keeps the update story

        private string _root = null!;
        private string _path = null!;
        private RecordingLogger _inner = null!;
        private VrModUpdateLogger _logger = null!;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "vrmod-updatelogger-" + Guid.NewGuid().ToString("N"));
            _path = VrModUpdateLog.PathFor(_root, Guid.Empty);
            _inner = new RecordingLogger();
            _logger = new VrModUpdateLogger(_inner, _path);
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

        [Test]
        public void VrModUpdateLogger_PassesEveryLevelOnToPlaynitesLog()
        {
            _logger.Info("i");
            _logger.Debug("d");
            _logger.Trace("t");
            _logger.Warn("w");
            _logger.Error("e");

            Assert.That(_inner.Calls, Is.EqualTo(new[] { "INFO i", "DEBUG d", "TRACE t", "WARN w", "ERROR e" }),
                "wrapping must not lose or reorder a single line Playnite already recorded");
        }

        [Test]
        public void VrModUpdateLogger_CopiesInfoWarnAndErrorIntoTheUpdateLog()
        {
            _logger.Info("update check: 1.5.1 is out");
            _logger.Warn("could not remove an older package");
            _logger.Error("download failed: refused checksum");

            var lines = File.ReadAllLines(_path);
            Assert.That(lines.Length, Is.EqualTo(3));
            Assert.That(lines[0], Does.EndWith("|INFO|update check: 1.5.1 is out"));
            Assert.That(lines[1], Does.EndWith("|WARN|could not remove an older package"));
            Assert.That(lines[2], Does.EndWith("|ERROR|download failed: refused checksum"));
        }

        [Test]
        public void VrModUpdateLogger_DropsOurOwnNameFromTheUpdateLogButNotFromPlaynites()
        {
            // Playnite's log is shared by every extension, so our lines there say whose they are. This file
            // is ours alone, where the prefix carried no information - and it was only on some of them:
            // what the update window logged arrived prefixed, what the plugin logged itself did not, so one
            // file read two ways (seen in a live log on 2026-12-04).
            _logger.Info("VRMod: update check: installed 1.6.0, newest 1.7.0, 1 release(s) to fetch.");
            _logger.Warn("VRMod: could not reach GitHub.");
            _logger.Info("the update to 1.7.0 has landed");

            var lines = File.ReadAllLines(_path);
            Assert.That(lines.Length, Is.EqualTo(3));
            Assert.That(lines[0], Does.EndWith("|INFO|update check: installed 1.6.0, newest 1.7.0, 1 release(s) to fetch."));
            Assert.That(lines[1], Does.EndWith("|WARN|could not reach GitHub."));
            Assert.That(lines[2], Does.EndWith("|INFO|the update to 1.7.0 has landed"),
                "a line that never carried the name is left exactly as it is");
            Assert.That(lines[0], Does.Not.Contain("VRMod: "));
            Assert.That(lines[1], Does.Not.Contain("VRMod: "));

            Assert.That(_inner.Calls, Is.EqualTo(new[]
            {
                "INFO VRMod: update check: installed 1.6.0, newest 1.7.0, 1 release(s) to fetch.",
                "WARN VRMod: could not reach GitHub.",
                "INFO the update to 1.7.0 has landed"
            }), "Playnite receives every line exactly as it was logged - the strip is only for our file");
        }

        [Test]
        public void VrModUpdateLogger_KeepsDebugAndTraceOutOfTheUsersUpdateHistory()
        {
            // The whole reason the shared log is unreadable is per-game debug chatter from a scan;
            // copying it here would recreate that problem in the file meant to be free of it.
            _logger.Info("update check done");
            for (var i = 0; i < 200; i++)
            {
                _logger.Debug("matcher chatter " + i);
                _logger.Trace("trace chatter " + i);
            }

            Assert.That(File.ReadAllLines(_path).Length, Is.EqualTo(1), "only the update story survives");
        }

        [Test]
        public void VrModUpdateLogger_PutsAnExceptionOnTheSameEntryAsItsMessage()
        {
            _logger.Error(new InvalidOperationException("stream closed"), "update download failed");

            var line = File.ReadAllText(_path);
            Assert.That(line, Does.Contain("update download failed"));
            Assert.That(line, Does.Contain("stream closed"), "the cause belongs with the sentence it explains");
            Assert.That(line.TrimEnd().Split('\n').Length, Is.EqualTo(1),
                "and still one entry per line, which is what the viewer and the trim count on");
        }

        [Test]
        public void VrModUpdateLogger_WritesNothingWhenThereIsNoLogToWriteButStillLogsToPlaynite()
        {
            var inner = new RecordingLogger();
            var logger = new VrModUpdateLogger(inner, null);

            logger.Info("something happened");

            Assert.That(inner.Calls, Is.EquivalentTo(new[] { "INFO something happened" }),
                "Playnite's log is never the thing that suffers");
        }

        [Test]
        public void VrModUpdateLogger_NeverThrowsWhenTheLogCannotBeWritten()
        {
            // A log path inside a regular file can never be written. The update that is being
            // described must survive that.
            Directory.CreateDirectory(_root);
            var blocker = Path.Combine(_root, "blocker");
            File.WriteAllText(blocker, "not a folder");
            var logger = new VrModUpdateLogger(_inner, Path.Combine(blocker, "sub", "update.log"));

            Assert.That(() => logger.Info("carried on regardless"), Throws.Nothing);
            Assert.That(_inner.Calls, Is.EquivalentTo(new[] { "INFO carried on regardless" }));
        }

        /// <summary>Records what it was asked to log, so "everything still reaches Playnite" is a fact.</summary>
        private sealed class RecordingLogger : Playnite.SDK.ILogger
        {
            public List<string> Calls { get; } = new List<string>();

            public void Info(string message) => Calls.Add("INFO " + message);
            public void Info(Exception exception, string message) => Calls.Add("INFO " + message + " / " + exception.Message);
            public void Debug(string message) => Calls.Add("DEBUG " + message);
            public void Debug(Exception exception, string message) => Calls.Add("DEBUG " + message + " / " + exception.Message);
            public void Warn(string message) => Calls.Add("WARN " + message);
            public void Warn(Exception exception, string message) => Calls.Add("WARN " + message + " / " + exception.Message);
            public void Error(string message) => Calls.Add("ERROR " + message);
            public void Error(Exception exception, string message) => Calls.Add("ERROR " + message + " / " + exception.Message);
            public void Trace(string message) => Calls.Add("TRACE " + message);
            public void Trace(Exception exception, string message) => Calls.Add("TRACE " + message + " / " + exception.Message);
        }

        #endregion
    }
}
