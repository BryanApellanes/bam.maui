using System.Formats.Asn1;
using System.Globalization;
using System.Numerics;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Checks a signature a platform returned before the store hands it on: a DER <c>SEQUENCE { INTEGER r, INTEGER s }</c>
/// (RFC 3279), strictly encoded, nothing after it, with r and s in [1, n-1] for P-256.  A store that gets anything else
/// reports a platform failure instead of returning bytes no verifier will accept.  Pure.
/// </summary>
internal static class DerEcdsaSignature
{
    // The order of the P-256 group (FIPS 186-4, D.1.2.3).
    private static readonly BigInteger P256Order = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    // Two 33-byte integers and their headers inside a sequence header: no valid P-256 signature is longer.
    private const int MaxLength = 72;

    /// <summary>Whether the bytes are a well-formed P-256 ECDSA signature.</summary>
    /// <param name="der">What the platform returned.</param>
    /// <returns>True when it is one.</returns>
    internal static bool IsValidP256(byte[]? der)
    {
        if (der is null || der.Length == 0 || der.Length > MaxLength)
        {
            return false;
        }
        try
        {
            AsnReader reader = new AsnReader(der, AsnEncodingRules.DER);
            AsnReader sequence = reader.ReadSequence();
            if (reader.HasData)
            {
                return false;
            }
            BigInteger r = sequence.ReadInteger();
            BigInteger s = sequence.ReadInteger();
            if (sequence.HasData)
            {
                return false;
            }
            return InRange(r) && InRange(s);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static bool InRange(BigInteger value)
    {
        return value.Sign > 0 && value < P256Order;
    }
}
