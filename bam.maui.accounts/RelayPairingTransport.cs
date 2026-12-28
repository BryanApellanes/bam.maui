using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bam.Maui.Accounts;

/// <summary>Timing for <see cref="RelayPairingTransport"/>.</summary>
public sealed class RelayPairingOptions
{
    /// <summary>How long to wait between reads of a slot not written yet. 3 seconds by default.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The largest response read, in bytes. 128 KB by default: the chain slot's cap and the state, with room.</summary>
    public int MaxResponseBytes { get; set; } = 128 * 1024;

    /// <summary>
    /// How long one call may take, from sending the request to reading the last byte of the answer. 30 seconds by default.
    /// A call that takes longer is <see cref="RelayPairingTransport.Unreachable"/>, which a wait reads again.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Both sides of a pairing over the account server's per-link mailbox (bam.maui#156; server: bam.useraccounts#213). It
/// posts and reads the slots under <c>account/devices/link/pair/</c>, every call a POST with a JSON body and nothing in
/// the URL.
/// <para>
/// A read of a slot not written yet answers "not yet", and the transport reads again every
/// <see cref="RelayPairingOptions.PollInterval"/>. It stops on the text, an end, a refusal, or the caller's cancellation.
/// A dropped connection or a rate limit while waiting is read again after the interval; the caller's token bounds the
/// wait. The link secret goes only on the new device's calls, never on the existing device's, and is never logged or put
/// in an exception.
/// </para>
/// <para>
/// The existing device's <see cref="HttpClient"/> carries its signed-in session; the app makes it the same way as for
/// its other account calls.
/// </para>
/// </summary>
public sealed class RelayPairingTransport : IInviteTransport, IJoinTransport
{
    /// <summary>The header every call carries, as the app's other account calls do, so the server's header guard admits it.</summary>
    public const string RequestHeaderName = "X-Bam-Account";

    /// <summary>The header's value.</summary>
    public const string RequestHeaderValue = "bam.maui";

    /// <summary>The routes' path under the account server's address.</summary>
    public const string RoutePrefix = "account/devices/link/pair/";

    /// <summary>The text the existing device posts in the <see cref="PairingSlot.Added"/> slot. The server doesn't read it.</summary>
    public const string AddedText = "bam-added.1";

    /// <summary>The transport's own code for a server that can't be reached.</summary>
    public const string Unreachable = "Unreachable";

    /// <summary>The transport's own code for a response it can't read.</summary>
    public const string InvalidResponse = "InvalidResponse";

    /// <summary>The code for text over a slot's cap, the server's or the transport's own check before sending.</summary>
    public const string TooLarge = "PairingTooLarge";

    /// <summary>The server's code for a rate limit.</summary>
    public const string RateLimited = "RateLimited";

    /// <summary>
    /// The transport's own code for a read that found the pairing already confirmed and the slot gone: the text can never
    /// arrive. A new device that sees it after resuming has already finished.
    /// </summary>
    public const string AlreadyPaired = "PairingAlreadyPaired";

    private readonly HttpClient _http;
    private readonly RelayPairingLink _link;
    private readonly RelayPairingOptions _options;
    private readonly TimeProvider _time;
    private readonly Uri _base;
    private readonly PairingSide _side;
    private bool _addedSeen;

    /// <summary>A transport for one link.</summary>
    /// <param name="http">The client: for the existing device, one that carries its session. Make it with
    /// <c>AllowAutoRedirect = false</c>, as for the app's other account calls, so a redirect can't move a call (and the new
    /// device's secret) to another address.</param>
    /// <param name="link">The link: <see cref="RelayPairingLink.ForApprover"/> or <see cref="RelayPairingLink.ForRequester"/>.</param>
    /// <param name="options">Timing; the defaults when null.</param>
    /// <param name="time">The clock for waiting; the system's when null.</param>
    /// <exception cref="ArgumentOutOfRangeException">An interval, timeout or size in <paramref name="options"/> isn't positive.</exception>
    public RelayPairingTransport(HttpClient http, RelayPairingLink link, RelayPairingOptions? options = null, TimeProvider? time = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _options = options ?? new RelayPairingOptions();
        // A zero interval reads in a hot loop, a zero timeout makes every call Unreachable, and a negative one has no bound.
        if (_options.PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The poll interval must be positive.");
        }
        if (_options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The timeout must be positive.");
        }
        if (_options.MaxResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The largest response must be positive.");
        }
        _time = time ?? TimeProvider.System;
        string root = link.Endpoint.AbsoluteUri.EndsWith('/') ? link.Endpoint.AbsoluteUri : link.Endpoint.AbsoluteUri + "/";
        _base = new Uri(new Uri(root), RoutePrefix);
        _side = link.HasSecret ? PairingSide.Requester : PairingSide.Approver;
    }

    /// <inheritdoc cref="IInviteTransport.Ended" />
    public PairingEnd? Ended { get; private set; }

    // The existing device's side.

    /// <inheritdoc />
    public Task<PairingEnd?> SendInviteAsync(string text, CancellationToken cancellationToken = default) => PostAsync(PairingSide.Approver, PairingSlot.Invite, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveCommitmentAsync(CancellationToken cancellationToken = default) => ReceiveAsync(PairingSide.Approver, PairingSlot.Commitment, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendChallengeAsync(string text, CancellationToken cancellationToken = default) => PostAsync(PairingSide.Approver, PairingSlot.Challenge, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveRevealAsync(CancellationToken cancellationToken = default) => ReceiveAsync(PairingSide.Approver, PairingSlot.Reveal, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendAddedAsync(CancellationToken cancellationToken = default) => PostAsync(PairingSide.Approver, PairingSlot.Added, AddedText, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendChainAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ChainMessage.FitsSlot(text))
        {
            // Checked here so nothing is sent: the caller offers the chain as text instead.
            throw new PairingTransportException(TooLarge, "The chain is larger than the relay's chain slot.");
        }
        return PostAsync(PairingSide.Approver, PairingSlot.Chain, text, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PairingEnd?> WaitForConfirmAsync(CancellationToken cancellationToken = default)
    {
        Require(PairingSide.Approver);
        if (Ended is not null)
        {
            return Ended;
        }
        // Any read returns the pairing state; the reveal is the last slot the existing device reads.
        PairingState state = await PollAsync(PairingSide.Approver, PairingSlot.Reveal, s => s.Phase != PairingPhase.Open, cancellationToken).ConfigureAwait(false);
        return state.Phase == PairingPhase.Paired ? null : Ended;
    }

    // The new device's side.

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveInviteAsync(CancellationToken cancellationToken = default) => ReceiveAsync(PairingSide.Requester, PairingSlot.Invite, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendCommitmentAsync(string text, CancellationToken cancellationToken = default) => PostAsync(PairingSide.Requester, PairingSlot.Commitment, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveChallengeAsync(CancellationToken cancellationToken = default) => ReceiveAsync(PairingSide.Requester, PairingSlot.Challenge, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendRevealAsync(string text, CancellationToken cancellationToken = default) => PostAsync(PairingSide.Requester, PairingSlot.Reveal, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveChainAsync(CancellationToken cancellationToken = default) => ReceiveAsync(PairingSide.Requester, PairingSlot.Chain, cancellationToken);

    /// <inheritdoc />
    public async Task<PairingEnd?> ConfirmAsync(CancellationToken cancellationToken = default)
    {
        Require(PairingSide.Requester);
        if (Ended is not null)
        {
            return Ended;
        }
        PairingState added = await PollAsync(PairingSide.Requester, PairingSlot.Added, s => s.Phase != PairingPhase.Open || s.Text is not null, cancellationToken).ConfigureAwait(false);
        if (added.Phase == PairingPhase.Ended)
        {
            return Ended;
        }
        if (added.Phase == PairingPhase.Paired)
        {
            return null;
        }
        PairingState state = await CallAsync("requester/confirm", null, null, null, cancellationToken).ConfigureAwait(false);
        if (state.Phase == PairingPhase.Paired)
        {
            return null;
        }
        if (state.Phase == PairingPhase.Ended)
        {
            return Ended;
        }
        throw new PairingTransportException(InvalidResponse, "The account server accepted the confirmation without recording the pairing.");
    }

    // Both sides.

    /// <inheritdoc cref="IInviteTransport.EndAsync" />
    public async Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default)
    {
        if (Ended is not null)
        {
            return Ended;
        }
        PairingState state = await CallAsync(_side == PairingSide.Approver ? "approver/end" : "requester/end", null, null, reason, cancellationToken).ConfigureAwait(false);
        if (state.Phase != PairingPhase.Ended)
        {
            throw new PairingTransportException(InvalidResponse, "The account server answered an end without ending the pairing.");
        }
        return Ended!;
    }

    private async Task<PairingEnd?> PostAsync(PairingSide side, PairingSlot slot, string text, CancellationToken cancellationToken)
    {
        Require(side);
        ArgumentNullException.ThrowIfNull(text);
        if (Ended is not null)
        {
            return Ended;
        }
        PairingState state = await CallAsync(side == PairingSide.Approver ? "approver/post" : "requester/post", slot, text, null, cancellationToken).ConfigureAwait(false);
        return state.Phase == PairingPhase.Ended ? Ended : null;
    }

    private async Task<PairingReceipt> ReceiveAsync(PairingSide side, PairingSlot slot, CancellationToken cancellationToken)
    {
        Require(side);
        if (Ended is not null)
        {
            return PairingReceipt.Ending(Ended);
        }
        PairingState state = await PollAsync(side, slot, s => s.Phase != PairingPhase.Open || s.Text is not null, cancellationToken).ConfigureAwait(false);
        if (state.Phase == PairingPhase.Ended)
        {
            return PairingReceipt.Ending(Ended!);
        }
        if (state.Text is null)
        {
            // Paired, and the slots are deleted at the confirmation: the text can never arrive.
            throw new PairingTransportException(AlreadyPaired, "The pairing is already confirmed, so the " + slot + " slot can't be read any more.");
        }
        return PairingReceipt.Message(state.Text);
    }

    private async Task<PairingState> PollAsync(PairingSide side, PairingSlot slot, Func<PairingState, bool> done, CancellationToken cancellationToken)
    {
        string route = side == PairingSide.Approver ? "approver/read" : "requester/read";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                PairingState state = await CallAsync(route, slot, null, null, cancellationToken).ConfigureAwait(false);
                if (done(state))
                {
                    return state;
                }
            }
            catch (PairingTransportException waiting) when (waiting.Code is Unreachable or RateLimited)
            {
                // Read again after the interval; the caller's token bounds the wait.
            }
            await Task.Delay(_options.PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<PairingState> CallAsync(string route, PairingSlot? slot, string? text, PairingEndReason? reason, CancellationToken cancellationToken)
    {
        byte[] body = Body(slot, text, reason);
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, route));
        request.Headers.TryAddWithoutValidation(RequestHeaderName, RequestHeaderValue);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        ByteArrayContent content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Content = content;
        // One timeout covers the whole exchange, so a server that sends headers and then stalls the body is cut off too.
        using CancellationTokenSource exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        exchange.CancelAfter(_options.Timeout);
        HttpStatusCode status;
        byte[] payload;
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, exchange.Token).ConfigureAwait(false);
            status = response.StatusCode;
            payload = await ReadCappedAsync(response, route, exchange.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException timedOut) when (!cancellationToken.IsCancellationRequested)
        {
            // Our timeout, or the HttpClient's own.
            throw new PairingTransportException(Unreachable, "The account server didn't answer pairing " + route + " in time.", timedOut);
        }
        catch (Exception failed) when ((failed is HttpRequestException || failed is IOException) && cancellationToken.IsCancellationRequested)
        {
            // A stream may fail with a plain IOException once the caller cancels: that is a cancellation.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception failed) when (failed is HttpRequestException || failed is IOException)
        {
            // A refused connection, a TLS failure or a connection dropped mid-body (HttpIOException is an IOException).
            throw new PairingTransportException(Unreachable, "The account server couldn't be reached for pairing " + route + ".", failed);
        }
        int statusCode = (int)status;
        if (statusCode is < 200 or > 299)
        {
            // The transport's own codes decide whether a wait reads again, so a refusal can't claim one: the status decides.
            string? named = CodeOf(payload);
            string code = named is null or Unreachable or InvalidResponse or AlreadyPaired ? CodeForStatus(status) : named;
            throw new PairingTransportException(code, "The account server refused pairing " + route + ": HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + ", code " + code + ".");
        }
        PairingState state = ReadState(payload, route);
        bool addedSlot = slot is PairingSlot.Added or PairingSlot.Chain;
        if (state.AddedUtc is not null || (addedSlot && state.Text is not null) || (addedSlot && text is not null && state.Phase != PairingPhase.Ended))
        {
            // Kept once seen: a later answer without it doesn't make the new device's keys deletable again. The Added and
            // Chain slots are written only after the new device is added, so reading either, or a post of either that the
            // server took, counts, as in TextPairingTransport, even when the answer leaves addedUtc out. A post answered
            // with an end wasn't stored, so it doesn't count.
            _addedSeen = true;
        }
        if (state.Phase == PairingPhase.Ended && Ended is null)
        {
            Ended = new PairingEnd(state.EndReason!.Value, state.EndedBy!.Value, state.EndedBy == _side, _addedSeen);
        }
        return state;
    }

    private static string CodeForStatus(HttpStatusCode status)
    {
        // A refusal without a code. A gateway answers 502, 503 or 504 while the account server restarts: nothing refused
        // the pairing, so a wait reads again.
        return status switch
        {
            HttpStatusCode.TooManyRequests => RateLimited,
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => Unreachable,
            _ => "Http" + ((int)status).ToString(CultureInfo.InvariantCulture),
        };
    }

    private byte[] Body(PairingSlot? slot, string? text, PairingEndReason? reason)
    {
        using MemoryStream stream = new MemoryStream();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("linkId", _link.LinkId);
            if (_side == PairingSide.Requester)
            {
                writer.WriteString("secret", _link.Secret);
            }
            if (slot is not null)
            {
                writer.WriteString("slot", slot.Value.ToString());
            }
            if (text is not null)
            {
                writer.WriteString("text", text);
            }
            if (reason is not null)
            {
                writer.WriteString("reason", reason.Value.ToString());
            }
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, string route, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > _options.MaxResponseBytes)
        {
            throw new PairingTransportException(InvalidResponse, "The account server's answer to pairing " + route + " is larger than the client accepts.");
        }
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }
            if (buffer.Length + read > _options.MaxResponseBytes)
            {
                throw new PairingTransportException(InvalidResponse, "The account server's answer to pairing " + route + " is larger than the client accepts.");
            }
            buffer.Write(chunk, 0, read);
        }
    }

    private static string? CodeOf(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.String)
            {
                string? code = error.GetString();
                if (code is not null && code.Length is > 0 and <= 64 && code.All(char.IsAsciiLetterOrDigit))
                {
                    return code;
                }
            }
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // Not JSON, or text that isn't valid (a lone surrogate): the status decides.
        }
        return null;
    }

    private static PairingState ReadState(byte[] payload, string route)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("phase", out JsonElement phaseElement)
                || phaseElement.ValueKind != JsonValueKind.String
                || !TryName(phaseElement.GetString(), out PairingPhase phase))
            {
                throw Invalid(route, "has no pairing phase");
            }
            string? text = OptionalString(root, "text", route);
            DateTimeOffset? addedUtc = OptionalTime(root, "addedUtc", route);
            PairingEndReason? endReason = null;
            PairingSide? endedBy = null;
            if (phase == PairingPhase.Ended)
            {
                if (!TryName(OptionalString(root, "endReason", route), out PairingEndReason parsedReason)
                    || !TryName(OptionalString(root, "endedBy", route), out PairingSide parsedSide))
                {
                    throw Invalid(route, "ends the pairing without a known reason and side");
                }
                endReason = parsedReason;
                endedBy = parsedSide;
            }
            return new PairingState(phase, endReason, endedBy, addedUtc, text);
        }
        catch (JsonException)
        {
            throw Invalid(route, "is not JSON");
        }
        catch (InvalidOperationException)
        {
            // A string that isn't valid text (a lone surrogate), or a member name that isn't.
            throw Invalid(route, "holds text that isn't valid");
        }
    }

    private static bool TryName<TEnum>(string? name, out TEnum value) where TEnum : struct, Enum
    {
        // Names only, as the server sends them: a number would parse as an enum value, and isn't accepted.
        value = default;
        return name is not null && name.Length > 0 && name.All(char.IsAsciiLetter) && Enum.TryParse(name, false, out value) && Enum.IsDefined(value);
    }

    private static string? OptionalString(JsonElement root, string name, string route)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid(route, "has a " + name + " that isn't text");
        }
        return value.GetString();
    }

    private static DateTimeOffset? OptionalTime(JsonElement root, string name, string route)
    {
        string? text = OptionalString(root, name, route);
        if (text is null)
        {
            return null;
        }
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time))
        {
            throw Invalid(route, "has a " + name + " that isn't a time");
        }
        return time;
    }

    private static PairingTransportException Invalid(string route, string why) => new PairingTransportException(InvalidResponse, "The account server's answer to pairing " + route + " " + why + ".");

    private void Require(PairingSide side)
    {
        if (side != _side)
        {
            throw new InvalidOperationException(side == PairingSide.Approver
                ? "This transport is the new device's; the existing device's calls need a link without a secret."
                : "This transport is the existing device's; the new device's calls need the link secret.");
        }
    }

    private enum PairingPhase
    {
        Open = 0,
        Paired,
        Ended,
    }

    private sealed record PairingState(PairingPhase Phase, PairingEndReason? EndReason, PairingSide? EndedBy, DateTimeOffset? AddedUtc, string? Text);
}
