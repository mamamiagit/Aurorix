using System.Drawing;
using Aurorix.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFileOriginalBackupTests
{
    [Fact]
    public void Save_KeepsTheFirstReplacedFileAndNeverOverwritesIt()
    {
        string folder = Directory.CreateTempSubdirectory("aurorix-backup-").FullName;
        try
        {
            string path = Path.Combine(folder, "GC12345678.asset");
            string backupPath = path + ".original.bak";
            byte[] original = [1, 2, 3, 4];
            File.WriteAllBytes(path, original);
            var asset = AssetFile.LoadOrCreate(Path.Combine(folder, "new.asset"), out _);

            asset.Save(path);
            asset.Save(path);

            Assert.Equal(original, File.ReadAllBytes(backupPath));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Save_OfANewFileCreatesNoBackup()
    {
        string folder = Directory.CreateTempSubdirectory("aurorix-backup-").FullName;
        try
        {
            string path = Path.Combine(folder, "GC12345678.asset");

            AssetFile.LoadOrCreate(path, out _).Save(path);

            Assert.Empty(Directory.GetFiles(folder, "*.bak"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MultiInstallSave_KeepsTheOriginal()
    {
        string folder = Directory.CreateTempSubdirectory("aurorix-backup-").FullName;
        try
        {
            string path = Path.Combine(folder, "GC12345678.asset");
            var source = AssetFile.CreateNew();
            using (var image = new Bitmap(4, 4))
                source.ReplaceImage(AssetType.Boxart, image, useCompression: false);
            source.Save(path);
            byte[] original = File.ReadAllBytes(path);

            AssetFileRepairWorkflow.SaveImagesToFolders(
                source, "GC12345678.asset", [folder], [AssetType.Boxart], _ => true);

            Assert.Equal(original, File.ReadAllBytes(path + ".original.bak"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
    [Fact]
    public void KeepOriginal_ConcurrentFirstCallsPreserveOneBackupWithoutFailing()
    {
        string folder = Directory.CreateTempSubdirectory("aurorix-backup-race-").FullName;
        try
        {
            string path = Path.Combine(folder, "GC12345678.asset");
            string backupPath = path + ".original.bak";
            byte[] original = Enumerable.Range(0, 4096).Select(value => (byte)(value % 251)).ToArray();
            File.WriteAllBytes(path, original);

            Parallel.For(0, 32, _ => AssetFile.KeepOriginal(path));

            Assert.Equal(original, File.ReadAllBytes(backupPath));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

}
