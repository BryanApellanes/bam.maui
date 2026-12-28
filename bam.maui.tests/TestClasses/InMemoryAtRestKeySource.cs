using Bam.Encryption;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>At-rest keys in memory, for tests: never creates a key on a get, as the real sources don't.</summary>
internal sealed class InMemoryAtRestKeySource : IAtRestKeySource
{
    private readonly Dictionary<string, byte[]> _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);

    public AeadKey? GetKey(string keyName)
    {
        lock (_keys)
        {
            return _keys.TryGetValue(keyName, out byte[]? key) ? new AeadKey(key) : null;
        }
    }

    public bool CreateKey(string keyName)
    {
        lock (_keys)
        {
            if (_keys.ContainsKey(keyName))
            {
                return false;
            }
            _keys[keyName] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(AeadKey.KeyLength);
            return true;
        }
    }
}
