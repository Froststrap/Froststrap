// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Localisation;
using Froststrap.Services;

namespace Froststrap.UI.ViewModels.Dialogs;

internal sealed class RevokeDeviceDialogViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private readonly Action<bool> _close;
    private readonly Func<CancellationToken, Task> _revokeAction;
    private readonly CancellationTokenSource _cts = new();
    private bool _isProcessing;
    private string? _errorMessage;

    public RevokeDeviceDialogViewModel(
        Action<bool> close,
        CloudDeviceResponse device,
        Func<CancellationToken, Task> revokeAction)
    {
        _close = close;
        _revokeAction = revokeAction;
        Heading = string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_RevokeDialog_Heading, device.Name);
        DeviceMeta = $"{FormatPlatform(device.Platform)} · {string.Format(
            CultureInfo.CurrentCulture,
            Strings.Menu_Integrations_Cloud_LastActive,
            CloudAccountPresentation.RelativeTime(device.LastSeenAt))}";
    }

    public string Heading { get; }
    public string DeviceMeta { get; }

    public bool IsProcessing
    {
        get => _isProcessing;
        private set
        {
            if (!SetProperty(ref _isProcessing, value)) return;
            OnPropertyChanged(nameof(RevokeButtonText));
        }
    }

    public string RevokeButtonText => IsProcessing
        ? Strings.Menu_Integrations_Cloud_Revoking
        : Strings.Menu_Integrations_Cloud_RevokeDevice;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public async Task RevokeAsync()
    {
        if (IsProcessing) return;
        IsProcessing = true;
        ErrorMessage = null;
        try
        {
            await _revokeAction(_cts.Token);
            _close(true);
        }
        catch (OperationCanceledException)
        {
            IsProcessing = false;
        }
        catch (Exception ex)
        {
            ErrorMessage = CloudErrorMessages.Describe(ex);
            IsProcessing = false;
        }
    }

    public void Cancel()
    {
        if (IsProcessing) return;
        _cts.Cancel();
        _close(false);
    }

    public void Dispose() => _cts.Dispose();

    private static string FormatPlatform(string platform)
        => platform.ToUpperInvariant() switch
        {
            "WINDOWS" => "Windows",
            "LINUX" => "Linux",
            "MACOS" => "macOS",
            _ => string.IsNullOrWhiteSpace(platform) ? "Unknown" : char.ToUpperInvariant(platform[0]) + platform[1..]
        };
}
