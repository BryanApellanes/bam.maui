using System.Globalization;
using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The signed-in device's side of device linking (bam.maui#40): type the code another device shows, see which device
/// is asking, then approve with a passkey or deny.  Approving is possible only after a preview is on screen, and it
/// approves only the request that preview showed (bam.maui#42 security review): changing the code clears the preview.
/// </summary>
public sealed class ApproveDeviceViewModel : PasskeyFlowViewModel
{
    private readonly IDeviceLinkClient _links;
    private string _code = string.Empty;
    private string? _previewedCode;
    private DeviceLinkPreview? _preview;
    private string? _outcomeTitle;

    /// <summary>Creates the view model.</summary>
    /// <param name="client">The passkey client.</param>
    /// <param name="links">The device-link client.</param>
    /// <param name="configuration">The app's passkey configuration.</param>
    /// <param name="navigator">Where the app goes when the session is gone.</param>
    /// <param name="logger">Where navigation failures are recorded, or null.</param>
    public ApproveDeviceViewModel(IPasskeyClient client, IDeviceLinkClient links, PasskeyConfiguration configuration, IPasskeyNavigator navigator, ILogger? logger = null)
        : base(client, configuration, navigator, logger)
    {
        _links = links ?? throw new ArgumentNullException(nameof(links));
        CheckCodeCommand = new PasskeyCommand(CheckCodeAsync, () => IsReady && !HasOutcome && !string.IsNullOrWhiteSpace(Code));
        ApproveCommand = new PasskeyCommand(ApproveAsync, () => IsReady && ShowsPreview);
        DenyCommand = new PasskeyCommand(DenyAsync, () => IsReady && ShowsPreview);
        LinkAnotherCommand = new PasskeyCommand(LinkAnotherAsync, () => HasOutcome);
    }

    /// <inheritdoc />
    public override PasskeyFlow Flow => PasskeyFlow.ApproveDevice;

    /// <summary>The heading.</summary>
    public string Title => Text.ApproveDeviceTitle;

    /// <summary>Under the heading.</summary>
    public string Intro => Text.ApproveDeviceIntro;

    /// <summary>The code the person typed.  Changing it clears the preview, so a preview always matches the code.</summary>
    public string Code
    {
        get => _code;
        set
        {
            if (Set(ref _code, value ?? string.Empty))
            {
                if (_preview is not null && !string.Equals(Normalize(_code), _previewedCode, StringComparison.Ordinal))
                {
                    _preview = null;
                    _previewedCode = null;
                    RaisePreview();
                }
                RaiseCommands();
            }
        }
    }

    /// <summary>True while a preview is on screen and nothing has been decided.</summary>
    public bool ShowsPreview => _preview is not null && !HasOutcome;

    /// <summary>True while the code field is on screen.</summary>
    public bool ShowsForm => IsReady && !HasOutcome;

    /// <summary>
    /// The preview's heading.  It carries no name, so a device's name can't read as part of the app's question
    /// (bam.maui#145): the name shows on its own, in <see cref="PreviewName"/>.
    /// </summary>
    public string PreviewTitle => _preview is null ? string.Empty : Text.ApproveDeviceHeading;

    /// <summary>
    /// What the device says it is, cleaned, for the screen to show apart from its own words, after
    /// <see cref="PasskeyText.ApproveDeviceCallsItself"/>: its name and platform, "name (platform)", as the web page
    /// shows them, or whichever it sent.  Both are the requester's own text, so neither goes in the app's sentences.
    /// Empty when it sent neither (see <see cref="PreviewNoName"/>).
    /// </summary>
    public string PreviewName => ClaimOf(_preview);

    /// <summary>True while a preview shows a device that gave a name, a platform or both.</summary>
    public bool HasPreviewName => ShowsPreview && PreviewName.Length > 0;

    /// <summary>What the preview says in place of the claim, when the device sent neither a name nor a platform; empty otherwise.</summary>
    public string PreviewNoName => _preview is not null && PreviewName.Length == 0 ? Text.ApproveDeviceNoName : string.Empty;

    /// <summary>True while a preview shows a device that gave neither a name nor a platform.</summary>
    public bool ShowsPreviewNoName => ShowsPreview && PreviewName.Length == 0;

    /// <summary>When the device asked, in local time; the platform is in <see cref="PreviewName"/>.</summary>
    public string PreviewDetail => _preview is null ? string.Empty : PasskeyText.WithName(Text.ApproveDeviceAskedAt, AskedAt(_preview));

    // Name and platform together, each isolated so a right-to-left one can't reorder the other; just one when the other
    // is missing or the same.
    private static string ClaimOf(DeviceLinkPreview? preview)
    {
        string? name = DisplayText.Clean(preview?.DeviceName);
        string? platform = DisplayText.Clean(preview?.Platform);
        if (name is not null && platform is not null && !string.Equals(name, platform, StringComparison.Ordinal))
        {
            return "\u2068" + name + "\u2069 (\u2068" + platform + "\u2069)";
        }
        return name ?? platform ?? string.Empty;
    }

    /// <summary>The site's warning, or the app's own when the site sent none.</summary>
    public string PreviewWarning => DisplayText.Clean(_preview?.Warning) ?? Text.ApproveDeviceWarning;

    /// <summary>True once the request was approved or denied.</summary>
    public bool HasOutcome => _outcomeTitle is not null;

    /// <summary>What happened: approved (naming the device) or denied.</summary>
    public string OutcomeTitle => _outcomeTitle ?? string.Empty;

    /// <summary>Looks the code up and shows which device is asking.</summary>
    public PasskeyCommand CheckCodeCommand { get; }

    /// <summary>Approves the previewed request with a passkey.</summary>
    public PasskeyCommand ApproveCommand { get; }

    /// <summary>Refuses the previewed request.</summary>
    public PasskeyCommand DenyCommand { get; }

    /// <summary>Clears the screen for another code.</summary>
    public PasskeyCommand LinkAnotherCommand { get; }

    /// <inheritdoc />
    protected override void RaiseCommands()
    {
        base.RaiseCommands();
        CheckCodeCommand?.RaiseCanExecuteChanged();
        ApproveCommand?.RaiseCanExecuteChanged();
        DenyCommand?.RaiseCanExecuteChanged();
        LinkAnotherCommand?.RaiseCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override void OnStateChanged()
    {
        base.OnStateChanged();
        RaisePreview();
    }

    private Task CheckCodeAsync()
    {
        string code = Normalize(Code);
        return RunAsync(token => _links.PreviewAsync(code, token), preview =>
        {
            if (preview.Purpose == DeviceLinkPurpose.Pair)
            {
                // This screen asks "let this device sign in"; a pairing is approved from the pairing screen, so the
                // question never shows for one (bam.maui#155).  Back returns to the code field.
                _preview = null;
                _previewedCode = null;
                RaisePreview();
                Refuse(new PasskeyError(PasskeyErrorCategory.InvalidOptions, Text.LinkPurposeMismatchMessage, HttpPasskeyBackend.BackendCodes.DeviceLinkPurposeMismatch));
                return Task.CompletedTask;
            }
            _preview = preview;
            _previewedCode = code;
            Reset();
            RaisePreview();
            return Task.CompletedTask;
        }, typedInput: true, workingText: Text.Updating);
    }

    private Task ApproveAsync()
    {
        DeviceLinkPreview? preview = _preview;
        string? code = _previewedCode;
        if (preview is null || code is null)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async token =>
        {
            // This screen approves ordinary links only: a pairing code is refused before the passkey prompt (bam.maui#155).
            PasskeyResult approved = await _links.ApproveAsync(code, preview, false, token);
            return approved.Succeeded ? PasskeyResult<bool>.Success(true) : PasskeyResult<bool>.Failure(approved.Error!);
        }, _ => Decided(PasskeyText.WithIsolatedName(Text.DeviceApprovedTitle, DeviceNameOf(preview))), typedInput: true);
        // typedInput: an approval refused for its code (a request the code no longer names) fails the same way again,
        // so the plan offers Back to a fresh code rather than Try again.
    }

    private Task DenyAsync()
    {
        DeviceLinkPreview? preview = _preview;
        if (preview is null)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async token =>
        {
            PasskeyResult denied = await _links.DenyAsync(preview.LinkId, token);
            return denied.Succeeded ? PasskeyResult<bool>.Success(true) : PasskeyResult<bool>.Failure(denied.Error!);
        }, _ => Decided(Text.DeviceDeniedTitle), typedInput: true, workingText: Text.Updating);
    }

    private Task Decided(string title)
    {
        _outcomeTitle = title;
        _preview = null;
        _previewedCode = null;
        RaisePreview();
        return Task.CompletedTask;
    }

    private Task LinkAnotherAsync()
    {
        _outcomeTitle = null;
        _preview = null;
        _previewedCode = null;
        _code = string.Empty;
        OnPropertyChanged(nameof(Code));
        Reset();
        RaisePreview();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override Task AfterBackAsync()
    {
        // A request that ended, one the code no longer names, or one this screen doesn't approve (a pairing) can't be
        // approved or denied here: Back returns to the code field.
        if (PasskeyRecovery.EndsDeviceLink(LastError?.BackendCode, Flow)
            || LastError?.BackendCode == HttpPasskeyBackend.BackendCodes.DeviceLinkCodeInvalid
            || LastError?.BackendCode == HttpPasskeyBackend.BackendCodes.DeviceLinkPurposeMismatch)
        {
            _preview = null;
            _previewedCode = null;
            RaisePreview();
        }
        return Task.CompletedTask;
    }

    private static string Normalize(string code)
    {
        return (code ?? string.Empty).Trim();
    }

    private void RaisePreview()
    {
        OnPropertyChanged(nameof(ShowsPreview));
        OnPropertyChanged(nameof(ShowsForm));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(PreviewName));
        OnPropertyChanged(nameof(HasPreviewName));
        OnPropertyChanged(nameof(PreviewNoName));
        OnPropertyChanged(nameof(ShowsPreviewNoName));
        OnPropertyChanged(nameof(PreviewDetail));
        OnPropertyChanged(nameof(PreviewWarning));
        OnPropertyChanged(nameof(HasOutcome));
        OnPropertyChanged(nameof(OutcomeTitle));
        RaiseCommands();
    }

    // The device's name cleaned for display (a custom IDeviceLinkBackend may not have), or the fallback when it sent none.
    private string DeviceNameOf(DeviceLinkPreview preview)
    {
        return DisplayText.Clean(preview.DeviceName) ?? Text.UnnamedDevice;
    }

    private static string AskedAt(DeviceLinkPreview preview)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(preview.RequestedUtc, DateTimeKind.Utc)).ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
    }
}
