using System.Text;
using System.Text.RegularExpressions;
using Terroir.Core;
using Terroir.Core.Platform;

namespace Terroir.Cli;

/// <summary>
/// The scripts <c>terroir service script &lt;action&gt;</c> prints (design of the native service
/// install, section 5): PowerShell on Windows, POSIX shell on Linux and macOS. The user saves one,
/// reads it and runs it elevated; a session only prints it. Each OS has one template (an embedded
/// resource, so it is versioned with the binary) made of sections opened by a line
/// <c>#### &lt;name&gt;</c>: <c>header</c>, <c>common</c>, then one function per action, and the steps
/// some actions share (<c>install-steps</c>...). A script is the header, the common helpers, the steps
/// its action takes, its own function and the call to it, and holds no value of the machine that
/// printed it: every path comes from its parameters or from the OS it runs on.
/// </summary>
public static class ServiceScripts
{
    public static IReadOnlyList<string> Actions { get; } = ["install", "grant", "revoke", "read", "upgrade", "rollback", "uninstall", "migrate"];

    private const string Marker = "#### ";

    /// <summary>The actions that take a Project root, which <see cref="For"/> can fill in.</summary>
    public static IReadOnlyList<string> ProjectActions { get; } = ["grant", "revoke"];

    // The sections an action needs besides its own: migrate runs the very steps of install and uninstall.
    private static readonly Dictionary<string, string[]> SharedSections = new(StringComparer.Ordinal)
    {
        ["install"] = ["install-steps"],
        ["uninstall"] = ["uninstall-steps"],
        ["migrate"] = ["install-steps", "uninstall-steps", "migrate-steps"],
    };

    // The parameter line of -Path in the Windows grant and revoke functions.
    private const string MandatoryPath = "[Parameter(Mandatory = $true)][string]$Path";

    /// <summary>
    /// The script of <paramref name="action"/> for <paramref name="os"/>. For grant and revoke, a
    /// <paramref name="projectRoot"/> becomes the default of -Path (Windows) or a first --path (POSIX):
    /// the script then runs without arguments, and a -Path or --path given when it runs still wins.
    /// </summary>
    public static string For(string action, HostOs os, string? projectRoot = null)
    {
        if (!Actions.Contains(action))
        {
            throw new ArgumentException($"unknown script action '{action}' (one of: {string.Join(", ", Actions)})", nameof(action));
        }

        if (projectRoot is not null)
        {
            if (ProjectRootError(action, os, projectRoot) is { } problem)
            {
                throw new ArgumentException(problem, nameof(projectRoot));
            }
        }

        var sections = Sections(Template(os));
        var (usage, function) = SplitUsage(sections[action]);
        var header = sections["header"]
            .Replace("{{version}}", ProductInfo.Version, StringComparison.Ordinal)
            .Replace("{{action}}", action, StringComparison.Ordinal)
            .Replace("{{usage}}\n", usage, StringComparison.Ordinal);

        var common = sections["common"] + string.Concat(SharedSections.GetValueOrDefault(action, []).Select(name => sections[name]));
        var script = new StringBuilder(header);
        if (projectRoot is not null)
        {
            script.Append("# Filled in with the Project root ").Append(projectRoot)
                .Append(os == HostOs.Windows ? " (a -Path given when it runs wins).\n" : " (a --path given when it runs wins).\n");
        }

        if (os == HostOs.Windows)
        {
            // A PowerShell script's parameters must come first: they are the action function's own,
            // copied, and passed on as they were given.
            var parameters = ParamBlock(function, action);
            if (projectRoot is not null)
            {
                parameters = parameters.Replace(MandatoryPath, $"[string]$Path = '{SingleQuotedContent(projectRoot)}'", StringComparison.Ordinal);
            }

            script.Append("[CmdletBinding()]\n").Append(parameters).Append('\n');
            script.Append(common).Append(function.TrimEnd('\n')).Append("\n\n");
            if (projectRoot is not null)
            {
                // A default value is not in $PSBoundParameters: it is passed on by name.
                script.Append("$PSBoundParameters['Path'] = $Path\n");
            }

            script.Append(FunctionName(function, "function ", " {", action)).Append(" @PSBoundParameters\n");
        }
        else
        {
            script.Append('\n').Append(common).Append(function.TrimEnd('\n')).Append("\n\n");
            script.Append(FunctionName(function, "", "() {", action));
            if (projectRoot is not null)
            {
                // The function takes the last --path it is given: one passed when it runs wins.
                script.Append(" --path '").Append(projectRoot.Replace("'", "'\\''", StringComparison.Ordinal)).Append('\'');
            }

            script.Append(" \"$@\"\n");
        }

        return script.ToString();
    }

    /// <summary>
    /// <paramref name="value"/> as the content of a PowerShell single-quoted string. PowerShell (5.1
    /// and 7) takes the ASCII quote and the typographic single quotes U+2018, U+2019, U+201A and
    /// U+201B alike as the quote character, and a doubled one as that character: each is doubled,
    /// or a root holding one (legal in a Windows file name) would end the string and run the rest.
    /// </summary>
    internal static string SingleQuotedContent(string value)
    {
        var escaped = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            escaped.Append(c);
            if (c is (char)0x27 or (char)0x2018 or (char)0x2019 or (char)0x201A or (char)0x201B)
            {
                escaped.Append(c);
            }
        }

        return escaped.ToString();
    }

    /// <summary>
    /// Why a Project root cannot be filled in, or null when it can: grant or revoke only, absolute
    /// for the script's OS (it runs elevated, from another folder), and without a control character
    /// (a line break would end the comment that names it).
    /// </summary>
    public static string? ProjectRootError(string action, HostOs os, string projectRoot)
    {
        if (!ProjectActions.Contains(action))
        {
            return $"only {string.Join(" and ", ProjectActions)} take a Project root, not {action}";
        }

        if (projectRoot.Any(char.IsControl))
        {
            return "the Project root holds a control character";
        }

        var absolute = os == HostOs.Windows
            ? Regex.IsMatch(projectRoot, @"^([A-Za-z]:[\\/]|\\\\[^\\/]+[\\/][^\\/]+)")
            : projectRoot.StartsWith('/');
        return absolute
            ? null
            : $"the Project root must be an absolute {(os == HostOs.Windows ? "Windows" : "POSIX")} path, not '{projectRoot}'";
    }

    /// <summary>Parses <c>--os windows|linux|macos</c>; null for any other name.</summary>
    public static HostOs? ParseOs(string name) => name switch
    {
        "windows" => HostOs.Windows,
        "linux" => HostOs.Linux,
        "macos" => HostOs.MacOS,
        _ => null,
    };

    private static string Template(HostOs os)
    {
        var name = os switch
        {
            HostOs.Windows => "windows.ps1",
            HostOs.MacOS => "macos.sh",
            _ => "linux.sh",
        };
        using var stream = typeof(ServiceScripts).Assembly.GetManifestResourceStream($"Terroir.Cli.ServiceScripts.{name}")
            ?? throw new InvalidOperationException($"the script template {name} is missing from the binary");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static Dictionary<string, string> Sections(string template)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        string? current = null;
        var text = new StringBuilder();
        foreach (var line in template.Split('\n'))
        {
            if (line.StartsWith(Marker, StringComparison.Ordinal))
            {
                if (current is not null)
                {
                    sections[current] = text.ToString();
                }

                current = line[Marker.Length..].Trim();
                text.Clear();
                continue;
            }

            text.Append(line).Append('\n');
        }

        if (current is not null)
        {
            sections[current] = text.ToString().TrimEnd('\n') + "\n";
        }

        return sections;
    }

    // The comment lines that open an action's section are its usage, shown in the header.
    private static (string Usage, string Function) SplitUsage(string section)
    {
        var lines = section.Split('\n');
        var count = lines.TakeWhile(l => l.StartsWith('#')).Count();
        var usage = string.Concat(lines.Take(count).Select(l => l + "\n"));
        return (usage, string.Join('\n', lines.Skip(count)).TrimStart('\n'));
    }

    // The lines from "    param(" to the next "    )" of the action's function.
    private static string ParamBlock(string function, string action)
    {
        var lines = function.Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == "param(");
        var end = start < 0 ? -1 : Array.FindIndex(lines, start, l => l.Trim() == ")");
        if (start < 0 || end < 0)
        {
            throw new InvalidOperationException($"the {action} function of the Windows template has no param( ... ) block");
        }

        return string.Concat(lines[start..(end + 1)].Select(l => (l.Length >= 4 ? l[4..] : l.TrimStart()) + "\n"));
    }

    private static string FunctionName(string function, string prefix, string suffix, string action)
    {
        var line = function.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.EndsWith(suffix, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"the {action} section of the template does not open with its function");
        return line[prefix.Length..^suffix.Length];
    }
}
