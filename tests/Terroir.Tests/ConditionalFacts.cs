namespace Terroir.Tests;

/// <summary>A fact that needs bash and nothing else (a repository script run on fixtures).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ScriptFactAttribute : FactAttribute
{
    public ScriptFactAttribute()
    {
        if (BashFactAttribute.Bash is null)
        {
            Skip = "bash not found";
        }
    }
}

/// <summary>A theory that needs bash and nothing else (a repository script run on fixtures).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ScriptTheoryAttribute : TheoryAttribute
{
    public ScriptTheoryAttribute()
    {
        if (BashFactAttribute.Bash is null)
        {
            Skip = "bash not found";
        }
    }
}

/// <summary>A fact about Windows access lists: skipped elsewhere.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows only (access lists)";
        }
    }
}

/// <summary>A theory about POSIX owners and mode bits: skipped on Windows.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PosixTheoryAttribute : TheoryAttribute
{
    public PosixTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "POSIX only (owners and mode bits)";
        }
    }
}

/// <summary>A fact that only holds outside a container: skipped inside one.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NotInContainerFactAttribute : FactAttribute
{
    public NotInContainerFactAttribute()
    {
        if (Terroir.Cli.Program.InContainerNow())
        {
            Skip = "inside a container every interface is the container's own";
        }
    }
}
