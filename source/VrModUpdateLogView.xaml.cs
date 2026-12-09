using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using Playnite.SDK;

namespace Playnite.VRMods
{
    /// <summary>
    /// The window that shows <see cref="VrModUpdateLog"/>: the plugin's own update history, with the
    /// four things a user wants to do with it - read, copy, open in his own editor, delete.
    ///
    /// Why this file and not Playnite's <c>extensions.log</c> is written out on the XAML side and on
    /// <see cref="VrModUpdateLog"/>: the shared log holds every extension's lines and Playnite rotates
    /// it on its own schedule, so it cannot be shown filtered, cannot be deleted by us, and cannot be
    /// promised to still contain anything.
    ///
    /// Every string here is set from the code-behind; the XAML holds shapes and their empty state, like
    /// the plugin's other dialogs. Nothing is hardcoded in colour or font - the chrome and the text
    /// styles resolve from the active Playnite theme.
    /// </summary>
    public partial class VrModUpdateLogView : Window
    {
        /// <summary>
        /// How many times a clipboard write is attempted. The Windows clipboard is owned by whichever
        /// process grabbed it last, and a clipboard manager or a remote-session agent can hold it for a
        /// moment while the user clicks; one attempt turns a transient collision into a reported
        /// failure for no reason. The wait between attempts doubles (see <see cref="ClipboardRetryDelayMs"/>):
        /// a holder that owns the clipboard for half a second is the common case, and three fixed 60 ms
        /// tries all landed inside the same held window on the machine where the suite failed 5 runs out
        /// of 5.
        /// </summary>
        internal const int ClipboardAttempts = 5;

        /// <summary>
        /// Base wait between clipboard attempts in milliseconds; each attempt waits double the previous
        /// (60, 120, 240, 480), so the worst case is under a second - a user-initiated modal action can
        /// afford it, and the waits stay on the UI thread the clipboard needs.
        /// </summary>
        internal const int ClipboardRetryDelayMs = 60;

        private readonly string? _logPath;

        /// <summary>
        /// <param name="logPath">The log to show, normally <see cref="VrModTagPlugin.UpdateLogPath"/>;
        /// null means the plugin could not work out where it lives, and the window says so with its
        /// buttons disabled rather than showing an empty box as if nothing had happened.</param>
        /// </summary>
        public VrModUpdateLogView(string? logPath)
        {
            _logPath = logPath;
            InitializeComponent();
            LoadLog();

            // Playnite dims a window that owns a child window (HasChildWindow -> Opacity 0.4) and
            // re-evaluates that only for its own WindowBase windows. This is a plain Window, so the
            // re-evaluation has to be raised around open and close the way the other three dialogs
            // do (see VrModReviewDialog.NotifyPlayniteChildOwnershipChanged). The close half is the
            // one that matters: leave it out and a dim set while this window was open sticks - the
            // Add-ons window behind goes grey and stays grey, still answering the mouse, looking dead
            // to the user. That is what the live run caught.
            ContentRendered += (s, e) => VrModReviewDialog.NotifyPlayniteChildOwnershipChanged(Owner);
            Closed += (s, e) => VrModReviewDialog.NotifyPlayniteChildOwnershipChanged(Owner);
        }

        /// <summary>
        /// Reads the file and fills the window: the path in the header line, the entries in the body
        /// (scrolled to the newest, because that is what he just did), and the buttons enabled only
        /// where they can do something. Called once at open - this is not a tail, and the log does not
        /// change while the window is open (the update path that writes it is finished by then).
        /// </summary>
        private void LoadLog()
        {
            var text = VrModUpdateLog.ReadAll(_logPath);

            if (string.IsNullOrEmpty(_logPath))
            {
                PathText.Text = "The plugin's data folder is not available.";
                StatusText.Text = "Nothing to show.";
                SetActionsEnabled(false);
                return;
            }

            // Shown as a path, so the user can see which file the buttons act on - and paste it into
            // a support message without opening the editor first.
            PathText.Text = _logPath;

            if (text.Length == 0)
            {
                LogText.Text = "No update has been attempted yet, so there is nothing logged. "
                    + "Entries appear here after a plugin update check, a download, or a hand-off to Playnite.";
                StatusText.Text = "";
                SetActionsEnabled(false);
                return;
            }

            LogText.Text = text;
            var shown = EntryCount(text);
            StatusText.Text = shown + " " + EntryWord(shown) + ", newest last.";

            // Newest last is the file's order; the caret goes to the end so the window opens on what
            // just happened rather than on the oldest entry in the file.
            LogText.CaretIndex = LogText.Text.Length;
            LogText.ScrollToEnd();
            SetActionsEnabled(true);
        }

        /// <summary>
        /// Presents a log that now holds nothing, and says what emptied it. Both routes to that state -
        /// opening a log that was never written, and deleting one - take their body from
        /// <see cref="LoadLog"/> and differ only in the status line. The delete path used to blank the
        /// body instead, so one screen state read two different ways, and the blank one explained
        /// nothing. Internal so a test can pin the shared presentation without driving the confirm
        /// dialog that stands in front of it.
        /// </summary>
        internal void ShowEmptyLog(string status)
        {
            LoadLog();
            StatusText.Text = status;
        }

        /// <summary>
        /// Copy: the whole log, verified. The claim "copied" is only made after the text is read back
        /// out of the clipboard and compared - the Windows clipboard belongs to whoever holds it, and
        /// a write can fail (or land somewhere else) while the call returns without error. A user who
        /// is told "copied" and then pastes an empty box has lost more trust than he gained from a
        /// quiet failure.
        /// </summary>
        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            var text = VrModUpdateLog.ReadAll(_logPath);
            if (text.Length == 0)
            {
                StatusText.Text = "There is nothing in the log to copy.";
                return;
            }

            if (TryCopyToClipboard(text, out var reason))
            {
                var copied = EntryCount(text);
                StatusText.Text = "Copied " + copied + " " + EntryWord(copied) + " to the clipboard.";
                return;
            }

            StatusText.Text = "Could not copy (" + reason + "). Select the text and press Ctrl+C instead.";
        }

        /// <summary>
        /// Opens the log with whatever the machine has for the file, through the shell (so it is the
        /// user's own chosen editor, not ours). The path is the plugin's own file derived from
        /// Playnite's data folder, never text from the log or from a source site - which is what makes
        /// shell execution acceptable here where <see cref="WebUrl"/> refuses it for scraped links.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "The shell fails in ways that cannot be enumerated here - no handler for the extension, access denied, the editor refusing, DDE oddities from a third-party text editor - and all of them get the same answer: say so in the user's words and give him the path. Narrowing the filter would turn one of them into an unhandled exception inside a button click.")]
        private void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_logPath) || !File.Exists(_logPath))
            {
                StatusText.Text = "There is no log file to open yet.";
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _logPath,
                    UseShellExecute = true
                });
                StatusText.Text = "Opened in your default text editor.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not open it (" + ex.Message + "). The file is " + _logPath;
            }
        }

        /// <summary>
        /// Deletes the log - after asking, and only ours. Nothing here touches Playnite's
        /// <c>extensions.log</c>: it belongs to every extension at once, and a "clear the log" button
        /// that quietly deleted other plugins' history would be a defect with a friendly label.
        /// <para>
        /// The asking arrives as <paramref name="confirm"/>, so the whole path - nothing to do, refused,
        /// the file held open, success - is reachable from a test without a Playnite host standing up a
        /// modal dialog. That is what lets the success case be pinned by behaviour rather than by reading
        /// the handler.
        /// </para>
        /// </summary>
        /// <param name="confirm">Asked how many entries are about to go; returns whether to go ahead.</param>
        /// <returns>True when the log was emptied.</returns>
        internal bool DeleteLog(Func<int, bool> confirm)
        {
            if (string.IsNullOrEmpty(_logPath))
                return false;

            var text = VrModUpdateLog.ReadAll(_logPath);
            if (text.Length == 0)
            {
                StatusText.Text = "The log is already empty.";
                return false;
            }

            if (!confirm(EntryCount(text)))
                return false;

            if (!VrModUpdateLog.Clear(_logPath))
            {
                StatusText.Text = "Could not delete it - something has the file open. It is " + _logPath;
                return false;
            }

            ShowEmptyLog("Log deleted.");
            return true;
        }

        /// <summary>Asks in Playnite's dialog, and only deletes on an unambiguous Yes.</summary>
        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            DeleteLog(held =>
                API.Instance.Dialogs.ShowMessage(
                    "Delete the VRMod Tags update log?\n\nIt holds " + held
                    + " " + EntryWord(held) + " and this cannot be undone. Playnite's own log is not touched.",
                    "VRMod Tags: update log", MessageBoxButton.YesNo, MessageBoxImage.Question)
                == MessageBoxResult.Yes);
        }

        /// <summary>Closes the window (the title bar's close button, themed like the other dialogs).</summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>
        /// Enables the three actions together. They all act on the file's contents, so "there is
        /// nothing to act on" is one answer rather than three separate checks that could disagree.
        /// </summary>
        private void SetActionsEnabled(bool enabled)
        {
            CopyButton.IsEnabled = enabled;
            OpenButton.IsEnabled = enabled;
            DeleteButton.IsEnabled = enabled;
        }

        /// <summary>
        /// Writes <paramref name="text"/> to the clipboard and proves it landed: the text is read back
        /// and compared before the call reports success. Retries the whole write-read pair
        /// <see cref="ClipboardAttempts"/> times, because the clipboard is another process's property
        /// and a momentary hold is routine.
        ///
        /// Must be called on an STA thread - WPF's clipboard is COM-backed and throws on any other,
        /// which is why the check is explicit: the button click arrives on the UI thread, and a
        /// background caller should fail with this reason rather than with a COM exception it has to
        /// decode.
        /// </summary>
        /// <param name="text">What to put on the clipboard.</param>
        /// <param name="failureReason">Why it did not work, in words for the window's status line.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "The clipboard fails as a COM exception when another process holds it, as an out-of-memory on a large text, or as a lost owner mid-write; each attempt already captures its message, retries, and reports the outcome to the user. No caller could act differently on any of the three.")]
        internal static bool TryCopyToClipboard(string text, out string failureReason)
        {
            failureReason = "";

            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                failureReason = "not on the UI thread";
                return false;
            }

            var reason = "";
            for (var attempt = 1; attempt <= ClipboardAttempts; attempt++)
            {
                try
                {
                    Clipboard.Clear();
                    if (!string.IsNullOrEmpty(text))
                        Clipboard.SetText(text, TextDataFormat.UnicodeText);

                    // The proof: what the clipboard holds now, read back from it, not what we asked it
                    // to hold. An empty copy is verified the same way - by the clipboard holding no
                    // text - so the method never claims an outcome it has not observed.
                    var holds = Clipboard.ContainsText(TextDataFormat.UnicodeText)
                        ? Clipboard.GetText(TextDataFormat.UnicodeText)
                        : string.Empty;

                    if (string.Equals(holds, text ?? string.Empty, StringComparison.Ordinal))
                        return true;

                    reason = "it read back different text";
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                }

                if (attempt < ClipboardAttempts)
                    Thread.Sleep(ClipboardRetryDelayMs * (1 << (attempt - 1)));
            }

            failureReason = reason;
            return false;
        }

        /// <summary>
        /// How many entries the text holds - one per line, which is the guarantee
        /// <see cref="VrModUpdateLog.FormatLine"/> makes by flattening every message onto a single
        /// line. Counted as lines with content, so a trailing break does not announce an entry
        /// that is not there.
        /// </summary>
        private static int EntryCount(string text)
        {
            var count = 0;
            foreach (var line in text.Split('\n'))
            {
                if (line.Trim().Length > 0)
                    count++;
            }

            return count;
        }

        /// <summary>
        /// "entry" or "entries" for a count, so the status line says "1 entry" instead of "1 entries".
        /// The rest of the plugin gets away with the parenthetical house style ("375 game(s) tagged")
        /// because it writes into a log; these three strings are read straight off the window, where
        /// "1 entry(ies)" would look like a bug rather than a hedge. Zero takes the plural, which is
        /// how English counts it, and the empty log never reaches this line anyway - LoadLog shows its
        /// own message when there is nothing to show.
        /// </summary>
        internal static string EntryWord(int count)
        {
            return count == 1 ? "entry" : "entries";
        }
    }
}
