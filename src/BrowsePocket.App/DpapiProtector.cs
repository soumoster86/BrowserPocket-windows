using System.Security.Cryptography;
using System.Text;
using BrowsePocket.Ai;

namespace BrowsePocket.App;

/// <summary>
/// Keeps the OpenAI key under Windows' Data Protection API for the current user (design doc 6.2): the file
/// holds only ciphertext that no other Windows account, and no other PC, can decrypt.
/// </summary>
public sealed class DpapiProtector : ISecretProtector
{
    // A fixed, app-specific second secret: another program running as the same user can still ask Windows
    // to decrypt, but a copy of the file is useless to it unless it also knows to supply this.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BrowsePocket.OpenAiKey.v1");

    public string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public string? Unprotect(string protectedText)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
