using System.Text;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// What the service scripts print for a person to paste into an elevated shell, whatever the path in
/// it, and how a revoke that leaves some access ends.
/// </summary>
public partial class ServiceScriptsTests
{
    // Each would run something, end the string or be changed if the line did not quote it.
    private static readonly string[] HostilePaths =
    [
        "/work/plain",
        "/work/with space",
        "/work/it's",
        "/work/l\u2019eau",
        "/work/a\u2018b\u201Ac\u201Bd",
        "/work/x'; hostile; '",
        "/work/x\u2019; hostile; \u2019",
        "/work/$(hostile)",
        "/work/`hostile`",
        "/work/\"$(hostile)\"",
        "/work/a;hostile",
        "/work/a & hostile | hostile",
        "/work/$HOME %PATH% !x *",
        "/work/back\\nslash\\",
    ];

    private static readonly string[] PathsWithControls = ["/work/a\nhostile", "/work/a\rhostile", "/work/a\n", "/work/\u001b[2Jx"];

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [BashFact]
    public void Linux_command_by_hand_is_one_command_on_the_exact_path()
    {
        var body = new StringBuilder("""
            hostile() { echo HOSTILE; }
            # One line of say, the command in it run with a setfacl that only shows what it is given.
            setfacl() { printf 'ARGS %s [%s]\n' "$#" "$4" | base64 | tr -d '\n'; echo; }
            try() {
              line=$(say "try again with: $(command_on 'setfacl -R -x u:terroir' "$1")")
              [ "$(printf '%s\n' "$line" | wc -l | tr -d ' ')" = 1 ] || echo "MORE LINES"
              eval "${line#*with: }"
            }

            """.Replace("\r", ""));
        foreach (var path in HostilePaths)
        {
            body.Append("try \"$(printf %s ").Append(Base64(path)).Append(" | base64 -d)\"\n");
        }

        foreach (var path in PathsWithControls)
        {
            // The x keeps a line break at the end, which $( ) would drop.
            body.Append("p=$(printf %s ").Append(Base64(path + "x")).Append(" | base64 -d); say \"on ${p%x}\"; command_on 'setfacl -R -x u:terroir' \"${p%x}\"\n");
        }

        foreach (var action in new[] { "revoke", "migrate" })
        {
            var run = RunTool(PosixShell, WithoutLastLine(Script(action, HostOs.Linux)) + body, ".sh", file => [.. ShellArgs, file]);

            Assert.True(run.ExitCode == 0, run.Stdout + run.Stderr);
            Assert.DoesNotContain("HOSTILE", run.Stdout + run.Stderr);
            Assert.DoesNotContain("MORE LINES", run.Stdout);
            var lines = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(HostilePaths.Select(p => Base64($"ARGS 4 [{p}]\n")), lines.Take(HostilePaths.Length));
            var refused = lines.Skip(HostilePaths.Length).ToList();
            Assert.Equal(2 * PathsWithControls.Length, refused.Count); // no path added a line
            Assert.All(refused.Where((_, i) => i % 2 == 0), l => Assert.StartsWith("terroir: on /work/", l));
            Assert.All(refused.Where((_, i) => i % 2 == 1), l => Assert.Equal("(no command is given: the path holds a control character)", l));
            Assert.DoesNotContain(run.Stdout, c => c is '\r' or '\u001b');
        }
    }

    // Every path in a line that names setfacl or chmod goes through the helper; what the reader fills in
    // is shown quoted.
    [Theory, InlineData(HostOs.Linux), InlineData(HostOs.MacOS)]
    public void Posix_lines_with_a_command_hold_no_bare_path(HostOs os)
    {
        foreach (var action in Actions)
        {
            foreach (var line in Script(action, os).Split('\n').Where(l => l.TrimStart().StartsWith("say ", StringComparison.Ordinal) || l.Contains("|| say ", StringComparison.Ordinal)))
            {
                var command = System.Text.RegularExpressions.Regex.Match(line, @"with: .*(setfacl|chmod) .*");
                if (command.Success)
                {
                    Assert.Matches(@"\$\(command_on "".*""\)|'<[^>]+>'", command.Value);
                    Assert.DoesNotMatch(@"(?<!')<(folder|Project root)>", command.Value);
                }
            }
        }
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_command_by_hand_is_one_command_on_the_exact_path(string _)
    {
        static string Windows(string path) => path.Replace("/work/", @"D:\work\").Replace("%PATH%", "%PATH");
        var list = string.Join(",", HostilePaths.Concat(PathsWithControls).Select(p => $"'{Base64(Windows(p))}'"));
        OnWindowsMachine($"$paths = @({list}) | ForEach-Object {{ [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($_)) }}\n" + """
            $sid = 'S-1-5-80-1-2-3-4-5'
            $script:hostile = 0; $script:seen = @()
            function hostile { $script:hostile++ }
            function icacls { $script:seen += ,@($args) }
            function Get-Item { param($LiteralPath, [switch]$Force) $script:seen += ,@($LiteralPath); throw 'enough' }
            function Test-Line { param($Name, $Line, $Path, $Statements)
                $t = $null; $e = $null
                $ast = [Management.Automation.Language.Parser]::ParseInput($Line, [ref]$t, [ref]$e)
                $script:seen = @()
                try { & ([scriptblock]::Create($Line)) } catch { }
                $one = $e.Count -eq 0 -and $ast.EndBlock.Statements.Count -eq $Statements -and $script:seen.Count -eq 1 -and $script:seen[0][0] -ceq $Path
                if (-not $one -or $Line -match '[\r\n]') { Say "WRONG $Name $Line" }
            }
            $failNative = '*'
            function Test-Entry { param($Path, $Sid) $true }
            function Test-Path { param($LiteralPath, $PathType) $true }
            $side = New-Object PSObject -Property @{ Service = 'some'; Owner = $sid; Account = 'some' }
            function Remove-Entry { param($Path, $Sid) throw 'refused' }
            foreach ($path in $paths) {
                $given = @(
                    @('remove', 4, (Remove-ReadOrWarn -Path $path -Account 'some' -Sid $sid -Done 'done' 3>&1)),
                    @('foreign', 4, (Remove-ForeignEntry -Layout $side -Path $path 3>&1)),
                    @('grant', 1, (Grant-ReadOrWarn -Path $path 3>&1)))
                foreach ($g in $given) {
                    $said = @($g[2] | Where-Object { $_ -is [Management.Automation.WarningRecord] })
                    $text = $said[0].Message
                    if ($said.Count -ne 1 -or $text -match '[\x00-\x1f]') { Say "WRONG $($g[0]) message $text" }
                    $line = $text.Substring($text.LastIndexOf('PowerShell: ') + 12)
                    if ($path -match '[\x00-\x1f]') {
                        if ($line -notlike '(no command is given: *)') { Say "WRONG $($g[0]) gives $line" }
                    }
                    else { Test-Line $g[0] $line $path $g[1] }
                }
            }
            $new.RunDir = "D:\it's"
            function Get-SocketClients { param($Layout) 'S-1-5-21-1-2-3-1001' }
            function Get-AccountName { param($Sid) $Sid }
            function Get-MachineSid { 'S-1-5-21-9-9-9' }
            try { Get-KnownClients -Layout $new } catch { $text = $_.Exception.Message }
            Test-Line 'client' $text.Substring($text.LastIndexOf('PowerShell: ') + 12) $new.RunDir 4
            Say "CHECKED $($paths.Count) HOSTILE $script:hostile"
            """, (_, output) =>
        {
            Assert.DoesNotContain("WRONG", output);
            Assert.Contains($"CHECKED {HostilePaths.Length + PathsWithControls.Length} HOSTILE 0", output);
        });
    }

    // R2-2: the Project is unregistered and the service restarted, but a caller must not take it for a
    // success while the service may still read the folder.
    [BashTheory]
    [InlineData(HostOs.Linux, "", 0)]
    [InlineData(HostOs.Linux, "fail", 1)]
    [InlineData(HostOs.Linux, "none", 1)]
    [InlineData(HostOs.MacOS, "", 0)]
    [InlineData(HostOs.MacOS, "fail", 1)]
    [InlineData(HostOs.MacOS, "unlisted", 1)]
    public void Posix_revoke_that_leaves_access_ends_its_steps_and_exits_1(HostOs os, string how, int expected)
    {
        var tools = Path.Combine(AppContext.BaseDirectory, "scripts-under-test", "t" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tools);
        try
        {
            var body = """
                HOW=$2
                PATH=$(cd "$1" && pwd):$PATH
                export HOW PATH
                tool() { printf '#!/bin/sh\n%s\n' "$2" > "$tools/$1"; chmod +x "$tools/$1"; }
                tools=$(cd "$1" && pwd)
                tool program 'echo "PROGRAM $*"'
                if [ "$HOW" = none ]; then
                  command() { [ "$*" != "-v setfacl" ] || return 1; builtin_command "$@"; }
                else
                  tool setfacl '[ "$HOW" != fail ]'
                fi
                # As on a Mac: chmod refuses an entry that is not there, ls -lde shows what is left (here
                # another folder needs the search entry).
                [ "$HOW" = "" ] && left='' || left=' 1: user:_terroir allow list,search'
                [ "$HOW" != unlisted ] || left=
                tool ls 'echo "drwxr-xr-x+ 2 x x 0 folder"; echo " 0: user:_terroir allow search"; '"echo '$left'"'; [ "$HOW" != unlisted ]'
                layout_binary=$tools/program
                require_root() { :; }
                require_installed() { :; }
                protect_config() { :; }
                restart_if_running() { echo RESTARTED; }
                mkdir "$1/it's; x"
                (cd "$1" && [ "$MAC" = no ] || tool chmod 'exit 1')
                terroir_revoke --path "$1/it's; x"
                echo ENDED

                """.Replace("\r", "").Replace("[ \"$MAC\" = no ]", os == HostOs.Linux ? "true" : "false");
            var run = RunTool(PosixShell, WithoutLastLine(Script("revoke", os)) + body, ".sh", file => [.. ShellArgs, file, tools.Replace('\\', '/'), how]);
            var all = run.Stdout + run.Stderr;

            Assert.True(run.ExitCode == expected, $"exit {run.ExitCode}: {all}");
            InOrder(run.Stdout, "PROGRAM service config --file", "--remove-project", "RESTARTED");
            Assert.Equal(expected == 0, run.Stdout.Contains("ENDED", StringComparison.Ordinal));
            Assert.Equal(expected == 1, run.Stderr.Contains("the service may still read it", StringComparison.Ordinal));
            if (os == HostOs.Linux && how == "fail")
            {
                Assert.Matches(@"try again with: setfacl -R -x u:terroir '/.*/it'\\''s; x'\n", run.Stderr);
            }
        }
        finally
        {
            Directory.Delete(tools, recursive: true);
        }
    }

    [PowerShellTheory]
    [InlineData("", 0)]
    [InlineData("*/remove:g*", 1)]
    public void Windows_revoke_that_leaves_access_ends_its_steps_and_exits_1(string fail, int expected)
    {
        var script = Script("revoke", HostOs.Windows);
        script = WithoutLastLine(script[script.IndexOf("Set-StrictMode", StringComparison.Ordinal)..]) + $$"""

            function Assert-Elevated { }
            function Assert-Installed { }
            function Get-TerroirLayout { New-Object PSObject -Property @{ Binary = 'program'; Config = 'config' } }
            function Protect-File { param([string]$Path) }
            function Restart-IfRunning { param($Layout) [Console]::Out.WriteLine('RESTARTED') }
            function Invoke-Native { param([string]$File, [string[]]$Arguments = @()) [Console]::Out.WriteLine("NATIVE $Arguments"); if ('{{fail}}' -and "$Arguments" -like '{{fail}}') { throw 'refused' } }
            Revoke-TerroirAccess -Path $PSScriptRoot
            [Console]::Out.WriteLine('ENDED')

            """.Replace("\r", "");
        foreach (var shell in PowerShellTheoryAttribute.All)
        {
            var run = RunTool(shell, script, ".ps1", file => ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file]);
            var all = $"{Path.GetFileName(shell)}: exit {run.ExitCode}: {run.Stdout}{run.Stderr}";

            Assert.True(run.ExitCode == expected, all);
            InOrder(run.Stdout, "--remove-project", "/remove:g", "RESTARTED");
            Assert.Equal(expected == 0, run.Stdout.Contains("ENDED", StringComparison.Ordinal));
            Assert.DoesNotContain("True", run.Stdout);
        }
    }
}
