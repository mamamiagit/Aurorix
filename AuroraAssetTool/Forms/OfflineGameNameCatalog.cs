using System.Reflection;
using System.Text;

namespace AuroraAssetTool.Forms;

/// <summary>A Title ID and its display name from one of Aurorix's bundled offline catalogs.</summary>
internal sealed record OfflineGameTitle(string TitleId, string Name, bool IsOriginalXbox);

/// <summary>
/// Loads the supplied Original Xbox and Xbox 360 title lists from embedded resources.
/// The source files are tab-delimited despite their .csv filenames. Duplicate rows are expected:
/// they represent multiple XBE hashes or media IDs for the same Title ID. The most frequent
/// title name wins; ties retain the first name in source-file order.
/// </summary>
internal static class OfflineGameNameCatalog
{
    private const string OriginalXboxResourceName = "AuroraAssetTool.GameLists.gamelistxbox.csv";
    private const string Xbox360ResourceName = "AuroraAssetTool.GameLists.gamelistxbox360.csv";

    private static readonly Lazy<IReadOnlyDictionary<string, OfflineGameTitle>> EmbeddedCatalog =
        new(LoadEmbeddedResources, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static int Count => EmbeddedCatalog.Value.Count;

    internal static bool TryGet(string? titleId, out OfflineGameTitle? title)
    {
        title = null;
        string normalizedId = titleId?.Trim().ToUpperInvariant() ?? string.Empty;
        return IsHex8(normalizedId) && EmbeddedCatalog.Value.TryGetValue(normalizedId, out title);
    }


    /// <summary>
    /// Resolves a name from the imported/downloaded catalog first, using the embedded
    /// catalog only when no preferred local name exists.
    /// </summary>
    internal static string? ResolveTitleName(
        string? preferredName,
        string? titleId,
        out OfflineGameTitle? bundledFallback)
    {
        bundledFallback = null;
        if (!string.IsNullOrWhiteSpace(preferredName))
            return preferredName;

        return TryGet(titleId, out bundledFallback) ? bundledFallback!.Name : null;
    }

    /// <summary>
    /// Resolves platform metadata from the imported/downloaded catalog first, using the
    /// embedded catalog when the preferred local catalog has no classification.
    /// </summary>
    internal static bool? ResolveIsOriginalXbox(bool? preferredIsOriginalXbox, string? titleId)
    {
        if (preferredIsOriginalXbox.HasValue)
            return preferredIsOriginalXbox;

        return TryGet(titleId, out OfflineGameTitle? bundledFallback)
            ? bundledFallback!.IsOriginalXbox
            : null;
    }

    internal static IReadOnlyDictionary<string, OfflineGameTitle> LoadFromStreams(
        Stream originalXboxList,
        Stream xbox360List)
    {
        ArgumentNullException.ThrowIfNull(originalXboxList);
        ArgumentNullException.ThrowIfNull(xbox360List);

        Dictionary<string, OfflineGameTitle> catalog = ParseList(originalXboxList, isOriginalXbox: true);
        Dictionary<string, OfflineGameTitle> xbox360Entries = ParseList(xbox360List, isOriginalXbox: false);

        foreach ((string titleId, OfflineGameTitle entry) in xbox360Entries)
        {
            if (!catalog.TryAdd(titleId, entry))
            {
                throw new InvalidDataException(
                    $"Title ID {titleId} appears in both the Original Xbox and Xbox 360 game lists.");
            }
        }

        return catalog;
    }

    private static IReadOnlyDictionary<string, OfflineGameTitle> LoadEmbeddedResources()
    {
        Assembly assembly = typeof(OfflineGameNameCatalog).Assembly;
        using Stream originalXbox = assembly.GetManifestResourceStream(OriginalXboxResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded Original Xbox game list '{OriginalXboxResourceName}' is missing.");
        using Stream xbox360 = assembly.GetManifestResourceStream(Xbox360ResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded Xbox 360 game list '{Xbox360ResourceName}' is missing.");

        return LoadFromStreams(originalXbox, xbox360);
    }

    private static Dictionary<string, OfflineGameTitle> ParseList(Stream stream, bool isOriginalXbox)
    {
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);

        string? header = reader.ReadLine();
        string[] headerColumns = header?.Split('\t') ?? Array.Empty<string>();
        string expectedSecondColumn = isOriginalXbox ? "xbe_md5" : "media_id";
        if (headerColumns.Length != 3 ||
            !headerColumns[0].Equals("title_id", StringComparison.OrdinalIgnoreCase) ||
            !headerColumns[1].Equals(expectedSecondColumn, StringComparison.OrdinalIgnoreCase) ||
            !headerColumns[2].Equals("title_name", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"The {(isOriginalXbox ? "Original Xbox" : "Xbox 360")} game list has an unexpected header.");
        }

        var candidatesByTitleId =
            new Dictionary<string, Dictionary<string, NameCandidate>>(StringComparer.OrdinalIgnoreCase);
        int rowNumber = 1;

        while (reader.ReadLine() is { } line)
        {
            rowNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] columns = line.Split('\t', 3);
            if (columns.Length != 3)
                throw new InvalidDataException($"Game list row {rowNumber} does not have three tab-delimited columns.");

            string titleId = columns[0].Trim().ToUpperInvariant();
            string titleName = columns[2].Trim();
            if (!IsHex8(titleId))
                throw new InvalidDataException($"Game list row {rowNumber} contains invalid Title ID '{columns[0]}'.");
            if (string.IsNullOrWhiteSpace(titleName))
                throw new InvalidDataException($"Game list row {rowNumber} has no title name for {titleId}.");

            if (!candidatesByTitleId.TryGetValue(titleId, out Dictionary<string, NameCandidate>? candidates))
            {
                candidates = new Dictionary<string, NameCandidate>(StringComparer.OrdinalIgnoreCase);
                candidatesByTitleId.Add(titleId, candidates);
            }

            if (candidates.TryGetValue(titleName, out NameCandidate? existing))
            {
                existing.Count++;
            }
            else
            {
                candidates.Add(titleName, new NameCandidate(titleName, firstSeenRow: rowNumber));
            }
        }

        var result = new Dictionary<string, OfflineGameTitle>(StringComparer.OrdinalIgnoreCase);
        foreach ((string titleId, Dictionary<string, NameCandidate> candidates) in candidatesByTitleId)
        {
            NameCandidate preferred = candidates.Values
                .OrderByDescending(candidate => candidate.Count)
                .ThenBy(candidate => candidate.FirstSeenRow)
                .First();

            result.Add(titleId, new OfflineGameTitle(titleId, preferred.Name, isOriginalXbox));
        }

        return result;
    }

    private static bool IsHex8(string value) =>
        value.Length == 8 && value.All(Uri.IsHexDigit);

    private sealed class NameCandidate(string name, int firstSeenRow)
    {
        public string Name { get; } = name;
        public int FirstSeenRow { get; } = firstSeenRow;
        public int Count { get; set; } = 1;
    }
}
