using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample.Fixtures;

/// <summary>
/// A device-link client for the approval fixture screen (bam.maui#74): any code previews a device with the fixture's
/// name, and approving or denying it succeeds without reaching a backend.  Linking this device fails.
/// </summary>
public sealed class FixtureDeviceLinkClient : IDeviceLinkClient
{
    private readonly string _deviceName;

    /// <summary>Creates the client.</summary>
    /// <param name="deviceName">The device name every preview shows.</param>
    public FixtureDeviceLinkClient(string deviceName)
    {
        _deviceName = deviceName ?? throw new ArgumentNullException(nameof(deviceName));
    }

    /// <inheritdoc />
    public Task<PasskeyResult<DeviceLinkPreview>> PreviewAsync(string code, CancellationToken cancellationToken = default)
        => Task.FromResult(PasskeyResult<DeviceLinkPreview>.Success(new DeviceLinkPreview
        {
            LinkId = "fixture-link",
            DeviceName = _deviceName,
            Platform = "Android",
            RequestedUtc = DateTime.UtcNow,
        }));

    /// <inheritdoc />
    public Task<PasskeyResult> ApproveAsync(string code, string linkId, CancellationToken cancellationToken = default) => Task.FromResult(PasskeyResult.Success());

    /// <inheritdoc />
    public Task<PasskeyResult> DenyAsync(string linkId, CancellationToken cancellationToken = default) => Task.FromResult(PasskeyResult.Success());

    /// <inheritdoc />
    public Task<PasskeyResult<DeviceLinkTicket>> RequestLinkAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(PasskeyResult<DeviceLinkTicket>.Failure(FixturePasskeyClient.Error()));

    /// <inheritdoc />
    public Task<PasskeyResult<WebAuthnCreationOptions>> WaitForApprovalAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default)
        => Task.FromResult(PasskeyResult<WebAuthnCreationOptions>.Failure(FixturePasskeyClient.Error()));

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> FinishLinkAsync(DeviceLinkTicket ticket, WebAuthnCreationOptions options, string? name = null, CancellationToken cancellationToken = default)
        => Task.FromResult(PasskeyResult<PasskeySignIn>.Failure(FixturePasskeyClient.Error()));
}
