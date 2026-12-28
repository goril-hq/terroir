namespace Terroir.Tests;

/// <summary>The test folders hold no link, also where the temp folder is reached through one (macOS).</summary>
public sealed class TestTempTests
{
    [SymlinkFact]
    public void A_folder_reached_through_links_is_named_by_its_real_path()
    {
        using var dir = new TempDir();
        var real = Directory.CreateDirectory(Path.Combine(dir.Path, "real", "sub")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(dir.Path, "first"), Path.Combine(dir.Path, "real"));
        Directory.CreateSymbolicLink(Path.Combine(dir.Path, "second"), "first");

        Assert.Equal(real, TestTemp.Real(Path.Combine(dir.Path, "second", "sub")));
    }
}
