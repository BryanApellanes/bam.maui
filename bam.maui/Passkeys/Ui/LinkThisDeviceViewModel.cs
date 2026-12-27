using System.Globalization;
using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The new device's side of device linking (bam.maui#40): name this device, get a code, wait while a signed-in device
/// approves it, then make this device's own passkey and sign in.  The passkey is made only when the person presses
/// <see cref="CreatePasskeyCommand"/>, so the system prompt always follows their own tap.  Before that the screen names
/// the account the device joins (<see cref="JoiningText"/>), and <see cref="NotMyAccountCommand"/> stops without making
/// a passkey (bam.maui#145).
/// </summary>
public sealed class LinkThisDeviceViewModel : PasskeyFlowViewModel
{
    private readonly IDeviceLinkClient _links;
    private string _deviceName = string.Empty;
    private string _platform = string.Empty;
    private DeviceLinkTicket? _ticket;
    private WebAuthnCreationOptions? _approved;
    private string? _account;
    private bool _stopped;

    /// <summary>Creates the view model.</summary>
    /// <param name="client">The passkey client (capabilities).</param>
    /// <param name="links">The device-link client.</param>
    /// <param name="configuration">The app's passkey configuration.</param>
    /// <param name="navigator">Where the app goes once this device is signed in.</param>
    /// <param name="logger">Where navigation failures are recorded, or null.</param>
    public LinkThisDeviceViewModel(IPasskeyClient client, IDeviceLinkClient links, PasskeyConfiguration configuration, IPasskeyNavigator navigator, ILogger? logger = null)
        : base(client, configuration, navigator, logger)
    {
        _links = links ?? throw new ArgumentNullException(nameof(links));
        StartCommand = new PasskeyCommand(StartAsync, () => IsReady && !IsApproved && !string.IsNullOrWhiteSpace(DeviceName));
        CreatePasskeyCommand = new PasskeyCommand(CreatePasskeyAsync, () => IsReady && IsApproved);
        NotMyAccountCommand = new PasskeyCommand(NotMyAccountAsync, () => IsReady && IsApproved);
    }

    /// <inheritdoc />
    public override PasskeyFlow Flow => PasskeyFlow.LinkDevice;

    /// <summary>The heading.</summary>
    public string Title => Text.LinkDeviceTitle;

    /// <summary>Under the heading.</summary>
    public string Intro => PasskeyText.WithName(Text.LinkDeviceIntro, ApplicationName);

    /// <summary>The name the approving device sees; the page fills in the device's own name.</summary>
    public string DeviceName
    {
        get => _deviceName;
        set
        {
            if (Set(ref _deviceName, value ?? string.Empty))
            {
                StartCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>A coarse platform label the approving device sees, such as "Android phone"; the page fills it in.</summary>
    public string Platform
    {
        get => _platform;
        set => Set(ref _platform, value ?? string.Empty);
    }

    /// <summary>
    /// The code to type on the signed-in device, while waiting.  Only a code <see cref="DeviceLinkCode.IsShowable"/> accepts
    /// gets here; any other ends the request as <see cref="PasskeyErrorCategory.InvalidServerResponse"/>.
    /// </summary>
    public string Code => _ticket?.UserCode ?? string.Empty;

    /// <summary>True while the code is shown: requested, not yet approved, and still waiting.</summary>
    public bool ShowsCode => _ticket is not null && _approved is null && IsWorking;

    /// <summary>When the code stops working, in local time.</summary>
    public string ExpiresText => _ticket is null
        ? string.Empty
        : PasskeyText.WithName(Text.LinkCodeExpires, _ticket.ExpiresUtc.ToLocalTime().ToString("t", CultureInfo.CurrentCulture));

    /// <summary>
    /// Where else to approve, when the backend named an https address on the relying party's own site; empty otherwise.
    /// The check runs here whatever <see cref="IDeviceLinkBackend"/> is in use (bam.maui#76), so a custom backend can't
    /// put another site's address on the screen.
    /// </summary>
    public string AddressText => Address is { } address ? PasskeyText.WithName(Text.LinkCodeAddress, address) : string.Empty;

    /// <summary>True when <see cref="AddressText"/> has something to show.</summary>
    public bool HasAddress => ShowsCode && Address is not null;

    private string? Address => DeviceLinkAddress.OnRelyingPartyOrNull(_ticket?.VerificationUri, Configuration.RelyingPartyId);

    /// <summary>True once the signed-in device approved and this device can make its passkey.</summary>
    public bool IsApproved => _approved is not null;

    /// <summary>
    /// Once approved, which account this device joins: the account's name from the server's creation options
    /// (<c>user.name</c>), cleaned for display.  Empty until then.
    /// </summary>
    public string JoiningText => _account is null ? string.Empty : PasskeyText.WithIsolatedName(Text.LinkJoiningAccount, _account);

    /// <summary>True while the screen offers <see cref="CreatePasskeyCommand"/>.</summary>
    public bool ShowsCreatePasskey => IsApproved && IsReady;

    /// <summary>True while the screen offers the name field and <see cref="StartCommand"/>.</summary>
    public bool ShowsForm => !IsApproved && IsReady;

    /// <summary>Asks for a code, then waits for the approval.</summary>
    public PasskeyCommand StartCommand { get; }

    /// <summary>Makes this device's passkey and finishes the link.</summary>
    public PasskeyCommand CreatePasskeyCommand { get; }

    /// <summary>
    /// Stops after the approval without making a passkey, for an account that isn't the person's own: the screen goes
    /// back to the name field.  Nothing is sent; the server's link expires unused.
    /// </summary>
    public PasskeyCommand NotMyAccountCommand { get; }

    /// <summary>
    /// Stops waiting for the approval when the screen goes away, so a left page doesn't keep claiming until the code
    /// expires: while the code is requested or shown.  Only that: once approved, a passkey prompt that is up is the
    /// person's to finish or cancel.
    /// </summary>
    public void StopWaiting()
    {
        if (IsWorking && !IsApproved)
        {
            // Sticky until the next Start: a code request the server answers despite the cancel must not start a wait.
            _stopped = true;
        }
        if (IsWorking && !IsApproved && CancelCommand.CanExecute(null))
        {
            CancelCommand.Execute(null);
        }
    }

    /// <inheritdoc />
    protected override void RaiseCommands()
    {
        base.RaiseCommands();
        StartCommand?.RaiseCanExecuteChanged();
        CreatePasskeyCommand?.RaiseCanExecuteChanged();
        NotMyAccountCommand?.RaiseCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override void OnStateChanged()
    {
        base.OnStateChanged();
        RaiseLink();
    }

    private Task StartAsync()
    {
        DeviceLinkRequest request = new DeviceLinkRequest { DeviceName = DeviceName.Trim(), Platform = Platform.Trim() };
        _approved = null;
        _stopped = false;
        // A request cancelled while waiting leaves its ticket; drop it so its dead code doesn't show while this one loads (bam.maui#84).
        _ticket = null;
        RaiseLink();
        return RunAsync(token => RequestShowableAsync(request, token), ticket =>
        {
            _ticket = ticket;
            if (_stopped)
            {
                // The screen went away while the code was requested: no one is there to read it.
                _ticket = null;
                Reset();
                RaiseLink();
                return Task.CompletedTask;
            }
            return WaitAsync(ticket);
        }, typedInput: true, workingText: Text.LinkRequesting);
    }

    // A code the person can't read out or type ends the request like a bad answer, whatever the backend (bam.maui#81).
    private async Task<PasskeyResult<DeviceLinkTicket>> RequestShowableAsync(DeviceLinkRequest request, CancellationToken token)
    {
        PasskeyResult<DeviceLinkTicket> result = await _links.RequestLinkAsync(request, token);
        if (result.Succeeded && !DeviceLinkCode.IsShowable(result.Value?.UserCode))
        {
            // Logged so a custom backend's author can find it; never the code itself.
            Logger?.Warning("Passkey {0} screen: the backend's code can't be shown or typed; the request ended as a bad answer.", Flow.ToString());
            PasskeyErrorCategory category = PasskeyErrorCategory.InvalidServerResponse;
            return PasskeyResult<DeviceLinkTicket>.Failure(new PasskeyError(category, Configuration.Messages.For(category)));
        }
        return result;
    }

    // Try again after a wait that failed waits on the same request; a request that ended offers only Back (start again).
    private Task WaitAsync(DeviceLinkTicket ticket)
    {
        return RunAsync(token => NamedAccountAsync(ticket, token), approval =>
        {
            _approved = approval.Options;
            _account = approval.Account;
            Reset();
            RaiseLink();
            return Task.CompletedTask;
        }, workingText: Text.LinkWaiting);
    }

    // The account goes on screen before the passkey is made, so options that don't name it fail like a bad answer (Try
    // again claims the same link again, as for an approval with no options): the passkey couldn't be made from them.
    private async Task<PasskeyResult<Approval>> NamedAccountAsync(DeviceLinkTicket ticket, CancellationToken token)
    {
        PasskeyResult<WebAuthnCreationOptions> result = await _links.WaitForApprovalAsync(ticket, token);
        if (!result.Succeeded)
        {
            return PasskeyResult<Approval>.Failure(result.Error!);
        }
        if (AccountOf(result.Value) is string account)
        {
            return PasskeyResult<Approval>.Success(new Approval(result.Value!, account));
        }
        Logger?.Warning("Passkey {0} screen: the approved options name no account; the request ended as a bad answer.", Flow.ToString());
        PasskeyErrorCategory category = PasskeyErrorCategory.InvalidServerResponse;
        return PasskeyResult<Approval>.Failure(new PasskeyError(category, Configuration.Messages.For(category)));
    }

    // user.name from the creation options, cleaned for display, or null when the options don't carry a readable one.
    // They are read as the passkey step reads them (WebAuthnOptionsJson): duplicate members and text that isn't valid
    // count as no account, so the screen never names an account the passkey step would then refuse.
    internal static string? AccountOf(WebAuthnCreationOptions? options)
    {
        if (options is null)
        {
            return null;
        }
        try
        {
            using System.Text.Json.JsonDocument document = WebAuthnOptionsJson.Open(options.Json, "The approved options");
            System.Text.Json.JsonElement user = WebAuthnOptionsJson.RequiredObject(document.RootElement, "user");
            return DisplayText.Clean(WebAuthnOptionsJson.OptionalString(user, "name", "user.name"));
        }
        catch (PasskeyException)
        {
            return null;
        }
    }

    private Task NotMyAccountAsync()
    {
        _ticket = null;
        _approved = null;
        _account = null;
        Reset();
        RaiseLink();
        return Task.CompletedTask;
    }

    private Task CreatePasskeyAsync()
    {
        DeviceLinkTicket? ticket = _ticket;
        WebAuthnCreationOptions? options = _approved;
        if (ticket is null || options is null)
        {
            return Task.CompletedTask;
        }
        string name = DeviceName.Trim();
        return RunAsync(token => _links.FinishLinkAsync(ticket, options, name, token), SignedInAsync);
    }

    private async Task SignedInAsync(PasskeySignIn signIn)
    {
        await Navigator.SignedInAsync(signIn, PasskeyFlow.LinkDevice);
        _ticket = null;
        _approved = null;
        _account = null;
        Reset();
        RaiseLink();
    }

    /// <inheritdoc />
    protected override Task AfterBackAsync()
    {
        // Back from a failure starts over when nothing is left to finish: before the approval (a new code is one tap
        // away), or once the request has ended.  After an approval a cancelled or failed passkey prompt keeps it.
        if (!IsApproved || PasskeyRecovery.EndsDeviceLink(LastError?.BackendCode, Flow))
        {
            _ticket = null;
            _approved = null;
            _account = null;
        }
        RaiseLink();
        return Task.CompletedTask;
    }

    private void RaiseLink()
    {
        OnPropertyChanged(nameof(Code));
        OnPropertyChanged(nameof(ShowsCode));
        OnPropertyChanged(nameof(ExpiresText));
        OnPropertyChanged(nameof(AddressText));
        OnPropertyChanged(nameof(HasAddress));
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(JoiningText));
        OnPropertyChanged(nameof(ShowsCreatePasskey));
        OnPropertyChanged(nameof(ShowsForm));
        RaiseCommands();
    }

    private sealed record Approval(WebAuthnCreationOptions Options, string Account);
}
