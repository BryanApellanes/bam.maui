using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Bam.Maui.Accounts;

/// <summary>
/// The commit-then-reveal comparison code of device pairing (as in Bluetooth numeric comparison and ZRTP). The new
/// device commits to its signed <see cref="JoinRequest"/> and a random secret before it sees the existing device's
/// random challenge; the code is a hash of all three. A device that sees the real request can't find one of its own
/// with the same code: by the time it learns the challenge it is already committed, so it has one try in a million.
/// </summary>
public static class JoinCode
{
    /// <summary>The bytes of a secret or challenge.</summary>
    public const int RandomBytes = 16;

    /// <summary>The new device's commitment: SHA-256 over the request's signed payload, its signature and the secret.</summary>
    /// <param name="request">The join request.</param>
    /// <param name="secret">The new device's random secret.</param>
    /// <returns>32 bytes.</returns>
    public static byte[] Commit(JoinRequest request, byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(secret);
        return SHA256.HashData(Frame("bam.maui.join.commit.v1", request.SignedPayload(), request.Signature, secret));
    }

    /// <summary>The six-digit code both devices show: SHA-256 over the request, the secret and the challenge.</summary>
    /// <param name="request">The join request.</param>
    /// <param name="secret">The new device's secret.</param>
    /// <param name="challenge">The existing device's challenge.</param>
    /// <returns>Six ASCII digits.</returns>
    public static string For(JoinRequest request, byte[] secret, byte[] challenge)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(challenge);
        byte[] hash = SHA256.HashData(Frame("bam.maui.join.code.v1", request.SignedPayload(), request.Signature, secret, challenge));
        return (BinaryPrimitives.ReadUInt32BigEndian(hash) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads what an owner typed as six digits: spaces and dashes are ignored, and digits from any script (full-width,
    /// Arabic-Indic) count as the digits they are. Anything else is null, so it never counts as a wrong guess.
    /// </summary>
    /// <param name="typed">What the owner typed.</param>
    /// <returns>Six ASCII digits, or null.</returns>
    public static string? Normalize(string? typed)
    {
        if (typed is null || typed.Length > 32)
        {
            return null;
        }
        StringBuilder digits = new StringBuilder(6);
        foreach (char c in typed)
        {
            if (char.IsWhiteSpace(c) || c == '-')
            {
                continue;
            }
            if (!char.IsDigit(c))
            {
                return null;
            }
            digits.Append((char)('0' + (int)char.GetNumericValue(c)));
        }
        return digits.Length == 6 ? digits.ToString() : null;
    }

    // Length-prefixed fields after a domain label, so no two inputs frame to the same bytes.
    private static byte[] Frame(string label, params byte[][] fields)
    {
        using MemoryStream stream = new MemoryStream();
        byte[] name = Encoding.ASCII.GetBytes(label);
        stream.Write(name);
        stream.WriteByte(0);
        Span<byte> length = stackalloc byte[4];
        foreach (byte[] field in fields)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, field.Length);
            stream.Write(length);
            stream.Write(field);
        }
        return stream.ToArray();
    }
}
