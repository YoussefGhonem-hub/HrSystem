using System.Security.Cryptography;

namespace HrSystem.Shared.Extensions;

public static class Utils
{
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnpqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Specials = "@#$%^&*_?";

    /// <summary>
    /// A random temporary password (D-10) with at least one upper-case letter, lower-case letter, digit and
    /// symbol, so it always meets the Identity password rules. Look-alike characters (0/O, 1/l/I) are left out
    /// because the password is read off the screen once and typed by hand.
    /// </summary>
    public static string GeneratePassword(int length = 12)
    {
        if (length < 8)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "A temporary password has at least 8 characters.");
        }

        const string all = Upper + Lower + Digits + Specials;
        var chars = new char[length];
        chars[0] = Pick(Upper);
        chars[1] = Pick(Lower);
        chars[2] = Pick(Digits);
        chars[3] = Pick(Specials);
        for (var i = 4; i < length; i++)
        {
            chars[i] = Pick(all);
        }

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    private static char Pick(string chars) => chars[RandomNumberGenerator.GetInt32(chars.Length)];
}
