using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Playnite.SDK;

namespace Playnite.VRMods
{
    /// <summary>
    /// The plugin's update dialog: what version is installed, what the newest published release
    /// is, what changed since the installed one, and one button that downloads that release and
    /// hands it to Playnite's own installer.
    ///
    /// It is opened from exactly two places — the settings page's "Check now" button and the click
    /// on the automatic check's bell notification — so a user who wants to update, and a user whom
    /// the plugin told about an update, end up deciding in the same window.
    ///
    /// Threading: the check and the download run on the thread pool; every change to a control
    /// happens on this window's dispatcher. Closing the window sets <see cref="_abandoned"}, which
    /// stops the window from touching any control afterwards and stops a completed download from
    /// being handed to Playnite — a user who closed the dialog did not ask to install anything.
    /// What it does instead is own the cancellation: both the check and the download run on a token
    /// this window created, so "Cancel" (and closing) stops the request rather than waiting it out,
    /// and the source is disposed once the request has been observed. A download stopped half way
    /// leaves nothing behind — the download's own handler deletes the partial file for any failure,
    /// cancellation included.
    ///
    /// The constructor starts no network request: the caller decides when the check starts
    /// (<see cref="StartCheck"/>). That keeps "construct this dialog" free of a live request, which
    /// is what lets the tests build the real dialog the way the rest of this plugin's dialogs are
    /// tested.
    /// </summary>
    public partial class VrModUpdateDialog : Window
    {
        /// <summary>What the dialog is doing, and therefore what its one action button means.</summary>
        internal enum UpdateState
        {
            /// <summary>The check is running.</summary>
            Checking,

            /// <summary>
            /// The check could not be answered - offline, refused, a fault - or the repository
            /// published nothing to compare against. "Checked, and you already have the newest" is
            /// <see cref="UpToDate"/>, not this; conflating the two would offer "Check again" to a user
            /// who is up to date and never tell him so.
            /// </summary>
            Failed,

            /// <summary>Checked: nothing newer than what is installed.</summary>
            UpToDate,

            /// <summary>Checked: a newer release exists and can be downloaded.</summary>
            UpdateAvailable,

            /// <summary>The package is being downloaded.</summary>
            Downloading,

            /// <summary>The package is complete and being handed to Playnite.</summary>
            Downloaded,
        }

        /// <summary>
        /// Playnite's logger, wrapped so every line this window writes also lands in the plugin's own
        /// update history (<see cref="VrModUpdateLogger"/>). The window's whole job is the update, so
        /// all of its lines belong in that history - and wrapping the logger, rather than adding a
        /// second call at each of the twelve sites, is what stops a line added next month from
        /// forgetting it.
        /// </summary>
        private readonly VrModUpdateLogger Log;

        private readonly string _packageDirectory;

        /// <summary>
        /// Set once the window has closed. Every continuation checks it before touching a control
        /// (a closed window still has a dispatcher, and painting into it is a defect, not a
        /// recovery path) and before handing a downloaded package to Playnite.
        /// </summary>
        private volatile bool _abandoned;

        /// <summary>
        /// The request this window started and has not seen the end of yet — the check or the download.
        /// Cancel stops it; closing stops it too. Disposed when the continuation has observed the
        /// result, which is the only point at which nothing in flight can still hold the token.
        /// </summary>
        private CancellationTokenSource? _request;

        /// <summary>
        /// Set the moment the user cancels, before the request has unwound. Every continuation checks
        /// it: a cancelled request is the user's decision, not a failure to report as one.
        /// </summary>
        private volatile bool _cancelling;

        private UpdateState _state = UpdateState.Checking;
        private VrModReleaseInfo? _update;
        private string? _downloadedPath;

        /// <summary>
        /// Builds the dialog. Nothing is fetched and nothing is decided here: the versions shown
        /// are the local one and a placeholder, and <see cref="StartCheck"/> is what asks GitHub.
        /// </summary>
        /// <param name="packageDirectory">
        /// Directory downloaded packages are written to (the plugin's own data folder). It is
        /// created on demand by the download, not here.
        /// </param>
        public VrModUpdateDialog(string packageDirectory, string? updateLogPath = null)
        {
            _packageDirectory = packageDirectory ?? throw new ArgumentNullException(nameof(packageDirectory));
            Log = new VrModUpdateLogger(LogManager.GetLogger(), updateLogPath);
            InitializeComponent();

            InstalledVersionText.Text = VrModUpdateChecker.FormatVersion(VrModUpdateChecker.InstalledVersion);
            AvailableVersionText.Text = "…";
            StatusText.Text = CheckingMessage;
            ApplyState(UpdateState.Checking);

            // Playnite dims a window that owns a child window and re-evaluates that only for its
            // own WindowBase windows; this is a plain Window, so raise the re-evaluation around
            // open and close the way the other two dialogs do.
            ContentRendered += (s, e) => VrModReviewDialog.NotifyPlayniteChildOwnershipChanged(Owner);
            Closed += (s, e) =>
            {
                // Anything still in flight may finish, but it may no longer paint or install: this
                // window is gone, and so is the user's decision to do anything here. Stopping it is
                // the kinder half: the partial file goes immediately instead of after the rest of the
                // package has been downloaded for nothing.
                _abandoned = true;
                _cancelling = true;
                _request?.Cancel();
                VrModReviewDialog.NotifyPlayniteChildOwnershipChanged(Owner);
            };
        }

        /// <summary>What the status line says while the check runs.</summary>
        internal const string CheckingMessage = "Checking the plugin's releases on GitHub…";

        /// <summary>
        /// Runs the check on a thread pool thread and reports the result on this window's
        /// dispatcher. Safe to call again after a failure — that is what the button's "Check again"
        /// does.
        /// </summary>
        internal void StartCheck()
        {
            if (_abandoned)
                return;

            _update = null;
            var request = BeginRequest();
            AvailableVersionText.Text = "…";
            StatusText.Text = CheckingMessage;
            ChangelogLabel.Visibility = Visibility.Collapsed;
            ChangelogBox.Visibility = Visibility.Collapsed;
            ApplyState(UpdateState.Checking);

            var task = Task.Run(() => VrModUpdateChecker.FetchReleasesAsync(request.Token));
            task.ContinueWith(t => ReportCheck(t, request), TaskScheduler.Default);
        }

        /// <summary>
        /// Continuation of the check: unwraps the task off the UI thread, then applies the result on
        /// it. A check that ended because the window closed is not reported at all — there is
        /// nothing left to paint, and calling it a failure would be inventing an error the user
        /// caused by closing the dialog.
        /// </summary>
        private void ReportCheck(Task<List<VrModReleaseInfo>> task, CancellationTokenSource request)
        {
            List<VrModReleaseInfo>? releases = null;
            string? failure = null;
            try
            {
                releases = task.GetAwaiter().GetResult();
            }
            catch (Exception ex) when (VrModUpdateChecker.IsUpdateRequestFailure(ex))
            {
                if (!_cancelling)
                {
                    failure = ex.Message;
                    Log.Warn($"VRMod: update check failed: {ex.Message}");
                }
            }
            finally
            {
                EndRequest(request);
            }

            if (_abandoned || _cancelling)
                return;

            var captured = releases;
            var capturedFailure = failure;
            if (Dispatcher.CheckAccess())
                ApplyCheckResult(captured, capturedFailure);
            else
                Dispatcher.Invoke(() => ApplyCheckResult(captured, capturedFailure));
        }

        /// <summary>
        /// Presents the check's answer: an error line, "you are up to date", or the newer release
        /// with its changelog. Runs on the UI thread.
        /// </summary>
        private void ApplyCheckResult(List<VrModReleaseInfo>? releases, string? failure)
        {
            if (failure != null)
            {
                _update = null;
                AvailableVersionText.Text = "—";
                SetStatus(failure, error: true);
                ApplyState(UpdateState.Failed);
                return;
            }

            var installed = VrModUpdateChecker.InstalledVersion;
            if (releases == null || releases.Count == 0)
            {
                // "No releases at all" is not an answer about this installation. It means the
                // repository published nothing we can read — which the user should hear as that,
                // not as "you are up to date".
                _update = null;
                AvailableVersionText.Text = "—";
                SetStatus("GitHub published no releases for this plugin, so there is nothing to check against.", error: true);
                ApplyState(UpdateState.Failed);
                Log.Warn("VRMod: update check: GitHub published no release this plugin can read.");
                return;
            }

            var newest = releases[0];
            foreach (var release in releases)
            {
                if (release.Version > newest.Version)
                    newest = release;
            }

            AvailableVersionText.Text = VrModUpdateChecker.FormatVersion(newest.Version);

            var update = VrModUpdateChecker.SelectUpdate(releases, installed);
            if (update == null)
            {
                _update = null;
                SetStatus($"You are up to date — {VrModUpdateChecker.FormatVersion(installed)} is the newest release.", error: false);
                ChangelogLabel.Visibility = Visibility.Collapsed;
                ChangelogBox.Visibility = Visibility.Collapsed;
                ApplyState(UpdateState.UpToDate);
                // A check with nothing to report is still a check that worked, and "did it even run?" is
                // the question a silent success leaves behind. This one was asked by hand: INFO.
                Log.Info($"VRMod: update check: up to date — {VrModUpdateChecker.FormatVersion(installed)} is the newest of {releases.Count} published release(s).");
                return;
            }

            _update = update;
            var since = VrModUpdateChecker.ReleasesSince(releases, installed);
            SetStatus(
                since.Count > 1
                    ? $"{since.Count} releases have come out since {VrModUpdateChecker.FormatVersion(installed)}. Downloading hands the new package to Playnite, which asks before installing."
                    : "Downloading hands the new package to Playnite, which asks before installing.",
                error: false);

            var changelog = VrModUpdateChecker.BuildChangelog(since);
            ChangelogText.Text = string.IsNullOrEmpty(changelog) ? "(no release notes)" : changelog;
            ChangelogLabel.Visibility = Visibility.Visible;
            ChangelogBox.Visibility = Visibility.Visible;
            ApplyState(UpdateState.UpdateAvailable);
            Log.Info($"VRMod: update check: installed {VrModUpdateChecker.FormatVersion(installed)}, newest {VrModUpdateChecker.FormatVersion(newest.Version)}, {since.Count} release(s) to fetch.");
        }

        /// <summary>
        /// The one button, doing whatever the current state means: retry a failed check, retry a
        /// failed hand-off of a package already on disk, or start the download. In every other state
        /// the button is disabled, so this switch has nothing to do.
        /// </summary>
        private void PrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            switch (_state)
            {
                case UpdateState.Failed when _downloadedPath != null:
                    HandOff(_downloadedPath!);
                    break;

                case UpdateState.Failed:
                    StartCheck();
                    break;

                case UpdateState.UpdateAvailable when _update != null:
                    StartDownload(_update!);
                    break;

                default:
                    break;
            }
        }

        /// <summary>Downloads the selected release into the plugin's data directory.</summary>
        private void StartDownload(VrModReleaseInfo release)
        {
            var target = Path.Combine(_packageDirectory, VrModUpdateChecker.BuildPackageFileName(release));
            var request = BeginRequest();
            ApplyState(UpdateState.Downloading);
            SetStatus($"Downloading {VrModUpdateChecker.FormatVersion(release.Version)}…", error: false);

            // Progress<T> posts back to the context it was created on — here, this window's
            // dispatcher — so the caption update below needs no marshaling of its own. The guard is
            // for a report that was already queued when the user cancelled: it must not repaint
            // "Downloading… 60%" over the caption Cancel put there.
            var progress = new Progress<(long BytesRead, long? TotalBytes)>(p =>
            {
                if (_cancelling || _abandoned)
                    return;

                PrimaryButton.Content = DownloadingCaption(p.BytesRead, p.TotalBytes);
            });

            var task = Task.Run(() => VrModUpdateChecker.DownloadPackageAsync(release, target, progress, request.Token));
            task.ContinueWith(t => ReportDownload(t, target, request), TaskScheduler.Default);
        }

        /// <summary>
        /// Continuation of the download: on success the package is handed to Playnite, on failure the
        /// dialog says what failed and the button offers to retry (with the package still on disk, so
        /// a retry does not download again).
        /// </summary>
        private void ReportDownload(Task<string> task, string targetPath, CancellationTokenSource request)
        {
            string? failure = null;
            bool completed = false;
            try
            {
                task.GetAwaiter().GetResult();
                completed = true;
            }
            catch (Exception ex) when (VrModUpdateChecker.IsPackageFailure(ex))
            {
                if (!_cancelling)
                {
                    failure = ex.Message;
                    Log.Warn($"VRMod: update download failed: {ex.Message}");
                }
            }
            finally
            {
                EndRequest(request);
            }

            if (_abandoned || _cancelling)
            {
                // The window closed, or the user pressed Cancel, while the package was coming down. A
                // complete file that nobody will hand to Playnite must not sit in the data folder
                // forever (the startup cleanup keeps the newest package it finds, on purpose, so it
                // would survive): remove it. A partial one is already gone - the download's own
                // handler deletes it whatever the failure was, cancellation included.
                if (completed)
                    TryDeleteUnhanded(targetPath);

                return;
            }

            if (completed)
            {
                _downloadedPath = targetPath;

                // Say what was verified, and say so when there was nothing to verify against. The digest
                // check lives in the checker (where it is testable and where a mismatch throws); this is
                // the sentence the log keeps, because "it downloaded" is not the same claim as "it is the
                // file the release published".
                long bytes = -1;
                try
                {
                    bytes = new FileInfo(targetPath).Length;
                }
                catch (Exception ex) when (VrModUpdateChecker.IsPackageFailure(ex))
                {
                    // The size is nice for the log line; the download already succeeded without it.
                }

                Log.Info(string.IsNullOrEmpty(_update?.PublishedSha256)
                    ? $"VRMod: downloaded {Path.GetFileName(targetPath)} ({bytes} bytes); this release publishes no checksum, so nothing was verified against one."
                    : $"VRMod: downloaded {Path.GetFileName(targetPath)} ({bytes} bytes) and it matches the SHA-256 this release publishes.");
            }

            var capturedFailure = failure;
            if (Dispatcher.CheckAccess())
                FinishDownload(capturedFailure);
            else
                Dispatcher.Invoke(() => FinishDownload(capturedFailure));
        }

        /// <summary>
        /// Removes a package that finished downloading but will never be handed to Playnite. Best
        /// effort: a file that cannot be deleted now is a leftover, not a hazard, and the next
        /// startup's cleanup is the backstop for it.
        /// </summary>
        private static void TryDeleteUnhanded(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { /* nothing more this window can do */ }
            catch (UnauthorizedAccessException) { /* same */ }
        }

        /// <summary>
        /// Removes the packages this folder has outlived, right after a successful hand-off, so the
        /// user does not wait for a restart to get the disk space back. The startup sweep in
        /// <see cref="VrModTagPlugin.CleanupUpdatePackages"/> does the same job for every case this
        /// window cannot see; the two share one rule, which is why neither ever needs a timer.
        ///
        /// The file just handed over has to be named as the one to keep, and that is the reason the
        /// rule takes a kept path at all: handing a package to Playnite only queues it, and the install
        /// on the next start reads this exact path. Deleting it here would leave Playnite logging
        /// "Cannot install extension, file doesn't exists" and the user on the old version, holding a
        /// dialog that told him the update had started.
        ///
        /// Off the UI thread, because the deletions are file operations on a folder this plugin does
        /// not control the health of (a roaming profile on a slow share can hold File.Delete for
        /// seconds), and they are worth nothing to a dialog that is closing anyway. Fully wrapped, so
        /// there is no unobserved task to fault.
        /// </summary>
        private void RemoveSupersededPackages(string keepPath)
        {
            var directory = _packageDirectory;
            Task.Run(() =>
            {
                try
                {
                    var deleted = VrModUpdateChecker.CleanupSupersededPackages(
                        directory, VrModUpdateChecker.InstalledVersion, keepPath);
                    foreach (var path in deleted)
                    {
                        Log.Info($"VRMod: removed an older update package ({Path.GetFileName(path)}).");
                    }
                }
                catch (Exception ex) when (VrModUpdateChecker.IsPackageFailure(ex))
                {
                    Log.Warn($"VRMod: could not remove older update packages: {ex.Message}");
                }
            });
        }

        private void FinishDownload(string? failure)
        {
            if (failure != null)
            {
                _downloadedPath = null;
                SetStatus($"The download failed: {failure}", error: true);
                ApplyState(UpdateState.Failed);
                return;
            }

            HandOff(_downloadedPath!);
        }

        /// <summary>
        /// Hands a completed package to Playnite's installer — the double-click equivalent — and
        /// closes this dialog so Playnite's own prompt is the thing the user reads. If the shell
        /// refused, the dialog stays open with the file path and the button becomes a retry that
        /// does not download again.
        /// </summary>
        private void HandOff(string packagePath)
        {
            ApplyState(UpdateState.Downloaded);
            SetStatus("Downloaded. Playnite will ask you to confirm the update, then to restart.", error: false);

            if (VrModUpdateChecker.TryOpenInstaller(packagePath, out var error))
            {
                Log.Info($"VRMod: handed the update package to Playnite for installation ({Path.GetFileName(packagePath)}).");
                RemoveSupersededPackages(packagePath);
                Close();
                return;
            }

            Log.Warn($"VRMod: could not hand the update package to Playnite: {error}");
            SetStatus(
                $"Playnite did not open the downloaded package ({error}). The file is \"{packagePath}\" — double-click it there, or install it from the releases page.",
                error: true);
            ApplyState(UpdateState.Failed);
        }

        /// <summary>
        /// Opens the releases page in the browser — the escape hatch, and the only button here that
        /// cannot change the installation. A release's own page when the check found one, otherwise
        /// the repository's releases list.
        /// </summary>
        private void ReleasesButton_Click(object sender, RoutedEventArgs e)
        {
            var url = !string.IsNullOrEmpty(_update?.ReleasePageUrl) ? _update!.ReleasePageUrl : VrModUpdateChecker.ReleasesPageUrl;
            if (!WebUrl.TryOpenInDefaultBrowser(url))
                SetStatus($"Your browser did not open \"{url}\".", error: true);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>
        /// Starts a request this window can stop. Cancelling whatever was started before is not a
        /// recovery path — no code here leaves a request running — but it is free, and it means the
        /// window can only ever have one thing in flight.
        /// </summary>
        private CancellationTokenSource BeginRequest()
        {
            _cancelling = false;
            _request?.Cancel();

            var request = new CancellationTokenSource();
            _request = request;
            return request;
        }

        /// <summary>Releases a finished request. Called by the continuation, once nothing holds the token.</summary>
        private void EndRequest(CancellationTokenSource request)
        {
            if (ReferenceEquals(_request, request))
                _request = null;

            request.Dispose();
        }

        /// <summary>
        /// Stops the request in flight and puts the dialog back where it was: the download returns to
        /// "a newer release is available" (the check's answer is still true), the check returns to the
        /// state that offers "Check again". Nothing was installed either way, and the partial file is
        /// the download's own handler's business — it deletes the file for any failure, this included.
        /// </summary>
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            // Flag it before cancelling: the continuation that comes back is a cancellation, and it
            // must not paint "the download failed" over a decision the user made on purpose.
            _cancelling = true;
            _request?.Cancel();

            if (_state == UpdateState.Downloading)
            {
                _downloadedPath = null;
                SetStatus("Cancelled. Nothing was downloaded and nothing was installed.", error: false);
                ApplyState(_update != null ? UpdateState.UpdateAvailable : UpdateState.Failed);
                Log.Info("VRMod: update download cancelled by the user.");
                return;
            }

            SetStatus("Cancelled.", error: false);
            AvailableVersionText.Text = "—";
            ApplyState(UpdateState.Failed);
            Log.Info("VRMod: update check cancelled by the user.");
        }

        /// <summary>
        /// Applies a state to the controls that mean something different in each one: the primary
        /// button's caption and enablement. Text and visibility of the rest is set by whoever caused
        /// the transition, because only they know what just happened.
        /// </summary>
        private void ApplyState(UpdateState state)
        {
            _state = state;
            PrimaryButton.IsEnabled = PrimaryButtonEnabled(state);
            PrimaryButton.Content = PrimaryButtonCaption(state, _update, _downloadedPath != null);
            CancelButton.Visibility = CancelApplies(state) ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// The two states where a request is in flight, and therefore where stopping it means something.
        /// In the others there is nothing to stop: the dialog is showing an answer, not working.
        /// </summary>
        internal static bool CancelApplies(UpdateState state) =>
            state == UpdateState.Checking || state == UpdateState.Downloading;

        /// <summary>
        /// The one button's caption for a state. Always the truth of the moment, which is why the
        /// dialog carries no separate progress label: two places saying what is happening is two
        /// places that can disagree.
        /// </summary>
        internal static string PrimaryButtonCaption(UpdateState state, VrModReleaseInfo? update, bool hasDownloadedPackage)
        {
            switch (state)
            {
                case UpdateState.Checking:
                    return "Checking…";
                case UpdateState.UpToDate:
                    return "Up to date";
                case UpdateState.UpdateAvailable:
                    if (update == null)
                        return "Download update";

                    // The size is asked for once: an earlier draft called FormatSize twice in this
                    // one expression - twice on the null test and again for the text.
                    var size = FormatSize(update.PackageSize);
                    var offer = $"Download {VrModUpdateChecker.FormatVersion(update.Version)}";
                    return size == null ? offer : $"{offer} ({size})";
                case UpdateState.Downloading:
                    return "Downloading…";
                case UpdateState.Downloaded:
                    return "Opening Playnite…";
                default: // Failed
                    return hasDownloadedPackage ? "Try installing again" : "Check again";
            }
        }

        /// <summary>Only the two states that lead somewhere actionable accept a click.</summary>
        internal static bool PrimaryButtonEnabled(UpdateState state) =>
            state == UpdateState.Failed || state == UpdateState.UpdateAvailable;

        /// <summary>The caption while a download runs: percent when the server declared a size, bytes when it did not.</summary>
        internal static string DownloadingCaption(long bytesRead, long? totalBytes)
        {
            if (totalBytes.HasValue && totalBytes.Value > 0)
            {
                // net462 has no Math.Clamp: the percentage is bounded by hand, because a server
                // that declares one size and sends more would otherwise print "Downloading… 118%".
                var percent = (int)Math.Round(bytesRead * 100.0 / totalBytes.Value);
                if (percent < 0) percent = 0;
                if (percent > 100) percent = 100;
                return string.Format(CultureInfo.InvariantCulture, "Downloading… {0}%", percent);
            }

            return string.Format(CultureInfo.InvariantCulture, "Downloading… {0}", FormatSize(bytesRead) ?? "0 KB");
        }

        /// <summary>
        /// A size in the two units that matter at this scale (MB for a package, KB below it), or
        /// null when there is no size to show. Kept to two units rather than a general formatter:
        /// this caption appears next to a version number, and a long unit string pushes it out.
        /// </summary>
        /// <summary>
        /// A size the way a user reads one. Below a megabyte that means kilobytes: the package this
        /// plugin publishes is a couple of megabytes today, but a caption of "Download 1.6.0 (0.0 MB)"
        /// is what rounding a small file to megabytes produces, and it reads like a broken dialog
        /// rather than a small file.
        /// </summary>
        private static string? FormatSize(long? bytes)
        {
            if (!bytes.HasValue || bytes.Value <= 0)
                return null;

            if (bytes.Value < 1024 * 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:N0} KB", bytes.Value / 1024.0);

            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes.Value / (1024.0 * 1024.0));
        }

        /// <summary>
        /// Writes the status line, in the theme's error colour when it is an error. Colour is not
        /// the only signal — the text says what failed — because the theme's error brush is not
        /// guaranteed to exist (a theme that does not define <c>NegativeRatingBrush</c> falls back to
        /// red rather than to invisible text).
        /// </summary>
        private void SetStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.Foreground = ThemeBrush(error ? "NegativeRatingBrush" : "TextBrush", error ? Brushes.Red : Brushes.White);
        }

        /// <summary>
        /// Resolves a Playnite theme brush by key, falling back when the key is unavailable (no
        /// application, or a theme that does not define it — as in a unit test with no theme).
        /// </summary>
        private static Brush ThemeBrush(string key, Brush fallback)
        {
            var app = Application.Current;
            if (app != null && app.TryFindResource(key) is Brush brush)
                return brush;
            return fallback;
        }
    }
}
