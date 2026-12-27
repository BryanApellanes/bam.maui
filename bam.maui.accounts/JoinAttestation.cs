using System.Security.Cryptography;
using System.Text;
using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.Accounts;

/// <summary>
/// Whether the existing device checked a joining device's hardware claim for itself (bam.maui#116).
/// </summary>
public enum JoinHardware
{
    /// <summary>The joining device's platform attestation verified: its device key is in secure hardware, as checked here.</summary>
    Verified,

    /// <summary>The joining device sent no attestation (Windows and Apple for now), so its hardware claim is its own
    /// word. The prompt says so before the owner approves.</summary>
    Unverified
}

/// <summary>
/// What an <see cref="IJoinAttestationVerifier"/> found.
/// </summary>
/// <param name="Verified">Whether the attestation verified.</param>
/// <param name="Protection">The protection it proved, when verified.</param>
/// <param name="Reason">Why it didn't verify, for the person; empty when verified.</param>
/// <param name="Retryable">The check couldn't be made this time (a status list fetch failed), not that the attestation is
/// bad: the invite stays open for another try (<see cref="DeviceAddition.CheckUnavailable"/>).</param>
public sealed record JoinAttestationVerdict(bool Verified, DeviceKeyProtection? Protection, string Reason, bool Retryable = false);

/// <summary>
/// Checks a joining device's key attestation on the existing device, before its owner is asked to approve.
/// </summary>
public interface IJoinAttestationVerifier
{
    /// <summary>Checks the attestation of the device key a join request names.</summary>
    /// <param name="attestation">The attestation the joining device sent.</param>
    /// <param name="deviceSpki">The joining device key it must attest, DER SubjectPublicKeyInfo.</param>
    /// <param name="challenge">The challenge the key must have been created with (<see cref="JoinChallengeFor"/>).</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The verdict; never throws for the attestation's content.</returns>
    Task<JoinAttestationVerdict> VerifyAsync(DeviceKeyAttestation attestation, byte[] deviceSpki, byte[] challenge, CancellationToken cancellationToken = default);

    /// <summary>The attestation challenge for a join: SHA-256 over the account, level and invite nonce, so an attestation made for
    /// another invite or account never verifies here.</summary>
    /// <param name="accountId">The invite's account.</param>
    /// <param name="level">The invite's level.</param>
    /// <param name="nonce">The invite's nonce.</param>
    /// <returns>32 bytes.</returns>
    public static byte[] JoinChallengeFor(string accountId, ProcessModes level, string nonce)
        => SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', "bam.maui.join.attest.v1", accountId, level.ToString(), nonce)));
}

/// <summary>
/// Gives the attestation status list Google publishes, so a revoked attestation key is refused.
/// </summary>
public interface IAttestationStatusSource
{
    /// <summary>The current list, or null when none can be had. A null list makes the default policy refuse.</summary>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <returns>The list, or null.</returns>
    Task<AndroidAttestationStatusList?> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Verifies Android key attestations with bam.encryption's <see cref="AndroidKeyAttestationVerifier"/>. Any other format is refused:
/// a device that can't attest sends none, and is then <see cref="JoinHardware.Unverified"/>.
/// </summary>
public sealed class AndroidJoinAttestationVerifier : IJoinAttestationVerifier
{
    private readonly IAttestationStatusSource? _statusSource;
    private readonly AndroidKeyAttestationPolicy _policy;
    private readonly AndroidKeyAttestationVerifier _verifier;

    /// <summary>Creates the verifier.</summary>
    /// <param name="statusSource">Where the status list comes from. With none, the default policy refuses every Android
    /// attestation (revocation unchecked), so a host that pairs Android devices gives one.</param>
    /// <param name="policy">The device policy; <see cref="AndroidKeyAttestationPolicy.Default"/> when null.</param>
    /// <param name="time">The clock certificates are checked against; the system clock when null.</param>
    public AndroidJoinAttestationVerifier(IAttestationStatusSource? statusSource, AndroidKeyAttestationPolicy? policy = null, TimeProvider? time = null)
    {
        _statusSource = statusSource;
        _policy = policy ?? AndroidKeyAttestationPolicy.Default;
        _verifier = new AndroidKeyAttestationVerifier(time ?? TimeProvider.System);
    }

    /// <inheritdoc />
    public async Task<JoinAttestationVerdict> VerifyAsync(DeviceKeyAttestation attestation, byte[] deviceSpki, byte[] challenge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        if (!string.Equals(attestation.Format, DeviceKeyAttestation.AndroidKey, StringComparison.Ordinal))
        {
            return new JoinAttestationVerdict(false, null, "its attestation is in a format this device can't check");
        }
        AndroidAttestationStatusList? list = null;
        if (_statusSource is not null)
        {
            try
            {
                list = await _statusSource.GetAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // No list: the policy decides, and the default refuses.
                list = null;
            }
        }
        AndroidKeyAttestationResult result = _verifier.Verify(new AndroidKeyAttestationRequest
        {
            Attestation = attestation,
            ExpectedSpki = deviceSpki,
            Challenge = challenge,
            StatusList = list,
            Policy = _policy,
        });
        if (result.Verified)
        {
            return new JoinAttestationVerdict(true, result.Protection, string.Empty);
        }
        if (result.Refusal == AndroidKeyAttestationRefusal.RevocationNotChecked)
        {
            // Not the joining device's fault: either this host gave no status source, or the fetch failed just now.
            return _statusSource is null
                ? new JoinAttestationVerdict(false, null, "this device isn't set up to check Android attestations (it has no status list source)")
                : new JoinAttestationVerdict(false, null, "Google's list of revoked attestation keys couldn't be fetched; check this device is online and enter the code again", Retryable: true);
        }
        return new JoinAttestationVerdict(false, null, ReasonFor(result.Refusal));
    }

    private static string ReasonFor(AndroidKeyAttestationRefusal? refusal) => refusal switch
    {
        AndroidKeyAttestationRefusal.Revoked => "its attestation key has been revoked",
        AndroidKeyAttestationRefusal.RootOfTrustRejected => "its boot state or bootloader lock doesn't meet the policy",
        AndroidKeyAttestationRefusal.SoftwareSecurityLevel => "its keys aren't in secure hardware (an emulator or a software key store)",
        AndroidKeyAttestationRefusal.ChallengeMismatch or AndroidKeyAttestationRefusal.KeyMismatch => "its attestation was made for another key or invite",
        _ => "its attestation doesn't verify (" + (refusal?.ToString() ?? "unknown") + ")",
    };
}

/// <summary>
/// Fetches Google's attestation status list (https://android.googleapis.com/attestation/status) and keeps it for
/// <see cref="RefreshAfter"/>. A failed fetch falls back to a copy no older than <see cref="MaximumAge"/>; past that, it
/// gives none, so a stale list never passes as fresh.
/// </summary>
public sealed class GoogleAttestationStatusSource : IAttestationStatusSource
{
    /// <summary>Where Google publishes the list.</summary>
    public static readonly Uri StatusUri = new Uri("https://android.googleapis.com/attestation/status");

    /// <summary>How long a fetched list is used before fetching again.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(12);

    /// <summary>The oldest list used when a fetch fails.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(24);

    internal const int MaxBytes = 4 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private AndroidAttestationStatusList? _list;
    private DateTimeOffset _fetched;

    /// <summary>Creates the source.</summary>
    /// <param name="http">The client to fetch with; the caller owns it.</param>
    /// <param name="time">The clock; the system clock when null.</param>
    public GoogleAttestationStatusSource(HttpClient http, TimeProvider? time = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<AndroidAttestationStatusList?> GetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (_list is not null && now - _fetched < RefreshAfter)
            {
                return _list;
            }
            AndroidAttestationStatusList? fetched = await FetchAsync(cancellationToken).ConfigureAwait(false);
            if (fetched is not null)
            {
                _list = fetched;
                _fetched = now;
                return fetched;
            }
            return _list is not null && now - _fetched < MaximumAge ? _list : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Whether the answer came from <see cref="StatusUri"/>'s host over https. A host's <see cref="HttpClient"/> may
    /// follow redirects, so the final address is checked, not only the one asked for.
    /// </summary>
    internal static bool CameFromGoogle(HttpResponseMessage response)
    {
        Uri? final = response.RequestMessage?.RequestUri;
        return final is not null
            && final.Scheme == Uri.UriSchemeHttps
            && string.Equals(final.Host, StatusUri.Host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads at most <see cref="MaxBytes"/>, with or without a <c>Content-Length</c>; null past that.</summary>
    internal static async Task<byte[]?> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream copy = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (copy.Length + read > MaxBytes)
            {
                return null;
            }
            copy.Write(buffer, 0, read);
        }
        return copy.ToArray();
    }

    private async Task<AndroidAttestationStatusList?> FetchAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(StatusUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes || !CameFromGoogle(response))
            {
                return null;
            }
            byte[]? body = await ReadBoundedAsync(response.Content, cancellationToken).ConfigureAwait(false);
            if (body is null)
            {
                return null;
            }
            return AndroidAttestationStatusList.TryParse(Encoding.UTF8.GetString(body), out AndroidAttestationStatusList? list, out _) ? list : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or ArgumentException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            return null;
        }
    }
}
