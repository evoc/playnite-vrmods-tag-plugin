using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;

namespace Playnite.VRMods
{
    /// <summary>
    /// ViewModel for the plugin settings UI.
    ///
    /// This class bridges the data model (VrModTagSettings) and the XAML settings view.
    /// It implements Playnite's ISettings interface, which requires:
    /// - BeginEdit(): Creates a working copy of settings for editing
    /// - CancelEdit(): Restores the working copy to the saved state
    /// - EndEdit(): Saves the working copy and persists to disk
    /// - VerifySettings(): Validates settings before saving
    ///
    /// The ViewModel also manages:
    /// - Source rows (merged enable checkbox + website link + scan status, bound to settings UI)
    /// - Decision counters (the Accepted count feeds the "Games with VR mods" statistic)
    /// - Command for scanning now
    ///
    /// Settings changes trigger:
    /// - CacheDurationMinutes: Logs the new value (cache uses it on next fetch)
    /// - ScanIntervalMinutes: Restarts the scheduled scan timer
    /// - EnableRototRobot/EnableFlat2VR/EnableUeVR: Syncs to registry and refreshes cache
    /// </summary>
    public class VrModSettingsViewModel : ObservableObject, ISettings
    {
        private static readonly ILogger Logger = LogManager.GetLogger();
        private readonly VrModTagPlugin _plugin;
        private readonly VrModSourceRegistry _registry;
        private VrModTagSettings? _editingClone;
        private readonly object _scanLock = new();
        private bool _isScanning;

        private VrModTagSettings _settings = null!;
        /// <summary>
        /// Current settings data.
        /// Set in BeginEdit(), EndEdit(), and CancelEdit().
        /// Property change events trigger source row updates.
        /// </summary>
        public VrModTagSettings Settings
        {
            get => _settings;
            set
            {
                if (_settings != null)
                    _settings.PropertyChanged -= OnSettingsPropertyChanged;
                if (value != null)
                {
#pragma warning disable CS8601 // Possible null reference assignment (SDK ObservableObject generic ref parameter)
                    SetValue(ref _settings, value);
#pragma warning restore CS8601
                    _settings!.PropertyChanged += OnSettingsPropertyChanged;
                    UpdateSourceRows();
                }
            }
        }

        /// <summary>
        /// True while a scan is in progress: this view model's own scan, or any scan holding the
        /// service's single-scan gate (menu, startup, scheduled). The settings UI disables its
        /// scan commands on this and shows <see cref="ScanStateText"/> while it is true, so a
        /// background scan is visible and cannot be doubled.
        /// </summary>
        public bool IsScanning => _isScanning || _plugin.TagService.IsScanRunning;

        /// <summary>
        /// "Scanning…" while <see cref="IsScanning"/>, empty otherwise: bound beside the scan
        /// buttons so a running background scan is visible without opening anything.
        /// </summary>
        public string ScanStateText => IsScanning ? "Scanning…" : string.Empty;

        /// <summary>
        /// One row per registered source (bound to the settings UI).
        /// Each row merges the enable checkbox, a clickable website link, and the
        /// last scan status for that source.
        /// </summary>
        public ObservableCollection<VrModSourceRowViewModel> SourceRows { get; } = new();

        private int _acceptedCount;

        /// <summary>
        /// Number of Accepted decisions — the games currently tagged with a VR mod.
        /// Drives the "Games with VR mods" statistic.
        /// </summary>
        public int AcceptedCount
        {
            get => _acceptedCount;
            private set => SetValue(ref _acceptedCount, value);
        }

        /// <summary>
        /// Number of listings the user blocked with "Block this mod".
        /// Drives the blocked statistic beside "Games with VR mods". Counts stored blocks, not entries -
        /// a blocked listing is still listed by its source, so this number and <see cref="AcceptedCount"/>
        /// measure different things and are not two halves of a total.
        /// </summary>
        public int BlockedCount
        {
            get => _blockedCount;
            private set => SetValue(ref _blockedCount, value);
        }

        private int _blockedCount;

        /// <summary>
        /// Command for the "Full Scan" button: runs a full scan with no dialog. It writes what the
        /// stored decisions say (accepted tagged, rejected left alone) and never writes the matches the
        /// scan just found; a pairing the user never decided is held for the review dialog. Enabled only
        /// when not currently scanning.
        /// </summary>
        public ICommand FullScanCommand { get; }

        /// <summary>
        /// Command for the "Review VR Mods" button: opens the review dialog for every matched
        /// game (new + accepted + rejected) from the in-memory source cache, WITHOUT rescanning —
        /// so the user can review or change their decisions. Only when no source data is cached
        /// yet (cold start) does it run a scan first. Enabled only when not currently scanning.
        /// </summary>
        public ICommand ReviewCommand { get; }

        /// <summary>
        /// Command for the "Help" button: opens the README that ships inside the installed
        /// extension package, so the documentation always matches the installed version.
        /// </summary>
        public ICommand HelpCommand { get; }

        /// <summary>
        /// Constructs the settings ViewModel.
        ///
        /// Steps:
        /// 1. Stores references to the plugin and source registry
        /// 2. Initializes the command (Scan &amp; Review VR Mods)
        /// 3. Loads saved settings from disk (or creates defaults)
        /// 4. Refreshes decision lists from saved decisions
        /// </summary>
        /// <param name="plugin">The plugin instance (for saving settings).</param>
        /// <param name="registry">The source registry (for source status).</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design", "CA1031:Do not catch general exception types",
            Justification = "Saved settings are user-owned files: corrupt, locked, or written by a newer version. Default settings beat a settings dialog that will not open.")]
        public VrModSettingsViewModel(VrModTagPlugin plugin, VrModSourceRegistry registry)
        {
            _plugin = plugin;
            _registry = registry;
            FullScanCommand = new RelayCommand(ExecuteFullScan, () => !IsScanning);
            ReviewCommand = new RelayCommand(ExecuteReview, () => !IsScanning);
            HelpCommand = new RelayCommand(() => VrModHelp.OpenManual());

            // A corrupted saved-settings file (e.g. an interrupted write) makes LoadPluginSettings
            // throw. Without this guard the exception would escape the plugin constructor and the
            // extension would fail to load at all; fall back to defaults instead so the user can
            // still open the settings (and save a fresh file) to recover.
            VrModTagSettings? savedSettings = null;
            try
            {
                savedSettings = _plugin.LoadPluginSettings<VrModTagSettings>();
            }
            catch (Exception ex)
            {
                Logger.Warn($"VRMod: saved settings could not be read ({ex.Message}); starting with default settings.");
                savedSettings = null;
            }
            if (savedSettings != null)
            {
                var removedLegacy = savedSettings.RemoveLegacyNameKeyedDecisions();
                if (removedLegacy > 0)
                {
                    Logger.Info($"VRMod: removed {removedLegacy} legacy name-keyed decision(s) from saved settings; "
                        + "those mappings are pending review again (decisions are now keyed by game Id).");
                }
                Settings = savedSettings;
            }
            else
            {
                Settings = new VrModTagSettings();
            }

            RefreshDecisionLists();

            // Reflect the persisted (or default) enable state on the registry BEFORE any scan.
            // Every source is constructed enabled (BaseVrModParser ctor), and SyncSettingsToRegistry
            // is otherwise only called on Save / live checkbox change — so without this, the startup
            // scan (and the scheduled timer) would fetch sources the user has disabled, including the
            // opt-in VorpX / Luke Ross sources that default to disabled. Syncing here makes
            // GetEnabledSources() correct from the very first scan.
            SyncSettingsToRegistry();
        }

        /// <summary>
        /// Read-only view of the source registry, whose per-source IsEnabled the scan gate
        /// (GetEnabledSources) reads. Exposed for tests and the settings grid.
        /// </summary>
        internal VrModSourceRegistry SourceRegistry => _registry;

        /// <summary>
        /// Handles property change events from the Settings data model.
        ///
        /// When any setting property changes, this method delegates to OnSettingsChanged
        /// to update the source status list and sync changes to the registry.
        /// </summary>
        /// <param name="sender">The settings object that changed.</param>
        /// <param name="e">Property change event arguments.</param>
        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            OnSettingsChanged(e.PropertyName);
        }

        /// <summary>
        /// Creates a working copy of settings for editing.
        ///
        /// Called when the settings dialog opens. Takes a rollback snapshot of
        /// the settings; the live settings object (shared with the tag service)
        /// is edited in place. "Cancel" rolls the editable values back to the
        /// snapshot; "Save" persists the live object as-is.
        /// </summary>
        public void BeginEdit()
        {
            _editingClone = Serialization.GetClone(Settings);
            // SourceStatuses is [DontSerialize], so the clone starts with an empty
            // dictionary. Share the live dictionary by reference so the snapshot
            // reflects the real scan statuses instead of "Never scanned".
            _editingClone.SourceStatuses = Settings.SourceStatuses;
        }

        /// <summary>
        /// Rolls the user-editable settings back to their BeginEdit values.
        ///
        /// Called when the user clicks "Cancel" in the settings dialog.
        /// The restore happens IN PLACE on the live settings object: the tag
        /// service holds this exact instance, so replacing it would desync the
        /// service's live decisions from what this page displays and persists —
        /// saving afterwards would then overwrite newer decisions with a stale
        /// snapshot. Decision data is never restored here: it is owned by the
        /// tag service and is not edited on this page.
        /// Guards against a missing snapshot to prevent inconsistent state.
        /// </summary>
        public void CancelEdit()
        {
            if (_editingClone == null)
                return;
            RestoreEditableValues(_editingClone);
            _editingClone = null;
            RefreshDecisionLists();
        }

        /// <summary>
        /// Copies the user-editable fields (scan interval, fuzzy threshold, cache
        /// duration, source enable flags, Links toggles) from a settings snapshot
        /// back onto the live settings object, in place.
        /// </summary>
        private void RestoreEditableValues(VrModTagSettings snapshot)
        {
            Settings.ScanIntervalMinutes = snapshot.ScanIntervalMinutes;
            Settings.FuzzyMatchThreshold = snapshot.FuzzyMatchThreshold;
            Settings.CacheDurationMinutes = snapshot.CacheDurationMinutes;
            Settings.CheckForUpdatesDuringScan = snapshot.CheckForUpdatesDuringScan;
            Settings.EnableRototRobot = snapshot.EnableRototRobot;
            Settings.EnableFlat2VR = snapshot.EnableFlat2VR;
            Settings.EnableUeVR = snapshot.EnableUeVR;
            Settings.EnableReFramework = snapshot.EnableReFramework;
            Settings.EnablePcvrCentral = snapshot.EnablePcvrCentral;
            Settings.EnableMrNlceHub = snapshot.EnableMrNlceHub;
            Settings.EnableMrSurvivorHub = snapshot.EnableMrSurvivorHub;
            Settings.EnableVorpX = snapshot.EnableVorpX;
            Settings.EnableLukeRoss = snapshot.EnableLukeRoss;
            Settings.EnableCompoundVR = snapshot.EnableCompoundVR;
            Settings.EnableUnflatVR = snapshot.EnableUnflatVR;
            Settings.EnableSteamCuratorUEVR = snapshot.EnableSteamCuratorUEVR;
            Settings.EnableSteamCuratorVorpX = snapshot.EnableSteamCuratorVorpX;
            Settings.EnableMyUevr = snapshot.EnableMyUevr;
            Settings.EnableUevrHub = snapshot.EnableUevrHub;
            Settings.EnablePcvrGamer = snapshot.EnablePcvrGamer;
            Settings.DisabledLinkSources = new List<string>(snapshot.DisabledLinkSources);
        }

        /// <summary>
        /// Saves the current settings and persists to disk.
        ///
        /// Called when the user clicks "Save" in the settings dialog.
        /// Steps:
        /// 1. Syncs source enable/disable settings to the registry
        /// 2. Saves settings to disk (calls _plugin.SavePluginSettings)
        /// 3. Refreshes decision lists from saved decisions
        ///
        /// The persisted object is the live settings instance shared with the
        /// tag service, whose decisions are always current — so saving here can
        /// never overwrite newer decisions made via the review dialog, a scan,
        /// or a reset.
        /// </summary>
        public void EndEdit()
        {
            SyncSettingsToRegistry();
            _plugin.SavePluginSettings(Settings);
            RefreshDecisionLists();
        }

        /// <summary>
        /// Validates settings before saving.
        ///
        /// Checks:
        /// - ScanIntervalMinutes: 0 (never) or 1–525600 minutes (365 days)
        /// - CacheDurationMinutes: 1–43200 minutes (30 days)
        /// - FuzzyMatchThreshold: 0.5–1.0 (lower values match nearly the whole library)
        ///
        /// Returns false with error messages if validation fails.
        /// Called by Playnite when the user clicks "Save" — prevents invalid settings from being saved.
        /// </summary>
        /// <param name="errors">List of validation error messages (empty if valid).</param>
        /// <returns>True if settings are valid, false otherwise.</returns>
        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            if (Settings.ScanIntervalMinutes < 0)
                errors.Add("Scan interval must not be negative (0 = never).");
            if (Settings.ScanIntervalMinutes > 525600)
                errors.Add("Scan interval must not exceed 525600 minutes (365 days).");
            if (Settings.CacheDurationMinutes < 1)
                errors.Add("Cache duration must be at least 1 minute.");
            if (Settings.CacheDurationMinutes > 43200)
                errors.Add("Cache duration must not exceed 43200 minutes (30 days).");
            // The setter clamps, so Settings.FuzzyMatchThreshold is always in range by the time this
            // runs; what still has to be reported is that the entered value was out of range at all.
            // Saying so here is what keeps "it quietly used a different number" from being the
            // behaviour — and returning false keeps the out-of-range number from being persisted.
            if (Settings.FuzzyMatchThresholdWasAdjusted)
            {
                errors.Add(
                    $"Fuzzy match threshold must be between {VrModTagSettings.MinFuzzyMatchThreshold:0%} and {VrModTagSettings.MaxFuzzyMatchThreshold:0%}. "
                    + $"The value you entered is out of that range and was adjusted to {Settings.FuzzyMatchThreshold:0%}. "
                    + "A threshold below 50% matches almost every game in the library, which means bulk tag and link writes you would have to undo by hand.");
                Settings.ClearFuzzyMatchThresholdAdjustment();
            }
            return errors.Count == 0;
        }

        /// <summary>
        /// Syncs source enable/disable settings from the data model to the registry.
        ///
        /// Called in EndEdit() to ensure the registry reflects the user's settings
        /// selections. The registry's IsEnabled property controls whether each source
        /// is fetched during scans.
        ///
        /// The id-to-setting mapping lives in <see cref="VrModSourceSettings"/>, not here:
        /// it used to be a switch in this method, duplicated in the settings grid's row view
        /// model and again in the tests that were meant to catch the drift, and sources kept
        /// landing in only some of the copies.
        /// </summary>
        private void SyncSettingsToRegistry()
        {
            VrModSourceSettings.ApplyEnableSettings(_registry, Settings);
        }

        /// <summary>
        /// Executes the "Scan &amp; Review VR Mods" command: runs a scan on a background thread
        /// (to avoid blocking the UI) and opens the review dialog for EVERY matched game
        /// (new + accepted + rejected), so the user can review or change their decisions.
        ///
        /// Guards against concurrent scans using _scanLock, and updates the source status
        /// list and decision lists on the UI thread after the scan completes.
        /// </summary>
        private void ExecuteFullScan() => RunScanOnBackground(() => _plugin.RunFullScanApplyOnly());

        /// <summary>
        /// The service's gate fired (on whichever thread held it): refresh everything the UI
        /// reads from scan state - source rows, decision lists, indicator, command gating - on
        /// the UI thread when there is one, inline otherwise (unit tests construct without a UI).
        /// The plugin wires this to the service's ScanStateChanged; the view model is built
        /// before the service exists, so it cannot subscribe itself.
        /// </summary>
        internal void RefreshForScanStateChanged()
        {
            void Apply()
            {
                UpdateSourceRows();
                RefreshDecisionLists();
                OnPropertyChanged(nameof(IsScanning));
                OnPropertyChanged(nameof(ScanStateText));
                CommandManager.InvalidateRequerySuggested();
            }

            if (Application.Current != null)
                Application.Current.Dispatcher.Invoke(Apply);
            else
                Apply();
        }

        /// <summary>
        /// Executes the "Review VR Mods" command: opens the review dialog for EVERY matched
        /// game (new + accepted + rejected) from the in-memory source cache, WITHOUT rescanning
        /// (the startup or an earlier scan populated the cache). Only on a cold start (no
        /// cached data) does it run a scan first. Runs on a background thread so the UI is not
        /// blocked while the dialog is open (same guard/refresh behavior as the scan path).
        /// </summary>
        private void ExecuteReview() => RunScanOnBackground(() => _plugin.RunReviewFromCache());

        /// <summary>
        /// Runs a blocking scan on a background thread (the scan methods block the caller in
        /// ActivateGlobalProgress / while the review dialog is open) and, when it returns,
        /// refreshes the source rows and decision lists on the UI thread. Guards against
        /// overlapping scans with <see cref="_scanLock"/> / <see cref="_isScanning"/>.
        /// </summary>
        private void RunScanOnBackground(System.Action scanAction)
        {
            lock (_scanLock)
            {
                if (_isScanning)
                    return;
                _isScanning = true;
            }

            OnPropertyChanged(nameof(IsScanning));
            OnPropertyChanged(nameof(ScanStateText));
            CommandManager.InvalidateRequerySuggested();
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    scanAction();
                }
                finally
                {
                    lock (_scanLock)
                    {
                        _isScanning = false;
                    }
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        OnPropertyChanged(nameof(IsScanning));
                        OnPropertyChanged(nameof(ScanStateText));
                        UpdateSourceRows();
                        RefreshDecisionLists();
                        CommandManager.InvalidateRequerySuggested();
                    });
                }
            });
        }

        /// <summary>
        /// Updates the SourceRows ObservableCollection.
        ///
        /// Clears the existing list and adds a VrModSourceRowViewModel for each
        /// registered source. Each row reads the enable state, website, and last
        /// scan status live from the registry and settings.
        ///
        /// Called when the settings instance changes or after a scan completes.
        /// Not called on every source enable toggle — the row's StatusText is
        /// computed live and the checkbox writes through to Settings directly.
        /// </summary>
        private void UpdateSourceRows()
        {
            SourceRows.Clear();
            foreach (var source in _registry.Sources)
            {
                var row = new VrModSourceRowViewModel(source, Settings);
                row.OnSourceDisabled = OnSourceRowDisabled;
                row.OnLinksToggled = OnSourceLinksToggled;
                SourceRows.Add(row);
            }
        }

        /// <summary>
        /// Handles a source's "Links" checkbox toggling in the settings UI. Reconciles that
        /// source's links across the library immediately: unchecking removes the source's links,
        /// checking restores them for saved accepted matches (needs the source's cached entries;
        /// a cold cache restores nothing until the next scan).
        /// </summary>
        private void OnSourceLinksToggled(string sourceId)
        {
            _plugin.TagService.ReconcileSourceLinksForSource(sourceId);
        }

        /// <summary>
        /// Handles a source being disabled in the settings UI (its row's IsEnabled went true→false).
        /// Asks whether to remove the VRMod tags that came from that source so the library stays clean;
        /// on Yes, removes them via the tag service. Decisions are left in place so re-enabling the
        /// source re-applies the tags automatically on the next scan.
        /// </summary>
        private void OnSourceRowDisabled(string sourceId)
        {
            var source = _registry.Sources.FirstOrDefault(s => string.Equals(s.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
            var sourceName = source?.DisplayName ?? sourceId;
            // Themed Playnite dialog (a native MessageBox is jarring here): "Remove tags" is the
            // default action, "Cancel" keeps the tags. Closing the dialog (X / Esc) also counts
            // as Cancel (ShowMessage returns null).
            var chosen = API.Instance.Dialogs.ShowMessage(
                "Remove the VRMod tags that came from \"" + sourceName + "\"?\n\nSay \"Remove tags\" to clean your library of tags that came from this source. Tags shared with other sources are kept.",
                "Source disabled",
                MessageBoxImage.Question,
                new List<MessageBoxOption>
                {
                    new MessageBoxOption(RemoveTagsOptionTitle, isDefault: true),
                    new MessageBoxOption(CancelOptionTitle, isCancel: true),
                });
            if (!ShouldRemoveTagsForSource(chosen?.Title))
                return;

            _plugin.TagService.RemoveTagsForSource(sourceId);
        }

        /// <summary>Button text for the "remove the source's tags" option in the source-disabled confirmation.</summary>
        internal const string RemoveTagsOptionTitle = "Remove tags";

        /// <summary>Button text for the cancel option in the source-disabled confirmation.</summary>
        internal const string CancelOptionTitle = "Cancel";

        /// <summary>
        /// Pure, testable mapping from the chosen option's title to whether the source's tags
        /// should be removed. An unknown or null title (dialog closed without a pick) maps to
        /// "keep the tags" (no removal).
        /// </summary>
        internal static bool ShouldRemoveTagsForSource(string? chosenOptionTitle)
        {
            return string.Equals(chosenOptionTitle, RemoveTagsOptionTitle, StringComparison.Ordinal);
        }

        /// <summary>
        /// Handles source-specific setting changes (EnableRototRobot, etc.).
        ///
        /// When a source enable/disable setting changes, syncs to the registry so
        /// new scans use the updated setting. The source rows do NOT need to be
        /// rebuilt: each row's enable checkbox writes through to Settings and its
        /// status text is computed live.
        /// </summary>
        /// <param name="settingName">The setting that changed.</param>
        private void SourceSettingChanged(string settingName)
        {
            if (VrModSourceSettings.IsSourceEnableSetting(settingName))
            {
                SyncSettingsToRegistry();
            }
        }

        /// <summary>
        /// Entry point for settings change notifications from the data model.
        ///
        /// Delegates to SourceSettingChanged for source-specific settings.
        /// Other settings (ScanIntervalMinutes, CacheDurationMinutes, etc.) are
        /// handled by VrModTagPlugin.OnSettingsChanged (which restarts timer, etc.).
        /// </summary>
        /// <param name="settingName">The setting that changed.</param>
        public void OnSettingsChanged(string settingName)
        {
            SourceSettingChanged(settingName);
        }

        /// <summary>
        /// Refreshes the decision counters from settings.
        ///
        /// Called in EndEdit() and after each scan to keep the statistics in sync
        /// with the current decisions stored in settings.
        /// </summary>
        public void RefreshDecisionLists()
        {
            var accepted = 0;
            foreach (var kvp in Settings.SnapshotMatchDecisions())
            {
                if (Enum.TryParse(kvp.Value, out MatchDecision decision) && decision == MatchDecision.Accepted)
                    accepted++;
            }
            AcceptedCount = accepted;
            // The blocked total is not a decision counter in the same sense (a block silences an offer,
            // it decides nothing about a game), but it belongs to the same refresh: it changes when the
            // review dialog saves or when a reset clears everything, and those are the two moments this
            // method is already called for.
            BlockedCount = Settings.BlockedListingCount;
        }

        /// <summary>
        /// Refreshes this page after the tag service's decisions changed out of
        /// band (review dialog saved, reset, auto-scan): rebuilds the per-source
        /// rows (match counts) and the decision totals. This page shares its
        /// settings object with the tag service, so no reload is needed — only a
        /// re-read of the live data.
        /// </summary>
        public void RefreshAfterDecisionsChanged()
        {
            UpdateSourceRows();
            RefreshDecisionLists();
        }

        /// <summary>
        /// Opens the plugin's update dialog from this page's "Check now" button, owned by the window
        /// hosting the page (Playnite's Add-ons window) so the dialog lands where the user is looking.
        /// Nothing here decides whether an update exists: the dialog asks GitHub, shows what changed
        /// since the installed version, and only then offers to fetch it.
        /// </summary>
        /// <param name="owner">The window hosting this settings page, or null.</param>
        internal void OpenUpdateDialog(Window? owner) => _plugin.ShowUpdateDialog(owner);

        /// <summary>
        /// Opens the plugin's update log from this page's "Update log" button. That log is the record of
        /// every update attempt - checks, downloads, what was verified, hand-offs, cancellations - and
        /// this button is the way to it that does not depend on catching a notification before it
        /// disappears. It shows the plugin's own file, never Playnite's shared extension log.
        /// </summary>
        /// <param name="owner">The window hosting this settings page, or null.</param>
        internal void OpenUpdateLog(Window? owner) => _plugin.ShowUpdateLogView(owner);
    }
}
