using System.Collections.Concurrent;

namespace Bam.Maui.Accounts;

/// <summary>An <see cref="ISecureValueStore"/> in process memory, for tests and previews. Nothing is encrypted or kept.</summary>
public sealed class InMemorySecureValueStore : ISecureValueStore
{
    private readonly ConcurrentDictionary<string, string> _values = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The keys stored, for tests.</summary>
    public IReadOnlyCollection<string> Keys => _values.Keys.ToList();

    /// <inheritdoc />
    public Task<string?> GetAsync(string key) => Task.FromResult(_values.TryGetValue(key, out string? value) ? value : null);

    /// <inheritdoc />
    public Task SetAsync(string key, string value)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.TryRemove(key, out _));
}
