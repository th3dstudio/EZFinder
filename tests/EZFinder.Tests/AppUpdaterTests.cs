using System.IO;
using EZFinder.Services;
using Xunit;

namespace EZFinder.Tests;

public sealed class AppUpdaterTests
{
    [Theory]
    [InlineData("V1.0.1", "1.0.0", true)]
    [InlineData("v1.1.0", "1.0.0", true)]
    [InlineData("V2.0.0", "1.9.5", true)]
    [InlineData("V1.0.0", "1.0.0-beta2", true)]
    [InlineData("V1.0.0", "1.0.0", false)]
    [InlineData("v1.0.0", "1.0.0", false)]
    [InlineData("V0.9.9", "1.0.0", false)]
    [InlineData("1.0.0-beta1", "1.0.0", false)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string latest, string current, bool expected)
    {
        Assert.Equal(expected, AppUpdaterService.IsNewerVersion(latest, current));
    }

    [Fact]
    public void ValidateWindowsPeFile_AcceptsValidMz_AndRejectsSmallOrNonPe()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ezfinder_pe_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var badSmall = Path.Combine(tempDir, "small.exe");
            File.WriteAllText(badSmall, "<html>error</html>");
            Assert.False(AppUpdaterService.ValidateWindowsPeFile(badSmall, 0, out _));

            var badMagic = Path.Combine(tempDir, "nomz.exe");
            File.WriteAllBytes(badMagic, new byte[1_050_000]);
            Assert.False(AppUpdaterService.ValidateWindowsPeFile(badMagic, 0, out _));

            var good = Path.Combine(tempDir, "good.exe");
            var data = new byte[1_050_000];
            data[0] = 0x4D; // 'M'
            data[1] = 0x5A; // 'Z'
            File.WriteAllBytes(good, data);
            Assert.True(AppUpdaterService.ValidateWindowsPeFile(good, data.Length, out var err), err);
            Assert.False(AppUpdaterService.ValidateWindowsPeFile(good, data.Length + 10, out _));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
