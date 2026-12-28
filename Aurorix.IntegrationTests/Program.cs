using System.Diagnostics;
using AuroraAssetTool.AssetFormat;
using Microsoft.Data.Sqlite;

if (args.Length >= 2 && args[0].Equals("--crash-asset-write", StringComparison.OrdinalIgnoreCase))
{
    string assetPath = args[1];
    var asset = AssetFile.Load(assetPath);
    asset.Save(assetPath, temporaryPath =>
    {
        using var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            options: FileOptions.WriteThrough);
        stream.Write(new byte[] { 0x41, 0x55, 0x52, 0x4F, 0x52, 0x49, 0x58 });
        stream.Flush(flushToDisk: true);
        Environment.FailFast("Injected process termination after the asset temp file was flushed.");
    });
    return;
}

if (args.Length >= 2 && args[0].Equals("--crash-db-batch", StringComparison.OrdinalIgnoreCase))
{
    string databasePath = args[1];
    var item = new ContentDbBatchItem(
        "4D5307E6",
        new ContentDbMetadata("Interrupted update", null, null, null, null));
    var preview = ContentDbUpdater.PreviewBatch(databasePath, new[] { item });
    ContentDbUpdater.ApplyPreviewBatch(
        databasePath,
        preview,
        createBackup: true,
        beforeCommit: () => Environment.FailFast(
            "Injected process termination after SQLite writes and before transaction commit."));
    return;
}

if (args.Contains("--xboxunity-archive-smoke", StringComparer.OrdinalIgnoreCase))
{
    using ArtworkNetworkOperationScope diagnosticScope = ArtworkNetworkDiagnostics.Begin(
        "4D5307E6",
        workflow: "XboxUnityArchiveSmoke");
    ArtworkNetworkOperation operation = diagnosticScope.Operation;
    var operationTimer = Stopwatch.StartNew();
    string diagnosticOutcome = "failed";
    try
    {
        const string titleId = "4D5307E6";
        Console.WriteLine($"Internet Archive fallback smoke test for Xbox 360 Title ID {titleId}...");

        // Port 1 on loopback is deliberately unused. This forces the primary XboxUnity
        // API path to fail immediately, exercising the real public Internet Archive fallback.
        using var xboxUnity = new XboxUnityClient(
            new Uri("http://127.0.0.1:1/Resources/Lib/"));
        var (covers, usedArchive) = await xboxUnity.GetCoversWithFallbackAsync(titleId);
        Require(usedArchive, "The archive smoke path did not use the Internet Archive fallback.");
        Require(covers.Count > 0, $"Internet Archive returned no cover variants for {titleId}.");

        CoverInfo selected = covers[0];
        Require(selected.IsArchive, "The selected cover was not marked as an Internet Archive result.");
        byte[] bytes = await xboxUnity.DownloadCoverAsync(selected, "large");
        using var image = ImageIO.LoadBitmap(bytes);
        Require(image.Width > 0 && image.Height > 0, "The archived XboxUnity image did not decode.");

        Console.WriteLine(
            $"Internet Archive cover {selected.CoverId}: {image.Width}x{image.Height}, {bytes.Length:N0} bytes.");
        diagnosticOutcome = "Internet Archive fallback smoke completed successfully";
    }
    finally
    {
        operationTimer.Stop();
        operation.Record("LiveProviderSmokeCompleted", new
        {
            durationMilliseconds = operationTimer.Elapsed.TotalMilliseconds,
            outcome = diagnosticOutcome
        });
        Console.WriteLine(
            $"[Network] {operation.Workflow} completed in {operationTimer.Elapsed.TotalMilliseconds:F0} ms. " +
            $"Structured log: {ArtworkNetworkDiagnostics.DefaultLogPath}");
        await operation.CompleteAsync(diagnosticOutcome);
    }
    return;
}

if (args.Contains("--xboxunity-cover-smoke", StringComparer.OrdinalIgnoreCase))
{
    using ArtworkNetworkOperationScope diagnosticScope = ArtworkNetworkDiagnostics.Begin(
        "5343080B",
        workflow: "GetArtCovers");
    ArtworkNetworkOperation operation = diagnosticScope.Operation;
    var operationTimer = Stopwatch.StartNew();
    string diagnosticOutcome = "failed";
    try
    {
    const string titleId = "5343080B";
    Console.WriteLine($"XboxUnity live cover image smoke test for Title ID {titleId}...");

    using var xboxUnity = new XboxUnityClient();
    var (covers, usedArchive) = await xboxUnity.GetCoversWithFallbackAsync(titleId);
    Require(covers.Count > 0, $"Neither XboxUnity nor the Internet Archive returned covers for Title ID {titleId}.");

    int imagesVerified = 0;
    foreach (CoverInfo cover in covers.Take(3))
    {
        byte[] imageBytes = await xboxUnity.DownloadCoverAsync(cover, "large");
        using var image = ImageIO.LoadBitmap(imageBytes);
        Require(image.Width > 0 && image.Height > 0, $"Cover {cover.CoverId} did not decode to a valid image.");
        Console.WriteLine($"{(cover.IsArchive ? "Internet Archive" : "XboxUnity")} cover {cover.CoverId}: {image.Width}x{image.Height}, {imageBytes.Length:N0} bytes");
        imagesVerified++;
    }

    Require(imagesVerified > 0, "No live cover images were verified.");
    Console.WriteLine($"Live cover image test passed using {(usedArchive ? "the Internet Archive fallback" : "XboxUnity")}. Verified {imagesVerified} cover image(s).");
        diagnosticOutcome = "XboxUnity cover smoke completed successfully";
    }
    finally
    {
        operationTimer.Stop();
        operation.Record("LiveProviderSmokeCompleted", new
        {
            durationMilliseconds = operationTimer.Elapsed.TotalMilliseconds,
            outcome = diagnosticOutcome
        });
        Console.WriteLine(
            $"[Network] {operation.Workflow} completed in {operationTimer.Elapsed.TotalMilliseconds:F0} ms. " +
            $"Structured log: {ArtworkNetworkDiagnostics.DefaultLogPath}");
        await operation.CompleteAsync(diagnosticOutcome);
    }
    return;
}


if (args.Contains("--artwork-provider-smoke", StringComparer.OrdinalIgnoreCase))
{
    using ArtworkNetworkOperationScope diagnosticScope = ArtworkNetworkDiagnostics.Begin(
        "MULTI",
        workflow: "ArtworkProviderSmoke");
    ArtworkNetworkOperation operation = diagnosticScope.Operation;
    var operationTimer = Stopwatch.StartNew();
    string diagnosticOutcome = "failed";
    try
    {
    Console.WriteLine("Xbox 360 screenshot gallery and Original Xbox artwork smoke tests");

    using (var x360 = new X360DbClient())
    {
        var xbox360Games = new[]
        {
            (Id: "545408A7", Name: "Grand Theft Auto V", MinimumGallery: 1),
            (Id: "4D5307E6", Name: "Halo 3", MinimumGallery: 1),
            (Id: "4D530910", Name: "Forza Motorsport 4", MinimumGallery: 1),
            (Id: "41560817", Name: "Call of Duty: Modern Warfare 2", MinimumGallery: 20),
        };

        foreach (var game in xbox360Games)
        {
            X360DbGameInfo info = await x360.GetGameInfoAsync(game.Id)
                ?? throw new InvalidOperationException($"x360db has no metadata for {game.Name} ({game.Id}).");
            Require(!string.IsNullOrWhiteSpace(info.TitleFull), $"x360db did not return a title for {game.Id}.");

            var gallery = info.Artwork?.Gallery ?? Array.Empty<string>();
            Require(gallery.Count >= game.MinimumGallery,
                $"x360db returned only {gallery.Count} screenshot URL(s) for {game.Name} ({game.Id}).");

            int screenshotLimit = game.Id == "41560817" ? 20 : 3;
            int verified = 0;
            var verifiedScreenshotBytes = new List<byte[]>();
            foreach (string url in gallery.Take(screenshotLimit))
            {
                byte[]? imageBytes = await x360.DownloadGalleryImageAsync(url);
                if (imageBytes is null)
                    throw new InvalidOperationException($"Marketplace screenshot was not found for {game.Name} ({game.Id}): {url}");
                using var image = ImageIO.LoadBitmap(imageBytes);
                Require(image.Width > 0 && image.Height > 0,
                    $"x360db gallery screenshot did not decode for {game.Name} ({game.Id}).");
                if (game.Id == "41560817")
                    verifiedScreenshotBytes.Add(imageBytes);
                verified++;
            }

            Console.WriteLine($"{info.TitleFull} ({game.Id}): {gallery.Count} gallery URL(s), {verified} verified image(s).");

            if (game.Id == "41560817")
            {
                Require(verifiedScreenshotBytes.Count == 20,
                    $"Modern Warfare 2 should produce 20 verified screenshot images, got {verifiedScreenshotBytes.Count}.");

                string screenshotPath = Path.Combine(
                    Path.GetTempPath(), $"aurorix-mw2-screenshots-{Guid.NewGuid():N}.asset");
                try
                {
                    var screenshotAsset = AssetFile.CreateNew();
                    for (int index = 0; index < verifiedScreenshotBytes.Count; index++)
                    {
                        using var image = ImageIO.LoadBitmap(verifiedScreenshotBytes[index]);
                        AssetType slot = (AssetType)(1u << (5 + index));
                        screenshotAsset.ReplaceImage(slot, image);
                    }

                    screenshotAsset.Save(screenshotPath);
                    var reopened = AssetFile.Load(screenshotPath);
                    Require(!reopened.HadDamage, "The saved MW2 screenshot asset was damaged when reopened.");

                    for (int index = 0; index < 20; index++)
                    {
                        AssetType slot = (AssetType)(1u << (5 + index));
                        using var reopenedImage = reopened.GetImage(slot);
                        Require(reopenedImage is not null,
                            $"Modern Warfare 2 Screenshot {index + 1} was missing after the asset was reopened.");
                    }

                    Console.WriteLine("Modern Warfare 2: all 20 screenshots were saved and reopened from SS41560817.asset.");
                }
                finally
                {
                    if (File.Exists(screenshotPath))
                        File.Delete(screenshotPath);
                }
            }
        }
    }

    using (var metadata = new OriginalXboxMetadataClient())
    using (var artwork = new OriginalXboxArtworkClient())
    {
        var originalXboxGames = new[]
        {
            (Id: "4D530004", Name: "Halo", HasBackground: true, HasScreenshots: true),
            (Id: "4D53000D", Name: "Fable", HasBackground: true, HasScreenshots: true),
            (Id: "4D530003", Name: "Project Gotham", HasBackground: true, HasScreenshots: true),
            (Id: "54540086", Name: "Grand Theft Auto", HasBackground: false, HasScreenshots: false),
        };

        foreach (var game in originalXboxGames)
        {
            IReadOnlyList<string> names = await metadata.GetTitleNamesAsync(game.Id);
            Require(names.Any(name => name.Contains(game.Name, StringComparison.OrdinalIgnoreCase)),
                $"MobCat did not resolve {game.Name} for Original Xbox Title ID {game.Id}. Names: {string.Join(" | ", names)}");

            byte[]? iconBytes = await artwork.DownloadArtworkAsync(game.Id, AssetType.Icon);
            Require(iconBytes is not null, $"MobCat has no Original Xbox icon for {game.Name} ({game.Id}).");
            using (var icon = ImageIO.LoadBitmap(iconBytes!))
                Require(icon.Width > 0 && icon.Height > 0, $"Original Xbox icon did not decode for {game.Name}.");

            byte[]? backgroundBytes = await artwork.DownloadArtworkAsync(game.Id, AssetType.Background);
            if (game.HasBackground)
            {
                Require(backgroundBytes is not null, $"MobCat has no Original Xbox background for {game.Name} ({game.Id}).");
                using var background = ImageIO.LoadBitmap(backgroundBytes!);
                Require(background.Width > 0 && background.Height > 0, $"Original Xbox background did not decode for {game.Name}.");
            }
            else if (backgroundBytes is not null)
            {
                using var background = ImageIO.LoadBitmap(backgroundBytes);
                Require(background.Width > 0 && background.Height > 0, $"Original Xbox background did not decode for {game.Name}.");
                Console.WriteLine($"{game.Name}: optional background is available and decoded.");
            }
            else
            {
                Console.WriteLine($"{game.Name}: no background asset is currently listed for this Title ID.");
            }

            OriginalXboxScreenshotBatch screenshots = await artwork.DownloadScreenshotsAsync(game.Id, 8);
            if (game.HasScreenshots)
            {
                Require(screenshots.Images.Count > 0,
                    $"MobCat returned no valid Original Xbox screenshots for {game.Name} ({game.Id}).");
                Console.WriteLine($"{game.Name} ({game.Id}): {screenshots.Images.Count} screenshot(s), {screenshots.InvalidImages} invalid, {screenshots.FailedRequests} failed request(s).");
            }
            else if (screenshots.Images.Count > 0)
            {
                Console.WriteLine($"{game.Name}: {screenshots.Images.Count} optional screenshot(s) were found and decoded.");
            }
            else
            {
                Console.WriteLine($"{game.Name}: no in-game screenshot files are currently listed for this Title ID.");
            }

            string preferredTitle = names[0];
            byte[]? banner = await artwork.DownloadArtworkAsync(
                game.Id, AssetType.Banner, preferredTitle, names);
            if (game.Id == "4D530004")
                Require(banner is not null,
                    "LaunchBox Games Database did not return a native Microsoft Xbox banner for Halo: Combat Evolved.");
            if (banner is not null)
            {
                using var bannerImage = ImageIO.LoadBitmap(banner);
                Require(bannerImage.Width > 0 && bannerImage.Height > 0,
                    $"LaunchBox banner did not decode for {game.Name}.");
                Require(bannerImage.Width > bannerImage.Height,
                    $"LaunchBox banner has unexpected non-wide dimensions for {game.Name}.");
                Console.WriteLine($"{game.Name}: native LaunchBox banner {bannerImage.Width}x{bannerImage.Height} verified.");
            }
            else
            {
                Console.WriteLine($"{game.Name}: no exact-title Original Xbox banner is currently listed.");
            }
        }

        Console.WriteLine("Original Xbox artwork lookup uses MobCat Title ID assets first, then exact-title Microsoft Xbox LaunchBox artwork. No cover or disc scans are relabeled as banners.");
    }

    Console.WriteLine("Artwork provider smoke tests passed.");
        diagnosticOutcome = "multi-provider artwork smoke completed successfully";
    }
    finally
    {
        operationTimer.Stop();
        operation.Record("LiveProviderSmokeCompleted", new
        {
            durationMilliseconds = operationTimer.Elapsed.TotalMilliseconds,
            outcome = diagnosticOutcome
        });
        await operation.CompleteAsync(diagnosticOutcome);
    }
    return;}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

Console.WriteLine("Original Xbox metadata integration smoke test");
Console.WriteLine("Fetching Halo: Combat Evolved (Title ID 4D530004) from live upstream datasets...");

using (var client = new OriginalXboxMetadataClient())
{
    OriginalXboxGameInfo game = await client.GetGameInfoAsync("4D530004")
        ?? throw new InvalidOperationException("MobCat database did not resolve Title ID 4D530004.");
    string titleName = game.TitleName
        ?? throw new InvalidOperationException("Resolved game title is empty.");
    Require(!string.IsNullOrWhiteSpace(titleName), "Resolved game title is empty.");
    Require(titleName.Contains("Halo", StringComparison.OrdinalIgnoreCase), "The wrong game was selected for Title ID 4D530004.");
    Require(!string.IsNullOrWhiteSpace(game.Description), "The synopsis workbook did not provide a description.");
    Require(!string.IsNullOrWhiteSpace(game.Publisher), "No publisher was resolved.");
    Require(!string.IsNullOrWhiteSpace(game.Developer), "The synopsis workbook did not provide a developer.");
    Require(!string.IsNullOrWhiteSpace(game.ReleaseDate), "The synopsis workbook did not provide a release date.");
    Require(!string.IsNullOrWhiteSpace(game.Genre), "The synopsis workbook did not provide a genre.");

    Console.WriteLine($"Title: {titleName}");
    Console.WriteLine($"Description: {(string.IsNullOrWhiteSpace(game.Description) ? "not matched" : "matched")}");
    Console.WriteLine($"Publisher: {game.Publisher ?? "(not supplied)"}");
    Console.WriteLine($"Developer: {game.Developer ?? "(not supplied)"}");
    Console.WriteLine($"Release date: {game.ReleaseDate ?? "(not supplied)"}");
    Console.WriteLine($"Genre: {game.Genre ?? "(not supplied)"}");
}

string tempDb = Path.Combine(Path.GetTempPath(), $"aurora-ogxbox-test-{Guid.NewGuid():N}.db");
try
{
    await using (var connection = new SqliteConnection($"Data Source={tempDb};Pooling=False"))
    {
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE ContentItems (
                TitleId INTEGER PRIMARY KEY,
                TitleName TEXT,
                Description TEXT,
                Publisher TEXT,
                Developer TEXT,
                ReleaseDate TEXT
            );
            CREATE TABLE DvdCache (
                TitleId INTEGER PRIMARY KEY,
                TitleName TEXT,
                Description TEXT,
                Publisher TEXT,
                Developer TEXT,
                ReleaseDate TEXT
            );
            """;
        await command.ExecuteNonQueryAsync();
        command.CommandText = "INSERT INTO ContentItems (TitleId, TitleName) VALUES (@id, 'Halo')";
        command.Parameters.AddWithValue("@id", ContentDbUpdater.HexTitleIdToDecimal("4D530004"));
        await command.ExecuteNonQueryAsync();
    }

    var changes = ContentDbUpdater.PreviewChanges(tempDb, "4D530004",
        "Halo: Combat Evolved", "Test description", "Microsoft", "Bungie", "2001-11-15");
    Require(changes.Count == 5, $"Expected five proposed metadata changes, got {changes.Count}.");

    int updated = ContentDbUpdater.ApplyChanges(tempDb, "4D530004",
        "Halo: Combat Evolved", "Test description", "Microsoft", "Bungie", "2001-11-15");
    Require(updated == 1, $"Expected one updated row, got {updated}.");

    await using var verify = new SqliteConnection($"Data Source={tempDb};Pooling=False");
    await verify.OpenAsync();
    await using var read = verify.CreateCommand();
    read.CommandText = "SELECT TitleName, Description, Publisher, Developer, ReleaseDate FROM ContentItems WHERE TitleId = @id";
    read.Parameters.AddWithValue("@id", ContentDbUpdater.HexTitleIdToDecimal("4D530004"));
    await using var reader = await read.ExecuteReaderAsync();
    Require(await reader.ReadAsync(), "Updated ContentItems row was not found.");
    Require(reader.GetString(0) == "Halo: Combat Evolved", "TitleName was not saved.");
    Require(reader.GetString(1) == "Test description", "Description was not saved.");
    Require(reader.GetString(2) == "Microsoft", "Publisher was not saved.");
    Require(reader.GetString(3) == "Bungie", "Developer was not saved.");
    Require(reader.GetString(4) == "2001-11-15", "ReleaseDate was not saved.");

    await reader.DisposeAsync();
    await read.DisposeAsync();
    await verify.DisposeAsync();
    Console.WriteLine("content.db preview, write, and read-back tests passed.");
}
finally
{
    if (File.Exists(tempDb)) File.Delete(tempDb);
}

Console.WriteLine("All Original Xbox integration smoke tests passed.");
