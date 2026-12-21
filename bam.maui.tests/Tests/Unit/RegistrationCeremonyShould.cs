using System.Net;
using System.Text.Json;
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>bam.maui#43: registration sends back the ceremony id bam.useraccounts#23 requires, and still works without one.</summary>
[UnitTestMenu("Registration ceremony Should", Selector = "rgcm")]
public class RegistrationCeremonyShould : UnitTestMenuContainer
{
    public RegistrationCeremonyShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void SendBackTheCeremonyIdTheBeginIssued()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs up and adds a passkey through the client against a server that issues ceremony ids", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"r\",\"ceremonyId\":\"reg-1\"},\"ceremonyId\":\"reg-1\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"a\",\"ceremonyId\":\"add-1\"},\"ceremonyId\":\"add-1\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"credentialId\":\"Y3JlZC0y\"}");
            PasskeyResults results = Run(endpoints);
            return new CeremonyOutcome(results.Registered, results.Added, CeremonyOf(endpoints.Requests[1]), CeremonyOf(endpoints.Requests[3]), endpoints.Requests[1].Body!.Contains("\"credential\""));
        })
        .TheTest
        .ShouldPass<CeremonyOutcome>((because, outcome) =>
        {
            because.ItsTrue("sign-up succeeds", outcome.Registered);
            because.ItsTrue("adding a passkey succeeds", outcome.Added);
            because.ItsTrue("sign-up's completion names its begin's ceremony: " + outcome.RegistrationCeremony, outcome.RegistrationCeremony == "reg-1");
            because.ItsTrue("and still carries the credential", outcome.CredentialSent);
            because.ItsTrue("adding's completion names its begin's ceremony: " + outcome.AdditionalCeremony, outcome.AdditionalCeremony == "add-1");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StillRegisterAgainstAServerWithoutCeremonyIds()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs up and adds a passkey against a server from before bam.useraccounts#23", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"r\"}}");
            endpoints.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"a\"},\"ceremonyId\":null}");
            endpoints.Respond(HttpStatusCode.OK, "{\"credentialId\":\"Y3JlZC0y\"}");
            PasskeyResults results = Run(endpoints);
            return new CeremonyOutcome(results.Registered, results.Added, CeremonyOf(endpoints.Requests[1]), CeremonyOf(endpoints.Requests[3]), true);
        })
        .TheTest
        .ShouldPass<CeremonyOutcome>((because, outcome) =>
        {
            because.ItsTrue("sign-up still succeeds", outcome.Registered);
            because.ItsTrue("adding still succeeds", outcome.Added);
            because.ItsTrue("and neither completion invents a ceremony id: " + outcome.RegistrationCeremony + "|" + outcome.AdditionalCeremony, outcome.RegistrationCeremony is null && outcome.AdditionalCeremony is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseACeremonyIdThatIsNotTheContract()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("begins with a numeric ceremony id and with an oversized one, and formats a challenge", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"r\"},\"ceremonyId\":42}");
            endpoints.Respond(HttpStatusCode.OK, "{\"options\":{\"challenge\":\"a\"},\"ceremonyId\":\"" + new string('x', 4096) + "\"}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            PasskeyException? numeric = Thrown(() => backend.BeginRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada" }).GetAwaiter().GetResult());
            PasskeyException? oversized = Thrown(() => backend.BeginAdditionalRegistrationChallengeAsync().GetAwaiter().GetResult());
            string formatted = new PasskeyRegistrationChallenge { Options = new WebAuthnCreationOptions("{}"), CeremonyId = "secret-ceremony" }.ToString()
                + new PasskeyAdditionalRegistrationChallenge { Options = new WebAuthnCreationOptions("{}"), CeremonyId = "secret-ceremony" }.ToString();
            return new BadCeremonyOutcome(numeric?.Category, oversized?.Category, formatted.Contains("secret-ceremony"));
        })
        .TheTest
        .ShouldPass<BadCeremonyOutcome>((because, outcome) =>
        {
            because.ItsTrue("a ceremony id that isn't a string is a bad answer: " + outcome.Numeric, outcome.Numeric == PasskeyErrorCategory.InvalidServerResponse);
            because.ItsTrue("so is one past the bound: " + outcome.Oversized, outcome.Oversized == PasskeyErrorCategory.InvalidServerResponse);
            because.ItsTrue("and a challenge never prints its ceremony id", !outcome.Printed);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static PasskeyResults Run(FakeAccountEndpoints endpoints)
    {
        PasskeyConfiguration configuration = PasskeyClientFixture.ValidConfiguration();
        using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(configuration, null, endpoints);
        PasskeyClient client = new PasskeyClient(backend, new FakePasskeyAuthenticator(new CallLog()), configuration, new PasskeyErrorNormalizer(configuration.Messages));
        bool registered = client.RegisterPasskeyAsync(new PasskeyRegistrationRequest { Handle = "ada" }).GetAwaiter().GetResult().Succeeded;
        bool added = client.AddPasskeyAsync("laptop").GetAwaiter().GetResult().Succeeded;
        return new PasskeyResults(registered, added);
    }

    private static string? CeremonyOf(RecordedRequest request)
    {
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        return body.RootElement.TryGetProperty("ceremonyId", out JsonElement value) ? value.GetString() : null;
    }

    private static PasskeyException? Thrown(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (PasskeyException exception)
        {
            return exception;
        }
    }

    private sealed record PasskeyResults(bool Registered, bool Added);

    private sealed record CeremonyOutcome(bool Registered, bool Added, string? RegistrationCeremony, string? AdditionalCeremony, bool CredentialSent);

    private sealed record BadCeremonyOutcome(PasskeyErrorCategory? Numeric, PasskeyErrorCategory? Oversized, bool Printed);
}
