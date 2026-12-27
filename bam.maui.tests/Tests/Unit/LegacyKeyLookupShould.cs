using Bam.DependencyInjection;
using Bam.Maui.DeviceKeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>What a "no key" answer, a load error and a failed delete from the Android Keystore mean before Android 12 (bam.maui#49).</summary>
[UnitTestMenu("Legacy Key Lookup Should", Selector = "lklu")]
public class LegacyKeyLookupShould : UnitTestMenuContainer
{
    private const string ServiceError = LegacyKeystoreErrors.ServiceErrorType;

    public LegacyKeyLookupShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void ReadOnlyNotFoundAndInvalidatedAsTheServiceSayingTheKeyIsGone()
    {
        When.A<LegacyKeyLookupShould>("classifies each service error behind a failed load", () => this, _ =>
        {
            return new ClassifyOutcome(
                LegacyKeystoreErrors.Classify(ServiceError, "Key not found"),
                LegacyKeystoreErrors.Classify(ServiceError, "Key permanently invalidated"),
                LegacyKeystoreErrors.Classify(ServiceError, "System error"),
                LegacyKeystoreErrors.Classify(ServiceError, "User authentication required"),
                LegacyKeystoreErrors.Classify(ServiceError, "Keystore not initialized"),
                LegacyKeystoreErrors.Classify(ServiceError, "-28"),
                LegacyKeystoreErrors.Classify("java.lang.IllegalStateException", "Key not found"),
                LegacyKeystoreErrors.Classify(ServiceError, "key not found"),
                LegacyKeystoreErrors.Classify(null, null));
        })
        .TheTest
        .ShouldPass<ClassifyOutcome>((because, outcome) =>
        {
            because.ItsTrue("not found and invalidated are read", outcome.NotFound == LegacyKeystoreError.KeyNotFound && outcome.Invalidated == LegacyKeystoreError.PermanentlyInvalidated);
            because.ItsTrue("they say the key is gone", LegacyKeystoreErrors.SaysGone(outcome.NotFound) && LegacyKeystoreErrors.SaysGone(outcome.Invalidated));
            because.ItsTrue("so does no master key: Android 11's key after the lock screen is cleared",
                outcome.Uninitialized == LegacyKeystoreError.Uninitialized && LegacyKeystoreErrors.SaysGone(outcome.Uninitialized));
            because.ItsTrue("a system error and a locked keystore are failures",
                outcome.System == LegacyKeystoreError.SystemError && outcome.Locked == LegacyKeystoreError.Locked
                && !LegacyKeystoreErrors.SaysGone(outcome.System) && !LegacyKeystoreErrors.SaysGone(outcome.Locked));
            because.ItsTrue("an unknown code is Other", outcome.Unknown == LegacyKeystoreError.Other && !LegacyKeystoreErrors.SaysGone(outcome.Unknown));
            because.ItsTrue("so is the right text on another exception type, or in another case", outcome.WrongType == LegacyKeystoreError.Other && outcome.WrongCase == LegacyKeystoreError.Other);
            because.ItsTrue("and no cause is NoCause, never gone", outcome.NoCause == LegacyKeystoreError.NoCause && !LegacyKeystoreErrors.SaysGone(outcome.NoCause));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TakeALoadErrorAsGoneOnlyWhenTheServiceSaysSoBeforeAndroid12()
    {
        When.A<LegacyKeyLookupShould>("reads a key, a gone key and a failing service, on old and new Android", () => this, _ =>
        {
            Func<Exception, bool> saysGone = ex => ex is LoadError load && LegacyKeystoreErrors.SaysGone(load.Error);
            LegacyLookup<string> found = LegacyKeyLookup.Read(() => "key", false, saysGone);
            LegacyLookup<string> nothing = LegacyKeyLookup.Read<string>(() => null, false, saysGone);
            LegacyLookup<string> gone = LegacyKeyLookup.Read<string>(() => throw new LoadError(LegacyKeystoreError.KeyNotFound), false, saysGone);
            bool systemThrows = Throws(() => LegacyKeyLookup.Read<string>(() => throw new LoadError(LegacyKeystoreError.SystemError), false, saysGone));
            bool lockedThrows = Throws(() => LegacyKeyLookup.Read<string>(() => throw new LoadError(LegacyKeystoreError.Locked), false, saysGone));
            bool noCauseThrows = Throws(() => LegacyKeyLookup.Read<string>(() => throw new LoadError(LegacyKeystoreError.NoCause), false, saysGone));
            bool goneOnTwelveThrows = Throws(() => LegacyKeyLookup.Read<string>(() => throw new LoadError(LegacyKeystoreError.KeyNotFound), true, saysGone));
            return new ReadOutcome(found, nothing, gone, systemThrows, lockedThrows, noCauseThrows, goneOnTwelveThrows);
        })
        .TheTest
        .ShouldPass<ReadOutcome>((because, outcome) =>
        {
            because.ItsTrue("a key that loads is returned", outcome.Found.Key == "key" && !outcome.Found.Gone);
            because.ItsTrue("a plain null is neither a key nor gone", outcome.Nothing.Key is null && !outcome.Nothing.Gone);
            because.ItsTrue("the service saying not found is gone", outcome.Gone.Key is null && outcome.Gone.Gone);
            because.ItsTrue("a system error goes to the caller", outcome.SystemThrows);
            because.ItsTrue("so does a locked keystore", outcome.LockedThrows);
            because.ItsTrue("and an error with no cause", outcome.NoCauseThrows);
            because.ItsTrue("from Android 12 every error goes to the caller", outcome.GoneOnTwelveThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TakeANullAsAbsentOnlyAfterASecondLookupAndWhenTheAliasIsntListed()
    {
        When.A<LegacyKeyLookupShould>("confirms a lookup's answer on old and new Android, with and without the store's note", () => this, _ =>
        {
            Lookups found = new Lookups(Nothing, new List<string>());
            string? kept = LegacyKeyLookup.Confirm(Key, "demo", false, found.Noted, found.Again, found.Aliases);
            Lookups reliable = new Lookups(Key, new List<string> { "demo" });
            string? onTwelve = LegacyKeyLookup.Confirm(Nothing, "demo", true, reliable.Noted, reliable.Again, reliable.Aliases);
            Lookups unnoted = new Lookups(Key, new List<string> { "demo" }, noted: false);
            string? neverMade = LegacyKeyLookup.Confirm(Nothing, "demo", false, unnoted.Noted, unnoted.Again, unnoted.Aliases);
            Lookups firstGone = new Lookups(Key, new List<string> { "demo" });
            string? saidGone = LegacyKeyLookup.Confirm(Gone, "demo", false, firstGone.Noted, firstGone.Again, firstGone.Aliases);
            Lookups recovered = new Lookups(Key, new List<string>());
            string? second = LegacyKeyLookup.Confirm(Nothing, "demo", false, recovered.Noted, recovered.Again, recovered.Aliases);
            Lookups secondGone = new Lookups(Gone, new List<string> { "demo" });
            string? saidGoneSecond = LegacyKeyLookup.Confirm(Nothing, "demo", false, secondGone.Noted, secondGone.Again, secondGone.Aliases);
            Lookups unlisted = new Lookups(Nothing, new List<string> { "other", "demo.biometry" });
            string? absent = LegacyKeyLookup.Confirm(Nothing, "demo", false, unlisted.Noted, unlisted.Again, unlisted.Aliases);
            Lookups empty = new Lookups(Nothing, new List<string>());
            string? emptyListing = LegacyKeyLookup.Confirm(Nothing, "demo", false, empty.Noted, empty.Again, empty.Aliases);
            Lookups listed = new Lookups(Nothing, new List<string> { "demo" });
            NativeKeyFailure? listedFailure = FailureOf(() => LegacyKeyLookup.Confirm(Nothing, "demo", false, listed.Noted, listed.Again, listed.Aliases));
            return new LookupOutcome(kept, found.Calls, onTwelve, reliable.Calls, neverMade, unnoted.Calls, saidGone, firstGone.Calls, second, recovered.Calls,
                saidGoneSecond, secondGone.Calls, absent, unlisted.Calls, emptyListing, empty.Calls, listedFailure, listed.Calls);
        })
        .TheTest
        .ShouldPass<LookupOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a key found the first time is returned with nothing asked again ({outcome.FoundCalls})", outcome.Kept == "key" && outcome.FoundCalls == 0);
            because.ItsTrue($"Android 12 and later is believed ({outcome.ReliableCalls})", outcome.OnTwelve is null && outcome.ReliableCalls == 0);
            because.ItsTrue($"a key the store never made is absent without a second look ({outcome.UnnotedCalls})", outcome.NeverMade is null && outcome.UnnotedCalls == 1);
            because.ItsTrue($"the service saying gone is absent at once, with no listing to contradict it ({outcome.FirstGoneCalls})", outcome.SaidGone is null && outcome.FirstGoneCalls == 0);
            because.ItsTrue("a second lookup on a fresh keystore that finds the key returns it", outcome.Second == "key" && outcome.RecoveredCalls == 2);
            because.ItsTrue("a second lookup the service answers with gone is absent without a listing", outcome.SaidGoneSecond is null && outcome.SecondGoneCalls == 2);
            because.ItsTrue("a noted key the listing doesn't have is absent; a longer alias starting with the name doesn't count", outcome.Absent is null && outcome.UnlistedCalls == 3);
            because.ItsTrue("an empty listing is absent too: the one case an outage can't be told from", outcome.EmptyListing is null && outcome.EmptyCalls == 3);
            because.ItsTrue("but a key that is listed and not returned is a failure, not invalidated", outcome.ListedFailure == NativeKeyFailure.Other && outcome.ListedCalls == 3);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CountADeleteThatThrowsAsDoneOnlyWhenASecondDeleteSucceeds()
    {
        When.A<LegacyKeyLookupShould>("deletes on Android 6, 7-11 and 12, with a first error, a failing service and another error", () => this, _ =>
        {
            Func<Exception, bool> isStoreError = ex => ex is StoreError;
            Deletes clean = new Deletes(false, false);
            bool cleanDone = !Throws(() => LegacyKeyDelete.Run(clean.Delete, clean.Again, false, true, isStoreError));
            Deletes invalidated = new Deletes(true, false);
            bool invalidatedDone = !Throws(() => LegacyKeyDelete.Run(invalidated.Delete, invalidated.Again, false, true, isStoreError));
            Deletes down = new Deletes(true, true);
            bool downThrows = Throws(() => LegacyKeyDelete.Run(down.Delete, down.Again, false, true, isStoreError));
            Deletes onTwelve = new Deletes(true, false);
            bool onTwelveThrows = Throws(() => LegacyKeyDelete.Run(onTwelve.Delete, onTwelve.Again, true, true, isStoreError));
            Deletes onSix = new Deletes(true, false);
            bool onSixThrows = Throws(() => LegacyKeyDelete.Run(onSix.Delete, onSix.Again, false, false, isStoreError));
            bool otherThrows = Throws(() => LegacyKeyDelete.Run(() => throw new TimeoutException(), () => { }, false, true, isStoreError));
            return new DeleteOutcome(cleanDone, clean.Calls, invalidatedDone, invalidated.Calls, downThrows, down.Calls, onTwelveThrows, onTwelve.Calls,
                onSixThrows, onSix.Calls, otherThrows);
        })
        .TheTest
        .ShouldPass<DeleteOutcome>((because, outcome) =>
        {
            because.ItsTrue("a delete that succeeds is done with one call", outcome.CleanDone && outcome.CleanCalls == 1);
            because.ItsTrue("a first error with a second delete that succeeds is done: Android 11's invalidated key", outcome.InvalidatedDone && outcome.InvalidatedCalls == 2);
            because.ItsTrue("a second error is reported, even if a listing would come back empty", outcome.DownThrows && outcome.DownCalls == 2);
            because.ItsTrue("from Android 12 a first error is reported with no retry", outcome.OnTwelveThrows && outcome.OnTwelveCalls == 1);
            because.ItsTrue("so is one on Android 6, whose quiet retry proves nothing", outcome.OnSixThrows && outcome.OnSixCalls == 1);
            because.ItsTrue("and an error that isn't the keystore's is never retried", outcome.OtherThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static LegacyLookup<string> Key => new LegacyLookup<string>("key", false);

    private static LegacyLookup<string> Nothing => new LegacyLookup<string>(null, false);

    private static LegacyLookup<string> Gone => new LegacyLookup<string>(null, true);

    private static bool Throws(Action run)
    {
        try
        {
            run();
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool Throws(Func<LegacyLookup<string>> read)
    {
        return Throws(() => { read(); });
    }

    private static NativeKeyFailure? FailureOf(Func<string?> confirm)
    {
        try
        {
            confirm();
            return null;
        }
        catch (NativeKeyException ex)
        {
            return ex.Failure;
        }
    }

    // A load error carrying the service's error, as Android 6-11's getKey throws.
    private sealed class LoadError : Exception
    {
        public LoadError(LegacyKeystoreError error) : base("load failed")
        {
            Error = error;
        }

        public LegacyKeystoreError Error { get; }
    }

    private sealed class StoreError : Exception
    {
        public StoreError() : base("delete failed") { }
    }

    // Counts the delete calls; each one throws the keystore's error when told to.
    private sealed class Deletes
    {
        private readonly bool _firstFails;
        private readonly bool _againFails;

        public Deletes(bool firstFails, bool againFails)
        {
            _firstFails = firstFails;
            _againFails = againFails;
        }

        public int Calls { get; private set; }

        public void Delete()
        {
            Calls++;
            if (_firstFails)
            {
                throw new StoreError();
            }
        }

        public void Again()
        {
            Calls++;
            if (_againFails)
            {
                throw new StoreError();
            }
        }
    }

    // Counts the calls past the first lookup: the note, the second lookup, the alias list.
    private sealed class Lookups
    {
        private readonly LegacyLookup<string> _again;
        private readonly List<string> _aliases;
        private readonly bool _noted;

        public Lookups(LegacyLookup<string> again, List<string> aliases, bool noted = true)
        {
            _again = again;
            _aliases = aliases;
            _noted = noted;
        }

        public int Calls { get; private set; }

        public bool Noted()
        {
            Calls++;
            return _noted;
        }

        public LegacyLookup<string> Again()
        {
            Calls++;
            return _again;
        }

        public IEnumerable<string> Aliases()
        {
            Calls++;
            return _aliases;
        }
    }

    private sealed record ClassifyOutcome(LegacyKeystoreError NotFound, LegacyKeystoreError Invalidated, LegacyKeystoreError System, LegacyKeystoreError Locked,
        LegacyKeystoreError Uninitialized, LegacyKeystoreError Unknown, LegacyKeystoreError WrongType, LegacyKeystoreError WrongCase, LegacyKeystoreError NoCause);

    private sealed record ReadOutcome(LegacyLookup<string> Found, LegacyLookup<string> Nothing, LegacyLookup<string> Gone, bool SystemThrows, bool LockedThrows,
        bool NoCauseThrows, bool GoneOnTwelveThrows);

    private sealed record LookupOutcome(string? Kept, int FoundCalls, string? OnTwelve, int ReliableCalls, string? NeverMade, int UnnotedCalls,
        string? SaidGone, int FirstGoneCalls, string? Second, int RecoveredCalls, string? SaidGoneSecond, int SecondGoneCalls,
        string? Absent, int UnlistedCalls, string? EmptyListing, int EmptyCalls, NativeKeyFailure? ListedFailure, int ListedCalls);

    private sealed record DeleteOutcome(bool CleanDone, int CleanCalls, bool InvalidatedDone, int InvalidatedCalls, bool DownThrows, int DownCalls,
        bool OnTwelveThrows, int OnTwelveCalls, bool OnSixThrows, int OnSixCalls, bool OtherThrows);
}
