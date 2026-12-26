namespace Terroir.Tests;

/// <summary>
/// Where the tests put their sockets (ServiceTestKit.SocketRoot): never under the user profile's
/// AppData on Windows, where a socket binds but cannot be connected to, and always short enough.
/// </summary>
public class SocketRootTests
{
    private const string Profile = @"C:\Users\someone";
    private const string Temp = @"C:\Users\someone\AppData\Local\Temp\";
    private const string ShortTemp = @"C:\Users\SOMEON~1\AppData\Local\Temp\";

    [Fact]
    public void A_checkout_outside_the_profile_keeps_its_obj_folder()
    {
        var obj = @"D:\work\example\tests\Terroir.Tests\obj\sock";
        Assert.Equal(obj, ServiceTestKit.ChooseSocketRoot(null, obj, windows: true, Profile, Temp));
    }

    [Fact]
    public void A_worktree_under_temp_moves_to_the_profile_root()
    {
        var obj = @"C:\Users\someone\AppData\Local\Temp\wt\e\tests\Terroir.Tests\obj\sock";
        Assert.Equal(Path.Combine(Profile, ".terroir-test-sock"), ServiceTestKit.ChooseSocketRoot(null, obj, windows: true, Profile, Temp));
    }

    [Fact]
    public void Any_folder_under_appdata_is_refused_whatever_its_length()
    {
        Assert.False(ServiceTestKit.SocketRootSuits(@"C:\Users\someone\AppData\Roaming\s", windows: true, Profile, Temp));
        Assert.False(ServiceTestKit.SocketRootSuits(@"c:\users\someone\appdata\local\s", windows: true, Profile, Temp));
        Assert.True(ServiceTestKit.SocketRootSuits(@"C:\Users\someone\AppDataX\s", windows: true, Profile, Temp));
    }

    [Fact]
    public void Temp_spelled_with_short_names_is_refused_too()
    {
        Assert.False(ServiceTestKit.SocketRootSuits(ShortTemp + "wt", windows: true, Profile, ShortTemp));
    }

    [Fact]
    public void An_obj_folder_too_long_for_a_socket_moves_to_the_temp_folder_off_windows()
    {
        var obj = "/home/someone/" + new string('d', 80) + "/tests/Terroir.Tests/obj/sock";
        Assert.Equal(Path.Combine("/tmp/", "terroir-test-sock"), ServiceTestKit.ChooseSocketRoot(null, obj, windows: false, "/home/someone", "/tmp/"));
        Assert.Equal("/home/someone/example/obj/sock", ServiceTestKit.ChooseSocketRoot(null, "/home/someone/example/obj/sock", windows: false, "/home/someone", "/tmp/"));
    }

    [Fact]
    public void The_variable_wins()
    {
        var configured = Path.Combine(Path.GetTempPath(), "s");
        Assert.Equal(Path.GetFullPath(configured), ServiceTestKit.ChooseSocketRoot(configured, @"D:\x\obj\sock", windows: true, Profile, Temp));
    }
}
