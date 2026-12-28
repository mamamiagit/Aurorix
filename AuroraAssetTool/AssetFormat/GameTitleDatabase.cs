using System.Net;
using System.Text;

namespace AuroraAssetTool.AssetFormat;

public sealed record GameListRefreshResult(
    int Xbox360Titles,
    int OriginalXboxTitles,
    IReadOnlyList<string> Failures)
{
    public bool Updated => Xbox360Titles > 0 || OriginalXboxTitles > 0;
}

public sealed record GameListImportResult(
    int Xbox360Titles,
    int OriginalXboxTitles,
    IReadOnlyList<string> ImportedFiles);

/// <summary>
/// Local, offline Title ID to display-name index based on the two game-list files
/// used by the modified ISO2GOD project. The upstream CSVs are downloaded into the
/// user's LocalAppData cache, never bundled into Aurorix's installer.
/// </summary>
public sealed class GameTitleDatabase : IDisposable
{
    private const int MaxListBytes = 8 * 1024 * 1024;
    private const int MinimumRemoteRows = 100;

    private const string Xbox360ListUrl =
        "https://raw.githubusercontent.com/r4dius/Iso2God/main/gamelist_xbox360.csv";
    private const string OriginalXboxListUrl =
        "https://raw.githubusercontent.com/r4dius/Iso2God/main/gamelist_xbox.csv";

    private readonly string _directory;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _indexGate = new();

    private Dictionary<string, string> _xbox360Titles = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _originalXboxTitles = new(StringComparer.OrdinalIgnoreCase);

    public GameTitleDatabase(string? directory = null, HttpClient? httpClient = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aurorix",
            "GameLists");

        Directory.CreateDirectory(_directory);

        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Aurorix/1.0");

        LoadFromDisk();
    }

    public int Xbox360Count
    {
        get { lock (_indexGate) return _xbox360Titles.Count; }
    }

    public int OriginalXboxCount
    {
        get { lock (_indexGate) return _originalXboxTitles.Count; }
    }

    public string? LookupTitleName(string? titleId)
    {
        string? normalized = NormalizeTitleId(titleId);
        if (normalized is null)
            return null;

        lock (_indexGate)
        {
            // GameData is predominantly Xbox 360 content, so prefer the Xbox 360
            // list if a Title ID happens to exist in both sources.
            if (_xbox360Titles.TryGetValue(normalized, out string? xbox360Name))
                return xbox360Name;

            return _originalXboxTitles.TryGetValue(normalized, out string? originalName)
                ? originalName
                : null;
        }
    }

    /// <summary>Returns the console generation recorded by the cached list, or null when unknown.</summary>
    public bool? IsOriginalXboxTitle(string? titleId)
    {
        string? normalized = NormalizeTitleId(titleId);
        if (normalized is null)
            return null;

        lock (_indexGate)
        {
            // Match LookupTitleName: Xbox 360 wins when an ID exists in both lists.
            if (_xbox360Titles.ContainsKey(normalized))
                return false;
            if (_originalXboxTitles.ContainsKey(normalized))
                return true;
            return null;
        }
    }

    /// <summary>
    /// Imports one or both ISO2GOD CSV/TSV game lists selected by the user.
    /// The header is used to identify the console generation, so file order and
    /// the original filename do not matter.
    /// </summary>
    public GameListImportResult ImportFiles(IEnumerable<string> sourcePaths)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var parsedFiles = new List<(string Source, bool IsXbox360, byte[] Bytes, int Count)>();
        foreach (string sourcePath in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                throw new FileNotFoundException("A selected game-list file could not be found.", sourcePath);

            var fileInfo = new FileInfo(sourcePath);
            if (fileInfo.Length <= 0 || fileInfo.Length > MaxListBytes)
                throw new InvalidDataException(
                    "Game-list files must be non-empty and no larger than " +
                    (MaxListBytes / (1024 * 1024)) + " MB.");

            byte[] bytes = File.ReadAllBytes(sourcePath);
            ParsedList parsed = ParseGameList(Encoding.UTF8.GetString(bytes));
            parsedFiles.Add((sourcePath, parsed.IsXbox360, bytes, parsed.Titles.Count));
        }

        if (parsedFiles.Count == 0)
            throw new InvalidDataException("Select at least one ISO2GOD game-list CSV file.");

        foreach (var file in parsedFiles)
        {
            string destinationName = file.IsXbox360 ? "gamelist_xbox360.csv" : "gamelist_xbox.csv";
            WriteAtomically(Path.Combine(_directory, destinationName), file.Bytes);
        }

        LoadFromDisk();

        return new GameListImportResult(
            Xbox360Count,
            OriginalXboxCount,
            parsedFiles.Select(file => Path.GetFileName(file.Source)).ToArray());
    }

    /// <summary>
    /// Refreshes both lists independently. A failed download never deletes or replaces
    /// the last valid local copy, so the dropdown remains usable without Wi-Fi.
    /// </summary>
    public async Task<GameListRefreshResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            Task<ListRefreshResult> xbox360Task = RefreshOneAsync(
                Xbox360ListUrl, "gamelist_xbox360.csv", isXbox360: true, cancellationToken);
            Task<ListRefreshResult> originalTask = RefreshOneAsync(
                OriginalXboxListUrl, "gamelist_xbox.csv", isXbox360: false, cancellationToken);

            ListRefreshResult[] results = await Task.WhenAll(xbox360Task, originalTask);
            LoadFromDisk();

            return new GameListRefreshResult(
                results[0].Success ? results[0].TitleCount : 0,
                results[1].Success ? results[1].TitleCount : 0,
                results.Where(result => !result.Success && result.Error is not null)
                    .Select(result => result.Error!)
                    .ToArray());
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<ListRefreshResult> RefreshOneAsync(
        string url,
        string fileName,
        bool isXbox360,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                throw new HttpRequestException("The upstream game-list file was not found.", null, response.StatusCode);

            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is long contentLength &&
                contentLength > MaxListBytes)
                throw new InvalidDataException("The upstream game-list file exceeded the size limit.");

            byte[] bytes = await ReadLimitedAsync(response.Content, MaxListBytes, cancellationToken);
            ParsedList parsed = ParseGameList(Encoding.UTF8.GetString(bytes));

            if (parsed.IsXbox360 != isXbox360)
                throw new InvalidDataException("The upstream game-list file has an unexpected console type.");

            if (parsed.Titles.Count < MinimumRemoteRows)
                throw new InvalidDataException(
                    "The upstream game-list file looked incomplete (" + parsed.Titles.Count + " valid rows).");

            WriteAtomically(Path.Combine(_directory, fileName), bytes);
            return new ListRefreshResult(true, parsed.Titles.Count, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
        {
            return new ListRefreshResult(
                false,
                0,
                fileName + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using Stream input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        byte[] buffer = new byte[32 * 1024];

        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                break;

            if (output.Length + read > maxBytes)
                throw new InvalidDataException("The downloaded game-list file exceeded the size limit.");

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private void LoadFromDisk()
    {
        Dictionary<string, string> xbox360 = ReadCachedList("gamelist_xbox360.csv", expectedXbox360: true);
        Dictionary<string, string> original = ReadCachedList("gamelist_xbox.csv", expectedXbox360: false);

        lock (_indexGate)
        {
            _xbox360Titles = xbox360;
            _originalXboxTitles = original;
        }
    }

    private Dictionary<string, string> ReadCachedList(string fileName, bool expectedXbox360)
    {
        string path = Path.Combine(_directory, fileName);
        if (!File.Exists(path))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length <= 0 || fileInfo.Length > MaxListBytes)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            ParsedList parsed = ParseGameList(File.ReadAllText(path, Encoding.UTF8));
            return parsed.IsXbox360 == expectedXbox360
                ? parsed.Titles
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private sealed record ParsedList(bool IsXbox360, Dictionary<string, string> Titles);
    private sealed record ListRefreshResult(bool Success, int TitleCount, string? Error);

    private static ParsedList ParseGameList(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("The game-list file is empty.");

        string[] lines = text.TrimStart('\uFEFF')
            .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);

        if (lines.Length < 2)
            throw new InvalidDataException("The game-list file contains no title records.");

        char delimiter = lines[0].Contains('\t') ? '\t' : ',';
        string[] headers = ParseDelimitedLine(lines[0], delimiter)
            .Select(NormalizeHeader)
            .ToArray();

        int titleIdColumn = Array.FindIndex(headers, header =>
            header is "title_id" or "titleid" or "title_id_hex");
        int titleNameColumn = Array.FindIndex(headers, header =>
            header is "title_name" or "title_name_full" or "gamename" or "game_name" or "name");
        int mediaIdColumn = Array.FindIndex(headers, header => header == "media_id");
        int xbeMd5Column = Array.FindIndex(headers, header => header is "xbe_md5" or "xbe_md5_hash");

        if (titleIdColumn < 0 || titleNameColumn < 0)
            throw new InvalidDataException("The file must contain Title ID and title name columns.");

        bool isXbox360 = mediaIdColumn >= 0;
        if (!isXbox360 && xbeMd5Column < 0)
            throw new InvalidDataException(
                "The file must contain either the Xbox 360 Media ID or Original Xbox XBE MD5 column.");

        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] fields = ParseDelimitedLine(line, delimiter);
            if (fields.Length <= Math.Max(titleIdColumn, titleNameColumn))
                continue;

            string? titleId = NormalizeTitleId(fields[titleIdColumn]);
            string titleName = fields[titleNameColumn].Trim();
            if (titleId is null || string.IsNullOrWhiteSpace(titleName))
                continue;

            // A Title ID may appear on several rows because different Media IDs or
            // XBE hashes share the same game. Keep the first non-empty game name.
            titles.TryAdd(titleId, titleName);
        }

        if (titles.Count == 0)
            throw new InvalidDataException("No valid Title ID and title-name records were found.");

        return new ParsedList(isXbox360, titles);
    }

    private static string NormalizeHeader(string value) =>
        value.Trim().TrimStart('\uFEFF').Replace(' ', '_').ToLowerInvariant();

    private static string? NormalizeTitleId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string normalized = value.Trim();
        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[2..];

        return normalized.Length == 8 && normalized.All(Uri.IsHexDigit)
            ? normalized.ToUpperInvariant()
            : null;
    }

    private static string[] ParseDelimitedLine(string line, char delimiter)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool insideQuotes = false;

        for (int index = 0; index < line.Length; index++)
        {
            char current = line[index];

            if (current == '"')
            {
                if (insideQuotes && index + 1 < line.Length && line[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    insideQuotes = !insideQuotes;
                }
            }
            else if (current == delimiter && !insideQuotes)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(current);
            }
        }

        if (insideQuotes)
            throw new InvalidDataException("The game-list file contains an unterminated quoted field.");

        fields.Add(field.ToString());
        return fields.ToArray();
    }

    private static void WriteAtomically(string destinationPath, byte[] bytes)
    {
        string? directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidDataException("The game-list cache path is invalid.");

        Directory.CreateDirectory(directory);
        string temporaryPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        // Do not dispose the semaphore while an in-flight refresh may still release it.
        // The form owns the HTTP client and closes it here to cancel outstanding requests.
        if (_ownsHttpClient)
            _http.Dispose();
    }
}
