using Bam.DependencyInjection;
using Bam.Maui.DeviceKeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>What a "no key" answer from the Android Keystore means before Android 12 (bam.maui#49).</summary>
[UnitTestMenu("Legacy Key Lookup Should", Selector = "lklu")]
public class LegacyKeyLookupShould : UnitTestMenuContainer
{
    public LegacyKeyLookupShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void TakeANullAsAbsentOnlyAfterASecondLookupAndAKeystoreThatAnswers()
    {
        When.A<LegacyKeyLookupShould>("confirms a lookup's answer on old and new Android, with and without the store's note", () => this, _ =>
        {
            Lookups found = new Lookups(null, new List<string>());
            string? kept = LegacyKeyLookup.Confirm("key", "demo", false, found.Noted, found.Again, found.Aliases);
            Lookups reliable = new Lookups("key", new List<string> { "demo" });
            string? onTwelve = LegacyKeyLookup.Confirm<string>(null, "demo", true, reliable.Noted, reliable.Again, reliable.Aliases);
            Lookups unnoted = new Lookups("key", new List<string> { "demo" }, noted: false);
            string? neverMade = LegacyKeyLookup.Confirm<string>(null, "demo", false, unnoted.Noted, unnoted.Again, unnoted.Aliases);
            Lookups recovered = new Lookups("key", new List<string>());
            string? second = LegacyKeyLookup.Confirm<string>(null, "demo", false, recovered.Noted, recovered.Again, recovered.Aliases);
            Lookups gone = new Lookups(null, new List<string> { "other", "demo.biometry" });
            string? absent = LegacyKeyLookup.Confirm<string>(null, "demo", false, gone.Noted, gone.Again, gone.Aliases);
            Lookups listed = new Lookups(null, new List<string> { "demo" });
            string? invalidated = LegacyKeyLookup.Confirm<string>(null, "demo", false, listed.Noted, listed.Again, listed.Aliases);
            Lookups unlisted = new Lookups(null, null);
            bool listingThrows = FailureOf(() => LegacyKeyLookup.Confirm<string>(null, "demo", false, unlisted.Noted, unlisted.Again, unlisted.Aliases)) == NativeKeyFailure.Other;
            return new LookupOutcome(kept, found.Calls, onTwelve, reliable.Calls, neverMade, unnoted.Calls, second, recovered.Calls, absent, gone.Calls, invalidated, listed.Calls, listingThrows);
        })
        .TheTest
        .ShouldPass<LookupOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a key found the first time is returned with nothing asked again ({outcome.FoundCalls})", outcome.Kept == "key" && outcome.FoundCalls == 0);
            because.ItsTrue($"Android 12 and later is believed ({outcome.ReliableCalls})", outcome.OnTwelve is null && outcome.ReliableCalls == 0);
            because.ItsTrue($"a key the store never made is absent without a second look ({outcome.UnnotedCalls})", outcome.NeverMade is null && outcome.UnnotedCalls == 1);
            because.ItsTrue("a second lookup on a fresh keystore that finds the key returns it", outcome.Second == "key" && outcome.RecoveredCalls == 2);
            because.ItsTrue("a noted key is absent after the second lookup and a keystore that lists its aliases", outcome.Absent is null && outcome.GoneCalls == 3);
            because.ItsTrue("a listed alias with no key is absent too: Android 11's invalidated key", outcome.Invalidated is null && outcome.ListedCalls == 3);
            because.ItsTrue("and so is a keystore that can't list its aliases", outcome.ListingThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TakeAKeyItCantLoadAsNoKeyOnlyBeforeAndroid12()
    {
        When.A<LegacyKeyLookupShould>("reads a key the keystore can't load, on old and new Android, and meets another failure", () => this, _ =>
        {
            Func<string?> unloadable = () => throw new InvalidOperationException("can't load");
            Func<Exception, bool> isUnloadable = ex => ex is InvalidOperationException;
            string? found = LegacyKeyLookup.Read(() => "key", false, isUnloadable);
            string? old = LegacyKeyLookup.Read(unloadable, false, isUnloadable);
            bool newThrows = Throws(() => LegacyKeyLookup.Read(unloadable, true, isUnloadable));
            bool otherThrows = Throws(() => LegacyKeyLookup.Read<string>(() => throw new TimeoutException(), false, isUnloadable));
            return new ReadOutcome(found, old, newThrows, otherThrows);
        })
        .TheTest
        .ShouldPass<ReadOutcome>((because, outcome) =>
        {
            because.ItsTrue("a key that loads is returned", outcome.Found == "key");
            because.ItsTrue("before Android 12 a key it can't load is no key, for Confirm to check", outcome.Old is null);
            because.ItsTrue("from Android 12 the failure goes to the caller", outcome.NewThrows);
            because.ItsTrue("and any other failure always does", outcome.OtherThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static bool Throws(Func<string?> read)
    {
        try
        {
            read();
            return false;
        }
        catch (Exception)
        {
            return true;
        }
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

    // Counts the calls past the first lookup: the note, the second lookup, the alias list.
    private sealed class Lookups
    {
        private readonly string? _again;
        private readonly List<string>? _aliases;
        private readonly bool _noted;

        public Lookups(string? again, List<string>? aliases, bool noted = true)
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

        public string? Again()
        {
            Calls++;
            return _again;
        }

        public IEnumerable<string> Aliases()
        {
            Calls++;
            return _aliases ?? throw new NativeKeyException(NativeKeyFailure.Other, "keystore down");
        }
    }

    private sealed record ReadOutcome(string? Found, string? Old, bool NewThrows, bool OtherThrows);

    private sealed record LookupOutcome(string? Kept, int FoundCalls, string? OnTwelve, int ReliableCalls, string? NeverMade, int UnnotedCalls,
        string? Second, int RecoveredCalls, string? Absent, int GoneCalls, string? Invalidated, int ListedCalls, bool ListingThrows);
}
