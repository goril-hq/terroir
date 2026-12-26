using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// A hook call never makes a Windows service open a network, device or extended path: the service
/// would authenticate on the network as the machine account. The resolver answers null for them.
/// </summary>
public class NetworkPathTests
{
    private static readonly DefaultPathResolver Windows = new(PathMap.Parse(null), HostOs.Windows);

    [Theory]
    [InlineData(@"\\host\share\x")]
    [InlineData("//host/share/x")]
    [InlineData(@"/\host\share\x")]
    [InlineData(@"\/host/share/x")]
    [InlineData(@"\\host@80\x")]
    [InlineData(@"\\host@SSL@443\DavWWWRoot\x")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"\\?\UNC\host\share\x")]
    [InlineData("//?/UNC/host/share/x")]
    [InlineData(@"\\.\C:\x")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData(@"\??\C:\x")]
    [InlineData("/??/UNC/host/share/x")]
    [InlineData(@"  ""\\host\share\x""  ")]
    [InlineData(@"'//host/share/x'")]
    public void A_network_or_device_path_is_not_reachable_on_windows(string path)
    {
        Assert.True(NetworkPath.Is(path));
        Assert.Null(Windows.Resolve(path, @"D:\work"));
    }

    [Theory]
    [InlineData(@"\\host\share")]
    [InlineData("//host/share")]
    [InlineData(@"\\?\C:\work")]
    [InlineData(@"\??\C:\work")]
    public void A_relative_path_in_a_network_folder_is_not_reachable_on_windows(string baseDirectory)
    {
        Assert.Null(Windows.Resolve("x.sh", baseDirectory));
        Assert.Null(Windows.Resolve("sub/x.sh", baseDirectory));
    }

    [Theory]
    [InlineData(@"D:\work\x", @"D:\work\x")]
    [InlineData("D:/work/x", @"d:\work\x")]
    [InlineData("/d/work/x", @"d:\work\x")]
    [InlineData(@"\work\x", @"\work\x")]
    [InlineData("/work/x", @"\work\x")]
    [InlineData("?/x", @"D:\work\?\x")]
    public void Local_paths_still_resolve_on_windows(string path, string expected)
    {
        Assert.False(NetworkPath.Is(path));
        Assert.Equal(expected, Windows.Resolve(path, @"D:\work"), ignoreCase: true);
    }

    [Fact]
    public void A_posix_host_keeps_its_double_slash_paths()
    {
        // On Linux and macOS a leading // is the root, not a share.
        var posix = new DefaultPathResolver(PathMap.Parse(null), HostOs.Linux);
        Assert.Equal("//home/someone/x", posix.Resolve("//home/someone/x", null));
    }

    [Fact]
    public void A_path_map_never_covers_a_network_path()
    {
        var mapped = new DefaultPathResolver(PathMap.Parse(@"D:\work=/work/d/work"), HostOs.Linux);
        Assert.Null(mapped.Resolve(@"\\host\share\x", null));
        Assert.Null(mapped.Resolve("x", @"\\host\share"));
        Assert.Equal("/work/d/work/x", mapped.Resolve("x", @"D:\work"));
    }

    [Fact]
    public void A_mapped_windows_host_refuses_a_network_path_before_the_map()
    {
        var mapped = new DefaultPathResolver(PathMap.Parse(@"\\host\share=/share"), HostOs.Windows);
        Assert.Null(mapped.Resolve(@"\\host\share\x", null));
    }
}
