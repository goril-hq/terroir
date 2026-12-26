using Terroir.Core.Platform;

namespace Terroir.Tests;

public class DataRootTests
{
    [Fact]
    public void Windows_uses_local_app_data()
    {
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { ["LOCALAPPDATA"] = @"C:\Users\someone\AppData\Local" });

        Assert.Equal(@"C:\Users\someone\AppData\Local\terroir\data", DataRoot.Resolve(host));
    }

    [Fact]
    public void Windows_without_local_app_data_explains_the_override()
    {
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone");

        var error = Assert.Throws<InvalidOperationException>(() => DataRoot.Resolve(host));
        Assert.Contains(DataRoot.OverrideVariable, error.Message);
    }

    [Fact]
    public void Linux_uses_xdg_data_home_when_set()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["XDG_DATA_HOME"] = "/srv/xdg/" });

        Assert.Equal("/srv/xdg/terroir/data", DataRoot.Resolve(host));
    }

    [Fact]
    public void Linux_defaults_to_local_share()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone");

        Assert.Equal("/home/someone/.local/share/terroir/data", DataRoot.Resolve(host));
    }

    [Fact]
    public void MacOS_uses_application_support()
    {
        var host = new FakeHost(HostOs.MacOS, "/Users/someone");

        Assert.Equal("/Users/someone/Library/Application Support/terroir/data", DataRoot.Resolve(host));
    }

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    [InlineData(HostOs.MacOS)]
    public void Override_wins_on_every_os(HostOs os)
    {
        var host = new FakeHost(os, "/home/someone", new() { [DataRoot.OverrideVariable] = "/data" });

        Assert.Equal("/data", DataRoot.Resolve(host));
    }
}
