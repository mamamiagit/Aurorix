using AuroraAssetTool.AssetFormat;
using Microsoft.Data.Sqlite;

if (args.Contains("--xboxunity-cover-smoke", StringComparer.OrdinalIgnoreCase))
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
    return;
}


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
