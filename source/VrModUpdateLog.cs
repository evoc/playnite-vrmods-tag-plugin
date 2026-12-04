using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Playnite.VRMods
{
    /// <summary>
    /// The plugin's own record of its update attempts: one plain-text file, appended to by every
    /// step of every run, shown by <see cref="VrModUpdateLogView"/> and openable in an editor.
    ///
    /// Why a file of our own, when Playnite already writes every <c>Logger.*</c> line to
    /// <c>extensions.log</c>: that file is shared by every extension, and Playnite alone decides its
    /// level, its ~4 MiB size cap and its two-archive retention (measured on a real instance: one
    /// full scan with debug output writes ~285 KB a minute, so the whole retained window - current
    /// file plus two archives, ~12 MiB - turns over in under an hour, and a whole update run is
    /// about 1 KB of it). Three things the user asks for are therefore impossible there: showing
    /// only the update's own lines, deleting just them, and any promise that they are still there
    /// when he looks. This file is small, ours, bounded by us, and deleted only when he asks.
    ///
    /// What Playnite's log still holds: everything, exactly as before. Every line written here has a
    /// twin there (see <see cref="Record"/>), which is where a developer reads the update story
    /// alongside the rest of the plugin; this file is what the user reads.
    ///
    /// Nothing here throws into the update process - a log that cannot be written is never a reason
    /// to fail an update. The caller gets the failure back as a return value and reports it its own
    /// way (normally to Playnite's log, which is why nothing here logs: it would be logging the
    /// failure to log).
    /// </summary>
    internal static class VrModUpdateLog
    {
        /// <summary>Name of the file inside the plugin's own data folder.</summary>
        internal const string FileName = "update.log";

        /// <summary>
        /// Size the file is allowed to reach before the oldest lines are dropped. Entries are a
        /// short sentence each, so this is room for a few hundred update runs; a real user updates a
        /// handful of times a year and never sees the trim.
        /// </summary>
        internal const int MaxFileBytes = 256 * 1024;

        /// <summary>
        /// How many newest lines survive a trim. A line count as well as a byte count, because the
        /// byte test alone decides the cut in the middle of an unrelated line and can leave the
        /// newest entry with almost nothing before it.
        /// </summary>
        internal const int MaxLinesKept = 500;

        /// <summary>
        /// Longest single entry's message. Every message here is one short sentence about an update
        /// step, but the text can carry an exception, and a pathological one (a nested aggregate with
        /// a full stack trace) could otherwise spend the whole file budget on itself and push out
        /// every earlier update. Truncated with the ellipsis, never dropped.
        /// </summary>
        internal const int MaxMessageChars = 2_000;

        /// <summary>Severity word written into the line. The three the update process can report.</summary>
        internal enum UpdateLogLevel
        {
            /// <summary>Something the user would want to know happened: a check outcome, a verified download, a hand-off.</summary>
            Info,

            /// <summary>Worth noticing but not fatal: a superseded package that could not be removed, a log write that failed.</summary>
            Warn,

            /// <summary>The update did not happen, or did not finish: an unreachable server, a refused checksum, an install that never landed.</summary>
            Error
        }

        /// <summary>
        /// Where the log lives: <c>{ExtensionsDataPath}\{plugin id}\update.log</c> - the folder the
        /// plugin already owns (it holds <c>config.json</c> and the downloaded update packages) and
        /// that an uninstall already removes. Split out as a function so the path rule is testable
        /// without a running Playnite.
        /// </summary>
        internal static string PathFor(string? extensionsDataPath, Guid pluginId)
        {
            if (string.IsNullOrEmpty(extensionsDataPath))
                throw new ArgumentException("No extensions data folder to put the log in.", nameof(extensionsDataPath));

            // GetFullPath on top of Combine, not decoration: a host that hands over its data folder with
            // a "/" in it (one install showed "...\<id>/update.log" in the log window's header) would
            // otherwise pass that mixed path straight through to the file, to the display, and to every
            // message that quotes it. One Windows path out, whatever came in.
            return System.IO.Path.GetFullPath(
                System.IO.Path.Combine(extensionsDataPath, pluginId.ToString("D"), FileName));
        }

        /// <summary>
        /// One log line: local timestamp, severity, message. The caller hands the timestamp in, so
        /// the format is pinned by a test instead of by a wall clock (the suite bans clock-dependent
        /// assertions).
        ///
        /// Local time on purpose: the file is read next to Playnite's <c>extensions.log</c>, which
        /// timestamps in local time too, and "which of these lines came after that one" is the only
        /// question the two files are compared to answer. A UTC stamp here would make that
        /// comparison a subtraction nobody will do while reading a log.
        ///
        /// The message is flattened: tabs and line breaks become spaces. One entry per line is what
        /// lets the viewer, the trim and a grep all work; an exception's stack trace would otherwise
        /// scatter one update step over fifty lines that no longer carry the timestamp.
        /// </summary>
        internal static string FormatLine(DateTime localTime, UpdateLogLevel level, string? message)
        {
            var text = SanitizeMessage(message);
            return localTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + "|" + LevelName(level) + "|" + text;
        }

        /// <summary>
        /// The lines to write out after appending <paramref name="newLine"/> to
        /// <paramref name="existing"/>, within the file budget. Pure over line lists: the byte
        /// policy is here, the file IO is not, so both are testable directly.
        ///
        /// Under budget, the answer is "everything, in order" - history is never rewritten. Over
        /// budget, the newest lines are kept and the oldest go, until **both** budgets hold: the line
        /// cap and the byte cap. They are enforced together on purpose - applying only the line cap
        /// would, for a file of a few long entries, decide nothing at all (400 fat lines are under
        /// 500 but over the byte cap), and the file would then be rewritten to identical contents on
        /// every append forever, over the cap and paying the write each time.
        ///
        /// The newest entry is kept even when it alone exceeds the byte cap: dropping the line the
        /// user just caused would be the worse failure, and one entry cannot be big enough to matter
        /// (see <see cref="MaxMessageChars"/>).
        /// </summary>
        internal static IReadOnlyList<string> LinesAfterAppend(IReadOnlyList<string>? existing, string newLine)
        {
            var all = new List<string>((existing?.Count ?? 0) + 1);
            if (existing != null)
                all.AddRange(existing);
            all.Add(newLine);

            if (EstimateBytes(all) <= MaxFileBytes && all.Count <= MaxLinesKept)
                return all;

            // Count backwards from the newest entry: the recent updates are the ones worth reading,
            // and what is dropped was readable while it mattered. Walking back (rather than cutting
            // a fixed head off) is what lets the byte cap decide the cut point inside the line cap.
            var kept = 0;
            long bytes = 0;
            for (var i = all.Count - 1; i >= 0; i--)
            {
                if (kept >= MaxLinesKept)
                    break;

                var lineBytes = all[i].Length + Environment.NewLine.Length;
                if (kept > 0 && bytes + lineBytes > MaxFileBytes)
                    break;

                bytes += lineBytes;
                kept++;
            }

            // Chronological order is preserved: the tail of the list is still oldest-first.
            return all.GetRange(all.Count - kept, kept);
        }

        /// <summary>
        /// Appends one entry to the file at <paramref name="path"/>, creating the folder and the
        /// file when neither exists yet, and trimming to the budget when the new line would not fit.
        /// Returns false when the entry could not be written (never throws).
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Writing the plugin's own log must never be able to fail the update it describes; the caller reports the false.")]
        internal static bool Append(string? path, DateTime localTime, UpdateLogLevel level, string? message)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            var line = FormatLine(localTime, level, message);
            try
            {
                var directory = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                var existing = ReadLines(path);

                // The cheap path first: under budget, one append, no rewrite of anything already there.
                if (existing.Count == 0 || FitsWithinBudget(existing, line))
                {
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                    return true;
                }

                var kept = LinesAfterAppend(existing, line);
                if (kept.Count == 0)
                    return false;

                WriteLines(path!, kept);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Everything in the log, oldest first, as one string for the viewer to show. Empty string
        /// when there is no log yet - which is the normal state until an update has been attempted,
        /// and the viewer says so rather than showing a blank box. Never throws: an unreadable file
        /// reads as empty, and the viewer's own buttons still work.
        /// </summary>
        internal static string ReadAll(string? path)
        {
            return string.Join(Environment.NewLine, ReadLines(path));
        }

        /// <summary>
        /// Deletes the log: the file only, and only this path. The folder stays (it holds
        /// <c>config.json</c> and any queued package). Returns false when the file could not be
        /// removed. A missing file counts as success - the log is already as deleted as it can be.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Deleting a log the user asked to delete is best-effort; the viewer turns the false into a message.")]
        internal static bool Clear(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return true;

                File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Reads the file as lines, tolerating a file that is missing or momentarily locked (another
        /// process reading it right after we wrote it). Empty list means "nothing to show".
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "An unreadable log reads as empty by design: the viewer still opens with its buttons, and the update path never learns about it. Which IO error occurred cannot change any of those answers.")]
        private static List<string> ReadLines(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return new List<string>();

                // FileShare.ReadWrite: the viewer may be holding the file open while the update path
                // appends, and neither side should make the other fail.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var lines = new List<string>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length > 0)
                            lines.Add(line);
                    }

                    return lines;
                }
            }
            catch
            {
                return new List<string>();
            }
        }

        /// <summary>
        /// Rewrites the whole file (the trim path). Written to a temporary file in the same folder
        /// first and moved over the original, so a crash between the two leaves the old log intact
        /// instead of a truncated one: losing history is the exact thing the budget must not do to
        /// the newest entries.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "The only cleanup here is the temporary file the trim wrote; a leftover costs kilobytes, and throwing it at the update that was being logged would be worse.")]
        private static void WriteLines(string path, IReadOnlyList<string> lines)
        {
            var temp = path + ".trim";
            try
            {
                File.WriteAllLines(temp, lines, Encoding.UTF8);
                File.Copy(temp, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch
                {
                    // A leftover temporary file costs a few kilobytes. Deleting the log it came from
                    // would be worse than the leftover.
                }
            }
        }

        /// <summary>
        /// True when appending <paramref name="line"/> to <paramref name="existing"/> stays inside
        /// both the byte budget and the line budget (checked separately, for the reason stated on
        /// <see cref="MaxLinesKept"/>).
        /// </summary>
        private static bool FitsWithinBudget(IReadOnlyList<string> existing, string line)
        {
            if (existing.Count + 1 > MaxLinesKept)
                return false;

            return EstimateBytes(existing) + line.Length + Environment.NewLine.Length <= MaxFileBytes;
        }

        /// <summary>
        /// Approximate size of the lines on disk: characters plus one line break each. UTF-8 could
        /// make a non-ASCII message larger than its character count, so this is a floor, not an
        /// exact size - which is the right direction for a budget (the file can be marginally over
        /// the cap, never meaningfully under it, and nothing reads the size for a decision).
        /// </summary>
        private static long EstimateBytes(IReadOnlyList<string> lines)
        {
            long total = 0;
            foreach (var line in lines)
            {
                total += line.Length + Environment.NewLine.Length;
                if (total > MaxFileBytes)
                    return total;     // callers only compare against the cap; no need to keep summing
            }

            return total;
        }

        /// <summary>The severity word for a level, as it appears in the file.</summary>
        private static string LevelName(UpdateLogLevel level)
        {
            switch (level)
            {
                case UpdateLogLevel.Warn: return "WARN";
                case UpdateLogLevel.Error: return "ERROR";
                default: return "INFO";
            }
        }

        /// <summary>
        /// Collapses whitespace runs to single spaces and cuts the message to
        /// <see cref="MaxMessageChars"/> (with an ellipsis, so a cut is visible rather than silent).
        /// Null and empty become a dash, because a line with no message reads like a broken writer.
        /// </summary>
        private static string SanitizeMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return "-";

            // Guarded above; the net462 reference assemblies carry no NotNullWhen annotation on
            // IsNullOrWhiteSpace, so the compiler cannot see what the guard did (same reason
            // VrModUpdateChecker.cs writes url!.Length after its own guard).
            var entry = message!;
            var sb = new StringBuilder(entry.Length);
            var previousWasSpace = false;
            foreach (var ch in entry)
            {
                var isSpace = char.IsWhiteSpace(ch);
                if (!isSpace)
                    sb.Append(ch);
                else if (!previousWasSpace && sb.Length > 0)
                    sb.Append(' ');

                previousWasSpace = isSpace;
            }

            var text = sb.ToString().TrimEnd();
            if (text.Length == 0)
                return "-";

            return text.Length <= MaxMessageChars
                ? text
                : text.Substring(0, MaxMessageChars - 1).TrimEnd() + "…";
        }
    }
}
