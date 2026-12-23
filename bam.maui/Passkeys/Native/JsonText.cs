using System.Text.Json;

namespace Bam.Maui.Passkeys;

/// <summary>
/// Reads a JSON string value without letting malformed text escape as an unexpected exception (bam.maui#72).
/// <see cref="JsonElement.GetString"/> throws <see cref="InvalidOperationException"/> when the value holds an escaped lone
/// surrogate (<c>"\uD800"</c>), which the error normalizer would file as <see cref="PasskeyErrorCategory.Unknown"/>; a
/// server answer like that is a bad answer, so callers turn a false return into their own invalid-response error.
/// </summary>
internal static class JsonText
{
    /// <summary>Reads <paramref name="value"/>, a JSON string, as text.</summary>
    /// <param name="value">An element whose <see cref="JsonElement.ValueKind"/> is <see cref="JsonValueKind.String"/>.</param>
    /// <param name="text">The text, or empty when it can't be read.</param>
    /// <returns>False when the string isn't valid text (a lone surrogate or invalid UTF-8). Also false for an element that
    /// isn't a string or whose document is disposed; every caller checks <see cref="JsonElement.ValueKind"/> first.</returns>
    public static bool TryRead(JsonElement value, out string text)
    {
        try
        {
            text = value.GetString() ?? string.Empty;
            return true;
        }
        catch (InvalidOperationException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// Finds the member named <paramref name="name"/> in <paramref name="obj"/>, skipping members whose names don't read as
    /// text. <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> throws when it meets such a name before the one
    /// it wants, so a refusal reader uses this to ignore the bad member wherever it sits (bam.maui#72). Like
    /// <c>TryGetProperty</c>, the last of duplicate members wins.
    /// </summary>
    /// <param name="obj">An element whose <see cref="JsonElement.ValueKind"/> is <see cref="JsonValueKind.Object"/>.</param>
    /// <param name="name">The member's name.</param>
    /// <param name="value">The member's value, when found.</param>
    /// <returns>True when a readable member with that name exists.</returns>
    public static bool TryGetLastMember(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        bool found = false;
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            string propertyName;
            try
            {
                propertyName = property.Name;
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            if (string.Equals(propertyName, name, StringComparison.Ordinal))
            {
                value = property.Value;
                found = true;
            }
        }
        return found;
    }

    /// <summary>
    /// Whether every member name and string value in <paramref name="element"/> reads as text. A member name holding a
    /// lone surrogate makes <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> throw when it scans past it, and
    /// a date string holding one makes <see cref="JsonElement.TryGetDateTime(out DateTime)"/> throw, so a document is
    /// checked once, right after it's parsed, before anything reads it (bam.maui#72). Depth is bounded by the parser's
    /// limit (64) and size by the caller's read cap.
    /// </summary>
    /// <param name="element">The parsed root.</param>
    /// <returns>False when any name or string isn't valid text.</returns>
    public static bool AllReadable(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    try
                    {
                        _ = property.Name;
                    }
                    catch (InvalidOperationException)
                    {
                        return false;
                    }
                    if (!AllReadable(property.Value))
                    {
                        return false;
                    }
                }
                return true;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (!AllReadable(item))
                    {
                        return false;
                    }
                }
                return true;
            case JsonValueKind.String:
                return TryRead(element, out _);
            default:
                return true;
        }
    }
}
