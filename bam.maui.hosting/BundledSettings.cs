using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bam.Maui.Hosting;

/// <summary>
/// Reads an app's settings from JSON, strictly: an unknown member, a key given twice, a trailing comma or an enum given as
/// a number is refused, so a misspelt key fails at start-up instead of silently falling back to its default. Errors name
/// the member and position, never a value. The build embeds the level's settings file under one resource name
/// (<c>build/Bam.Maui.Level.props</c>), and <see cref="ReadBundled{T}"/> reads it back.
/// </summary>
public static class BundledSettings
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = false,
        // Enums read as their names ("Dark"); numbers, and names that aren't defined, are refused.
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    /// <summary>Reads settings from JSON.</summary>
    /// <typeparam name="T">The app's settings class.</typeparam>
    /// <param name="json">The settings document.</param>
    /// <param name="name">The document's name, for error messages.</param>
    /// <returns>The settings.</returns>
    /// <exception cref="ArgumentException">The document is empty or isn't valid settings JSON.</exception>
    public static T Read<T>(Stream json, string name)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        try
        {
            T? settings = JsonSerializer.Deserialize<T>(json, Json);
            return settings ?? throw new ArgumentException(name + " is empty.");
        }
        catch (JsonException exception)
        {
            // The parser's message names the member and position, never a value.
            throw new ArgumentException(name + " is not valid: " + exception.Message, exception);
        }
    }

    /// <summary>Reads the settings embedded in an assembly.</summary>
    /// <typeparam name="T">The app's settings class.</typeparam>
    /// <param name="assembly">The app's assembly.</param>
    /// <param name="resourceName">The settings resource's name, such as <c>samplesettings.json</c>.</param>
    /// <returns>The settings.</returns>
    /// <exception cref="InvalidOperationException">The resource is missing from the build.</exception>
    /// <exception cref="ArgumentException">The resource isn't valid settings JSON.</exception>
    public static T ReadBundled<T>(Assembly assembly, string resourceName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw new InvalidOperationException(resourceName + " is not embedded in the app.");
        }
        return Read<T>(stream, resourceName);
    }
}
