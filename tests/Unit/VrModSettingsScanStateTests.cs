using System;
using NSubstitute;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.VRMods;

namespace PlayniteVRMods.Tests.Unit
{
    // Task 228: a scan running in the background (menu, startup, scheduled) must be visible in
    // the settings UI and must keep a second scan from starting. The service's single-scan gate
    // is the single source of truth; these tests pin the view-model wiring through the
    // plugin-as-composition-root path (the VM is built before the service exists, so the plugin
    // wires the gate's state changes to the VM).
    [TestFixture]
    public class VrModSettingsScanStateTests
    {
        private static VrModTagPlugin BuildPlugin()
        {
            var paths = Substitute.For<IPlaynitePathsAPI>();
            paths.ExtensionsDataPath.Returns(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "vrmod-scanstate-" + Guid.NewGuid().ToString("N")));
            var api = Substitute.For<IPlayniteAPI>();
            api.Paths.Returns(paths);
            return new VrModTagPlugin(api);
        }

        [Test]
        public void BackgroundScan_HoldsGate_IndicatorAndCommandsFollow()
        {
            var plugin = BuildPlugin();
            var vm = plugin.SettingsViewModel;

            Assert.That(vm.IsScanning, Is.False);
            Assert.That(vm.ScanStateText, Is.EqualTo(string.Empty));
            Assert.That(vm.FullScanCommand.CanExecute(null), Is.True);
            Assert.That(vm.ReviewCommand.CanExecute(null), Is.True);

            plugin.TagService.SetScanInFlightForTests(true);

            Assert.That(vm.IsScanning, Is.True);
            Assert.That(vm.ScanStateText, Is.EqualTo("Scanning…"));
            Assert.That(vm.FullScanCommand.CanExecute(null), Is.False);
            Assert.That(vm.ReviewCommand.CanExecute(null), Is.False);

            plugin.TagService.SetScanInFlightForTests(false);

            Assert.That(vm.IsScanning, Is.False);
            Assert.That(vm.ScanStateText, Is.EqualTo(string.Empty));
            Assert.That(vm.FullScanCommand.CanExecute(null), Is.True);
            Assert.That(vm.ReviewCommand.CanExecute(null), Is.True);
        }

        [Test]
        public void ServiceGate_RaisesStateChangedBothWays()
        {
            var plugin = BuildPlugin();
            int changes = 0;
            plugin.TagService.ScanStateChanged += (s, e) => changes++;

            plugin.TagService.SetScanInFlightForTests(true);
            Assert.That(plugin.TagService.IsScanRunning, Is.True);
            plugin.TagService.SetScanInFlightForTests(false);
            Assert.That(plugin.TagService.IsScanRunning, Is.False);
            Assert.That(changes, Is.EqualTo(2));
        }
    }
}