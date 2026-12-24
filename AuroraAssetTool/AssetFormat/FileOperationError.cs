namespace AuroraAssetTool.AssetFormat;

public static class FileOperationError
{
    public static string Format(Exception exception, string operation, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        string target = string.IsNullOrWhiteSpace(path)
            ? "the selected location"
            : $"'{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}'";

        string guidance = exception switch
        {
            DriveNotFoundException =>
                "The drive is no longer available. Reconnect it, wait for Windows to recognize it, then try again.",
            DirectoryNotFoundException =>
                "The folder could not be found. Check that the USB drive is connected and that the GameData path is still correct.",
            FileNotFoundException =>
                "The file no longer exists at that location. Rescan the game folder and try again.",
            UnauthorizedAccessException =>
                "Windows denied access. Check the folder permissions and make sure the drive is not write-protected.",
            InvalidOperationException =>
                "The file or database state may have changed since it was loaded. Reload it and try the operation again.",
            InvalidDataException or EndOfStreamException =>
                "The file contents are invalid, incomplete, or damaged. Keep a copy of the original before replacing it, if you may need to recover its data.",
            NotSupportedException =>
                "The file format or operation is not supported. Check that this is a valid Aurora asset or database file.",
            HttpRequestException or TaskCanceledException or TimeoutException =>
                "The online request failed or timed out. Check your internet connection and try again. If the problem continues, the provider may be temporarily unavailable.",
            IOException =>
                "The drive may have disconnected, or another program may be using the file. Reconnect the drive, close other programs accessing it, and try again.",
            _ =>
                "Check that the selected location is available and that you have permission to access it."
        };

        return $"Aurorix couldn't {operation} {target}. {guidance}\n\nDetails: {exception.Message}";
    }
}
