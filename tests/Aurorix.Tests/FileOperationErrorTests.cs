using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class FileOperationErrorTests
{
    [Theory]
    [InlineData(typeof(DriveNotFoundException), "drive is no longer available")]
    [InlineData(typeof(DirectoryNotFoundException), "folder could not be found")]
    [InlineData(typeof(FileNotFoundException), "file no longer exists")]
    [InlineData(typeof(UnauthorizedAccessException), "Windows denied access")]
    [InlineData(typeof(InvalidOperationException), "state may have changed")]
    [InlineData(typeof(InvalidDataException), "invalid, incomplete, or damaged")]
    [InlineData(typeof(EndOfStreamException), "invalid, incomplete, or damaged")]
    [InlineData(typeof(NotSupportedException), "not supported")]
    [InlineData(typeof(IOException), "drive may have disconnected")]
    [InlineData(typeof(HttpRequestException), "online request failed or timed out")]
    [InlineData(typeof(TaskCanceledException), "online request failed or timed out")]
    [InlineData(typeof(TimeoutException), "online request failed or timed out")]
    public void Format_ProvidesSpecificRecoveryGuidance(Type exceptionType, string expected)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType, "test failure")!;

        string message = FileOperationError.Format(exception, "save the asset", @"E:\Apps\Aurora\GC12345678.asset");

        Assert.Contains("save the asset", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GC12345678.asset", message);
        Assert.Contains(expected, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Details: test failure", message);
    }

    [Fact]
    public void Format_RejectsNullException()
    {
        Assert.Throws<ArgumentNullException>(() => FileOperationError.Format(null!, "load the asset"));
    }

    [Fact]
    public void Format_RejectsBlankOperation()
    {
        Assert.Throws<ArgumentException>(() => FileOperationError.Format(new IOException("failure"), " "));
    }
}
