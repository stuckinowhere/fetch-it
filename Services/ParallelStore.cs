using System.Text.Json;

namespace FetchIt.Services;

/// <summary>How many files of one link, and how many links, download at the same time.</summary>
public static class ParallelStore
{
    public const int DefaultFiles = 4;
    public const int DefaultLinks = 2;

    public static readonly IReadOnlyList<int> FileChoices = [1, 2, 4, 8];
    public static readonly IReadOnlyList<int> LinkChoices = [1, 2, 3, 4];

    private static readonly object Gate = new();
    private static (int Files, int Links)? _loaded;

    /// <summary>Tests point this at a temporary file, so they never touch the user's setting.</summary>
    internal static string? PathOverride { get; set; }

    public static string FilePath => PathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "WasdFetchIt",
        "parallel.json");

    public static int Files => Current().Files;
    public static int Links => Current().Links;

    private static (int Files, int Links) Current()
    {
        lock (Gate)
            return _loaded ??= Read();
    }

    private static (int, int) Read()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var root = doc.RootElement;
                return (
                    Pick(root, "files", FileChoices, DefaultFiles),
                    Pick(root, "links", LinkChoices, DefaultLinks));
            }
        }
        catch
        {
            // A damaged file falls back to the defaults.
        }

        return (DefaultFiles, DefaultLinks);
    }

    private static int Pick(JsonElement root, string name, IReadOnlyList<int> choices, int fallback)
        => root.TryGetProperty(name, out var value)
           && value.TryGetInt32(out var number)
           && choices.Contains(number)
            ? number
            : fallback;

    public static void Save(int files, int links)
    {
        var next = (
            FileChoices.Contains(files) ? files : DefaultFiles,
            LinkChoices.Contains(links) ? links : DefaultLinks);
        lock (Gate)
            _loaded = next;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new { files = next.Item1, links = next.Item2 }));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not save the parallel setting: {ex.Message}");
        }
    }

    /// <summary>Forget the cached values, so the next read comes from the file.</summary>
    internal static void Reload()
    {
        lock (Gate)
            _loaded = null;
    }
}
