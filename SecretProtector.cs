using System.Security.Cryptography;
using System.Text;

namespace DeepSeekPeakWarner;

/// <summary>
/// Encrypts secrets for the current Windows user with DPAPI. Secrets are only stored encrypted in settings.json.
/// </summary>
public static class SecretProtector
{
    public static string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        byte[] encrypted = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plaintext),
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    public static string Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return string.Empty;
        }

        try
        {
            byte[] decrypted = ProtectedData.Unprotect(
                Convert.FromBase64String(protectedValue),
                optionalEntropy: null,
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string Mask(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return string.Empty;
        }

        string tail = secret.Length <= 4 ? secret[^Math.Min(2, secret.Length)..] : secret[^4..];
        return "••••••••••" + tail;
    }
}
