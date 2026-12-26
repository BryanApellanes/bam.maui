using System.Collections.Concurrent;

namespace Bam.Maui.Accounts;

/// <summary>An <see cref="IAppFileStore"/> in process memory, for tests and previews. Nothing is kept.</summary>
public sealed class InMemoryAppFileStore : IAppFileStore
{
    private readonly ConcurrentDictionary<string, byte[]> _files = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);

    /// <summary>The names stored, for tests.</summary>
    public IReadOnlyCollection<string> Names => _files.Keys.ToList();

    /// <inheritdoc />
    public Task<byte[]?> ReadAsync(string name)
        => Task.FromResult(_files.TryGetValue(AppFileName.Checked(name), out byte[]? content) ? (byte[]?)content.ToArray() : null);

    /// <inheritdoc />
    public Task WriteAsync(string name, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _files[AppFileName.Checked(name)] = content.ToArray();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string name) => Task.FromResult(_files.TryRemove(AppFileName.Checked(name), out _));

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListAsync(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        return Task.FromResult<IReadOnlyList<string>>(_files.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToList());
    }
}
