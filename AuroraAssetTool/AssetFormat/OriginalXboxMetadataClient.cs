using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.AssetFormat;

public sealed record OriginalXboxGameInfo(
    string TitleId, string? TitleName, string? Description, string? Publisher,
    string? Developer, string? ReleaseDate, string? Genre);

/// <summary>
/// Combines MobCat's Title ID SQLite index with the XBMC4Gamers worldwide synopsis workbook.
/// MobCat provides the reliable Title ID to English title mapping. The workbook adds descriptive
/// and publication metadata, which it indexes by title rather than by executable Title ID.
/// Only exact normalized title matches are accepted to avoid silently assigning metadata to
/// similarly named games.
/// </summary>
public sealed class OriginalXboxMetadataClient : IDisposable
{
    private const string MobCatUrl = "https://www.mobcat.zip/XboxIDs/titleIDs.db";
    private const string MobCatFallbackUrl =
        "https://raw.githubusercontent.com/MobCat/MobCats-original-xbox-game-list/main/MobCatsOGXboxTitleIDs.db";
    private const long MaxMetadataDownloadBytes = 64L * 1024 * 1024;
    private const long MaxWorkbookExpandedBytes = 256L * 1024 * 1024;
    private const long MaxWorkbookXmlEntryBytes = 64L * 1024 * 1024;
    private const long MaxWorkbookXmlCharacters = 64L * 1024 * 1024;
    private const int MaxWorkbookEntries = 4096;
    private const string SynopsisUrl = "https://raw.githubusercontent.com/jazzycian/XBMC4Gamers-Synopsis-Information/master/Xbox%20Worldwide%20Game%20Info%20XBMC4Gamers.xlsx";
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private readonly string _cache;
    private readonly object _synopsisIndexLock = new();
    private Dictionary<string, SynopsisFields>? _synopsisIndex;
    private string? _synopsisIndexFingerprint;
    private string? _validatedSynopsisWorkbookPath;
    private string? _validatedSynopsisWorkbookFingerprint;
    private bool _validatedSynopsisWorkbookIsValid;
    private readonly FileSystemWatcher _workbookWatcher;
    private string? _workbookFingerprintPath;
    private string? _workbookFingerprint;
    private long _workbookFingerprintLength = -1;
    private DateTime _workbookFingerprintLastWriteUtc;
    private long _workbookChangeVersion;
    private long _workbookFingerprintVersion = -1;

    public OriginalXboxMetadataClient()
        : this(null, null)
    {
    }

    public OriginalXboxMetadataClient(HttpClient? httpClient, string? cacheDirectory)
    {
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraAssetTool/1.0");

        _cache = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AuroraAssetTool", "MetadataCache");
        Directory.CreateDirectory(_cache);

        _workbookWatcher = new FileSystemWatcher(_cache, "*.xlsx")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite |
                NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
            EnableRaisingEvents = false
        };
        _workbookWatcher.Changed += OnWorkbookFileChanged;
        _workbookWatcher.Created += OnWorkbookFileChanged;
        _workbookWatcher.Deleted += OnWorkbookFileChanged;
        _workbookWatcher.Renamed += OnWorkbookFileRenamed;
        _workbookWatcher.Error += OnWorkbookWatcherError;
        _workbookWatcher.EnableRaisingEvents = true;
    }

    public async Task<OriginalXboxGameInfo?> GetGameInfoAsync(string titleId, CancellationToken cancellationToken = default)
    {
        string id = NormalizeTitleId(titleId);
        if (id.Length != 8 || !id.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must be eight hexadecimal characters.", nameof(titleId));

        string databasePath = await GetMobCatDatabaseAsync(cancellationToken);
        MobCatTitle? title = await LookupEnglishNameAsync(databasePath, id, cancellationToken);
        if (string.IsNullOrWhiteSpace(title?.Name)) return null;

        string gameName = CleanDisplayName(title.Name);
        string workbookPath = await GetCachedFileAsync("XboxWorldwideGameInfo.xlsx", SynopsisUrl, cancellationToken);
        var metadata = await Task.Run(() => FindSynopsisCached(workbookPath, gameName), cancellationToken);

        return new OriginalXboxGameInfo(id, gameName, metadata.Description,
            metadata.Publisher ?? title.Publisher, metadata.Developer, metadata.ReleaseDate, metadata.Genre);
    }

    private async Task<string> GetMobCatDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await GetCachedFileAsync(
                "MobCatsOGXboxTitleIDs-v2.db", MobCatUrl, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is InvalidDataException or HttpRequestException or TimeoutException)
        {
            // The website is the primary source, but it has intermittently returned HTML
            // instead of the database. The upstream GitHub repository keeps a valid SQLite
            // snapshot that can be used when the hosted download is unavailable.
            return await GetCachedFileAsync(
                "MobCatsOGXboxTitleIDs-v2.db", MobCatFallbackUrl, cancellationToken);
        }
    }

    private async Task<string> GetCachedFileAsync(string fileName, string url, CancellationToken cancellationToken)
    {
        // Multiple Title ID lookups can request the same cache file at once. Serialize the
        // download so they cannot truncate or overwrite the shared .download temp file.
        await _cacheGate.WaitAsync(cancellationToken);
        try
        {
            string path = Path.Combine(_cache, fileName);
            bool validateSqlite = string.Equals(Path.GetExtension(path), ".db", StringComparison.OrdinalIgnoreCase);
            bool validateWorkbook = string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase);

            bool hasStaleValidCache = false;
            if (File.Exists(path))
            {
                bool isValidCache = !validateSqlite && !validateWorkbook;
                if (validateSqlite)
                    isValidCache = await IsValidSqliteDatabaseAsync(path, cancellationToken);
                else if (validateWorkbook)
                    isValidCache = IsValidSynopsisWorkbookCached(path);

                if (isValidCache)
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7))
                        return path;

                    hasStaleValidCache = true;
                }
                else if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7))
                {
                    File.Delete(path);
                }
            }

            string temp = path + ".download";
            try
            {
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    try
                    {
                        using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        if (_http.Timeout != Timeout.InfiniteTimeSpan)
                            downloadTimeout.CancelAfter(_http.Timeout);

                        using var response = await _http.GetAsync(
                            url, HttpCompletionOption.ResponseHeadersRead, downloadTimeout.Token);
                        response.EnsureSuccessStatusCode();
                        await CopyResponseToFileAsync(
                            response.Content, temp, MaxMetadataDownloadBytes, downloadTimeout.Token);

                        bool isValidDownload = true;
                        if (validateSqlite)
                            isValidDownload = await IsValidSqliteDatabaseAsync(temp, cancellationToken);
                        else if (validateWorkbook)
                            isValidDownload = IsValidSynopsisWorkbook(temp);

                        if (!isValidDownload)
                        {
                            File.Delete(temp);
                            if (attempt == 2)
                            {
                                string expectedType = validateSqlite ? "SQLite database" : "Excel workbook";
                                throw new InvalidDataException(
                                    $"Downloaded metadata file '{fileName}' is not a valid {expectedType} after two attempts.");
                            }
                            continue;
                        }

                        if (validateWorkbook)
                        {
                            // Keep replacement and index invalidation atomic with respect to
                            // lookups that may be parsing the current workbook.
                            lock (_synopsisIndexLock)
                            {
                                File.Move(temp, path, true);
                                InvalidateWorkbookCaches();
                            }
                        }
                        else
                        {
                            File.Move(temp, path, true);
                        }
                        return path;
                    }
                    catch (Exception ex) when (IsTransientDownloadFailure(ex, cancellationToken) && attempt < 2)
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                        // Retry only transport failures, timeouts, rate limits, and server errors.
                        // Caller cancellation and permanent client/data errors are never retried.
                        await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    }
                    catch
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                        throw;
                    }
                }

                throw new InvalidDataException($"Unable to download a valid metadata file: {fileName}.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch when (hasStaleValidCache)
            {
                // Keep the last known-good copy available when the provider is down or
                // returns an invalid file. A failed refresh must never replace that copy.
                if (File.Exists(temp)) File.Delete(temp);
                return path;
            }
            catch (HttpRequestException ex)
            {
                throw new HttpRequestException(
                    $"Original Xbox metadata provider '{new Uri(url).Host}' failed while downloading '{fileName}': {ex.Message}",
                    ex, ex.StatusCode);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Timed out downloading '{fileName}' from Original Xbox metadata provider '{new Uri(url).Host}'.", ex);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(
                    $"Original Xbox metadata provider '{new Uri(url).Host}' returned invalid '{fileName}': {ex.Message}", ex);
            }
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private static async Task CopyResponseToFileAsync(
        HttpContent content, string path, long maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
            throw new InvalidDataException(
                $"Metadata download exceeded the {maxBytes}-byte size limit.");

        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, FileOptions.Asynchronous);
        await CopyStreamBoundedAsync(input, output, maxBytes, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static async Task CopyStreamBoundedAsync(
        Stream input, Stream output, long maxBytes, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[81920];
        long totalBytes = 0;
        while (true)
        {
            int bytesRead = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (bytesRead == 0) return;

            totalBytes += bytesRead;
            if (totalBytes > maxBytes)
                throw new InvalidDataException(
                    $"Metadata download exceeded the {maxBytes}-byte size limit.");

            await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
        }
    }

    private static bool IsTransientDownloadFailure(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return false;

        if (exception is TaskCanceledException)
            return true;

        if (exception is HttpRequestException requestException)
        {
            if (requestException.StatusCode is null)
                return true;

            int statusCode = (int)requestException.StatusCode.Value;
            return statusCode is 408 or 425 or 429 || statusCode >= 500;
        }

        return false;
    }

    private static async Task<bool> IsValidSqliteDatabaseAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] header = new byte[16];
                int bytesRead = await stream.ReadAsync(header.AsMemory(), cancellationToken);
                if (bytesRead != header.Length ||
                    !header.AsSpan().SequenceEqual("SQLite format 3\0"u8))
                    return false;
            }

            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            };
            await using var connection = new SqliteConnection(connectionString.ToString());
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            object? result = await command.ExecuteScalarAsync(cancellationToken);
            return string.Equals(Convert.ToString(result), "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool IsValidSynopsisWorkbookCached(string path)
    {
        lock (_synopsisIndexLock)
        {
            string fingerprint = GetWorkbookFingerprintLocked(path);
            if (string.Equals(_validatedSynopsisWorkbookPath, path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_validatedSynopsisWorkbookFingerprint, fingerprint, StringComparison.Ordinal))
                return _validatedSynopsisWorkbookIsValid;

            bool isValid = IsValidSynopsisWorkbook(path);
            string finalFingerprint = GetWorkbookFingerprintLocked(path);
            if (!string.Equals(fingerprint, finalFingerprint, StringComparison.Ordinal))
                isValid = IsValidSynopsisWorkbook(path);

            _validatedSynopsisWorkbookPath = path;
            _validatedSynopsisWorkbookFingerprint = finalFingerprint;
            _validatedSynopsisWorkbookIsValid = isValid;
            return isValid;
        }
    }

    private void OnWorkbookFileChanged(object sender, FileSystemEventArgs args) =>
        MarkWorkbookFingerprintDirty();

    private void OnWorkbookFileRenamed(object sender, RenamedEventArgs args) =>
        MarkWorkbookFingerprintDirty();

    private void OnWorkbookWatcherError(object sender, ErrorEventArgs args) =>
        MarkWorkbookFingerprintDirty();

    private void MarkWorkbookFingerprintDirty() =>
        Interlocked.Increment(ref _workbookChangeVersion);

    // Called while _synopsisIndexLock is held. Hash only on first use, a watcher event,
    // or a cheap metadata change. Normal game lookups therefore do not reread the workbook.
    private string GetWorkbookFingerprintLocked(string path)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var before = new FileInfo(path);
            if (!before.Exists)
                throw new FileNotFoundException("Original Xbox synopsis workbook was not found.", path);

            long changeVersion = Volatile.Read(ref _workbookChangeVersion);
            if (_workbookFingerprintVersion == changeVersion &&
                string.Equals(_workbookFingerprintPath, path, StringComparison.OrdinalIgnoreCase) &&
                _workbookFingerprintLength == before.Length &&
                _workbookFingerprintLastWriteUtc == before.LastWriteTimeUtc &&
                _workbookFingerprint is not null)
                return _workbookFingerprint;

            string fingerprint;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                fingerprint = Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                // The workbook may be in the middle of an atomic replacement. Retry
                // instead of failing a lookup because a FileSystemWatcher event raced us.
                Thread.Yield();
                continue;
            }

            var after = new FileInfo(path);
            after.Refresh();
            bool fileChanged = !after.Exists || before.Length != after.Length ||
                before.LastWriteTimeUtc != after.LastWriteTimeUtc;
            if (fileChanged)
            {
                if (attempt < maxAttempts)
                {
                    Thread.Yield();
                    continue;
                }
                throw new IOException("Original Xbox synopsis workbook kept changing while its cache fingerprint was being calculated.");
            }

            // FileSystemWatcher notifications are asynchronous. A delayed notification can
            // arrive while hashing even though an atomic replacement has already completed.
            // When that happens, hash a second time and accept only identical, stable content.
            if (Volatile.Read(ref _workbookChangeVersion) != changeVersion)
            {
                // Snapshot the notification version before the second hash. If another
                // notification arrives during hashing, retry instead of associating the
                // newly observed version with a potentially older fingerprint.
                long confirmationVersion = Volatile.Read(ref _workbookChangeVersion);
                string confirmation;
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    confirmation = Convert.ToHexString(SHA256.HashData(stream));
                }
                catch (IOException) when (attempt < maxAttempts)
                {
                    Thread.Yield();
                    continue;
                }

                var verified = new FileInfo(path);
                verified.Refresh();
                if (!verified.Exists || before.Length != verified.Length ||
                    before.LastWriteTimeUtc != verified.LastWriteTimeUtc ||
                    !string.Equals(fingerprint, confirmation, StringComparison.Ordinal) ||
                    confirmationVersion != Volatile.Read(ref _workbookChangeVersion))
                {
                    if (attempt < maxAttempts)
                    {
                        Thread.Yield();
                        continue;
                    }
                    throw new IOException("Original Xbox synopsis workbook kept changing while its cache fingerprint was being calculated.");
                }

                fingerprint = confirmation;
                after = verified;
                changeVersion = confirmationVersion;
            }

            bool changed = !string.Equals(_workbookFingerprintPath, path, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_workbookFingerprint, fingerprint, StringComparison.Ordinal);
            if (changed)
            {
                _synopsisIndex = null;
                _synopsisIndexFingerprint = null;
                _validatedSynopsisWorkbookPath = null;
                _validatedSynopsisWorkbookFingerprint = null;
            }

            _workbookFingerprintPath = path;
            _workbookFingerprint = fingerprint;
            _workbookFingerprintLength = after.Length;
            _workbookFingerprintLastWriteUtc = after.LastWriteTimeUtc;
            _workbookFingerprintVersion = changeVersion;
            return fingerprint;
        }

        throw new IOException("Could not calculate a stable Original Xbox synopsis workbook fingerprint.");
    }

    private void InvalidateWorkbookCaches()
    {
        _synopsisIndex = null;
        _synopsisIndexFingerprint = null;
        _validatedSynopsisWorkbookPath = null;
        _validatedSynopsisWorkbookFingerprint = null;
        _workbookFingerprint = null;
        _workbookFingerprintPath = null;
        _workbookFingerprintLength = -1;
        _workbookFingerprintVersion = -1;
    }

    private static void ValidateArchiveLimits(ZipArchive archive)
    {
        if (archive.Entries.Count > MaxWorkbookEntries)
            throw new InvalidDataException("The synopsis workbook contains too many ZIP entries.");

        long expandedBytes = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.Length < 0 || entry.Length > MaxWorkbookExpandedBytes - expandedBytes)
                throw new InvalidDataException("The synopsis workbook expands beyond the safety limit.");
            expandedBytes += entry.Length;

            if (entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                entry.Length > MaxWorkbookXmlEntryBytes)
                throw new InvalidDataException("A synopsis workbook XML part exceeds the safety limit.");
        }
    }

    private static XDocument LoadBoundedXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxWorkbookXmlEntryBytes)
            throw new InvalidDataException("A synopsis workbook XML part exceeds the safety limit.");

        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxWorkbookXmlCharacters
        });
        return XDocument.Load(reader);
    }

    private static bool IsValidSynopsisWorkbook(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            ValidateArchiveLimits(archive);
            var contentTypesEntry = archive.GetEntry("[Content_Types].xml");
            var workbookEntry = archive.GetEntry("xl/workbook.xml");
            var relationshipsEntry = archive.GetEntry("xl/_rels/workbook.xml.rels");
            if (contentTypesEntry is null || workbookEntry is null || relationshipsEntry is null)
                return false;

            XDocument contentTypes;
            XDocument workbook;
            XDocument relationships;
            contentTypes = LoadBoundedXml(contentTypesEntry);
            workbook = LoadBoundedXml(workbookEntry);
            relationships = LoadBoundedXml(relationshipsEntry);

            if (contentTypes.Root?.Name.LocalName != "Types" ||
                workbook.Root?.Name.LocalName != "workbook" ||
                relationships.Root?.Name.LocalName != "Relationships")
                return false;

            XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XNamespace packageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
            XNamespace officeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            var sheets = workbook.Descendants(spreadsheet + "sheet").ToList();
            if (sheets.Count == 0)
                return false;

            var worksheetEntries = archive.Entries
                .Where(entry => entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                    && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (worksheetEntries.Count == 0)
                return false;

            foreach (var sheet in sheets)
            {
                string? relationshipId = (string?)sheet.Attribute(officeRelationships + "id");
                if (string.IsNullOrWhiteSpace(relationshipId))
                    return false;

                var matchingRelationships = relationships.Root.Elements(packageRelationships + "Relationship")
                    .Where(entry => string.Equals(
                        (string?)entry.Attribute("Id"), relationshipId, StringComparison.Ordinal))
                    .Take(2)
                    .ToList();
                if (matchingRelationships.Count != 1)
                    return false;

                var relationship = matchingRelationships[0];
                if (!string.Equals((string?)relationship.Attribute("Type"),
                        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet",
                        StringComparison.Ordinal) ||
                    string.Equals((string?)relationship.Attribute("TargetMode"), "External",
                        StringComparison.OrdinalIgnoreCase))
                    return false;

                string? target = (string?)relationship.Attribute("Target");
                if (string.IsNullOrWhiteSpace(target) ||
                    !Uri.TryCreate(new Uri("http://package/xl/workbook.xml"), target, out var targetUri) ||
                    !string.Equals(targetUri.Host, "package", StringComparison.OrdinalIgnoreCase) ||
                    targetUri.Query.Length > 0 || targetUri.Fragment.Length > 0)
                    return false;

                string worksheetPath = Uri.UnescapeDataString(targetUri.AbsolutePath.TrimStart('/'));
                if (!worksheetPath.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) ||
                    !worksheetPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!worksheetEntries.Any(entry =>
                    string.Equals(entry.FullName, worksheetPath, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }

            // The lookup parser scans every worksheet part in this workbook package, including
            // orphaned parts. Validate all of them so a malformed extra part cannot break lookup.
            foreach (var worksheetEntry in worksheetEntries)
            {
                var worksheet = LoadBoundedXml(worksheetEntry);
                if (worksheet.Root?.Name != spreadsheet + "worksheet" ||
                    worksheet.Root.Element(spreadsheet + "sheetData") is null)
                    return false;
            }

            var sharedStringsEntry = archive.GetEntry("xl/sharedStrings.xml");
            if (sharedStringsEntry is not null)
            {
                var sharedStrings = LoadBoundedXml(sharedStringsEntry);
                if (sharedStrings.Root?.Name != spreadsheet + "sst")
                    return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
            or XmlException or ArgumentException)
        {
            return false;
        }
    }

    private sealed record MobCatTitle(string Name, string? Publisher);

    private static async Task<MobCatTitle?> LookupEnglishNameAsync(string databasePath, string titleId, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(cancellationToken);

        var tables = new List<string>();
        await using (var tableCommand = connection.CreateCommand())
        {
            tableCommand.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view') ORDER BY name";
            await using var tableReader = await tableCommand.ExecuteReaderAsync(cancellationToken);
            while (await tableReader.ReadAsync(cancellationToken))
                tables.Add(tableReader.GetString(0));
        }

        string? tableName = tables.FirstOrDefault(t => NormalizeHeader(t) is "titleids" or "titleid");
        if (tableName is null)
            throw new InvalidDataException($"MobCat database has no TitleIDs table. Found: {string.Join(", ", tables)}");

        var columns = new List<string>();
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\")";
            await using var reader = await schema.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                columns.Add(reader.GetString(1));
        }

        string? idColumn = columns.FirstOrDefault(c => NormalizeHeader(c) == "titleid");
        string? nameColumn = columns.FirstOrDefault(c => NormalizeHeader(c) is "fullname" or "engname" or "englishname" or "gamename")
            ?? columns.FirstOrDefault(c => NormalizeHeader(c) == "titlename");
        string? publisherColumn = columns.FirstOrDefault(c => NormalizeHeader(c) == "publisher");
        if (idColumn is null || nameColumn is null)
            throw new InvalidDataException(
                $"MobCat database table '{tableName}' has unexpected columns. Found: {string.Join(", ", columns)}");

        string quotedTable = tableName.Replace("\"", "\"\"");
        string quotedId = idColumn.Replace("\"", "\"\"");
        string quotedName = nameColumn.Replace("\"", "\"\"");
        string publisherExpression = publisherColumn is null ? "NULL" : $"\"{publisherColumn.Replace("\"", "\"\"")}\"";
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"{quotedName}\", {publisherExpression} FROM \"{quotedTable}\" WHERE REPLACE(REPLACE(UPPER(\"{quotedId}\"), '0X', ''), ' ', '') = @id";
        command.Parameters.AddWithValue("@id", titleId);
        await using var result = await command.ExecuteReaderAsync(cancellationToken);

        // A Title ID can be shared by regional discs, demos, and bonus discs. Choose the
        // most frequently represented cleaned Full_Name rather than whichever row SQLite
        // happens to return first.
        var candidates = new List<MobCatTitle>();
        while (await result.ReadAsync(cancellationToken))
        {
            string? name = result.IsDBNull(0) ? null : result.GetString(0);
            string? publisher = result.IsDBNull(1) ? null : result.GetString(1);
            if (!string.IsNullOrWhiteSpace(name))
                candidates.Add(new MobCatTitle(name, publisher));
        }

        return candidates
            .GroupBy(candidate => NormalizeGameName(CleanDisplayName(candidate.Name)))
            .Where(group => group.Key.Length > 0)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group
                .GroupBy(candidate => candidate.Publisher ?? "")
                .OrderByDescending(publisherGroup => publisherGroup.Count())
                .Select(publisherGroup => publisherGroup.First())
                .First())
            .FirstOrDefault();
    }

    private static string CleanDisplayName(string name)
    {
        string cleaned = Regex.Replace(name, @"\s*\((?:En|Ja|Fr|De|Es|It|Zh|Ko|Nl|Sv|No|Da|Fi|Pt|Ru|Pl|Cs|Hu|El|He|Ar)(?:,[A-Za-z]+)*\)\s*$",
            "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\s*\(Rev(?:ision)?\s*\d+\)\s*$", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\s*\((USA|US|World|Europe|PAL|NTSC|Japan|JPN|Asia|Korea|Australia|Germany|France|Italy|Spain)(?:\s+[^()]*)?\)\s*$",
            "", RegexOptions.IgnoreCase);
        return cleaned.Trim();
    }

    private sealed record SynopsisFields(string? Description, string? Publisher, string? Developer, string? ReleaseDate, string? Genre);

    private SynopsisFields FindSynopsisCached(string workbookPath, string gameName)
    {
        lock (_synopsisIndexLock)
        {
            string fingerprint = GetWorkbookFingerprintLocked(workbookPath);
            if (_synopsisIndex is null ||
                !string.Equals(_synopsisIndexFingerprint, fingerprint, StringComparison.Ordinal))
            {
                _synopsisIndex = BuildSynopsisIndex(workbookPath);
                string finalFingerprint = GetWorkbookFingerprintLocked(workbookPath);
                if (!string.Equals(fingerprint, finalFingerprint, StringComparison.Ordinal))
                {
                    _synopsisIndex = BuildSynopsisIndex(workbookPath);
                    fingerprint = GetWorkbookFingerprintLocked(workbookPath);
                }

                _synopsisIndexFingerprint = fingerprint;
            }

            return _synopsisIndex.TryGetValue(NormalizeSynopsisTitle(gameName), out var metadata)
                ? metadata
                : new SynopsisFields(null, null, null, null, null);
        }
    }

    private static SynopsisFields FindSynopsis(string workbookPath, string gameName)
    {
        var index = BuildSynopsisIndex(workbookPath);
        return index.TryGetValue(NormalizeSynopsisTitle(gameName), out var metadata)
            ? metadata
            : new SynopsisFields(null, null, null, null, null);
    }

    private static Dictionary<string, SynopsisFields> BuildSynopsisIndex(string workbookPath)
    {
        using var archive = ZipFile.OpenRead(workbookPath);
        ValidateArchiveLimits(archive);
        var shared = ReadSharedStrings(archive);
        var index = new Dictionary<string, SynopsisFields>(StringComparer.Ordinal);

        // Parse each worksheet once and merge regional rows into a normalized title index.
        foreach (var sheetEntry in archive.Entries
            .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                     && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var document = LoadBoundedXml(sheetEntry);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = document.Descendants(ns + "row").Select(row =>
                row.Elements(ns + "c").ToDictionary(c => ColumnIndex((string?)c.Attribute("r") ?? ""),
                    c => ReadCell(c, ns, shared))).ToList();

            bool IsTitleHeader(string? value) => NormalizeHeader(value) is
                "title" or "titlename" or "gametitle" or "gamename" or "xboxgametitle" or
                "name" or "engname" or "englishname" or "englishtitle" or "fulltitle";

            int headerIndex = rows.FindIndex(row => row.Values.Any(IsTitleHeader));
            if (headerIndex < 0) continue;

            var headers = rows[headerIndex];
            int FindColumn(params string[] aliases)
            {
                foreach (var pair in headers)
                    if (aliases.Contains(NormalizeHeader(pair.Value), StringComparer.Ordinal))
                        return pair.Key;
                return -1;
            }

            int titleCol = FindColumn("title", "titlename", "gametitle", "gamename", "xboxgametitle",
                "name", "engname", "englishname", "englishtitle", "fulltitle");
            int descriptionCol = FindColumn("synopsis", "description", "plot", "overview", "summary");
            int publisherCol = FindColumn("publisher", "publishedby");
            int developerCol = FindColumn("developer", "developedby");
            int releaseCol = FindColumn("releasedate", "released", "date");
            int genreCol = FindColumn("genre", "genres");

            if (titleCol < 0) continue;

            foreach (var row in rows.Skip(headerIndex + 1))
            {
                if (!row.TryGetValue(titleCol, out string? candidate))
                    continue;

                string normalizedTitle = NormalizeSynopsisTitle(candidate);
                if (normalizedTitle.Length == 0)
                    continue;

                var found = new SynopsisFields(Get(row, descriptionCol), Get(row, publisherCol),
                    Get(row, developerCol), Get(row, releaseCol), Get(row, genreCol));

                if (index.TryGetValue(normalizedTitle, out var previous))
                {
                    index[normalizedTitle] = new SynopsisFields(
                        previous.Description ?? found.Description,
                        previous.Publisher ?? found.Publisher,
                        previous.Developer ?? found.Developer,
                        previous.ReleaseDate ?? found.ReleaseDate,
                        previous.Genre ?? found.Genre);
                }
                else
                {
                    index.Add(normalizedTitle, found);
                }
            }
        }

        return index;
    }

    private static string? Get(Dictionary<int, string?> row, int column) =>
        column >= 0 && row.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim() : null;

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return new List<string>();
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return LoadBoundedXml(entry).Descendants(ns + "si")
            .Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToList();
    }

    private static string? ReadCell(XElement cell, XNamespace ns, List<string> shared)
    {
        string? type = (string?)cell.Attribute("t");
        if (type == "inlineStr")
            return string.Concat(cell.Descendants(ns + "t").Select(t => t.Value));
        string? value = cell.Element(ns + "v")?.Value;
        if (type == "s" && int.TryParse(value, out int index) && index >= 0 && index < shared.Count)
            return shared[index];
        return value;
    }

    private static int ColumnIndex(string cellReference)
    {
        int result = 0;
        foreach (char ch in cellReference)
        {
            if (!char.IsLetter(ch)) break;
            result = result * 26 + char.ToUpperInvariant(ch) - 'A' + 1;
        }
        return result - 1;
    }

    private static string NormalizeHeader(string? value) =>
        new((value ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string NormalizeSynopsisTitle(string? value) =>
        NormalizeGameName(CleanDisplayName(value ?? ""));

    private static string NormalizeGameName(string? value)
    {
        string cleaned = new((value ?? "").ToLowerInvariant()
            .Where(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)).ToArray());
        cleaned = string.Join(" ", cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        // Some datasets include a leading article while others omit it. Ignore only the
        // leading English article so punctuation and article differences do not block a match.
        return cleaned.StartsWith("the ", StringComparison.Ordinal) ? cleaned[4..] : cleaned;
    }

    private static string NormalizeTitleId(string value) =>
        value.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();

    public void Dispose()
    {
        _workbookWatcher.Dispose();
        if (_ownsHttpClient)
            _http.Dispose();
    }
}


/// <summary>Decides whether x360db is needed for missing text metadata or its supplemental
/// Xbox Live rating, which the Original Xbox sources do not provide.</summary>
public static class MetadataFallbackPolicy
{
    // The Original Xbox source does not provide Xbox Live user ratings. Query x360db
    // unless the caller already has a rating, even when every text field is complete.
    public static bool ShouldQueryXbox360Fallback(OriginalXboxGameInfo? originalInfo, bool hasRating = false) =>
        !hasRating ||
        originalInfo is null ||
        string.IsNullOrWhiteSpace(originalInfo.TitleName) ||
        string.IsNullOrWhiteSpace(originalInfo.Description) ||
        string.IsNullOrWhiteSpace(originalInfo.Publisher) ||
        string.IsNullOrWhiteSpace(originalInfo.Developer) ||
        string.IsNullOrWhiteSpace(originalInfo.ReleaseDate);

    public static string? FirstAvailable(string? preferred, string? fallback) =>
        !string.IsNullOrWhiteSpace(preferred) ? preferred : fallback;
}


/// <summary>Calculates batch lookup diagnostics without counting one game twice when both
/// metadata providers fail for the same Title ID.</summary>
public static class MetadataLookupDiagnostics
{
    public static int CountGamesWithErrors(IReadOnlyList<bool> originalXboxFailures, IReadOnlyList<bool> x360DbFailures)
    {
        ValidateProviderLists(originalXboxFailures, x360DbFailures);
        int count = 0;
        for (int i = 0; i < originalXboxFailures.Count; i++)
            if (originalXboxFailures[i] || x360DbFailures[i]) count++;
        return count;
    }

    public static int CountUnresolvedGamesWithErrors(IReadOnlyList<bool> metadataFound,
        IReadOnlyList<bool> originalXboxFailures, IReadOnlyList<bool> x360DbFailures)
    {
        ValidateLists(metadataFound, originalXboxFailures, x360DbFailures);
        int count = 0;
        for (int i = 0; i < metadataFound.Count; i++)
            if (!metadataFound[i] && (originalXboxFailures[i] || x360DbFailures[i])) count++;
        return count;
    }

    public static int CountNotFoundGames(IReadOnlyList<bool> metadataFound,
        IReadOnlyList<bool> originalXboxFailures, IReadOnlyList<bool> x360DbFailures)
    {
        ValidateLists(metadataFound, originalXboxFailures, x360DbFailures);
        int count = 0;
        for (int i = 0; i < metadataFound.Count; i++)
            if (!metadataFound[i] && !originalXboxFailures[i] && !x360DbFailures[i]) count++;
        return count;
    }

    private static void ValidateProviderLists(IReadOnlyList<bool> originalXboxFailures,
        IReadOnlyList<bool> x360DbFailures)
    {
        ArgumentNullException.ThrowIfNull(originalXboxFailures);
        ArgumentNullException.ThrowIfNull(x360DbFailures);
        if (originalXboxFailures.Count != x360DbFailures.Count)
            throw new ArgumentException("Provider failure lists must have the same number of entries.");
    }

    private static void ValidateLists(IReadOnlyList<bool> metadataFound,
        IReadOnlyList<bool> originalXboxFailures, IReadOnlyList<bool> x360DbFailures)
    {
        ArgumentNullException.ThrowIfNull(metadataFound);
        ValidateProviderLists(originalXboxFailures, x360DbFailures);
        if (metadataFound.Count != originalXboxFailures.Count)
            throw new ArgumentException("Metadata and provider failure lists must have the same number of entries.");
    }
}
