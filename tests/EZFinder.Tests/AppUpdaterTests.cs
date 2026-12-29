using System.Diagnostics;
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

    [Theory]
    [InlineData(@"C:\Users\tim\Downloads\EZFinder.exe", true)]
    [InlineData(@"C:\Users\tim\Downloads\EZFinder (1).exe", true)]
    [InlineData(@"C:\Tools (x64)\MyEZFinder.exe", true)]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe", false)]
    [InlineData(@"C:\temp\testhost.exe", false)]
    [InlineData(@"C:\temp\EZFinder.dll", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedExecutablePath_AllowsRenamedExes_AndRejectsHostBinaries(string? path, bool expected)
    {
        Assert.Equal(expected, AppUpdaterService.IsSupportedExecutablePath(path));
    }

    [Fact]
    public void BuildUpdateScript_SwapsRenamedExecutableWithSpacesAndParentheses()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ezfinder_swap_test ({Guid.NewGuid():N})");
        Directory.CreateDirectory(tempDir);
        var scriptPath = Path.Combine(tempDir, "swap test (1).cmd");
        try
        {
            var currentExe = Path.Combine(tempDir, "EZFinder (1).exe");
            var newExe = currentExe + ".new";
            var oldExe = currentExe + ".old";

            File.WriteAllText(currentExe, "OLD_BINARY_CONTENT");
            File.WriteAllText(newExe, "NEW_BINARY_CONTENT");

            var script = AppUpdaterService.BuildUpdateScript(currentExe, newExe, oldExe, relaunch: false);
            File.WriteAllText(scriptPath, script);

            // Ensure script avoids parenthesized if blocks that break on paths containing ')'
            Assert.DoesNotContain("if errorlevel 1 (", script, StringComparison.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi)!;
            Assert.True(proc.WaitForExit(15000), "Update script did not exit within 15 seconds.");

            Assert.True(File.Exists(currentExe), "Updated executable is missing.");
            Assert.Equal("NEW_BINARY_CONTENT", File.ReadAllText(currentExe));
            Assert.False(File.Exists(newExe), ".new file should be removed after swap.");
            Assert.False(File.Exists(oldExe), ".old file should be removed after swap.");
            Assert.False(File.Exists(scriptPath), "Update script should self-delete after completion.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
