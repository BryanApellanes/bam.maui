using Bam.Maui.Passkeys;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>A backend written before the members with defaults existed: it implements only the members it must, so their defaults run.</summary>
public sealed class OlderPasskeyBackend : IPasskeyBackend
{
    public Task<PasskeyRegistrationChallenge> BeginRegistrationAsync(PasskeyRegistrationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeySignIn> CompleteRegistrationAsync(PasskeyRegistrationRequest request, WebAuthnRegistrationResponse response, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<WebAuthnCreationOptions> BeginAdditionalRegistrationAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<string> CompleteAdditionalRegistrationAsync(WebAuthnRegistrationResponse response, string? name = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyAuthenticationChallenge> BeginAuthenticationAsync(string? handle, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeySignIn> CompleteAuthenticationAsync(PasskeyAuthenticationChallenge challenge, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<PasskeyCredential>> GetPasskeysAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeySignOut> DeletePasskeyAsync(string credentialId, PasskeyKeySetRemoval keySet, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyHandoverChallenge> BeginKeySetHandoverAsync(string credentialId, string? heirCredentialId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeySignOut> CompleteKeySetHandoverAsync(string credentialId, PasskeyHandoverChallenge challenge, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyRecoveryChallenge> BeginKeySetRecoveryAsync(string? removedCredentialId, string? heirCredentialId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyRecoveryStarted> CompleteKeySetRecoveryAsync(PasskeyRecoveryChallenge challenge, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task CancelKeySetRecoveryAsync(string recoveryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RenamePasskeyAsync(string credentialId, string? name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeySignOut> SignOutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SaveProfileAsync(PasskeyProfile profile, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>A client written before the members with defaults existed: it implements only the members it must, so their defaults run.</summary>
public sealed class OlderPasskeyClient : IPasskeyClient
{
    public Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignIn>> RegisterPasskeyAsync(PasskeyRegistrationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<string>> AddPasskeyAsync(string? name = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateWithUsernameAsync(string handle, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<IReadOnlyList<PasskeyCredential>>> GetRegisteredPasskeysAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, PasskeyKeySetRemoval keySet, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignOut>> HandOverKeySetAsync(string credentialId, string? heirCredentialId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeyRecoveryStarted>> RecoverKeySetAsync(string heirCredentialId, string? removedCredentialId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult> CancelKeySetRecoveryAsync(string recoveryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult> RenamePasskeyAsync(string credentialId, string? name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult<PasskeySignOut>> SignOutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyResult> SaveProfileAsync(PasskeyProfile profile, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<PasskeyStatus> GetPasskeyStatusAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
