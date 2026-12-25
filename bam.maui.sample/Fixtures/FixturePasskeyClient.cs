using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample.Fixtures;

/// <summary>
/// A passkey client for the fixture screens (bam.maui#74): it lists one passkey per fixture name and reaches no backend.
/// Anything else it is asked to do fails with a message that says it is a fixture.
/// </summary>
public sealed class FixturePasskeyClient : IPasskeyClient
{
    private static readonly DateTime Created = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>The passkeys the list shows: one per fixture name, named after it and on a device of that name.</summary>
    public static IReadOnlyList<PasskeyCredential> Passkeys { get; } = FixtureNames.All
        .Select((name, index) => new PasskeyCredential
        {
            CredentialId = "fixture-" + name.Key,
            Name = name.Value,
            Device = name.Value,
            CreatedUtc = Created.AddDays(index),
            LastUsedUtc = Created.AddDays(index + 1),
            IsCurrent = index == 0,
        })
        .ToList();

    /// <inheritdoc />
    public Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <inheritdoc />
    public Task<PasskeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default) => Task.FromResult(Capabilities());

    /// <inheritdoc />
    public Task<PasskeyResult<IReadOnlyList<PasskeyCredential>>> GetRegisteredPasskeysAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(PasskeyResult<IReadOnlyList<PasskeyCredential>>.Success(Passkeys));

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> RegisterPasskeyAsync(PasskeyRegistrationRequest request, CancellationToken cancellationToken = default) => Fails<PasskeySignIn>();

    /// <inheritdoc />
    public Task<PasskeyResult<string>> AddPasskeyAsync(string? name = null, CancellationToken cancellationToken = default) => Fails<string>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateAsync(CancellationToken cancellationToken = default) => Fails<PasskeySignIn>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateWithUsernameAsync(string handle, CancellationToken cancellationToken = default) => Fails<PasskeySignIn>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, CancellationToken cancellationToken = default) => Fails<PasskeySignOut>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, PasskeyKeySetRemoval keySet, CancellationToken cancellationToken = default) => Fails<PasskeySignOut>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> HandOverKeySetAsync(string credentialId, string? heirCredentialId = null, CancellationToken cancellationToken = default) => Fails<PasskeySignOut>();

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeyRecoveryStarted>> RecoverKeySetAsync(string heirCredentialId, string? removedCredentialId = null, CancellationToken cancellationToken = default) => Fails<PasskeyRecoveryStarted>();

    /// <inheritdoc />
    public Task<PasskeyResult> CancelKeySetRecoveryAsync(string recoveryId, CancellationToken cancellationToken = default) => Task.FromResult(PasskeyResult.Failure(Error()));

    /// <inheritdoc />
    public Task<PasskeyResult> RenamePasskeyAsync(string credentialId, string? name, CancellationToken cancellationToken = default) => Task.FromResult(PasskeyResult.Failure(Error()));

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> SignOutAsync(CancellationToken cancellationToken = default) => Fails<PasskeySignOut>();

    /// <inheritdoc />
    public Task<PasskeyResult> SaveProfileAsync(PasskeyProfile profile, CancellationToken cancellationToken = default) => Task.FromResult(PasskeyResult.Failure(Error()));

    /// <inheritdoc />
    public Task<PasskeyStatus> GetPasskeyStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new PasskeyStatus { Capabilities = Capabilities() });

    private static PasskeyCapabilities Capabilities() => new PasskeyCapabilities { Availability = PasskeyAvailability.Available, SupportsDiscoverableCredentials = true };

    internal static PasskeyError Error() => new PasskeyError(PasskeyErrorCategory.FeatureDisabled, "This is a fixture screen: it only shows names.");

    private static Task<PasskeyResult<TValue>> Fails<TValue>() => Task.FromResult(PasskeyResult<TValue>.Failure(Error()));
}
