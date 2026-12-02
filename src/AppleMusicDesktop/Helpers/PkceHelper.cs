using System.Security.Cryptography;
using System.Text;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Generates RFC 7636 PKCE code_verifier, S256 code_challenge, and CSRF state values
/// for Desktop OAuth 2.0 authorization without a client secret.
/// </summary>
public static class PkceHelper
{
    public static string GenerateCodeVerifier(int byteLength = 64)
    {
        if (byteLength is < 32 or > 96)
        {
            throw new ArgumentOutOfRangeException(
                nameof(byteLength),
                byteLength,
                "PKCE code_verifier byte length must be between 32 and 96 to meet RFC 7636 length constraints.");
        }

        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Base64UrlEncode(bytes);
    }

    public static string ComputeCodeChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    public static string GenerateState()
    {
        return Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
    }

    public static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
