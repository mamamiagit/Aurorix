using System.Drawing.Imaging;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class IconContactSheetTests
{
    [Fact]
    public void Writes_the_complete_fluent_icon_contact_sheet()
    {
        string workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? Directory.GetCurrentDirectory();
        string outputDirectory = Path.Combine(workspace, "TestResults");
        Directory.CreateDirectory(outputDirectory);
        string outputPath = Path.Combine(outputDirectory, "Aurorix-icon-contact-sheet.png");

        using var sheet = AurorixIcons.CreateContactSheet();
        sheet.Save(outputPath, ImageFormat.Png);

        Assert.True(File.Exists(outputPath));
        Assert.Equal(18, AurorixIcons.All.Count);
    }
}
