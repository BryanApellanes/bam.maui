using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Passkeys;
using Bam.Maui.Sample;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The sample's Account tab (bam.maui#119) over in-memory stores.</summary>
[UnitTestMenu("Account Tab Should", Selector = "acct")]
public class AccountTabShould : UnitTestMenuContainer
{
    public AccountTabShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void CreateAProfileThatOutlivesTheAppAndDeleteIt()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("lists nothing, creates a profile, reads it in a new tab over the same stores, then deletes it", (keys, reg) =>
        {
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, secure, files, keys, DeviceKind.Phone);
            tab.RefreshAsync().GetAwaiter().GetResult();
            string empty = tab.Status + "|" + tab.Rows.Count;
            bool ran = tab.CreateAsync().GetAwaiter().GetResult();
            string created = tab.Status;
            string? warning = tab.Warning;
            AccountRow row = tab.Rows.Single();
            int heldAfterCreate = keys.Held();

            AccountTab restarted = SampleAccounts.Tab(ProcessModes.Dev, secure, files, keys, DeviceKind.Phone);
            restarted.RefreshAsync().GetAwaiter().GetResult();
            AccountRow again = restarted.Rows.Single();
            AccountTab otherLevel = SampleAccounts.Tab(ProcessModes.Test, secure, files, keys, DeviceKind.Phone);
            otherLevel.RefreshAsync().GetAwaiter().GetResult();

            string? warningAfterRestart = restarted.Warning;
            restarted.DeleteAsync(again.AccountId).GetAwaiter().GetResult();
            return new LifeOutcome(empty, ran, created, warning, row, keys.Reasons.ToList(), heldAfterCreate, again, otherLevel.Rows.Count,
                restarted.Status, restarted.Rows.Count, keys.Held(), files.Names.Count, warningAfterRestart, restarted.Warning);
        })
        .TheTest
        .ShouldPass<LifeOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an empty device says so ({outcome.Empty})", outcome.Empty == "No profile on this device yet.|0");
            because.ItsTrue($"create runs and says so ({outcome.Created})", outcome.Ran && outcome.Created == "Created.");
            because.ItsTrue("the skip warning shows, since no second device or key was added, and says adding one comes later",
                outcome.Warning == SecondAuthority.SkipWarning + " " + AccountTab.AddDeviceLater);
            because.ItsTrue("it follows the profile: still there after a restart, gone once the profile is deleted",
                outcome.WarningAfterRestart == outcome.Warning && outcome.WarningAfterDelete is null);
            because.ItsTrue("the row says this is the account's only device", outcome.Row.AtRisk && outcome.Row.Detail.Contains("only device", StringComparison.Ordinal));
            because.ItsTrue($"the row shows this device's label and the one-entry history ({outcome.Row.Detail})",
                outcome.Row.Detail.Contains("This device: Phone", StringComparison.Ordinal) && outcome.Row.Detail.Contains("History: 1 entry", StringComparison.Ordinal)
                && outcome.Row.Detail.Contains("Level: Dev", StringComparison.Ordinal) && outcome.Row.CanDelete);
            because.ItsTrue("the row never claims the key's protection is verified",
                outcome.Row.Detail.Contains("isn't verified", StringComparison.Ordinal) && !outcome.Row.Detail.Contains("verified hardware", StringComparison.OrdinalIgnoreCase));
            because.ItsTrue($"the device prompt names what it's for ({string.Join(";", outcome.Reasons)})", outcome.Reasons.Contains(AccountTab.CreatePrompt));
            because.ItsTrue($"creating made the device and request keys ({outcome.HeldAfterCreate})", outcome.HeldAfterCreate == 2);
            because.ItsTrue("a new tab over the same stores reads the same profile, as after a restart", outcome.Again == outcome.Row);
            because.ItsTrue("another level's tab doesn't see it", outcome.OtherLevelRows == 0);
            because.ItsTrue($"delete removes the record, the keys and the chain file ({outcome.Deleted}, rows {outcome.RowsAfterDelete}, keys {outcome.HeldAfterDelete}, files {outcome.FilesAfterDelete})",
                outcome.Deleted.StartsWith("Deleted.", StringComparison.Ordinal) && outcome.RowsAfterDelete == 0 && outcome.HeldAfterDelete == 0 && outcome.FilesAfterDelete == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RunOneOperationAtATime()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("starts a create that waits at the device prompt, then tries to refresh, create and delete", (keys, reg) =>
        {
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            keys.SignGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> first = Task.Run(() => tab.CreateAsync());
            bool reachedPrompt = keys.SignWaiting.Task.Wait(TimeSpan.FromSeconds(5));
            bool busy = tab.IsBusy;
            // Each is bounded: one that wrongly runs would wait at the same prompt, and reads as having run.
            bool refreshed = Ran(tab.RefreshAsync());
            bool createdAgain = Ran(tab.CreateAsync());
            bool deleted = Ran(tab.DeleteAsync("anything"));
            keys.SignGate.SetResult(true);
            bool firstRan = first.Wait(TimeSpan.FromSeconds(5)) && first.Result;
            return new OneAtATimeOutcome(reachedPrompt, busy, refreshed, createdAgain, deleted, firstRan, tab.IsBusy, tab.Rows.Count, keys.Held());
        })
        .TheTest
        .ShouldPass<OneAtATimeOutcome>((because, outcome) =>
        {
            because.ItsTrue("the create reached the device prompt and the tab is busy", outcome.ReachedPrompt && outcome.Busy);
            because.ItsTrue("a refresh, a second create and a delete started meanwhile don't run",
                !outcome.Refreshed && !outcome.CreatedAgain && !outcome.Deleted);
            because.ItsTrue($"the first create finishes alone: one profile, two keys ({outcome.Rows}, {outcome.Held})",
                outcome.FirstRan && !outcome.BusyAfter && outcome.Rows == 1 && outcome.Held == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepAProfileWhoseHistoryCanBeFetchedAgain()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("loses a profile's chain file, then its keys, and tries to delete each", (keys, reg) =>
        {
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, secure, files, keys, DeviceKind.Phone);
            tab.CreateAsync().GetAwaiter().GetResult();
            string accountId = tab.Rows.Single().AccountId;
            foreach (string name in files.Names.ToList())
            {
                files.DeleteAsync(name).GetAwaiter().GetResult();
            }
            // The list still shows it deletable: the delete reads it again and finds it recoverable.
            tab.DeleteAsync(accountId).GetAwaiter().GetResult();
            string reread = tab.Status;
            int heldAfterReread = keys.Held();
            tab.RefreshAsync().GetAwaiter().GetResult();
            AccountRow lost = tab.Rows.Single();
            tab.DeleteAsync(accountId).GetAwaiter().GetResult();
            string refusal = tab.Status;
            int rowsAfterRefusal = tab.Rows.Count;
            int heldAfterRefusal = keys.Held();
            return new FetchableOutcome(lost, refusal, rowsAfterRefusal, heldAfterRefusal, reread, heldAfterReread);
        })
        .TheTest
        .ShouldPass<FetchableOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a delete started from a list read before the file was lost reads the profile again and keeps it ({outcome.Reread}, keys {outcome.HeldAfterReread})",
                outcome.Reread.StartsWith("That profile changed, so it wasn't deleted.", StringComparison.Ordinal) && outcome.HeldAfterReread == 2);
            because.ItsTrue($"a profile whose chain file is lost says the history can be fetched again ({outcome.Lost.Detail})",
                outcome.Lost.Detail.Contains("history file is missing or damaged", StringComparison.Ordinal));
            because.ItsTrue("and isn't offered for delete", !outcome.Lost.CanDelete);
            because.ItsTrue($"asking to delete it anyway changes nothing ({outcome.Refusal})",
                outcome.Refusal == "That profile can't be deleted here." && outcome.RowsAfterRefusal == 1 && outcome.HeldAfterRefusal == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepAProfileWhoseKeysStoppedWorking()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("deletes a profile's keys behind the tab's back, then tries to delete the profile", (keys, reg) =>
        {
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, secure, new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            tab.CreateAsync().GetAwaiter().GetResult();
            string accountId = tab.Rows.Single().AccountId;
            foreach (DeviceKeyInfo key in keys.ListAsync("acct.dev").GetAwaiter().GetResult().Value!)
            {
                keys.DeleteAsync(key.Id).GetAwaiter().GetResult();
            }
            tab.RefreshAsync().GetAwaiter().GetResult();
            AccountRow broken = tab.Rows.Single();
            tab.DeleteAsync(accountId).GetAwaiter().GetResult();
            return new BrokenOutcome(broken, tab.Status, tab.Rows.Count);
        })
        .TheTest
        .ShouldPass<BrokenOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a profile whose keys stopped working is kept for recovery, as the library says ({outcome.Broken.Detail})",
                !outcome.Broken.CanDelete && outcome.Broken.Detail.Contains("Keep it", StringComparison.Ordinal));
            because.ItsTrue($"and a delete is refused ({outcome.Status})", outcome.Status == "That profile can't be deleted here." && outcome.Rows == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepNothingWhenCreatingFails()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("creates while the secure store refuses writes, then with the prompt cancelled, then with no key store", (keys, reg) =>
        {
            RefusingSecureStore refusing = new RefusingSecureStore();
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, refusing, new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            tab.CreateAsync().GetAwaiter().GetResult();
            string unsaved = tab.Status;
            string? unsavedWarning = tab.Warning;
            int heldAfterUnsaved = keys.Held();

            AccountTab cancelling = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            cancelling.CreateAsync(new CancellationToken(true)).GetAwaiter().GetResult();
            string cancelled = cancelling.Status;
            int heldAfterCancel = keys.Held();

            AccountTab keyless = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), null, DeviceKind.Phone);
            keyless.CreateAsync().GetAwaiter().GetResult();
            return new FailureOutcome(unsaved, unsavedWarning, heldAfterUnsaved, tab.Rows.Count, cancelled, heldAfterCancel, keyless.CanCreate, keyless.Status);
        })
        .TheTest
        .ShouldPass<FailureOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a profile that couldn't be saved leaves no keys and no warning ({outcome.Unsaved}, keys {outcome.HeldAfterUnsaved})",
                outcome.Unsaved.StartsWith("The profile couldn't be saved, so nothing was kept.", StringComparison.Ordinal) && outcome.HeldAfterUnsaved == 0
                && outcome.UnsavedWarning is null);
            because.ItsTrue($"a cancelled prompt creates nothing ({outcome.Cancelled}, keys {outcome.HeldAfterCancel})",
                outcome.Cancelled.StartsWith("Cancelled. Nothing was created.", StringComparison.Ordinal) && outcome.HeldAfterCancel == 0);
            because.ItsTrue($"a device with no key store offers no create and says why ({outcome.KeylessStatus})",
                !outcome.KeylessCanCreate && outcome.KeylessStatus == "This device has no key store, so it can't hold a profile.");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OpenFromTheStartPageAndDeleteOnlyOnASecondTap()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("opens the Account tab from the sign-in page's toolbar, creates, then taps delete once and twice", (keys, reg) =>
        {
            ServiceRegistry registry = new ServiceRegistry();
            registry.For<IPasskeyBackend>().Use(new FakePasskeyBackend(new CallLog()));
            registry.For<IPasskeyAuthenticator>().Use(new FakePasskeyAuthenticator(new CallLog()));
            registry.AddPasskeyClient(PasskeyClientFixture.ValidConfiguration());
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            Window? window = null;
            DateTime clock = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            SampleNavigator navigator = new SampleNavigator(registry, () => window, () => new AccountPage(tab, registry.Get<PasskeyTheme>(), () => clock));
            registry.AddPasskeyUi(navigator);
            window = new Window(navigator.StartPage());
            NavigationPage navigation = (NavigationPage)window.Page!;
            int items = navigation.RootPage.ToolbarItems.Count(item => item.Text == SampleNavigator.AccountItemText);
            int itemsOnAnotherStart = navigator.StartPage() is NavigationPage again ? again.RootPage.ToolbarItems.Count(item => item.Text == SampleNavigator.AccountItemText) : -1;
            // An integrator may register the sign-in page as one instance: building the start page again adds no second item.
            ServiceRegistry single = new ServiceRegistry();
            single.For<IPasskeyBackend>().Use(new FakePasskeyBackend(new CallLog()));
            single.For<IPasskeyAuthenticator>().Use(new FakePasskeyAuthenticator(new CallLog()));
            single.AddPasskeyClient(PasskeyClientFixture.ValidConfiguration());
            SampleNavigator singleNavigator = new SampleNavigator(single, () => null, () => new ContentPage());
            single.AddPasskeyUi(singleNavigator);
            PasskeySignInPage shared = single.Get<PasskeySignInPage>();
            single.For<PasskeySignInPage>().Use(shared);
            singleNavigator.StartPage();
            ((NavigationPage)singleNavigator.StartPage()).Navigation.PopToRootAsync();
            int itemsOnSharedPage = shared.ToolbarItems.Count(item => item.Text == SampleNavigator.AccountItemText);

            navigator.ShowAccountsAsync(navigation.RootPage).GetAwaiter().GetResult();
            AccountPage page = (AccountPage)navigation.CurrentPage;
            tab.CreateAsync().GetAwaiter().GetResult();
            page.ShowAsync().GetAwaiter().GetResult();
            int rowsShown = page.RowViews.Count;
            Button delete = Find<Button>(page.RowViews.Single(), "AccountDelete");
            ((IButtonController)delete).SendClicked();
            string afterOneTap = delete.Text + "|" + tab.Rows.Count;
            clock = clock.AddSeconds(1);
            ((IButtonController)delete).SendClicked();
            WaitUntil(() => !tab.IsBusy && tab.Rows.Count == 0);

            SampleNavigator without = new SampleNavigator(registry, () => null);
            int itemsWithout = ((NavigationPage)without.StartPage()).RootPage.ToolbarItems.Count(item => item.Text == SampleNavigator.AccountItemText);
            return new PageOutcome(items, itemsOnAnotherStart, itemsOnSharedPage, rowsShown, afterOneTap, tab.Rows.Count, keys.Held(), itemsWithout, without.HasAccounts);
        })
        .TheTest
        .ShouldPass<PageOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the sign-in page has one Account item, however often it's built ({outcome.Items}, {outcome.ItemsOnAnotherStart})",
                outcome.Items == 1 && outcome.ItemsOnAnotherStart == 1);
            because.ItsTrue($"a sign-in page shown twice still has one ({outcome.ItemsOnSharedPage})", outcome.ItemsOnSharedPage == 1);
            because.ItsTrue($"the page shows the created profile ({outcome.RowsShown})", outcome.RowsShown == 1);
            because.ItsTrue($"one tap only asks for another, saying it can't be undone for the only device ({outcome.AfterOneTap})",
                outcome.AfterOneTap == AccountPage.ConfirmDeleteText + " (it can't be undone)|1");
            because.ItsTrue($"the second tap deletes the profile and its keys ({outcome.RowsAfter}, {outcome.HeldAfter})", outcome.RowsAfter == 0 && outcome.HeldAfter == 0);
            because.ItsTrue("a sample without an account level has no Account item", outcome.ItemsWithout == 0 && !outcome.HasAccountsWithout);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void DeleteBothKeysOrSayWhichRemain()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("deletes a profile when the vault throws after removing the record, and a damaged one", (keys, reg) =>
        {
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            ThrowAfterDeleteVault vault = new ThrowAfterDeleteVault(Vault(secure, files, keys));
            AccountTab tab = new AccountTab(vault, Service(keys), keys, DeviceKind.Phone);
            tab.CreateAsync().GetAwaiter().GetResult();
            string accountId = tab.Rows.Single().AccountId;
            tab.DeleteAsync(accountId).GetAwaiter().GetResult();
            string thrown = tab.Status;
            int heldAfterThrown = keys.Held();

            AccountTab plain = SampleAccounts.Tab(ProcessModes.Dev, secure, files, keys, DeviceKind.Phone);
            plain.CreateAsync().GetAwaiter().GetResult();
            string damagedId = plain.Rows.Single().AccountId;
            string recordKey = secure.Keys.Single(key => key.EndsWith(".profile." + damagedId, StringComparison.Ordinal));
            secure.SetAsync(recordKey, "{ not a record").GetAwaiter().GetResult();
            plain.RefreshAsync().GetAwaiter().GetResult();
            AccountRow damaged = plain.Rows.Single();
            plain.DeleteAsync(damagedId).GetAwaiter().GetResult();
            return new KeysOutcome(thrown, heldAfterThrown, damaged.CanDelete, plain.Status, keys.Held());
        })
        .TheTest
        .ShouldPass<KeysOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a vault that throws after removing the record still gets both keys deleted ({outcome.Thrown}, keys {outcome.HeldAfterThrown})",
                outcome.Thrown.StartsWith("Deleted.", StringComparison.Ordinal) && outcome.HeldAfterThrown == 0);
            because.ItsTrue($"a damaged record is deleted, and the tab says its keys may remain ({outcome.Damaged})",
                outcome.DamagedCanDelete && outcome.Damaged.Contains("may still be on this device", StringComparison.Ordinal) && outcome.HeldAfterDamaged == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NotCallADroppedWriteCreated()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("creates over MAUI storage that drops writes, then over one that keeps them; removes a missing key", (keys, reg) =>
        {
            FakeSecureStorage dropping = new FakeSecureStorage { DropWrites = true };
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new MauiSecureValueStore(dropping), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            tab.CreateAsync().GetAwaiter().GetResult();
            string dropped = tab.Status;
            int heldAfterDropped = keys.Held();

            FakeSecureStorage keeping = new FakeSecureStorage();
            MauiSecureValueStore store = new MauiSecureValueStore(keeping);
            store.SetAsync("a", "1").GetAwaiter().GetResult();
            string? read = store.GetAsync("a").GetAwaiter().GetResult();
            bool removedPresent = store.RemoveAsync("a").GetAwaiter().GetResult();
            bool removedMissing = store.RemoveAsync("a").GetAwaiter().GetResult();
            bool setThrew = false;
            try
            {
                new MauiSecureValueStore(new FakeSecureStorage { DropWrites = true }).SetAsync("b", "2").GetAwaiter().GetResult();
            }
            catch (IOException)
            {
                setThrew = true;
            }
            return new DroppedOutcome(dropped, heldAfterDropped, tab.Rows.Count, read, removedPresent, removedMissing, setThrew);
        })
        .TheTest
        .ShouldPass<DroppedOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a write the store drops fails the create, and the keys go ({outcome.Dropped}, keys {outcome.Held})",
                outcome.Dropped.StartsWith("The profile couldn't be saved", StringComparison.Ordinal) && outcome.Held == 0 && outcome.Rows == 0);
            because.ItsTrue($"a kept write reads back ({outcome.Read})", outcome.Read == "1");
            because.ItsTrue("the adapter itself throws on a dropped write, so no caller takes it as kept", outcome.SetThrew);
            because.ItsTrue("remove says whether there was a value, though MAUI's Android Remove always says yes", outcome.RemovedPresent && !outcome.RemovedMissing);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowAnOperationStartedElsewhere()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("opens a second page while a create waits at the prompt, then lets the create finish", (keys, reg) =>
        {
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            keys.SignGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> create = Task.Run(() => tab.CreateAsync());
            keys.SignWaiting.Task.Wait(TimeSpan.FromSeconds(5));
            AccountPage second = new AccountPage(tab, new PasskeyTheme(PasskeyClientFixture.ValidConfiguration().Branding));
            second.Follow();
            second.ShowAsync().GetAwaiter().GetResult();
            bool working = second.ShowsWorking;
            bool createEnabled = second.CreateEnabled;
            keys.SignGate.SetResult(true);
            create.Wait(TimeSpan.FromSeconds(5));
            WaitUntil(() => second.RowViews.Count == 1);
            return new ElsewhereOutcome(working, createEnabled, second.RowViews.Count, second.ShowsWorking, second.CreateEnabled);
        })
        .TheTest
        .ShouldPass<ElsewhereOutcome>((because, outcome) =>
        {
            because.ItsTrue("a page opened during a create shows it's working and offers no second create", outcome.Working && !outcome.CreateEnabled);
            because.ItsTrue($"and shows the profile when the create ends ({outcome.RowsAfter})", outcome.RowsAfter == 1 && !outcome.WorkingAfter && outcome.CreateEnabledAfter);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OfferCreateOnlyWhereItCanWork()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore { SupportedAccess = new[] { DeviceKeyAccess.None } }))
        .When<HardwareLikeStore>("refreshes on a store that can't prompt, as Windows' TPM store can't", (keys, reg) =>
        {
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Computer);
            bool before = tab.CanCreate;
            tab.RefreshAsync().GetAwaiter().GetResult();
            return new CreateOfferOutcome(before, tab.CanCreate, tab.CreateUnavailableReason);
        })
        .TheTest
        .ShouldPass<CreateOfferOutcome>((because, outcome) =>
        {
            because.ItsTrue("create is offered until the store says otherwise", outcome.Before);
            because.ItsTrue($"a store that can't ask for a biometric or passcode gets no create, and the reason ({outcome.Reason})",
                !outcome.After && outcome.Reason == "This device can't ask for a biometric or the passcode before each signature.");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ConfirmADeleteOnlyWithASeparateTapInTime()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("double-taps delete, waits too long, then confirms", (keys, reg) =>
        {
            AccountTab tab = SampleAccounts.Tab(ProcessModes.Dev, new InMemorySecureValueStore(), new InMemoryAppFileStore(), keys, DeviceKind.Phone);
            DateTime clock = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            AccountPage page = new AccountPage(tab, new PasskeyTheme(PasskeyClientFixture.ValidConfiguration().Branding), () => clock);
            tab.CreateAsync().GetAwaiter().GetResult();
            page.ShowAsync().GetAwaiter().GetResult();
            Button delete = Find<Button>(page.RowViews.Single(), "AccountDelete");
            ((IButtonController)delete).SendClicked();
            clock = clock.AddMilliseconds(100);
            ((IButtonController)delete).SendClicked();
            int afterDoubleTap = tab.Rows.Count;
            clock = clock.AddSeconds(6);
            ((IButtonController)delete).SendClicked();
            int afterLateTap = tab.Rows.Count;
            clock = clock.AddSeconds(1);
            ((IButtonController)delete).SendClicked();
            WaitUntil(() => !tab.IsBusy && tab.Rows.Count == 0);
            return new TapOutcome(afterDoubleTap, afterLateTap, tab.Rows.Count);
        })
        .TheTest
        .ShouldPass<TapOutcome>((because, outcome) =>
        {
            because.ItsTrue("a double tap doesn't delete", outcome.AfterDoubleTap == 1);
            because.ItsTrue("a tap after the window asks again instead of deleting", outcome.AfterLateTap == 1);
            because.ItsTrue("a separate tap within the window deletes", outcome.AfterConfirm == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void GiveEachBundledLevelItsOwnAccountLevel()
    {
        When.A<AccountTabShould>("reads accountLevel from each bundled settings file", () => this, _ =>
            new LevelsOutcome(Level("samplesettings.dev.json"), Level("samplesettings.test.json"), Level(SampleSettings.ResourceName)))
        .TheTest
        .ShouldPass<LevelsOutcome>((because, outcome) =>
        {
            because.ItsTrue($"dev holds dev profiles ({outcome.Dev})", outcome.Dev == ProcessModes.Dev);
            because.ItsTrue($"test holds test profiles ({outcome.Test})", outcome.Test == ProcessModes.Test);
            because.ItsTrue($"prod has no Account tab until adding a device ships ({outcome.Prod})", outcome.Prod is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static ProcessModes? Level(string resource)
    {
        using Stream stream = typeof(SampleSettings).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException(resource + " isn't embedded.");
        return SampleSettings.Read(stream).AccountLevel;
    }

    private static ProfileVault Vault(InMemorySecureValueStore secure, InMemoryAppFileStore files, HardwareLikeStore keys)
        => new ProfileVault(secure, files, keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });

    private static AccountKeyService Service(HardwareLikeStore keys) => AccountKit.Service(keys, ProcessModes.Dev);

    // A vault whose delete removes the record, then throws, as one whose index write fails does.
    private sealed class ThrowAfterDeleteVault : IProfileVault
    {
        private readonly IProfileVault _inner;

        public ThrowAfterDeleteVault(IProfileVault inner) => _inner = inner;

        public Task SaveAsync(AccountProfile profile) => _inner.SaveAsync(profile);

        public Task<ProfileLoad> LoadAsync(string accountId) => _inner.LoadAsync(accountId);

        public Task<ProfileList> ListAsync() => _inner.ListAsync();

        public async Task<bool> DeleteAsync(string accountId)
        {
            await _inner.DeleteAsync(accountId).ConfigureAwait(false);
            throw new IOException("The index write failed.");
        }
    }

    // MAUI's ISecureStorage as its Android implementation behaves: Remove always says yes, and a broken store drops
    // writes without an error.
    private sealed class FakeSecureStorage : ISecureStorage
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>();

        public bool DropWrites { get; set; }

        public Task<string?> GetAsync(string key) => Task.FromResult(_values.TryGetValue(key, out string? value) ? value : null);

        public Task SetAsync(string key, string value)
        {
            if (!DropWrites)
            {
                _values[key] = value;
            }
            return Task.CompletedTask;
        }

        public bool Remove(string key)
        {
            _values.Remove(key);
            return true;
        }

        public void RemoveAll() => _values.Clear();
    }

    private sealed record KeysOutcome(string Thrown, int HeldAfterThrown, bool DamagedCanDelete, string Damaged, int HeldAfterDamaged);

    private sealed record DroppedOutcome(string Dropped, int Held, int Rows, string? Read, bool RemovedPresent, bool RemovedMissing, bool SetThrew);

    private sealed record ElsewhereOutcome(bool Working, bool CreateEnabled, int RowsAfter, bool WorkingAfter, bool CreateEnabledAfter);

    private sealed record CreateOfferOutcome(bool Before, bool After, string? Reason);

    private sealed record TapOutcome(int AfterDoubleTap, int AfterLateTap, int AfterConfirm);

    private sealed record LevelsOutcome(ProcessModes? Dev, ProcessModes? Test, ProcessModes? Prod);

    private static T Find<T>(Element root, string automationId) where T : VisualElement
    {
        if (root is T match && match.AutomationId == automationId)
        {
            return match;
        }
        if (root is Layout layout)
        {
            foreach (IView child in layout.Children)
            {
                if (child is Element element && TryFind(element, automationId, out T? found))
                {
                    return found!;
                }
            }
        }
        throw new InvalidOperationException(automationId + " isn't on the page.");
    }

    private static bool TryFind<T>(Element root, string automationId, out T? found) where T : VisualElement
    {
        try
        {
            found = Find<T>(root, automationId);
            return true;
        }
        catch (InvalidOperationException)
        {
            found = null;
            return false;
        }
    }

    // Whether an operation ran, waiting at most two seconds; one still waiting then counts as having run.
    private static bool Ran(Task<bool> operation) => !operation.Wait(TimeSpan.FromSeconds(2)) || operation.Result;

    private static void WaitUntil(Func<bool> condition)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
        {
            Thread.Sleep(10);
        }
    }

    // A secure store whose writes all fail, as a full or locked keystore's do.
    private sealed class RefusingSecureStore : ISecureValueStore
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);

        public Task SetAsync(string key, string value) => throw new IOException("The secure store refused the write.");

        public Task<bool> RemoveAsync(string key) => Task.FromResult(false);
    }

    private sealed record LifeOutcome(string Empty, bool Ran, string Created, string? Warning, AccountRow Row, List<string?> Reasons, int HeldAfterCreate, AccountRow Again,
        int OtherLevelRows, string Deleted, int RowsAfterDelete, int HeldAfterDelete, int FilesAfterDelete, string? WarningAfterRestart, string? WarningAfterDelete);

    private sealed record OneAtATimeOutcome(bool ReachedPrompt, bool Busy, bool Refreshed, bool CreatedAgain, bool Deleted, bool FirstRan, bool BusyAfter, int Rows, int Held);

    private sealed record FetchableOutcome(AccountRow Lost, string Refusal, int RowsAfterRefusal, int HeldAfterRefusal, string Reread, int HeldAfterReread);

    private sealed record BrokenOutcome(AccountRow Broken, string Status, int Rows);

    private sealed record FailureOutcome(string Unsaved, string? UnsavedWarning, int HeldAfterUnsaved, int Rows, string Cancelled, int HeldAfterCancel, bool KeylessCanCreate, string KeylessStatus);

    private sealed record PageOutcome(int Items, int ItemsOnAnotherStart, int ItemsOnSharedPage, int RowsShown, string AfterOneTap, int RowsAfter, int HeldAfter, int ItemsWithout, bool HasAccountsWithout);
}
