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
    /// <returns>False when the string isn't valid UTF-16 text (a lone surrogate).</returns>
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
}
