using QRCoder;

namespace BrowsePocket.Browser;

/// <summary>
/// The QR code for "send this page to my phone" (FR-35). The address is encoded on this PC; nothing
/// is sent anywhere. The matrix includes the four-module quiet zone the standard asks for.
/// </summary>
public static class QrCode
{
    /// <summary>The longest address the code carries (error correction level M, version 40, bytes).</summary>
    public const int MaxLength = 2_300;

    /// <summary>True for a module that is dark; the matrix is square.</summary>
    public static bool[,] Matrix(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) throw new ArgumentException("The address is empty or too long for a QR code.", nameof(text));
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M, forceUtf8: true);
        var rows = data.ModuleMatrix; // already includes a quiet zone of 4 modules
        var size = rows.Count;
        var result = new bool[size, size];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                result[y, x] = rows[y][x];
        return result;
    }
}
