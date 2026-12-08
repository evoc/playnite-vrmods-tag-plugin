using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Playnite.VRMods
{
    /// <summary>
    /// The one place that knows which <see cref="VrModTagSettings"/> property turns a given
    /// source on or off.
    ///
    /// WHY THIS EXISTS. That relation used to be copied into four separate hand-maintained
    /// places, and every one of them drifted:
    ///
    ///   - <c>VrModSourceRowViewModel.IsEnabled</c> getter and setter (two switches);
    ///   - <c>VrModTagSettings.SyncSettingsToRegistry</c>, which pushes the setting onto
    ///     <c>IVrModSource.IsEnabled</c> - the value the scan actually obeys, because
    ///     <c>VrModSourceRegistry</c> hands out <c>_sources.Where(s =&gt; s.IsEnabled)</c>;
    ///   - <c>VrModTagSettings.SourceSettingChanged</c>, which decides whether a settings edit
    ///     is a source toggle at all, and re-syncs the registry when it is;
    ///   - <c>VrModTagPlugin.OnSettingsChanged</c>, which clears the tag cache when a source
    ///     is toggled so tags from a source that just went off do not linger.
    ///
    /// The last two listed nine of the fifteen sources. So for CompoundVR, UnflatVR, both
    /// Steam Curators, MyUEVR and UEVR Hub, unchecking the box moved the checkbox, wrote the
    /// setting, and neither re-synced the registry nor cleared the cache: the source kept
    /// running every scan and its tags stayed on games until something else happened to
    /// trigger a sync. A sixth source - MyUEVR on the way in - reached only three of the four
    /// sites and had the same bug.
    ///
    /// A source id with no entry is not an error here: it falls back to the source object's own
    /// <c>IsEnabled</c>, which is what a source that deliberately has no setting (or a test
    /// double) needs. What must never happen again is a source with a setting that no site
    /// knows about, so <see cref="IsSourceEnableSetting"/> is derived by reflection from the
    /// settings type rather than from another list. Adding a source now means one line in
    /// <see cref="Toggles"/> plus the property, and the sync and cache paths cover it on their
    /// own.
    /// </summary>
    public static class VrModSourceSettings
    {
        /// <summary>One source's read and write accessor for its enable setting.</summary>
        private sealed class Toggle
        {
            public Toggle(Func<VrModTagSettings, bool> get, Action<VrModTagSettings, bool> set)
            {
                Get = get;
                Set = set;
            }

            public Func<VrModTagSettings, bool> Get { get; }

            public Action<VrModTagSettings, bool> Set { get; }
        }

        /// <summary>
        /// Source id (as registered, matched case-insensitively) to its enable setting.
        /// Every entry must correspond to a source registered in <c>VrModTagPlugin</c>, and
        /// every source registered there must have an entry here unless it genuinely has no
        /// user-facing toggle.
        /// </summary>
        private static readonly Dictionary<string, Toggle> Toggles = new Dictionary<string, Toggle>(StringComparer.OrdinalIgnoreCase)
        {
            ["rototrobot"] = new Toggle(s => s.EnableRototRobot, (s, v) => s.EnableRototRobot = v),
            ["flat2vr"] = new Toggle(s => s.EnableFlat2VR, (s, v) => s.EnableFlat2VR = v),
            ["uevr"] = new Toggle(s => s.EnableUeVR, (s, v) => s.EnableUeVR = v),
            ["myuevr"] = new Toggle(s => s.EnableMyUevr, (s, v) => s.EnableMyUevr = v),
            ["uevrhub"] = new Toggle(s => s.EnableUevrHub, (s, v) => s.EnableUevrHub = v),
            ["pcvrgamer"] = new Toggle(s => s.EnablePcvrGamer, (s, v) => s.EnablePcvrGamer = v),
            ["reframework"] = new Toggle(s => s.EnableReFramework, (s, v) => s.EnableReFramework = v),
            ["pcvrcentral"] = new Toggle(s => s.EnablePcvrCentral, (s, v) => s.EnablePcvrCentral = v),
            ["mrnlcehub"] = new Toggle(s => s.EnableMrNlceHub, (s, v) => s.EnableMrNlceHub = v),
            ["mrsurvivorhub"] = new Toggle(s => s.EnableMrSurvivorHub, (s, v) => s.EnableMrSurvivorHub = v),
            ["vorpx"] = new Toggle(s => s.EnableVorpX, (s, v) => s.EnableVorpX = v),
            ["lukeross"] = new Toggle(s => s.EnableLukeRoss, (s, v) => s.EnableLukeRoss = v),
            ["compoundvr"] = new Toggle(s => s.EnableCompoundVR, (s, v) => s.EnableCompoundVR = v),
            ["unflatvr"] = new Toggle(s => s.EnableUnflatVR, (s, v) => s.EnableUnflatVR = v),
            ["steamcuratoruevr"] = new Toggle(s => s.EnableSteamCuratorUEVR, (s, v) => s.EnableSteamCuratorUEVR = v),
            ["steamcuratorvorpx"] = new Toggle(s => s.EnableSteamCuratorVorpX, (s, v) => s.EnableSteamCuratorVorpX = v),
        };

        /// <summary>
        /// True when <paramref name="propertyName"/> is one of the settings that enable or
        /// disable a source - derived from the settings type, so a source added tomorrow is
        /// recognised without editing a list.
        /// </summary>
        public static bool IsSourceEnableSetting(string? propertyName)
        {
            return propertyName != null && EnableSettingNames.Value.Contains(propertyName);
        }

        /// <summary>
        /// Reads the enable setting that belongs to <paramref name="sourceId"/>.
        /// </summary>
        /// <returns>False when the source has no setting, in which case the caller should keep
        /// using the source object's own value.</returns>
        public static bool TryGet(string sourceId, VrModTagSettings settings, out bool enabled)
        {
            enabled = false;
            if (string.IsNullOrEmpty(sourceId) || settings == null || !Toggles.TryGetValue(sourceId, out var toggle))
                return false;

            enabled = toggle.Get(settings);
            return true;
        }

        /// <summary>
        /// Writes the enable setting that belongs to <paramref name="sourceId"/>.
        /// </summary>
        /// <returns>False when the source has no setting, in which case the caller should write
        /// the value to the source object instead.</returns>
        public static bool TrySet(string sourceId, VrModTagSettings settings, bool value)
        {
            if (string.IsNullOrEmpty(sourceId) || settings == null || !Toggles.TryGetValue(sourceId, out var toggle))
                return false;

            toggle.Set(settings, value);
            return true;
        }

        /// <summary>
        /// Pushes every source's enable setting onto the registry's source objects, which is
        /// what the scan obeys (<c>VrModSourceRegistry</c> hands out only the enabled ones).
        /// A source with no setting keeps whatever it has.
        /// </summary>
        public static void ApplyEnableSettings(VrModSourceRegistry registry, VrModTagSettings settings)
        {
            if (registry == null || settings == null)
                return;

            foreach (var source in registry.Sources)
            {
                if (TryGet(source.SourceId, settings, out var enabled))
                    source.IsEnabled = enabled;
            }
        }

        private static readonly Lazy<HashSet<string>> EnableSettingNames =
            new Lazy<HashSet<string>>(BuildEnableSettingNames);

        private static HashSet<string> BuildEnableSettingNames()
        {
            return new HashSet<string>(
                typeof(VrModTagSettings)
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.PropertyType == typeof(bool)
                        && p.Name.StartsWith("Enable", StringComparison.Ordinal)
                        && p.CanRead && p.CanWrite)
                    .Select(p => p.Name),
                StringComparer.Ordinal);
        }
    }
}
