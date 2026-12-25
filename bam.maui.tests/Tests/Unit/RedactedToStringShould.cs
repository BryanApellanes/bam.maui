using System.Reflection;
using System.Runtime.CompilerServices;
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// Every type that overrides ToString to redact a secret, a challenge, a ceremony id or personal data prints its type name
/// only, so none of it reaches a log through string formatting (bam.maui#96).
/// </summary>
[UnitTestMenu("RedactedToString Should", Selector = "rdts")]
public class RedactedToStringShould : UnitTestMenuContainer
{
    public RedactedToStringShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    /// <summary>
    /// The types whose ToString must name the type only.  A new type holding anything like the above is added here along with
    /// its override; a type dropped from this list, or an override removed, is a review question.  DeviceLinkPreview keeps the
    /// generated ToString on purpose (bam.maui#98): its link id claims nothing without the ticket's secret, and the approving
    /// person is shown its device name and platform anyway.
    /// </summary>
    private static readonly Type[] Redacted =
    [
        typeof(PasskeyRegistrationRequest), typeof(PasskeyRegistrationChallenge), typeof(PasskeyAdditionalRegistrationChallenge),
        typeof(PasskeyAuthenticationChallenge), typeof(PasskeyProfile), typeof(PasskeySignIn), typeof(PasskeyCredential),
        typeof(PasskeyHandoverChallenge), typeof(PasskeyRecoveryChallenge), typeof(PasskeyPendingRecovery),
        typeof(WebAuthnCreationOptions), typeof(WebAuthnRequestOptions), typeof(WebAuthnRegistrationResponse), typeof(WebAuthnAssertionResponse),
        typeof(WebAuthnCredentialDescriptor), typeof(WebAuthnCreationRequest), typeof(WebAuthnAssertionRequest),
        typeof(DeviceLinkTicket), typeof(DeviceLinkApproval)
    ];

    private const string Marker = "redaction-marker";

    [UnitTest]
    public void NameTheTypeOnlyForEveryRedactedType()
    {
        After.Setup(reg => reg.Set(Redacted))
        .When<Type[]>("formats an instance of each redacted type, made without a constructor and with a marker in every string field", (types, reg) =>
        {
            List<string> printsMore = new List<string>();
            foreach (Type type in types)
            {
                // An override that returns nameof(...) reads no field, so an instance with every field unset is enough.  Without
                // it a record prints "Name { Field = ... }" (the compiler declares that ToString on the record itself, so checking
                // where ToString is declared proves nothing) and a class prints its full name.
                // Every string field, backing fields included, holds a marker, so an override that prints a field only when
                // it is set fails too.
                object instance = RuntimeHelpers.GetUninitializedObject(type);
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (field.FieldType == typeof(string))
                    {
                        field.SetValue(instance, Marker);
                    }
                }

                string formatted = instance.ToString() ?? string.Empty;
                if (formatted != type.Name)
                {
                    printsMore.Add($"{type.Name}: {formatted}");
                }
            }

            return new SweepOutcome(types.Length, printsMore);
        })
        .TheTest
        .ShouldPass<SweepOutcome>((because, outcome) =>
        {
            because.ItsTrue("the sweep covers all 19 redacted types", outcome.Checked == 19);
            because.ItsTrue($"each prints its type name only (got: {string.Join("; ", outcome.PrintsMore)})", outcome.PrintsMore.Count == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheProfileEmailOutOfFormattedText()
    {
        After.Setup(reg => reg.Set(new PasskeyProfile { DisplayName = "Ada Secretname", Email = "ada.secret@example.com" }))
        .When<PasskeyProfile>("formats a profile directly and in an interpolated string", (profile, reg) =>
        {
            return new ProfileOutcome(profile.ToString(), $"profile {profile}");
        })
        .TheTest
        .ShouldPass<ProfileOutcome>((because, outcome) =>
        {
            because.ItsTrue("a profile names its type only", outcome.Direct == nameof(PasskeyProfile));
            because.ItsTrue("an interpolated profile shows neither the email nor the display name",
                !outcome.Interpolated.Contains("secret", StringComparison.OrdinalIgnoreCase) && !outcome.Interpolated.Contains("Ada"));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private sealed record SweepOutcome(int Checked, List<string> PrintsMore);

    private sealed record ProfileOutcome(string Direct, string Interpolated);
}
