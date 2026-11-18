using System.Reflection;

namespace BrowsePocket;

/// <summary>Files embedded from the Assets folder: the same starter list and Readability.js as Android.</summary>
public static class Assets
{
    private static readonly Assembly Assembly = typeof(Assets).Assembly;

    /// <summary>Opens an asset by its path under Assets, such as "filters/starter.txt".</summary>
    public static Stream Open(string path)
    {
        var stream = Assembly.GetManifestResourceStream(path) ?? Assembly.GetManifestResourceStream(path.Replace('/', '\\'));
        return stream ?? throw new FileNotFoundException($"Asset {path} is not embedded");
    }

    public static string ReadText(string path)
    {
        using var reader = new StreamReader(Open(path));
        return reader.ReadToEnd();
    }

    public static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(Open(path));
        while (reader.ReadLine() is { } line) yield return line;
    }
}
