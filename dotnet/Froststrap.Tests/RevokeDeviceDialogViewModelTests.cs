// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using Froststrap.Localisation;
using Froststrap.Services;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.Tests;

public sealed class RevokeDeviceDialogViewModelTests
{
    [Fact]
    public async Task SuccessfulRevocation_ClosesDialogAndIdentifiesDevice()
    {
        bool? result = null;
        int calls = 0;
        using var viewModel = new RevokeDeviceDialogViewModel(
            value => result = value,
            Device(),
            _ =>
            {
                calls++;
                return Task.CompletedTask;
            });

        viewModel.Heading.Should().Contain("Gaming PC");
        viewModel.DeviceMeta.Should().Contain("Windows");
        await viewModel.RevokeAsync();

        calls.Should().Be(1);
        result.Should().BeTrue();
        viewModel.HasError.Should().BeFalse();
    }

    [Fact]
    public async Task Revocation_IgnoresRepeatedSubmissionsWhileProcessing()
    {
        bool? result = null;
        int calls = 0;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewModel = new RevokeDeviceDialogViewModel(
            value => result = value,
            Device(),
            _ =>
            {
                calls++;
                return completion.Task;
            });

        Task first = viewModel.RevokeAsync();
        viewModel.IsProcessing.Should().BeTrue();
        viewModel.RevokeButtonText.Should().Be(Strings.Menu_Integrations_Cloud_Revoking);

        Task second = viewModel.RevokeAsync();
        calls.Should().Be(1);
        viewModel.Cancel();
        result.Should().BeNull();

        completion.SetResult();
        await Task.WhenAll(first, second);

        calls.Should().Be(1);
        result.Should().BeTrue();
    }

    [Fact]
    public async Task FailedRevocation_ShowsApiErrorAndAllowsRetry()
    {
        bool? result = null;
        using var viewModel = new RevokeDeviceDialogViewModel(
            value => result = value,
            Device(),
            _ => throw new CloudApiException(
                HttpStatusCode.NotFound,
                "device_not_found",
                "Device not found.",
                "request-id",
                new CloudRateLimitInfo(null, null, null, null)));

        await viewModel.RevokeAsync();

        result.Should().BeNull();
        viewModel.HasError.Should().BeTrue();
        viewModel.ErrorMessage.Should().Be(Strings.Menu_Integrations_Cloud_Error_DeviceNotFound);
        viewModel.IsProcessing.Should().BeFalse();
        viewModel.RevokeButtonText.Should().Be(Strings.Menu_Integrations_Cloud_RevokeDevice);
    }

    [Fact]
    public void Cancel_ClosesWithoutCallingRevoke()
    {
        bool? result = null;
        int calls = 0;
        using var viewModel = new RevokeDeviceDialogViewModel(
            value => result = value,
            Device(),
            _ =>
            {
                calls++;
                return Task.CompletedTask;
            });

        viewModel.Cancel();

        calls.Should().Be(0);
        result.Should().BeFalse();
    }

    private static CloudDeviceResponse Device()
        => new(
            "device-1",
            "Gaming PC",
            "windows",
            "2.1.0",
            DateTimeOffset.UtcNow.AddDays(-3),
            DateTimeOffset.UtcNow.AddMinutes(-2),
            IsCurrent: false);
}
