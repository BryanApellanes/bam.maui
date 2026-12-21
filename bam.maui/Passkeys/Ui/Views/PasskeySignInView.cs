namespace Bam.Maui.Passkeys;

/// <summary>
/// The sign-in screen as a reusable view: brand, heading, welcome line, the passkey button and username field the
/// <see cref="PasskeySignInMode"/> calls for, the app's other way to sign in, and the link to registration.  Host it in
/// any page, or use <see cref="PasskeySignInPage"/>.  Call <see cref="PasskeySignInViewModel.LoadAsync"/> when it appears.
/// </summary>
public sealed class PasskeySignInView : PasskeyScreenLayout
{
    /// <summary>Creates the view.</summary>
    /// <param name="viewModel">The sign-in view model; it becomes the binding context.</param>
    /// <param name="theme">The app's passkey theme.</param>
    public PasskeySignInView(PasskeySignInViewModel viewModel, PasskeyTheme theme)
        : base(theme, (viewModel ?? throw new ArgumentNullException(nameof(viewModel))).Branding, Build(viewModel))
    {
        ViewModel = viewModel;
        BindingContext = viewModel;
    }

    /// <summary>The view model.</summary>
    public PasskeySignInViewModel ViewModel { get; }

    private static View Build(PasskeySignInViewModel viewModel)
    {
        PasskeyText text = viewModel.Text;
        VerticalStackLayout form = new VerticalStackLayout { Spacing = 16 };
        form.Children.Add(PasskeyViewParts.Heading(nameof(PasskeySignInViewModel.Title)));
        form.Children.Add(PasskeyViewParts.Body(nameof(PasskeySignInViewModel.Welcome)));

        Label note = PasskeyViewParts.Body(nameof(PasskeyFlowViewModel.Note), PasskeyResourceKeys.Text);
        PasskeyViewParts.ShowWhen(note, nameof(PasskeyFlowViewModel.HasNote));
        form.Children.Add(note);

        if (viewModel.ShowsPasskeyButton)
        {
            form.Children.Add(PasskeyViewParts.Primary(text.SignInWithPasskey, nameof(PasskeySignInViewModel.SignInCommand)));
        }
        if (viewModel.ShowsUsername)
        {
            if (viewModel.ShowsUsernameHint)
            {
                form.Children.Add(PasskeyViewParts.Fixed(text.UsernameChoiceHint, 14));
            }
            form.Children.Add(PasskeyViewParts.Field(text.UsernameLabel, nameof(PasskeySignInViewModel.Handle), text.UsernamePlaceholder, Keyboard.Plain, false));
            Button next = viewModel.ShowsPasskeyButton
                ? PasskeyViewParts.Secondary(text.Continue, nameof(PasskeySignInViewModel.ContinueCommand))
                : PasskeyViewParts.Primary(text.Continue, nameof(PasskeySignInViewModel.ContinueCommand));
            form.Children.Add(next);
        }
        if (viewModel.HasAlternative)
        {
            form.Children.Add(PasskeyViewParts.Link(viewModel.AlternativeLabel, nameof(PasskeyFlowViewModel.UseAnotherWayCommand)));
        }
        if (viewModel.Configuration.Experience.OfferDeviceLinking)
        {
            // Bound, not fixed: it hides once a link call finds the server doesn't link devices.
            Button linkDevice = PasskeyViewParts.Link(text.SignInWithAnotherDevice, nameof(PasskeySignInViewModel.LinkDeviceCommand));
            PasskeyViewParts.ShowWhen(linkDevice, nameof(PasskeySignInViewModel.OffersDeviceLinking));
            form.Children.Add(linkDevice);
        }
        if (viewModel.OffersRegistration)
        {
            form.Children.Add(PasskeyViewParts.Link(text.CreateAccountPrompt, nameof(PasskeyFlowViewModel.GoToRegistrationCommand)));
        }
        PasskeyViewParts.ShowWhen(form, nameof(PasskeyFlowViewModel.IsReady));

        // While the app's SignedInAsync runs (loading the account, pushing a page) the screen says what is happening.
        ActivityIndicator spinner = new ActivityIndicator { IsRunning = true, HeightRequest = 32 };
        spinner.SetDynamicResource(ActivityIndicator.ColorProperty, PasskeyResourceKeys.Primary);
        VerticalStackLayout signedIn = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                PasskeyViewParts.Heading(nameof(PasskeySignInViewModel.SignedInTitle)),
                PasskeyViewParts.Body(nameof(PasskeySignInViewModel.SigningInText)),
                spinner
            }
        };
        PasskeyViewParts.ShowWhen(signedIn, nameof(PasskeySignInViewModel.ShowsSigningIn));

        // A waiting key-set recovery is shown before the app takes over, so a person who didn't start it can stop it.
        Label pendingTitle = PasskeyViewParts.Fixed(text.PendingRecoveryTitle, 20, PasskeyResourceKeys.Text);
        SemanticProperties.SetHeadingLevel(pendingTitle, SemanticHeadingLevel.Level2);
        Button cancelMove = PasskeyViewParts.Primary(text.CancelRecovery, nameof(PasskeySignInViewModel.CancelRecoveryCommand));
        cancelMove.SetBinding(VisualElement.IsVisibleProperty, nameof(PasskeySignInViewModel.OffersCancelRecovery));
        VerticalStackLayout pending = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                pendingTitle,
                PasskeyViewParts.Body(nameof(PasskeySignInViewModel.PendingRecoveryText), PasskeyResourceKeys.Text),
                cancelMove,
                PasskeyViewParts.Secondary(text.ContinueSignedIn, nameof(PasskeySignInViewModel.ContinueSignedInCommand))
            }
        };
        PasskeyViewParts.ShowWhen(pending, nameof(PasskeySignInViewModel.ShowsPendingRecovery));

        return new VerticalStackLayout
        {
            Spacing = 0,
            Children = { form, signedIn, pending, new PasskeyStatusView(text, viewModel.Configuration.Experience.AlternativeSignInLabel) }
        };
    }
}
