using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Egami.VectorFormats.Lottie;

/// <summary>One animation of a package as its manifest lists it, with the theme it starts with.</summary>
internal sealed record PackagedAnimation(string Id, string? InitialTheme);

/// <summary>
/// A dotLottie package (.lottie): a ZIP of a manifest, Lottie animations, their pictures and fonts, and themes that give their
/// slots other values. Both the layout of version 1 (animations/, images/) and of version 2 (a/, i/, t/, f/) are read. Only
/// what is asked for is unpacked, and all of it together stays within the context's total size.
/// </summary>
internal sealed class LottiePackage : IDisposable
{
    private const int MaxEntries = 10_000;

    private static readonly string[] AnimationFolders = ["a/", "animations/"];
    private static readonly string[] ThemeFolders = ["t/", "themes/"];
    private static readonly string[] ImageFolders = ["", "i/", "images/"];

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    private readonly SafetyLimits _limits;
    private long _unpacked;

    private LottiePackage(ZipArchive zip, SafetyLimits limits)
    {
        _zip = zip;
        _limits = limits;
    }

    /// <summary>Gets the animations, in the manifest's order.</summary>
    public PackagedAnimation[] Animations { get; private set; } = [];

    /// <summary>Gets the themes' ids.</summary>
    public string[] Themes { get; private set; } = [];

    /// <summary>Gets the id of the animation the manifest starts with.</summary>
    public string? Initial { get; private set; }

    public static bool IsZip(ReadOnlySpan<byte> data) => data.StartsWith("PK\u0003\u0004"u8);

    public static bool IsGzip(ReadOnlySpan<byte> data) => data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B;

    /// <summary>Unpacks a gzip file, such as Telegram's .tgs, within the context's total size.</summary>
    public static byte[] Gunzip(ReadOnlyMemory<byte> data, SafetyLimits limits)
    {
        try
        {
            using GZipStream gzip = new(AsStream(data), CompressionMode.Decompress);
            return ReadCapped(gzip, limits, 0);
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException("Lottie", 0, "The compressed animation is broken.", e);
        }
    }

    public static LottiePackage Open(ReadOnlyMemory<byte> data, SafetyLimits limits)
    {
        ZipArchive? zip = null;
        try
        {
            zip = new ZipArchive(AsStream(data), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries)
            {
                throw new LimitExceededException("MaxEntries", MaxEntries, zip.Entries.Count);
            }

            LottiePackage package = new(zip, limits);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                package._entries.TryAdd(entry.FullName.Replace('\\', '/').TrimStart('/'), entry);
            }

            package.ReadManifest();
            zip = null;
            return package;
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException("Lottie", 0, "The .lottie package is broken.", e);
        }
        finally
        {
            zip?.Dispose();
        }
    }

    /// <summary>The JSON of an animation.</summary>
    public byte[]? Animation(string id) => Find(AnimationFolders, id + ".json");

    public byte[]? Theme(string id) => Find(ThemeFolders, id + ".json");

    /// <summary>A picture by the name an animation or a theme gives it.</summary>
    public byte[]? Image(string name) => Find(ImageFolders, name.TrimStart('/'));

    /// <summary>The fonts of f/, each with its file name without the extension.</summary>
    public IEnumerable<(string Name, byte[] Data)> Fonts(int most)
    {
        foreach ((string path, ZipArchiveEntry entry) in _entries.Where(e => e.Key.StartsWith("f/", StringComparison.Ordinal) && !e.Key.EndsWith('/')).Take(most))
        {
            yield return (System.IO.Path.GetFileNameWithoutExtension(path), Unpack(entry));
        }
    }

    public void Dispose() => _zip.Dispose();

    private byte[]? Find(string[] folders, string name)
    {
        foreach (string folder in folders)
        {
            if (_entries.TryGetValue(folder + name, out ZipArchiveEntry? entry))
            {
                return Unpack(entry);
            }
        }

        return null;
    }

    private byte[] Unpack(ZipArchiveEntry entry)
    {
        try
        {
            using Stream stream = entry.Open();
            byte[] data = ReadCapped(stream, _limits, _unpacked);
            _unpacked += data.Length;
            return data;
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException)
        {
            throw new CorruptDataException("Lottie", 0, "A file of the .lottie package cannot be unpacked.", e);
        }
    }

    private static byte[] ReadCapped(Stream stream, SafetyLimits limits, long used)
    {
        long max = Math.Min(limits.MaxTotalBytes, Array.MaxLength);
        using MemoryStream buffer = new();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (used + buffer.Length + read > max)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, used + buffer.Length + read);
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return buffer.ToArray();
    }

    private static MemoryStream AsStream(ReadOnlyMemory<byte> data)
        => MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);

    private void ReadManifest()
    {
        List<PackagedAnimation> animations = [];
        List<string> themes = [];
        if (_entries.TryGetValue("manifest.json", out ZipArchiveEntry? entry))
        {
            byte[] bytes = Unpack(entry);
            try
            {
                using JsonDocument json = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                JsonElement root = json.RootElement;
                foreach (JsonElement animation in Objects(root, "animations").Take(MaxEntries))
                {
                    if (Id(animation, "id") is string id)
                    {
                        animations.Add(new PackagedAnimation(id, Id(animation, "initialTheme")));
                    }
                }

                themes.AddRange(Objects(root, "themes").Take(MaxEntries).Select(theme => Id(theme, "id")).OfType<string>());

                // Version 2 names it under "initial", version 1 beside the list.
                Initial = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("initial", out JsonElement initial) && Id(initial, "animation") is string first
                    ? first
                    : Id(root, "activeAnimationId");
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                throw new CorruptDataException("Lottie", 0, "The manifest of the .lottie package is not valid JSON.", e);
            }
        }

        Animations = animations.Count > 0 ? [.. animations] : [.. Named(AnimationFolders).Select(id => new PackagedAnimation(id, null))];
        Themes = themes.Count > 0 ? [.. themes] : [.. Named(ThemeFolders)];
        if (Animations.Length == 0)
        {
            throw new CorruptDataException("Lottie", 0, "The .lottie package holds no animation.");
        }
    }

    // The ids of the JSON files of some folders.
    private IEnumerable<string> Named(string[] folders)
        => _entries.Keys
            .SelectMany(path => folders.Where(folder => path.StartsWith(folder, StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)).Select(folder => path[folder.Length..^5]))
            .Order(StringComparer.Ordinal);

    private static JsonElement[] Objects(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray()]
            : [];

    private static string? Id(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 500 } text
            ? text
            : null;
}
