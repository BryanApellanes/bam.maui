using System.Text.Json;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The account endpoints' device-linking routes (<c>/account/devices/link/…</c>, bam.useraccounts#70) as an
/// <see cref="IDeviceLinkBackend"/>.  It sends through an <see cref="HttpPasskeyBackend"/>, so both share one client,
/// one session cookie, one timeout and one response cap: the approving calls need the session that signing in set, and
/// the new device's <see cref="FinishAsync"/> sets the session the passkey calls then use.  The passkey backend owns
/// the client and disposes it; this class owns nothing.
/// <para>
/// A server that doesn't link devices doesn't map these routes, so a 404 with no error code is reported as
/// <c>DeviceLinkDisabled</c> (<see cref="PasskeyErrorCategory.FeatureDisabled"/>).  A 404 with
/// <c>DeviceLinkCodeInvalid</c> is a wrong code, not a missing feature.
/// </para>
/// </summary>
public sealed class HttpDeviceLinkBackend : IDeviceLinkBackend
{
    internal const int MaxLinkIdLength = 128;
    internal const int MaxLinkSecretLength = 256;
    internal const int MaxUserCodeLength = 32;
    internal const int MaxDeviceTextLength = 128;
    internal const int MaxWarningLength = 1024;
    internal const int MaxAddressLength = 2048;
    internal const int MaxExpiresInSeconds = 3600;
    internal const int MaxIntervalSeconds = 60;

    private readonly HttpPasskeyBackend _passkeys;
    private readonly TimeProvider _time;

    /// <summary>Creates a link backend that sends through <paramref name="passkeys"/>.</summary>
    /// <param name="passkeys">The app's passkey backend; its client and session are shared.</param>
    public HttpDeviceLinkBackend(HttpPasskeyBackend passkeys)
        : this(passkeys, TimeProvider.System)
    {
    }

    /// <summary>Creates a link backend on a given clock; the seam tests use.</summary>
    internal HttpDeviceLinkBackend(HttpPasskeyBackend passkeys, TimeProvider time)
    {
        _passkeys = passkeys ?? throw new ArgumentNullException(nameof(passkeys));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<DeviceLinkTicket> RequestAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        byte[] body = HttpPasskeyBackend.Body(writer =>
        {
            writer.WriteString("deviceName", Clip(request.DeviceName));
            writer.WriteString("platform", Clip(request.Platform));
        });
        JsonElement root = await SendAsync(Routes.Request, body, cancellationToken).ConfigureAwait(false);
        return new DeviceLinkTicket
        {
            LinkId = HttpPasskeyBackend.RequiredString(root, "linkId", Routes.Request, MaxLinkIdLength),
            LinkSecret = HttpPasskeyBackend.RequiredString(root, "linkSecret", Routes.Request, MaxLinkSecretLength),
            UserCode = HttpPasskeyBackend.RequiredString(root, "userCode", Routes.Request, MaxUserCodeLength),
            VerificationUri = SameSiteHttpsOrNull(HttpPasskeyBackend.OptionalString(root, "verificationUri", Routes.Request)),
            ExpiresUtc = _time.GetUtcNow().AddSeconds(RequiredSeconds(root, "expiresIn", Routes.Request, MaxExpiresInSeconds)),
            Interval = TimeSpan.FromSeconds(RequiredSeconds(root, "interval", Routes.Request, MaxIntervalSeconds))
        };
    }

    /// <inheritdoc />
    public async Task<DeviceLinkClaim> ClaimAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        byte[] body = HttpPasskeyBackend.Body(writer =>
        {
            writer.WriteString("linkId", ticket.LinkId);
            writer.WriteString("linkSecret", ticket.LinkSecret);
        });
        try
        {
            JsonElement root = await SendAsync(Routes.Claim, body, cancellationToken).ConfigureAwait(false);
            return new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions(HttpPasskeyBackend.RequiredObject(root, "options", Routes.Claim)) };
        }
        catch (PasskeyException pending) when (pending.BackendCode == HttpPasskeyBackend.BackendCodes.DeviceLinkPending)
        {
            // Waiting for approval is the normal answer to a claim, not a refusal.
            return new DeviceLinkClaim { Approved = false };
        }
    }

    /// <inheritdoc />
    public async Task<PasskeySignIn> FinishAsync(DeviceLinkTicket ticket, WebAuthnRegistrationResponse response, string? name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(response);
        byte[] body = HttpPasskeyBackend.Body(writer =>
        {
            writer.WriteString("linkId", ticket.LinkId);
            writer.WriteString("linkSecret", ticket.LinkSecret);
            HttpPasskeyBackend.WriteCredential(writer, response.Json);
            if (!string.IsNullOrWhiteSpace(name))
            {
                writer.WriteString("name", name.Trim());
            }
        });
        JsonElement root = await SendAsync(Routes.Finish, body, cancellationToken).ConfigureAwait(false);
        return HttpPasskeyBackend.ReadSignIn(root, Routes.Finish);
    }

    /// <inheritdoc />
    public async Task<DeviceLinkPreview> PreviewAsync(string code, CancellationToken cancellationToken = default)
    {
        JsonElement root = await SendAsync(Routes.Preview, CodeBody(code), cancellationToken).ConfigureAwait(false);
        return new DeviceLinkPreview
        {
            LinkId = HttpPasskeyBackend.RequiredString(root, "linkId", Routes.Preview, MaxLinkIdLength),
            DeviceName = DisplayText.Clean(HttpPasskeyBackend.OptionalString(root, "deviceName", Routes.Preview, MaxDeviceTextLength)) ?? string.Empty,
            Platform = DisplayText.Clean(HttpPasskeyBackend.OptionalString(root, "platform", Routes.Preview, MaxDeviceTextLength)) ?? string.Empty,
            RequestedUtc = HttpPasskeyBackend.RequiredDate(root, "requestedUtc", Routes.Preview),
            Warning = DisplayText.Clean(HttpPasskeyBackend.OptionalString(root, "warning", Routes.Preview, MaxWarningLength))
        };
    }

    /// <inheritdoc />
    public async Task<DeviceLinkApproval> BeginApprovalAsync(string code, CancellationToken cancellationToken = default)
    {
        JsonElement root = await SendAsync(Routes.ApproveBegin, CodeBody(code), cancellationToken).ConfigureAwait(false);
        return new DeviceLinkApproval
        {
            LinkId = HttpPasskeyBackend.RequiredString(root, "linkId", Routes.ApproveBegin, MaxLinkIdLength),
            Options = new WebAuthnRequestOptions(HttpPasskeyBackend.RequiredObject(root, "options", Routes.ApproveBegin))
        };
    }

    /// <inheritdoc />
    public async Task CompleteApprovalAsync(DeviceLinkApproval approval, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(response);
        byte[] body = HttpPasskeyBackend.Body(writer =>
        {
            writer.WriteString("linkId", approval.LinkId);
            HttpPasskeyBackend.WriteCredential(writer, response.Json);
        });
        await SendAsync(Routes.ApproveComplete, body, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DenyAsync(string linkId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(linkId);
        byte[] body = HttpPasskeyBackend.Body(writer => writer.WriteString("linkId", linkId));
        await SendAsync(Routes.Deny, body, cancellationToken).ConfigureAwait(false);
    }

    private Task<JsonElement> SendAsync(string route, byte[] body, CancellationToken cancellationToken)
    {
        return _passkeys.SendAsync(HttpMethod.Post, route, route, body, cancellationToken, HttpPasskeyBackend.BackendCodes.DeviceLinkDisabled);
    }

    private static byte[] CodeBody(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return HttpPasskeyBackend.Body(writer => writer.WriteString("code", code.Trim()));
    }

    private static string Clip(string value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length > MaxDeviceTextLength ? trimmed[..MaxDeviceTextLength] : trimmed;
    }

    private static int RequiredSeconds(JsonElement root, string name, string route, int max)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int seconds) || seconds < 1 || seconds > max)
        {
            throw HttpPasskeyBackend.Invalid(route, $"has no usable {name}");
        }
        return seconds;
    }

    private string? SameSiteHttpsOrNull(string? value)
    {
        // Shown to the person as where to approve, so only the account site's own https address is kept, and only one
        // short enough to lay out (bam.maui#51); a longer one is dropped like any other unusable address.  User info
        // ("https://other.example@account.example/") would make the line start with another site's name, and another
        // port is another server, so both are dropped too (bam.maui#53).
        if (value is null || value.Length > MaxAddressLength || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, _passkeys.AccountEndpoint.Host, StringComparison.OrdinalIgnoreCase)
            || uri.UserInfo.Length > 0 || uri.Port != _passkeys.AccountEndpoint.Port)
        {
            return null;
        }
        string address = uri.AbsoluteUri;
        return address.Length > MaxAddressLength ? null : address;
    }

    private static class Routes
    {
        internal const string Request = "devices/link/request";
        internal const string Claim = "devices/link/claim";
        internal const string Finish = "devices/link/finish";
        internal const string Preview = "devices/link/preview";
        internal const string ApproveBegin = "devices/link/approve/begin";
        internal const string ApproveComplete = "devices/link/approve/complete";
        internal const string Deny = "devices/link/deny";
    }
}
