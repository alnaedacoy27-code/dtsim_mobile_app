
using System.Security.Cryptography;

namespace DarwinTradingMobileAPI.Services;

public static class PasswordHasher
{
    private const int HashSize = 32;
    private const string Prefix = "PBKDF2-SHA256";
    private const int Iterations = 120000;
    private const int SaltSize = 16;

    /// <summary>A new salted hash in the desktop's format (DTSIMS2 PasswordHasher.Hash).</summary>
    public static string Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return Prefix + "$" + Iterations + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(key);
    }

    public static bool Verify(string password, string stored)
    {
        try
        {
            if (string.IsNullOrEmpty(password) ||
                string.IsNullOrEmpty(stored))
                return false;

            string[] parts = stored.Split('$');

            if (parts.Length != 4 || parts[0] != Prefix)
                return false;

            if (!int.TryParse(parts[1], out int iterations) ||
                iterations < 1 || iterations > 1000000)
                return false;

            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);

            if (salt.Length != 16 || expected.Length != HashSize)
                return false;

            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                HashSize);

            return CryptographicOperations.FixedTimeEquals(
                actual, expected);
        }
        catch
        {
            return false;
        }
    }
}
