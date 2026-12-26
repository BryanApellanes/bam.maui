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

            restarted.DeleteAsync(again.AccountId).GetAwaiter().GetResult();
            return new LifeOutcome(empty, ran, created, warning, row, keys.Reasons.ToList(), heldAfterCreate, again, otherLevel.Rows.Count,
                restarted.Status, restarted.Rows.Count, keys.Held(), files.Names.Count);
        })
        .TheTest
        .ShouldPass<LifeOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an empty device says so ({outcome.Empty})", outcome.Empty == "No profile on this device yet.|0");
            because.ItsTrue($"create runs and says so ({outcome.Created})", outcome.Ran && outcome.Created == "Created.");
            because.ItsTrue("the skip warning shows, since no second device or key was added", outcome.Warning == SecondAuthority.SkipWarning);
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
            tab.RefreshAsync().GetAwaiter().GetResult();
            AccountRow lost = tab.Rows.Single();
            tab.DeleteAsync(accountId).GetAwaiter().GetResult();
            string refusal = tab.Status;
            int rowsAfterRefusal = tab.Rows.Count;
            int heldAfterRefusal = keys.Held();
            return new FetchableOutcome(lost, refusal, rowsAfterRefusal, heldAfterRefusal);
        })
        .TheTest
        .ShouldPass<FetchableOutcome>((because, outcome) =>
        {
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
    public void OfferToDeleteAProfileWhoseKeysAreGone()
    {
        After.Setup(reg => reg.Set(new HardwareLikeStore()))
        .When<HardwareLikeStore>("deletes a profile's keys behind the tab's back, then deletes the profile", (keys, reg) =>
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
            because.ItsTrue($"a profile whose keys are gone can be deleted ({outcome.Broken.Detail})", outcome.Broken.CanDelete && !outcome.Broken.Detail.StartsWith("This device:", StringComparison.Ordinal));
            because.ItsTrue($"and deleting it removes the record ({outcome.Status})", outcome.Status.StartsWith("Deleted", StringComparison.Ordinal) && outcome.Rows == 0);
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
            SampleNavigator navigator = new SampleNavigator(registry, () => window, () => new AccountPage(tab, registry.Get<PasskeyTheme>()));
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
            because.ItsTrue($"one tap only asks for another ({outcome.AfterOneTap})", outcome.AfterOneTap == AccountPage.ConfirmDeleteText + "|1");
            because.ItsTrue($"the second tap deletes the profile and its keys ({outcome.RowsAfter}, {outcome.HeldAfter})", outcome.RowsAfter == 0 && outcome.HeldAfter == 0);
            because.ItsTrue("a sample without an account level has no Account item", outcome.ItemsWithout == 0 && !outcome.HasAccountsWithout);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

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
        int OtherLevelRows, string Deleted, int RowsAfterDelete, int HeldAfterDelete, int FilesAfterDelete);

    private sealed record OneAtATimeOutcome(bool ReachedPrompt, bool Busy, bool Refreshed, bool CreatedAgain, bool Deleted, bool FirstRan, bool BusyAfter, int Rows, int Held);

    private sealed record FetchableOutcome(AccountRow Lost, string Refusal, int RowsAfterRefusal, int HeldAfterRefusal);

    private sealed record BrokenOutcome(AccountRow Broken, string Status, int Rows);

    private sealed record FailureOutcome(string Unsaved, string? UnsavedWarning, int HeldAfterUnsaved, int Rows, string Cancelled, int HeldAfterCancel, bool KeylessCanCreate, string KeylessStatus);

    private sealed record PageOutcome(int Items, int ItemsOnAnotherStart, int ItemsOnSharedPage, int RowsShown, string AfterOneTap, int RowsAfter, int HeldAfter, int ItemsWithout, bool HasAccountsWithout);
}
