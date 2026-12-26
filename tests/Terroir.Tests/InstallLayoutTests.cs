using Terroir.Core.Platform;

namespace Terroir.Tests;

public class InstallLayoutTests
{
    [Fact]
    public void Windows_layout_uses_program_files_and_program_data()
    {
        var l = InstallLayout.For(new FakeHost(HostOs.Windows, @"C:\Users\someone",
            new() { ["ProgramFiles"] = @"C:\Program Files", ["ProgramData"] = @"C:\ProgramData" }));

        Assert.Equal(@"NT SERVICE\terroir", l.Account);
        Assert.Equal(@"C:\Program Files\terroir\terroir.exe", l.BinaryPath);
        Assert.Equal(@"C:\ProgramData\terroir\config\service.json", l.ConfigFile);
        Assert.Equal(@"C:\ProgramData\terroir\data", l.DataRoot);
        Assert.Equal(@"C:\ProgramData\terroir\run\terroir.sock", l.SocketPath);
        Assert.Null(l.ClientsGroup);
    }

    [Fact]
    public void Linux_layout_is_opt_etc_var_lib_run()
    {
        var l = InstallLayout.For(new FakeHost(HostOs.Linux, "/home/someone"));

        Assert.Equal("terroir", l.Account);
        Assert.Equal("/opt/terroir/terroir", l.BinaryPath);
        Assert.Equal("/etc/terroir/service.json", l.ConfigFile);
        Assert.Equal("/var/lib/terroir", l.DataRoot);
        Assert.Equal("/run/terroir/terroir.sock", l.SocketPath);
        Assert.Equal("terroir-clients", l.ClientsGroup);
    }

    [Fact]
    public void MacOS_layout_uses_library()
    {
        var l = InstallLayout.For(new FakeHost(HostOs.MacOS, "/Users/someone"));

        Assert.Equal("_terroir", l.Account);
        Assert.Equal("/usr/local/libexec/terroir/terroir", l.BinaryPath);
        Assert.Equal("/Library/Application Support/terroir/config/service.json", l.ConfigFile);
        Assert.Equal("/Library/Application Support/terroir/data", l.DataRoot);
        Assert.Equal("/var/run/terroir/terroir.sock", l.SocketPath);
        Assert.Equal("_terroir-clients", l.ClientsGroup);
    }

    [Theory]
    [InlineData("ProgramData")]
    [InlineData("ProgramFiles")]
    public void Windows_layout_without_a_variable_names_it(string missing)
    {
        var vars = new Dictionary<string, string> { ["ProgramFiles"] = @"C:\Program Files", ["ProgramData"] = @"C:\ProgramData" };
        vars.Remove(missing);

        var error = Assert.Throws<InvalidOperationException>(() => InstallLayout.For(new FakeHost(HostOs.Windows, @"C:\Users\someone", vars)));
        Assert.Contains(missing, error.Message);
    }
}
