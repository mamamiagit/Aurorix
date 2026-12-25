using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using AuroraAssetTool;
using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class MainFormTitleIdValidationTests
{
    [Fact]
    public void FindAllGameFolders_RejectsNonHexTitleIdsBeforeUsingThemAsPaths()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var gameData = Directory.CreateTempSubdirectory();
                try
                {
                    using var form = new MainForm(new AuroraAssetTool.AppSettings());

                    var gameDataBox = (TextBox)typeof(MainForm)
                        .GetField("_gameDataPathBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .GetValue(form)!;
                    var titleIdBox = (TextBox)typeof(MainForm)
                        .GetField("_titleIdBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .GetValue(form)!;
                    gameDataBox.Text = gameData.FullName;
                    titleIdBox.Text = "../../..";

                    var method = typeof(MainForm).GetMethod(
                        "FindAllGameFolders",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    Assert.NotNull(method);

                    object?[] arguments = { null };
                    var folders = Assert.IsType<List<string>>(method!.Invoke(form, arguments));

                    Assert.Empty(folders);
                    Assert.Contains("hex", Assert.IsType<string>(arguments[0]).ToLowerInvariant());
                }
                finally
                {
                    gameData.Delete(recursive: true);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Title ID validation test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
