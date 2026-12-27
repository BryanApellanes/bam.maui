namespace Bam.Maui.Passkeys;

/// <summary>The new device's screen for device linking: name, code, wait, then make a passkey.</summary>
public sealed class LinkThisDeviceView : PasskeyScreenLayout
{
    /// <summary>Creates the view.</summary>
    /// <param name="viewModel">Its view model.</param>
    /// <param name="theme">The brand's theme.</param>
    public LinkThisDeviceView(LinkThisDeviceViewModel viewModel, PasskeyTheme theme)
        : base(theme, (viewModel ?? throw new ArgumentNullException(nameof(viewModel))).Branding, Build(viewModel))
    {
        ViewModel = viewModel;
        BindingContext = viewModel;
    }

    /// <summary>The view model.</summary>
    public LinkThisDeviceViewModel ViewModel { get; }

    private static View Build(LinkThisDeviceViewModel viewModel)
    {
        PasskeyText text = viewModel.Text;
        Label note = PasskeyViewParts.Body(nameof(PasskeyFlowViewModel.Note), PasskeyResourceKeys.Text);
        PasskeyViewParts.ShowWhen(note, nameof(PasskeyFlowViewModel.HasNote));
        VerticalStackLayout form = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                PasskeyViewParts.Heading(nameof(LinkThisDeviceViewModel.Title)),
                PasskeyViewParts.Body(nameof(LinkThisDeviceViewModel.Intro)),
                note,
                PasskeyViewParts.Field(text.DeviceNameLabel, nameof(LinkThisDeviceViewModel.DeviceName), text.DeviceNamePlaceholder, Keyboard.Text, false),
                PasskeyViewParts.Primary(text.GetLinkCode, nameof(LinkThisDeviceViewModel.StartCommand)),
                PasskeyViewParts.Link(text.SignInPrompt, nameof(PasskeyFlowViewModel.GoToSignInCommand))
            }
        };
        PasskeyViewParts.ShowWhen(form, nameof(LinkThisDeviceViewModel.ShowsForm));

        // The code is the screen's point while it waits, so it is large and read out as one item.
        Label code = PasskeyViewParts.Body(nameof(LinkThisDeviceViewModel.Code), PasskeyResourceKeys.Text);
        code.FontSize = 32;
        code.FontAttributes = FontAttributes.Bold;
        code.HorizontalTextAlignment = TextAlignment.Center;
        Label address = PasskeyViewParts.Body(nameof(LinkThisDeviceViewModel.AddressText));
        PasskeyViewParts.ShowWhen(address, nameof(LinkThisDeviceViewModel.HasAddress));
        Label codeTitle = PasskeyViewParts.Fixed(text.LinkCodeTitle, 20, PasskeyResourceKeys.Text);
        SemanticProperties.SetHeadingLevel(codeTitle, SemanticHeadingLevel.Level2);
        VerticalStackLayout waiting = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                codeTitle,
                code,
                PasskeyViewParts.Fixed(text.LinkCodeInstructions, 14),
                address,
                PasskeyViewParts.Body(nameof(LinkThisDeviceViewModel.ExpiresText))
            }
        };
        PasskeyViewParts.ShowWhen(waiting, nameof(LinkThisDeviceViewModel.ShowsCode));

        Label approvedTitle = PasskeyViewParts.Fixed(text.LinkApprovedTitle, 20, PasskeyResourceKeys.Text);
        SemanticProperties.SetHeadingLevel(approvedTitle, SemanticHeadingLevel.Level2);
        VerticalStackLayout approved = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                approvedTitle,
                PasskeyViewParts.Fixed(text.LinkApprovedMessage),
                PasskeyViewParts.Body(nameof(LinkThisDeviceViewModel.JoiningText), PasskeyResourceKeys.Text),
                PasskeyViewParts.Primary(text.CreatePasskey, nameof(LinkThisDeviceViewModel.CreatePasskeyCommand)),
                PasskeyViewParts.Secondary(text.LinkNotMyAccount, nameof(LinkThisDeviceViewModel.NotMyAccountCommand))
            }
        };
        PasskeyViewParts.ShowWhen(approved, nameof(LinkThisDeviceViewModel.ShowsCreatePasskey));

        return new VerticalStackLayout
        {
            Spacing = 16,
            Children = { form, waiting, approved, new PasskeyStatusView(text, viewModel.Configuration.Experience.AlternativeSignInLabel) }
        };
    }
}

/// <summary>The signed-in device's screen for device linking: type the code, see the device, approve or deny.</summary>
public sealed class ApproveDeviceView : PasskeyScreenLayout
{
    /// <summary>Creates the view.</summary>
    /// <param name="viewModel">Its view model.</param>
    /// <param name="theme">The brand's theme.</param>
    public ApproveDeviceView(ApproveDeviceViewModel viewModel, PasskeyTheme theme)
        : base(theme, (viewModel ?? throw new ArgumentNullException(nameof(viewModel))).Branding, Build(viewModel))
    {
        ViewModel = viewModel;
        BindingContext = viewModel;
    }

    /// <summary>The view model.</summary>
    public ApproveDeviceViewModel ViewModel { get; }

    private static View Build(ApproveDeviceViewModel viewModel)
    {
        PasskeyText text = viewModel.Text;
        Label note = PasskeyViewParts.Body(nameof(PasskeyFlowViewModel.Note), PasskeyResourceKeys.Text);
        PasskeyViewParts.ShowWhen(note, nameof(PasskeyFlowViewModel.HasNote));
        Button check = PasskeyViewParts.Secondary(text.CheckLinkCode, nameof(ApproveDeviceViewModel.CheckCodeCommand));
        VerticalStackLayout form = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                PasskeyViewParts.Heading(nameof(ApproveDeviceViewModel.Title)),
                PasskeyViewParts.Body(nameof(ApproveDeviceViewModel.Intro)),
                note,
                PasskeyViewParts.Field(text.LinkCodeLabel, nameof(ApproveDeviceViewModel.Code), text.LinkCodePlaceholder, Keyboard.Plain, false),
                check
            }
        };
        PasskeyViewParts.ShowWhen(form, nameof(ApproveDeviceViewModel.ShowsForm));

        // Approve sits only inside the preview, so it can't be pressed before the person has seen which device asks.
        Label previewTitle = PasskeyViewParts.Heading(nameof(ApproveDeviceViewModel.PreviewTitle));
        Label warning = PasskeyViewParts.Body(nameof(ApproveDeviceViewModel.PreviewWarning), PasskeyResourceKeys.Error);
        // The device's name is its own claim: it sits in a bordered box of its own, never inside the app's sentence, so a
        // name that holds a full stop can't read as the app speaking (bam.maui#145).
        Label name = PasskeyViewParts.Body(nameof(ApproveDeviceViewModel.PreviewName), PasskeyResourceKeys.Text);
        name.FontAttributes = FontAttributes.Bold;
        Border nameBox = new Border { Padding = new Thickness(12, 8), StrokeThickness = 1, Content = name };
        nameBox.SetDynamicResource(Border.StrokeProperty, PasskeyResourceKeys.MutedText);
        VerticalStackLayout claim = new VerticalStackLayout
        {
            Spacing = 6,
            Children = { PasskeyViewParts.Fixed(text.ApproveDeviceCallsItself), nameBox }
        };
        PasskeyViewParts.ShowWhen(claim, nameof(ApproveDeviceViewModel.HasPreviewName));
        Label noName = PasskeyViewParts.Body(nameof(ApproveDeviceViewModel.PreviewNoName));
        PasskeyViewParts.ShowWhen(noName, nameof(ApproveDeviceViewModel.ShowsPreviewNoName));
        VerticalStackLayout preview = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                previewTitle,
                claim,
                noName,
                PasskeyViewParts.Body(nameof(ApproveDeviceViewModel.PreviewDetail), PasskeyResourceKeys.Text),
                warning,
                PasskeyViewParts.Primary(text.ApproveDevice, nameof(ApproveDeviceViewModel.ApproveCommand)),
                PasskeyViewParts.Secondary(text.DenyDevice, nameof(ApproveDeviceViewModel.DenyCommand))
            }
        };
        PasskeyViewParts.ShowWhen(preview, nameof(ApproveDeviceViewModel.ShowsPreview));

        VerticalStackLayout outcome = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                PasskeyViewParts.Heading(nameof(ApproveDeviceViewModel.OutcomeTitle)),
                PasskeyViewParts.Secondary(text.LinkAnotherDevice, nameof(ApproveDeviceViewModel.LinkAnotherCommand))
            }
        };
        PasskeyViewParts.ShowWhen(outcome, nameof(ApproveDeviceViewModel.HasOutcome));

        return new VerticalStackLayout
        {
            Spacing = 16,
            Children = { form, preview, outcome, new PasskeyStatusView(text, viewModel.Configuration.Experience.AlternativeSignInLabel) }
        };
    }
}
