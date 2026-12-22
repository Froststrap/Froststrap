// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Services;
using Froststrap.UI.ViewModels.Settings;

namespace Froststrap.Tests;

[Collection("AppSettings")]
public sealed class CloudSettingsViewModelTests
{
    public CloudSettingsViewModelTests()
    {
        App.Settings.Prop.CloudApiEnvironment = CloudEnvironment.Production;
        App.Settings.Prop.CloudSyncEnabled = true;
        App.Settings.Prop.EnablePlaytimeTracking = true;
    }

    [Fact]
    public void Card_StartsCollapsed_AndExpandedStateCanBeToggled()
    {
        var viewModel = new CloudSettingsViewModel();

        viewModel.IsExpanded.Should().BeFalse();
        viewModel.IsExpanded = true;
        viewModel.IsExpanded.Should().BeTrue();
        viewModel.IsExpanded = false;
        viewModel.IsExpanded.Should().BeFalse();
    }

    [Fact]
    public void DevicesSection_CanBeExpandedAndCollapsed()
    {
        var viewModel = new CloudSettingsViewModel();

        viewModel.IsDevicesExpanded.Should().BeFalse();
        viewModel.ToggleDevicesCommand.Execute(null);
        viewModel.IsDevicesExpanded.Should().BeTrue();
        viewModel.ToggleDevicesCommand.Execute(null);
        viewModel.IsDevicesExpanded.Should().BeFalse();
    }

    [Fact]
    public void CloudSyncToggle_IsIndependentFromLocalPlaytimeTracking()
    {
        var viewModel = new CloudSettingsViewModel();

        viewModel.EnableSync.Should().BeTrue();
        viewModel.EnableSync = false;

        App.Settings.Prop.CloudSyncEnabled.Should().BeFalse();
        App.Settings.Prop.EnablePlaytimeTracking.Should().BeTrue();
        viewModel.EnableSync.Should().BeFalse();
    }

    [Fact]
    public void NotLinkedState_PresentsAccountPlaceholdersAndLinkAction()
    {
        var viewModel = new CloudSettingsViewModel();

        viewModel.AccountStatus.Should().Be(CloudAccountStatus.NotLinked);
        viewModel.AccountStatusText.Should().Be("Not linked");
        viewModel.AccountStatusMessage.Should().Contain("isn't linked");
        viewModel.MaskedAccountId.Should().Be("—");
        viewModel.LinkedDevicesText.Should().Be("0 devices");
        viewModel.LastSuccessfulSyncText.Should().Be("Never");
        viewModel.CanLinkDevice.Should().BeTrue();
    }

    [Fact]
    public void EmptyDeviceList_IsHandledGracefully()
    {
        var viewModel = new CloudSettingsViewModel();

        viewModel.MergeDevices([]);

        viewModel.Devices.Should().BeEmpty();
        viewModel.HasNoDevices.Should().BeTrue();
        viewModel.HasDevices.Should().BeFalse();
        viewModel.LinkedDevicesText.Should().Be("0 devices");
    }

    [Fact]
    public void DeviceList_ShowsActiveAndRevokedDevicesSeparately_AndRefreshesCounts()
    {
        var viewModel = new CloudSettingsViewModel();
        var activeOne = Device("device-1", "Gaming PC", "windows");
        var activeTwo = Device("device-2", "Laptop", "linux");
        viewModel.MergeDevices([activeOne, activeTwo]);

        viewModel.Devices.Should().HaveCount(2).And.OnlyContain(item => item.IsActive && item.CanRevoke);
        viewModel.LinkedDevicesText.Should().Be("2 devices");
        var first = viewModel.Devices.Single(item => item.Id == "device-1");
        first.Name.Should().Be("Gaming PC");
        first.PlatformText.Should().Be("Windows");
        first.DetailsText.Should().Contain("Last active");
        first.StatusText.Should().Be("Active");

        viewModel.MarkDeviceRevoked(activeOne);

        viewModel.Devices.Should().HaveCount(2);
        var revoked = viewModel.Devices.Single(item => item.Id == "device-1");
        revoked.IsRevoked.Should().BeTrue();
        revoked.IsActive.Should().BeFalse();
        revoked.CanRevoke.Should().BeFalse();
        revoked.StatusText.Should().Be("Revoked");
        viewModel.Devices.Single(item => item.Id == "device-2").IsActive.Should().BeTrue();
        viewModel.LinkedDevicesText.Should().Be("1 device");

        viewModel.MergeDevices([activeTwo]);
        viewModel.Devices.Should().ContainSingle(item => item.Id == "device-1" && item.IsRevoked);
        viewModel.LinkedDevicesText.Should().Be("1 device");
    }

    private static CloudDeviceResponse Device(string id, string name, string platform)
        => new(
            id,
            name,
            platform,
            "2.1.0",
            DateTimeOffset.UtcNow.AddDays(-3),
            DateTimeOffset.UtcNow.AddMinutes(-2),
            IsCurrent: false);
}
