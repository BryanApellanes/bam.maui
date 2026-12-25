using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The device-linking records never print what claims or approves a link (bam.maui#46).</summary>
[UnitTestMenu("DeviceLinkModels Should", Selector = "dlmo")]
public class DeviceLinkModelsShould : UnitTestMenuContainer
{
    public DeviceLinkModelsShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void KeepLinkSecretsOutOfFormattedText()
    {
        After.Setup(reg => reg.Set(new DeviceLinkTicket
        {
            LinkId = "link-id-secret",
            LinkSecret = "link-secret-value",
            UserCode = "SECR-ETCD",
            VerificationUri = "https://example.test/link?secret=1",
            ExpiresUtc = DateTimeOffset.UnixEpoch,
            Interval = TimeSpan.FromSeconds(5)
        }))
        .When<DeviceLinkTicket>("formats a ticket, an approval and an approved claim, directly and in a string", (ticket, reg) =>
        {
            DeviceLinkApproval approval = new DeviceLinkApproval { LinkId = "link-id-secret", Options = new WebAuthnRequestOptions("{\"challenge\":\"secret\"}") };
            DeviceLinkClaim claim = new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"secret\"}") };
            return new FormattedOutcome(ticket.ToString(), $"ticket {ticket}", approval.ToString(), claim.ToString());
        })
        .TheTest
        .ShouldPass<FormattedOutcome>((because, outcome) =>
        {
            because.ItsTrue("a ticket names its type only", outcome.Ticket == nameof(DeviceLinkTicket));
            because.ItsTrue("a ticket in an interpolated string shows no secret, id, code or address",
                !outcome.Interpolated.Contains("secret", StringComparison.OrdinalIgnoreCase) && !outcome.Interpolated.Contains("SECR"));
            because.ItsTrue("an approval names its type only", outcome.Approval == nameof(DeviceLinkApproval));
            because.ItsTrue("an approved claim does not print its creation options", !outcome.Claim.Contains("secret"));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private sealed record FormattedOutcome(string Ticket, string Interpolated, string Approval, string Claim);
}
