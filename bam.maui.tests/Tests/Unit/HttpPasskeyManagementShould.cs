using System.Net;
using System.Text.Json;
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

[UnitTestMenu("Http Passkey Management Should", Selector = "pkhm")]
public class HttpPasskeyManagementShould : UnitTestMenuContainer
{
    private const string Credential = "{\"id\":\"AQID\",\"rawId\":\"AQID\",\"type\":\"public-key\",\"response\":{\"clientDataJSON\":\"e30\"}}";
    private const string SessionCookie = ".Bam.Account=s3ss10n; Path=/; Secure; HttpOnly; SameSite=Lax";

    public HttpPasskeyManagementShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void ManageTheSignedInAccount()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs up without a profile, lists, adds a named passkey, renames and clears a name, saves the profile, then removes the session's passkey", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"ada\",\"nextUrl\":\"/\",\"profileCreated\":false}", SessionCookie)
                .Respond(HttpStatusCode.OK, "{\"passkeys\":[{\"id\":\"AQID\",\"name\":null,\"createdUtc\":\"2026-11-01T10:00:00Z\",\"current\":true,\"registeredKeySet\":true,\"device\":null,\"backedUp\":null},{\"id\":\"BAUG\",\"name\":\"Laptop\",\"createdUtc\":\"2026-11-02T10:00:00Z\",\"current\":false,\"registeredKeySet\":false,\"device\":\"" + LongestDevice + "\",\"backedUp\":false},{\"id\":\"BwgJ\",\"backedUp\":true}]}")
                .Respond(HttpStatusCode.OK, "{\"options\":{\"rp\":{\"id\":\"example.com\"}}}")
                .Respond(HttpStatusCode.OK, "{\"credentialId\":\"CgsM\"}")
                .Respond(HttpStatusCode.NoContent, null)
                .Respond(HttpStatusCode.NoContent, null)
                .Respond(HttpStatusCode.NoContent, null)
                .Respond(HttpStatusCode.OK, "{\"signedOut\":true,\"nextUrl\":\"/account/signedout\"}")
                .Respond(HttpStatusCode.Unauthorized, "{\"error\":\"NotSignedIn\",\"message\":\"x\"}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
            PasskeyRegistrationRequest form = new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" };

            PasskeySignIn signIn = backend.CompleteRegistrationAsync(form, new WebAuthnRegistrationResponse(Credential)).GetAwaiter().GetResult();
            IReadOnlyList<PasskeyCredential> passkeys = backend.GetPasskeysAsync().GetAwaiter().GetResult();
            backend.BeginAdditionalRegistrationAsync().GetAwaiter().GetResult();
            string added = backend.CompleteAdditionalRegistrationAsync(new WebAuthnRegistrationResponse(Credential), "My phone").GetAwaiter().GetResult();
            backend.RenamePasskeyAsync("BAUG", "Work laptop").GetAwaiter().GetResult();
            backend.RenamePasskeyAsync("BAUG", "  ").GetAwaiter().GetResult();
            backend.SaveProfileAsync(new PasskeyProfile { DisplayName = "Ada", Email = "ada@example.com" }).GetAwaiter().GetResult();
            PasskeySignOut removed = backend.DeletePasskeyAsync("AQID").GetAwaiter().GetResult();
            PasskeyException? afterRemoval = Caught(() => backend.GetPasskeysAsync());

            List<RecordedRequest> requests = fake.Requests;
            using JsonDocument addBody = JsonDocument.Parse(requests[3].Body!);
            using JsonDocument profileBody = JsonDocument.Parse(requests[6].Body!);
            return new ManageOutcome(
                signIn.ProfileCreated,
                string.Join(";", passkeys.Select(Describe)),
                Members(addBody.RootElement) + "|" + addBody.RootElement.GetProperty("name").GetString(),
                added,
                requests[4].Method + " " + requests[4].Uri + " " + requests[4].Body,
                requests[5].Body ?? "no body",
                requests[6].Method + " " + requests[6].Uri + " " + Members(profileBody.RootElement),
                string.Join(",", requests.Skip(1).Select(request => request.Cookie ?? "none")),
                string.Join(",", requests.Select(request => request.AccountHeader ?? "missing")),
                requests.Any(request => request.HasOrigin),
                requests[7].Method + " " + requests[7].Uri,
                removed.SignedOut + "|" + removed.NextUrl,
                afterRemoval?.Category);
        })
        .TheTest
        .ShouldPass<ManageOutcome>((because, outcome) =>
        {
            because.ItsTrue("a sign-up without its profile says so", !outcome.ProfileCreated);
            because.ItsTrue("the list carries the session and key-set flags, and leaves unreported ones null: " + outcome.Passkeys,
                outcome.Passkeys == "AQID|-|current=True|keyset=True|device=null|backedUp=null;BAUG|Laptop|current=False|keyset=False|device=" + LongestDevice + "|backedUp=False;BwgJ|-|current=null|keyset=null|device=null|backedUp=True");
            because.ItsTrue("adding sends the credential and the name: " + outcome.AddMembers, outcome.AddMembers == "credential,name|My phone");
            because.ItsTrue("and returns the new id", outcome.Added == "CgsM");
            because.ItsTrue("a rename posts the name to the passkey: " + outcome.Rename, outcome.Rename == "POST https://example.com/account/passkeys/BAUG/name {\"name\":\"Work laptop\"}");
            because.ItsTrue("a blank name clears it: " + outcome.ClearedName, outcome.ClearedName == "{\"name\":null}");
            because.ItsTrue("the profile posts the name and email: " + outcome.Profile, outcome.Profile == "POST https://example.com/account/profile displayName,email");
            because.ItsTrue("the session rides on every signed-in call, and not after the session ended: " + outcome.Cookies,
                outcome.Cookies == ".Bam.Account=s3ss10n,.Bam.Account=s3ss10n,.Bam.Account=s3ss10n,.Bam.Account=s3ss10n,.Bam.Account=s3ss10n,.Bam.Account=s3ss10n,.Bam.Account=s3ss10n,none");
            because.ItsTrue("every call carries the header: " + outcome.Headers, !outcome.Headers.Contains("missing"));
            because.ItsTrue("and none an Origin", !outcome.AnyOrigin);
            because.ItsTrue("removal is a DELETE on the passkey: " + outcome.Delete, outcome.Delete == "DELETE https://example.com/account/passkeys/AQID");
            because.ItsTrue("removing the session's passkey reports the sign-out: " + outcome.Removed, outcome.Removed == "True|/account/signedout");
            because.ItsTrue("the next call is not signed in", outcome.AfterRemoval == PasskeyErrorCategory.NotSignedIn);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ForgetTheSessionOnSignOut()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs in, removes a passkey that keeps the session, signs out, then calls again", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\"}", SessionCookie)
                .Respond(HttpStatusCode.OK, "{\"signedOut\":false,\"nextUrl\":null}")
                .Respond(HttpStatusCode.OK, "{\"passkeys\":[]}")
                .Respond(HttpStatusCode.OK, "{\"signedOut\":false,\"nextUrl\":\"//evil.example\"}")
                .Respond(HttpStatusCode.OK, "{\"passkeys\":[]}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);

            PasskeySignIn signIn = backend.CompleteAuthenticationAsync(new PasskeyAuthenticationChallenge { Options = new WebAuthnRequestOptions("{}"), CeremonyId = "c-1" }, new WebAuthnAssertionResponse(Credential)).GetAwaiter().GetResult();
            PasskeySignOut kept = backend.DeletePasskeyAsync("BAUG").GetAwaiter().GetResult();
            backend.GetPasskeysAsync().GetAwaiter().GetResult();
            PasskeySignOut signedOut = backend.SignOutAsync().GetAwaiter().GetResult();
            backend.GetPasskeysAsync().GetAwaiter().GetResult();

            List<RecordedRequest> requests = fake.Requests;
            return new SignOutOutcome(
                signIn.ProfileCreated,
                kept.SignedOut,
                requests[2].Cookie,
                requests[3].Method + " " + requests[3].Uri + " " + requests[3].Body,
                signedOut.SignedOut + "|" + (signedOut.NextUrl ?? "null"),
                requests[4].Cookie);
        })
        .TheTest
        .ShouldPass<SignOutOutcome>((because, outcome) =>
        {
            because.ItsTrue("a sign-in that doesn't mention the profile has one", outcome.ProfileCreated);
            because.ItsTrue("removing another passkey keeps the session", !outcome.KeptSignedOut);
            because.ItsTrue("so its cookie is still sent: " + outcome.CookieAfterRemoval, outcome.CookieAfterRemoval == ".Bam.Account=s3ss10n");
            because.ItsTrue("sign-out posts an empty object: " + outcome.SignOut, outcome.SignOut == "POST https://example.com/account/signout {}");
            because.ItsTrue("its next URL off the site is dropped: " + outcome.SignedOut, outcome.SignedOut == "False|null");
            because.ItsTrue("and the cookie is forgotten even when the server says no session ended", outcome.CookieAfterSignOut is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ForgetTheSessionWhenSignOutFails()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs in, then signs out offline, against a 500, and against a reply without signedOut", (unused, reg) =>
        {
            string offline = FailedSignOut(new FakeResponse { Throw = new HttpRequestException("offline") });
            string serverError = FailedSignOut(new FakeResponse { Status = HttpStatusCode.InternalServerError, Body = "{}" });
            string noAnswer = FailedSignOut(new FakeResponse { Body = "{\"nextUrl\":null}" });
            return new FailedSignOutOutcome(offline, serverError, noAnswer);
        })
        .TheTest
        .ShouldPass<FailedSignOutOutcome>((because, outcome) =>
        {
            because.ItsTrue("an unreachable sign-out still drops the cookie: " + outcome.Offline, outcome.Offline == "NetworkFailure|null");
            because.ItsTrue("so does one the server failed: " + outcome.ServerError, outcome.ServerError == "InvalidServerResponse|null");
            because.ItsTrue("and one whose answer isn't the contract: " + outcome.NoAnswer, outcome.NoAnswer == "InvalidServerResponse|null");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    // Signs in (setting the session cookie), signs out against the given answer, then lists: the category the sign-out
    // failed with, and the cookie the list sent.
    private static string FailedSignOut(FakeResponse signOutAnswer)
    {
        FakeAccountEndpoints fake = new FakeAccountEndpoints()
            .Respond(HttpStatusCode.OK, "{\"handle\":\"ada\"}", SessionCookie)
            .Respond(signOutAnswer)
            .Respond(HttpStatusCode.OK, "{\"passkeys\":[]}");
        using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
        backend.CompleteAuthenticationAsync(new PasskeyAuthenticationChallenge { Options = new WebAuthnRequestOptions("{}"), CeremonyId = "c-1" }, new WebAuthnAssertionResponse(Credential)).GetAwaiter().GetResult();
        PasskeyException? failed = Caught(() => backend.SignOutAsync());
        backend.GetPasskeysAsync().GetAwaiter().GetResult();
        return (failed?.Category.ToString() ?? "no failure") + "|" + (fake.Requests[2].Cookie ?? "null");
    }

    [UnitTest]
    public void RefuseMalformedManagementResponses()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("gets bad answers from each management endpoint, and an unsaved profile", (unused, reg) =>
        {
            List<string> wrong = new List<string>();
            Check(wrong, "delete without signedOut", "{\"nextUrl\":null}", backend => backend.DeletePasskeyAsync("AQID"), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "delete with a string signedOut", "{\"signedOut\":\"yes\"}", backend => backend.DeletePasskeyAsync("AQID"), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "sign-out without a body", null, backend => backend.SignOutAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a current that isn't true or false", "{\"passkeys\":[{\"id\":\"AQID\",\"current\":1}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a backedUp that isn't true or false", "{\"passkeys\":[{\"id\":\"AQID\",\"backedUp\":\"yes\"}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a device that isn't a string", "{\"passkeys\":[{\"id\":\"AQID\",\"device\":7}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a device over 128 characters", "{\"passkeys\":[{\"id\":\"AQID\",\"device\":\"" + new string('d', HttpDeviceLinkBackend.MaxDeviceTextLength + 1) + "\"}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "an added id that isn't base64url", "{\"credentialId\":\"../signout\"}", backend => backend.CompleteAdditionalRegistrationAsync(new WebAuthnRegistrationResponse(Credential)), PasskeyErrorCategory.InvalidServerResponse);
            string longName = new string('n', 257);
            Check(wrong, "a passkey name over 256 characters", "{\"passkeys\":[{\"id\":\"AQID\",\"name\":\"" + longName + "\"}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a display name over 256 characters", "{\"handle\":\"ada\",\"displayName\":\"" + longName + "\"}", backend => backend.CompleteRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" }, new WebAuthnRegistrationResponse(Credential)), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a handle over 256 characters", "{\"handle\":\"" + longName + "\"}", backend => backend.CompleteRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" }, new WebAuthnRegistrationResponse(Credential)), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a recovery that removes an over-long id", "{\"passkeys\":[],\"pendingRecovery\":{\"id\":\"cmVj\",\"removes\":\"" + new string('A', 1401) + "\",\"heir\":\"BAUG\",\"effectiveUtc\":\"2026-11-29T12:00:00Z\"}}", backend => backend.GetPasskeyListAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a profileCreated that isn't true or false", "{\"handle\":\"ada\",\"profileCreated\":\"no\"}", backend => backend.CompleteRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" }, new WebAuthnRegistrationResponse(Credential)), PasskeyErrorCategory.InvalidServerResponse);

            FakeAccountEndpoints unsaved = new FakeAccountEndpoints().Respond(HttpStatusCode.Conflict, "{\"error\":\"ProfileNotSaved\",\"message\":\"x\"}");
            using HttpPasskeyBackend profileBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, unsaved);
            PasskeyException? notSaved = Caught(() => profileBackend.SaveProfileAsync(new PasskeyProfile { DisplayName = "Ada" }));

            FakeAccountEndpoints refused = new FakeAccountEndpoints();
            using HttpPasskeyBackend renameBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, refused);
            PasskeyException? unsafeRename = Caught(() => renameBackend.RenamePasskeyAsync("../signout", "x"));

            // At the cap, both names are kept whole.
            string atCap = new string('n', 256);
            FakeAccountEndpoints edge = new FakeAccountEndpoints()
                .Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"" + atCap + "\"}", SessionCookie)
                .Respond(HttpStatusCode.OK, "{\"passkeys\":[{\"id\":\"AQID\",\"name\":\"" + atCap + "\"}]}");
            using HttpPasskeyBackend edgeBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, edge);
            PasskeySignIn signedUp = edgeBackend.CompleteRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" }, new WebAuthnRegistrationResponse(Credential)).GetAwaiter().GetResult();
            string? listedName = edgeBackend.GetPasskeysAsync().GetAwaiter().GetResult()[0].Name;
            bool atCapKept = signedUp.DisplayName == atCap && listedName == atCap;
            return new MalformedOutcome(string.Join("; ", wrong), notSaved?.Category, notSaved?.BackendCode, unsafeRename?.Category, refused.Requests.Count, atCapKept);
        })
        .TheTest
        .ShouldPass<MalformedOutcome>((because, outcome) =>
        {
            because.ItsTrue("every bad answer is an invalid server response: " + outcome.Wrong, outcome.Wrong.Length == 0);
            because.ItsTrue("an unsaved profile is an unknown failure, not a verification one: " + outcome.NotSaved, outcome.NotSaved == PasskeyErrorCategory.Unknown);
            because.ItsTrue("and keeps the server's code", outcome.NotSavedCode == "ProfileNotSaved");
            because.ItsTrue("an unsafe id is never renamed", outcome.UnsafeRename == PasskeyErrorCategory.InvalidOptions);
            because.ItsTrue("and nothing is sent", outcome.RenameSent == 0);
            because.ItsTrue("names of exactly 256 characters are kept whole", outcome.AtCapKept);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static void Check(List<string> wrong, string name, string? body, Func<HttpPasskeyBackend, Task> call, PasskeyErrorCategory expected)
    {
        FakeAccountEndpoints fake = new FakeAccountEndpoints().Respond(HttpStatusCode.OK, body);
        using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
        PasskeyErrorCategory? got = Caught(() => call(backend))?.Category;
        if (got != expected)
        {
            wrong.Add(name + ": " + (got?.ToString() ?? "no failure"));
        }
    }

    [UnitTest]
    public void ReportUnreadableTextAsABadAnswer()
    {
        After.Setup(reg => reg.Set(new List<string>()))
        .When<List<string>>("answers with strings holding an escaped lone surrogate on every kind of route, then a valid pair", (wrong, reg) =>
        {
            string high = "\\" + "uD800";
            string low = "\\" + "uDC00";
            string pair = "\\" + "uD83D" + "\\" + "uDCF1";
            Check(wrong, "a passkey name with a lone high surrogate", "{\"passkeys\":[{\"id\":\"AQID\",\"name\":\"Lap" + high + "\"}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a passkey id with a lone low surrogate", "{\"passkeys\":[{\"id\":\"" + low + "\"}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a display name with a lone surrogate", "{\"handle\":\"ada\",\"displayName\":\"" + high + "\"}", backend => backend.CompleteRegistrationAsync(new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" }, new WebAuthnRegistrationResponse(Credential)), PasskeyErrorCategory.InvalidServerResponse);
            using (JsonDocument options = JsonDocument.Parse("{\"rp\":{\"id\":\"" + high + "\"},\"transports\":[\"usb\",\"" + low + "\"]}"))
            {
                PasskeyErrorCategory? rpId = Caught(() => Task.FromResult(WebAuthnOptionsJson.OptionalString(options.RootElement.GetProperty("rp"), "id", "rp.id")))?.Category;
                PasskeyErrorCategory? transports = Caught(() => Task.FromResult(WebAuthnOptionsJson.Strings(options.RootElement, "transports", "transports")))?.Category;
                if (rpId != PasskeyErrorCategory.InvalidOptions || transports != PasskeyErrorCategory.InvalidOptions)
                {
                    wrong.Add("WebAuthn options with a lone surrogate: rp.id " + (rpId?.ToString() ?? "no failure") + ", transports " + (transports?.ToString() ?? "no failure"));
                }
            }

            FakeAccountEndpoints preview = new FakeAccountEndpoints().Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"" + low + "\"}");
            using HttpPasskeyBackend previewBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, preview);
            PasskeyErrorCategory? previewed = Caught(() => new HttpDeviceLinkBackend(previewBackend).PreviewAsync("ABCD-EFGH"))?.Category;
            if (previewed != PasskeyErrorCategory.InvalidServerResponse)
            {
                wrong.Add("a preview device name with a lone surrogate: " + (previewed?.ToString() ?? "no failure"));
            }

            FakeAccountEndpoints refusal = new FakeAccountEndpoints().Respond(HttpStatusCode.Conflict, "{\"error\":\"" + high + "\",\"message\":\"x\"}");
            using HttpPasskeyBackend refusalBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, refusal);
            PasskeyException? refused = Caught(() => refusalBackend.RenamePasskeyAsync("AQID", "x"));
            if (refused is null || refused.Category != PasskeyErrorCategory.ServerVerificationFailed || refused.BackendCode is not null)
            {
                wrong.Add("a refusal whose code has a lone surrogate: " + (refused is null ? "no failure" : refused.Category + "/" + (refused.BackendCode ?? "no code")));
            }

            Check(wrong, "a member name with a lone surrogate after the list", "{\"passkeys\":[],\"" + high + "\":1}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a member name with a lone surrogate before the list", "{\"" + high + "\":1,\"passkeys\":[]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);
            Check(wrong, "a nested member name with a lone surrogate", "{\"passkeys\":[{\"id\":\"AQID\",\"" + low + "\":true}]}", backend => backend.GetPasskeysAsync(), PasskeyErrorCategory.InvalidServerResponse);

            FakeAccountEndpoints datedPreview = new FakeAccountEndpoints().Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z" + high + "\",\"deviceName\":\"Pixel\"}");
            using HttpPasskeyBackend datedBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, datedPreview);
            PasskeyErrorCategory? dated = Caught(() => new HttpDeviceLinkBackend(datedBackend).PreviewAsync("ABCD-EFGH"))?.Category;
            if (dated != PasskeyErrorCategory.InvalidServerResponse)
            {
                wrong.Add("a preview date with a lone surrogate: " + (dated?.ToString() ?? "no failure"));
            }

            PasskeyException? tooNew = Refused("{\"error\":\"HeirTooNew\",\"message\":\"x\",\"eligibleUtc\":\"2026-12-03T08:00:00Z\"}");
            PasskeyException? tooNewBadDate = Refused("{\"error\":\"HeirTooNew\",\"message\":\"x\",\"eligibleUtc\":\"2026-12-03T08:00:00Z" + low + "\"}");
            if (tooNew is null || tooNewBadDate is null || tooNewBadDate.Category != tooNew.Category || tooNewBadDate.BackendCode != "HeirTooNew" || tooNewBadDate.EligibleUtc is not null || tooNew.EligibleUtc is null)
            {
                wrong.Add("a HeirTooNew refusal whose date has a lone surrogate: " + (tooNewBadDate is null ? "no failure" : tooNewBadDate.Category + "/" + (tooNewBadDate.BackendCode ?? "no code") + "/" + (tooNewBadDate.EligibleUtc?.ToString("o") ?? "no date")));
            }
            // A bad member name is ignored wherever it sits: the readable code and date still count.
            string date = "\"eligibleUtc\":\"2026-12-03T08:00:00Z\"";
            string[] namedRefusals =
            {
                "{\"" + high + "\":1,\"error\":\"x\"}",
                "{\"error\":\"x\",\"" + high + "\":1}",
                "{\"error\":\"HeirTooNew\",\"" + high + "\":1," + date + "}",
                "{\"error\":\"HeirTooNew\"," + date + ",\"" + low + "abcdefghijklmnop\":1}",
                // Duplicates: the last readable "error" wins, as with TryGetProperty.
                "{\"error\":\"x\",\"" + high + "\":1,\"error\":\"HeirTooNew\"," + date + "}",
            };
            foreach (string body in namedRefusals)
            {
                PasskeyException? refusedByName = Refused(body);
                bool heir = body.Contains("HeirTooNew", StringComparison.Ordinal);
                PasskeyErrorCategory expectedCategory = heir ? tooNew!.Category : PasskeyErrorCategory.ServerVerificationFailed;
                if (refusedByName is null || refusedByName.Category != expectedCategory || refusedByName.BackendCode != (heir ? "HeirTooNew" : "x") || (refusedByName.EligibleUtc is null) == heir)
                {
                    wrong.Add("a refusal with a lone-surrogate member name (" + body.Replace("\\", "/", StringComparison.Ordinal) + "): " + (refusedByName is null ? "no failure" : refusedByName.Category + "/" + (refusedByName.BackendCode ?? "no code") + "/" + (refusedByName.EligibleUtc?.ToString("o") ?? "no date")));
                }
            }

            PasskeyErrorCategory? openedValue = Caught(() => { WebAuthnOptionsJson.Open("{\"challenge\":\"AQID\",\"note\":\"" + low + "\"}", "The options").Dispose(); return Task.CompletedTask; })?.Category;
            PasskeyErrorCategory? openedName = Caught(() => { WebAuthnOptionsJson.Open("{\"challenge\":\"AQID\",\"" + high + "\":1}", "The options").Dispose(); return Task.CompletedTask; })?.Category;
            if (openedValue != PasskeyErrorCategory.InvalidOptions || openedName != PasskeyErrorCategory.InvalidOptions)
            {
                wrong.Add("WebAuthn options parsed with a lone surrogate: value " + (openedValue?.ToString() ?? "no failure") + ", member name " + (openedName?.ToString() ?? "no failure"));
            }

            FakeAccountEndpoints valid = new FakeAccountEndpoints().Respond(HttpStatusCode.OK, "{\"passkeys\":[{\"id\":\"AQID\",\"name\":\"Phone " + pair + "\"}]}");
            using HttpPasskeyBackend validBackend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, valid);
            string? named = validBackend.GetPasskeysAsync().GetAwaiter().GetResult()[0].Name;
            if (named != "Phone " + char.ConvertFromUtf32(0x1F4F1))
            {
                wrong.Add("a valid surrogate pair: " + (named ?? "null"));
            }
            return string.Join("; ", wrong);
        })
        .TheTest
        .ShouldPass<string>((because, wrong) =>
        {
            because.ItsTrue("unreadable text is a bad answer on every route, a refusal's unreadable code is ignored, and a valid pair reads: " + wrong, wrong.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CleanTheSignedInDisplayName()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("completes two sign-ups whose display names carry a bidi override and a line feed, then nothing visible", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"Ada\\u202E\\nLovelace\",\"nextUrl\":\"/\"}", SessionCookie)
                .Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"\\u200B\\u3164\",\"nextUrl\":\"/\"}", SessionCookie);
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
            PasskeyRegistrationRequest form = new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" };
            PasskeySignIn cleaned = backend.CompleteRegistrationAsync(form, new WebAuthnRegistrationResponse(Credential)).GetAwaiter().GetResult();
            PasskeySignIn blank = backend.CompleteRegistrationAsync(form, new WebAuthnRegistrationResponse(Credential)).GetAwaiter().GetResult();
            return (cleaned.DisplayName ?? "null") + "|" + (blank.DisplayName ?? "null") + "|" + cleaned.Handle;
        })
        .TheTest
        .ShouldPass<string>((because, shown) =>
        {
            because.ItsTrue("the display name is cleaned, one with nothing visible is absent, and the handle is untouched: " + shown, shown == "Ada Lovelace|null|ada");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CleanTheNamesItShows()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("lists passkeys whose name and device carry control, bidi and zero-width characters", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"passkeys\":[{\"id\":\"AQID\",\"name\":\"Lap\\u202Etop\\n\\n\",\"device\":\"Pixel\\u200B\\t8\"},{\"id\":\"BAUG\",\"name\":\"\\u200B \",\"device\":\"\\n\"}]}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
            IReadOnlyList<PasskeyCredential> passkeys = backend.GetPasskeysAsync().GetAwaiter().GetResult();
            return string.Join(";", passkeys.Select(passkey => (passkey.Name ?? "null") + "|" + (passkey.Device ?? "null")));
        })
        .TheTest
        .ShouldPass<string>((because, listed) =>
        {
            because.ItsTrue("names and devices are cleaned, and one with nothing visible left is absent: " + listed, listed == "Laptop|Pixel 8;null|null");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    // A device name at exactly the client's limit, which must still be accepted.
    private static readonly string LongestDevice = new string('d', HttpDeviceLinkBackend.MaxDeviceTextLength);

    private static string Describe(PasskeyCredential credential)
    {
        return credential.CredentialId + "|" + (credential.Name ?? "-") + "|current=" + (credential.IsCurrent?.ToString() ?? "null") + "|keyset=" + (credential.IsRegisteredKeySet?.ToString() ?? "null")
            + "|device=" + (credential.Device ?? "null") + "|backedUp=" + (credential.BackedUp?.ToString() ?? "null");
    }

    private static string Members(JsonElement element)
    {
        return string.Join(",", element.EnumerateObject().Select(property => property.Name));
    }

    // A 409 from the key-set recovery route, the one that reads a HeirTooNew refusal's eligibility date.
    private static PasskeyException? Refused(string body)
    {
        FakeAccountEndpoints fake = new FakeAccountEndpoints().Respond(HttpStatusCode.Conflict, body);
        using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
        return Caught(() => backend.BeginKeySetRecoveryAsync(null, "BAUG"));
    }

    private static PasskeyException? Caught(Func<Task> call)
    {
        try
        {
            call().GetAwaiter().GetResult();
            return null;
        }
        catch (PasskeyException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            return new PasskeyException(PasskeyErrorCategory.Unknown, exception.GetType().Name);
        }
    }

    private sealed record ManageOutcome(bool ProfileCreated, string Passkeys, string AddMembers, string Added, string Rename, string ClearedName, string Profile, string Cookies, string Headers, bool AnyOrigin, string Delete, string Removed, PasskeyErrorCategory? AfterRemoval);

    private sealed record SignOutOutcome(bool ProfileCreated, bool KeptSignedOut, string? CookieAfterRemoval, string SignOut, string SignedOut, string? CookieAfterSignOut);

    private sealed record FailedSignOutOutcome(string Offline, string ServerError, string NoAnswer);

    private sealed record MalformedOutcome(string Wrong, PasskeyErrorCategory? NotSaved, string? NotSavedCode, PasskeyErrorCategory? UnsafeRename, int RenameSent, bool AtCapKept);
}
