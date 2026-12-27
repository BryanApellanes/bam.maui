using Bam.Maui.Passkeys;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>A link backend whose answers and failures a test sets up front; records each call and whether its token could cancel.</summary>
public sealed class FakeDeviceLinkBackend : IDeviceLinkBackend
{
    private readonly CallLog _log;

    public FakeDeviceLinkBackend(CallLog log)
    {
        _log = log;
    }

    public Dictionary<string, Exception> Failures { get; } = new Dictionary<string, Exception>();
    public Dictionary<string, bool> CancellableTokens { get; } = new Dictionary<string, bool>();
    public Action<string>? BeforeCall { get; set; }
    public Queue<Func<DeviceLinkClaim>> Claims { get; } = new Queue<Func<DeviceLinkClaim>>();
    public string? FinishedName { get; private set; }
    public string? DeniedLinkId { get; private set; }
    public PasskeySignIn SignIn { get; set; } = new PasskeySignIn { Handle = "ada" };
    public DeviceLinkPurpose? RequestedPurpose { get; private set; }
    public List<bool> BeganPairing { get; } = new List<bool>();
    public bool? CompletedPairing { get; private set; }

    /// <summary>When set, the approval begin answers with this flag whatever it was asked; null echoes the request.</summary>
    public bool? AnswerPairing { get; set; }

    public DeviceLinkPreview Preview { get; set; } = new DeviceLinkPreview { LinkId = "link-1", DeviceName = "Pixel 9", Platform = "Android phone", RequestedUtc = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc) };

    public DeviceLinkTicket Ticket { get; set; } = new DeviceLinkTicket
    {
        LinkId = "link-1",
        LinkSecret = "secret-1",
        UserCode = "ABCD-EFGH",
        ExpiresUtc = new DateTimeOffset(2026, 12, 21, 12, 10, 0, TimeSpan.Zero),
        Interval = TimeSpan.FromSeconds(5)
    };

    public Task<DeviceLinkTicket> RequestAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default)
    {
        Enter("link.request", cancellationToken);
        RequestedPurpose = request.Purpose;
        return Task.FromResult(Ticket);
    }

    public Task<DeviceLinkClaim> ClaimAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default)
    {
        Enter("link.claim", cancellationToken);
        DeviceLinkClaim claim = Claims.Count > 0 ? Claims.Dequeue()() : new DeviceLinkClaim { Approved = false };
        return Task.FromResult(claim);
    }

    public Task<PasskeySignIn> FinishAsync(DeviceLinkTicket ticket, WebAuthnRegistrationResponse response, string? name, CancellationToken cancellationToken = default)
    {
        Enter("link.finish", cancellationToken);
        FinishedName = name;
        return Task.FromResult(SignIn);
    }

    public Task<DeviceLinkPreview> PreviewAsync(string code, CancellationToken cancellationToken = default)
    {
        Enter("link.preview", cancellationToken);
        return Task.FromResult(Preview);
    }

    public Task<DeviceLinkApproval> BeginApprovalAsync(string code, CancellationToken cancellationToken = default)
    {
        return BeginApprovalAsync(code, false, cancellationToken);
    }

    public Task<DeviceLinkApproval> BeginApprovalAsync(string code, bool pairing, CancellationToken cancellationToken = default)
    {
        Enter("link.approveBegin", cancellationToken);
        BeganPairing.Add(pairing);
        return Task.FromResult(new DeviceLinkApproval { LinkId = "link-1", Options = new WebAuthnRequestOptions("{\"challenge\":\"approve\"}"), Pairing = AnswerPairing ?? pairing });
    }

    public Task CompleteApprovalAsync(DeviceLinkApproval approval, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default)
    {
        Enter("link.approveComplete", cancellationToken);
        CompletedPairing = approval.Pairing;
        return Task.CompletedTask;
    }

    public Task DenyAsync(string linkId, CancellationToken cancellationToken = default)
    {
        Enter("link.deny", cancellationToken);
        DeniedLinkId = linkId;
        return Task.CompletedTask;
    }

    private void Enter(string call, CancellationToken cancellationToken)
    {
        CancellableTokens[call] = cancellationToken.CanBeCanceled;
        _log.Add(call);
        BeforeCall?.Invoke(call);
        if (Failures.TryGetValue(call, out Exception? failure))
        {
            throw failure;
        }
    }
}

/// <summary>A clock a test moves by hand.</summary>
public sealed class ManualTime : TimeProvider
{
    public ManualTime(DateTimeOffset now)
    {
        Now = now;
    }

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Everything a link-client test needs, wired together; waiting moves the clock instead of sleeping.</summary>
public sealed class DeviceLinkFixture
{
    public DeviceLinkFixture()
    {
        Log = new CallLog();
        Backend = new FakeDeviceLinkBackend(Log);
        Authenticator = new FakePasskeyAuthenticator(Log);
        Configuration = PasskeyClientFixture.ValidConfiguration();
        Time = new ManualTime(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
    }

    public CallLog Log { get; }
    public FakeDeviceLinkBackend Backend { get; }
    public FakePasskeyAuthenticator Authenticator { get; }
    public PasskeyConfiguration Configuration { get; }
    public ManualTime Time { get; }
    public List<TimeSpan> Waits { get; } = new List<TimeSpan>();

    /// <summary>Shared by every client this fixture makes, as the registry shares it.</summary>
    internal DeviceLinkAvailability Availability { get; } = new DeviceLinkAvailability();

    public DeviceLinkClient Client(bool withBackend = true)
    {
        return new DeviceLinkClient(withBackend ? Backend : null, Authenticator, Configuration, new PasskeyErrorNormalizer(Configuration.Messages), null, Time, (wait, token) =>
        {
            token.ThrowIfCancellationRequested();
            Waits.Add(wait);
            Time.Now = Time.Now.Add(wait);
            return Task.CompletedTask;
        }, Availability);
    }
}
