using System.Text;

namespace Bam.Maui.Accounts;

/// <summary>
/// The account name people compare on two devices while pairing (bam.maui#156): the first 20 hex characters of the account
/// id, in five groups of four, such as <c>3f9a 07c2 e1b4 58d0 aa61</c>.
/// <para>
/// The account id is a SHA-256 of the genesis device key, so 20 characters (80 bits) keeps a relay from making a key
/// offline whose name matches a chosen account. The 12 characters shown before (48 bits) didn't. Both pairing screens and
/// the Account tab show this form.
/// </para>
/// </summary>
public static class AccountShortName
{
    /// <summary>How many hex characters of the account id the name shows.</summary>
    public const int Characters = 20;

    /// <summary>How many characters are in each group.</summary>
    public const int GroupSize = 4;

    /// <summary>The account's short name.</summary>
    /// <param name="accountId">The account id: lowercase or uppercase hex, at least <see cref="Characters"/> long.</param>
    /// <returns>Five groups of four lowercase hex characters, separated by single spaces.</returns>
    /// <exception cref="ArgumentException">The id is shorter than <see cref="Characters"/> or isn't hex.</exception>
    public static string Format(string accountId)
    {
        ArgumentNullException.ThrowIfNull(accountId);
        if (accountId.Length < Characters)
        {
            throw new ArgumentException("An account id has at least " + Characters + " hex characters.", nameof(accountId));
        }
        StringBuilder name = new StringBuilder(Characters + Characters / GroupSize - 1);
        for (int i = 0; i < Characters; i++)
        {
            char c = accountId[i];
            if (!char.IsAsciiHexDigit(c))
            {
                throw new ArgumentException("An account id is hex.", nameof(accountId));
            }
            if (i > 0 && i % GroupSize == 0)
            {
                name.Append(' ');
            }
            name.Append(char.ToLowerInvariant(c));
        }
        return name.ToString();
    }
}
