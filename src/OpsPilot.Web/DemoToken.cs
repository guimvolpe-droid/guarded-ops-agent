using System.Security.Cryptography;
using System.Text;

namespace OpsPilot.Web;

public static class DemoToken
{
    /// <summary>
    /// Constant-time comparison. Both sides are hashed first, so the time taken does not
    /// depend on how much of the token matches or on its length.
    /// </summary>
    public static bool Matches(string? provided, string expected)
    {
        if (provided is null)
            return false;
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }
}
