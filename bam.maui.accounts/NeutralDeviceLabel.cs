namespace Bam.Maui.Accounts;

/// <summary>
/// The name a device gets on the account key chain: its kind and the next number not taken by another device of that
/// kind, such as "Phone 1" or "Tablet 2" (threeheadz-tracker#62, Q17 a). Nothing a person types reaches it.
/// </summary>
public static class NeutralDeviceLabel
{
    /// <summary>The word each kind is labelled with.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The word.</returns>
    public static string Word(DeviceKind kind) => kind switch
    {
        DeviceKind.Phone => "Phone",
        DeviceKind.Tablet => "Tablet",
        DeviceKind.Computer => "Computer",
        _ => "Device"
    };

    /// <summary>The label for a new device of <paramref name="kind"/>, given the names the account's devices already have.</summary>
    /// <param name="kind">The new device's kind.</param>
    /// <param name="existingNames">The names already on the chain; null or empty for a new account.</param>
    /// <returns>The kind's word and the lowest number from 1 that no existing name of that kind uses.</returns>
    public static string For(DeviceKind kind, IEnumerable<string>? existingNames = null)
    {
        string word = Word(kind);
        HashSet<int> taken = new HashSet<int>();
        foreach (string name in existingNames ?? Array.Empty<string>())
        {
            if (name is not null && name.StartsWith(word + " ", StringComparison.Ordinal)
                && int.TryParse(name.AsSpan(word.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number))
            {
                taken.Add(number);
            }
        }
        int next = 1;
        while (taken.Contains(next))
        {
            next++;
        }
        return word + " " + next.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
