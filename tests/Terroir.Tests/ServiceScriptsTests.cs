using System.Diagnostics;
using System.Text.RegularExpressions;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The scripts <c>terroir service script &lt;action&gt;</c> prints (design of the native service install,
/// sections 1, 2a and 5). They are never run here: they would install a real service. They are
/// checked for content and, where the tool is present, for syntax (PowerShell parser, bash -n, sh -n).
/// </summary>
public partial class ServiceScriptsTests
{
    private static readonly string[] Actions = ["install", "grant", "revoke", "read", "upgrade", "rollback", "uninstall", "migrate"];
    private static readonly HostOs[] Systems = [HostOs.Windows, HostOs.Linux, HostOs.MacOS];

    public static TheoryData<string, HostOs> AllActionsAllOs()
    {
        var data = new TheoryData<string, HostOs>();
        foreach (var os in Systems)
        {
            foreach (var action in Actions)
            {
                data.Add(action, os);
            }
        }

        return data;
    }

    public static TheoryData<HostOs> AllOs() => new(Systems);

    public static TheoryData<string> ActionNames()
    {
        var data = new TheoryData<string>();
        foreach (var action in Actions)
        {
            data.Add(action);
        }

        return data;
    }

    private static string Script(string action, HostOs os) => ServiceScripts.For(action, os);

    // ---- no machine value -------------------------------------------------------------------

    [Theory, MemberData(nameof(AllActionsAllOs))]
    public void Script_holds_no_machine_value(string action, HostOs os)
    {
        var script = Script(action, os);

        Assert.DoesNotContain("someone", script, StringComparison.OrdinalIgnoreCase);
        // No drive path: Windows locations come from $env:ProgramFiles and $env:ProgramData.
        Assert.DoesNotMatch(new Regex(@"\b[A-Za-z]:[\\/]"), script);
        // No home folder of anyone.
        Assert.DoesNotMatch(new Regex(@"/home/\w|/Users/\w|\\Users\\\w", RegexOptions.IgnoreCase), script);
        // Nothing of this machine.
        foreach (var value in new[] { Environment.UserName, Environment.MachineName, Environment.UserDomainName })
        {
            if (value.Length >= 4 && !value.Equals("terroir", StringComparison.OrdinalIgnoreCase))
            {
                Assert.DoesNotContain(value, script, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Theory, MemberData(nameof(AllActionsAllOs))]
    public void Script_is_plain_ascii_with_unix_line_ends(string action, HostOs os)
    {
        var script = Script(action, os);

        // ASCII keeps Windows PowerShell 5.1 (which reads a BOM-less file as ANSI) and every shell
        // on the same text; it also rules out the em dash.
        Assert.All(script, c => Assert.True(c is '\n' or '\t' || (c >= ' ' && c < 0x7F), $"character U+{(int)c:X4} in the {action} script for {os}"));
        Assert.DoesNotContain('\r', script);
    }

    [Theory, MemberData(nameof(AllActionsAllOs))]
    public void Script_names_its_action_and_the_version(string action, HostOs os)
    {
        var script = Script(action, os);

        Assert.Contains($"terroir {ProductInfoVersion()}", script);
        Assert.Contains($"service script {action}", script);
    }

    [Theory, MemberData(nameof(AllActionsAllOs))]
    public void Script_stops_without_elevation(string action, HostOs os)
    {
        var script = Script(action, os);

        if (os == HostOs.Windows)
        {
            Assert.Contains("WindowsBuiltInRole]::Administrator", script);
            Assert.Contains("Assert-Elevated", script);
        }
        else
        {
            Assert.Contains("id -u", script);
            Assert.Contains("require_root", script);
        }
    }

    // ---- install -----------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllOs))]
    public void Install_checks_the_hash_before_copying(HostOs os)
    {
        foreach (var action in new[] { "install", "upgrade" })
        {
            var script = Script(action, os);
            var (check, copy) = os == HostOs.Windows
                ? ("Confirm-Sha256 -File $Binary -Sums $Sums", "Copy-Item -LiteralPath $Binary")
                : ("verify_sha256 \"$binary\" \"$sums\"", "cp \"$binary\"");

            var checkAt = script.IndexOf(check, StringComparison.Ordinal);
            var copyAt = script.IndexOf(copy, StringComparison.Ordinal);
            Assert.True(checkAt >= 0, $"{os} {action}: no hash check");
            Assert.True(copyAt >= 0, $"{os} {action}: no copy");
            Assert.True(checkAt < copyAt, $"{os} {action}: the copy comes before the hash check");
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Hash_check_reads_the_binary_line_of_the_sums_file(HostOs os)
    {
        var script = Script("install", os);

        // The line is found by the binary's file name, and a missing line or a different hash stops.
        Assert.Contains("no line for", script);
        Assert.Contains("SHA-256 mismatch", script);
        Assert.DoesNotContain("attestation verify", script);
        Assert.DoesNotContain("http://github", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Windows_install_registers_the_virtual_account()
    {
        var script = Script("install", HostOs.Windows);

        Assert.Contains(@"NT SERVICE\terroir", script);
        Assert.Contains("New-Service", script);
        Assert.Contains("[string]$StartupType = 'Automatic'", script);
        Assert.Contains("    Register-TerroirService -Layout $layout\n", PsFunction(script, "Install-Terroir"));
        Assert.Contains("serve --service", script);
        Assert.Contains("'failure', 'terroir'", script);   // recovery: restart on failure
        Assert.Contains("'failureflag', 'terroir', '1'", script);   // an error exit counts as a failure
        Assert.Contains("$env:ProgramFiles", script);
        Assert.Contains("$env:ProgramData", script);
    }

    [Fact]
    public void Windows_install_creates_the_event_log_source_and_uninstall_removes_it()
    {
        Assert.Contains("CreateEventSource('terroir', 'Application')", Script("install", HostOs.Windows));
        Assert.Contains("DeleteEventSource($Layout.Service)", Script("uninstall", HostOs.Windows));
        Assert.Contains("Service   = 'terroir'", Script("uninstall", HostOs.Windows));
    }

    [Fact]
    public void Windows_socket_folder_lets_the_service_create_and_the_user_connect()
    {
        var script = Script("install", HostOs.Windows);

        // The folder ACL (inherited by the socket file, which is what controls connect): the service
        // may create and remove files there, the named user may only open the files it inherits to,
        // never create one (so no session can squat the socket name before the service starts).
        Assert.Contains(@"terroir\run", script);
        Assert.Contains("${serviceAccount}:(OI)(CI)M", script);
        Assert.Contains(":(OI)(IO)(R,W)", script);
        Assert.Contains("/inheritance:r", script);
        Assert.Contains("/setowner", script);
    }

    [Fact]
    public void Windows_data_root_is_closed_to_users()
    {
        var script = Script("install", HostOs.Windows);

        var dataLine = Assert.Single(script.Split('\n'), l => l.Contains("Set-FolderAcl -Path $Layout.Data ", StringComparison.Ordinal));
        Assert.DoesNotContain("${users}", dataLine);
        Assert.Contains("${serviceAccount}:(OI)(CI)M", dataLine);
        Assert.Contains("${admins}", dataLine);
    }

    [Fact]
    public void Linux_install_writes_a_hardened_unit()
    {
        var script = Script("install", HostOs.Linux);

        Assert.Contains("Restart=on-failure", script);
        Assert.Contains("NoNewPrivileges=yes", script);
        Assert.Contains("ProtectSystem=strict", script);
        Assert.Contains("/run/terroir", script);
        Assert.Contains("ExecStart=/opt/terroir/terroir serve --service", script);
        Assert.Contains("User=terroir", script);
        Assert.Contains("  write_unit\n", script[script.IndexOf("terroir_install()", StringComparison.Ordinal)..]);
    }

    // ProtectSystem=strict makes the file system read-only for the service except ReadWritePaths. The
    // door claims a nonce by renaming it in the nonce folder and then deletes it: without that folder
    // in the list, every door call answers Untrusted (the critical finding of the final review).
    [Fact]
    public void Linux_unit_lets_the_service_write_exactly_its_data_socket_and_nonce_folders()
    {
        var script = Script("install", HostOs.Linux);
        var layout = InstallLayout.For(new FakeHost(HostOs.Linux, "/home/someone"));

        var line = Assert.Single(script.Split('\n'), l => l.StartsWith("ReadWritePaths=", StringComparison.Ordinal));
        Assert.Equal($"ReadWritePaths={layout.DataRoot} /run/terroir {layout.NonceDir}", line);
        Assert.Contains($"layout_nonce_dir={layout.NonceDir}", script);
    }

    // The unit was written only at install, so an install made before the door kept a unit that keeps
    // the nonce folder read-only. Upgrade rewrites it and has systemd read it before the switch
    // restarts the service.
    [Fact]
    public void Linux_upgrade_rewrites_the_unit_and_reloads_systemd_before_the_switch()
    {
        var script = Script("upgrade", HostOs.Linux);
        var body = script[script.IndexOf("terroir_upgrade()", StringComparison.Ordinal)..];

        var write = body.IndexOf("  write_unit\n", StringComparison.Ordinal);
        var reload = body.IndexOf("systemctl daemon-reload", StringComparison.Ordinal);
        var nonce = body.IndexOf("ensure_nonce_dir", StringComparison.Ordinal);
        var switchAt = body.IndexOf("switch_binary \"$layout_binary.new\"", StringComparison.Ordinal);
        Assert.True(nonce >= 0 && write > nonce, "upgrade writes the unit after the nonce folder exists");
        Assert.True(reload > write, "upgrade reloads systemd after writing the unit");
        Assert.True(switchAt > reload, "upgrade reloads systemd before the switch restarts the service");
        Assert.Contains("ReadWritePaths=/var/lib/terroir /run/terroir /etc/terroir/nonce", script);
        Assert.Contains("mv -f \"$layout_unit.new\" \"$layout_unit\"", script);
    }

    [Fact]
    public void Linux_unit_makes_the_socket_group_terroir_clients_mode_0660()
    {
        var script = Script("install", HostOs.Linux);

        Assert.Contains("RuntimeDirectory=terroir", script);
        Assert.Contains("RuntimeDirectoryMode=0750", script);
        Assert.Contains("Group=terroir-clients", script);
        Assert.Contains("UMask=0007", script);
        Assert.Contains("layout_clients=terroir-clients", script);
        Assert.Contains("usermod -a -G \"$layout_clients\" \"$user\"", script);
        Assert.Contains("useradd --system", script);
    }

    [Fact]
    public void MacOS_install_writes_a_launchd_daemon_with_logs_and_socket_group()
    {
        var script = Script("install", HostOs.MacOS);

        Assert.Contains("/Library/LaunchDaemons/", script);
        Assert.Contains("<key>KeepAlive</key>", script);
        Assert.Contains("<key>StandardOutPath</key>", script);
        Assert.Contains("<key>StandardErrorPath</key>", script);
        Assert.Contains("<key>UserName</key>", script);
        Assert.Contains("<string>_terroir</string>", script);
        Assert.Contains("<key>GroupName</key>", script);
        Assert.Contains("<string>_terroir-clients</string>", script);
        Assert.Contains("<key>Umask</key>", script);
        Assert.Contains("/var/run/terroir", script);
        Assert.Contains("untested", script);
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Install_layout_matches_the_install_layout(HostOs os)
    {
        var script = Script("install", os);

        if (os == HostOs.Windows)
        {
            foreach (var part in new[] { @"'terroir\terroir.exe'", @"'terroir\config\service.json'", @"'terroir\data'", @"'terroir\run\terroir.sock'" })
            {
                Assert.Contains(part, script);
            }

            return;
        }

        var layout = InstallLayout.For(new FakeHost(os, "/nowhere"));
        foreach (var path in new[] { layout.BinaryPath, layout.ConfigFile, layout.DataRoot, layout.SocketPath, layout.Account, layout.ClientsGroup! })
        {
            Assert.Contains(path, script);
        }
    }

    [Fact]
    public void Import_refuses_a_non_empty_target()
    {
        foreach (var os in Systems)
        {
            var script = Script("install", os);

            Assert.Contains("is not empty", script);
            Assert.Contains("audit", script);
            Assert.Contains("claims", script);
            Assert.Contains("control.json", script);
            Assert.Contains("control-log.jsonl", script);
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Install_writes_default_settings_adds_to_path_starts_and_runs_doctor(HostOs os)
    {
        var script = Script("install", os);

        Assert.Contains("\"mode\": \"shadow\"", script);
        Assert.Contains("27613", script);
        Assert.Contains("doctor", script);
        if (os == HostOs.Windows)
        {
            // The machine PATH, read and written unexpanded so %SystemRoot% entries stay as they are.
            Assert.Contains(@"HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", script);
            Assert.Contains("'DoNotExpandEnvironmentNames'", script);
            Assert.Contains("-Type ExpandString", script);
            Assert.Contains("Set-MachinePath -Entries ($entries + $Layout.BinaryDir)", script);
            Assert.Contains("\n    Add-BinaryToPath -Layout $layout\n", script);
            Assert.Contains("Start-Service", script);
        }
        else
        {
            Assert.Contains("/usr/local/bin/terroir", script);
        }
    }

    [Fact]
    public void Windows_install_takes_named_parameters_without_machine_defaults()
    {
        var script = Script("install", HostOs.Windows);

        Assert.Matches(new Regex(@"\[Parameter\(Mandatory\s*=\s*\$true\)\]\s*\[string\]\$Binary"), script);
        Assert.Matches(new Regex(@"\[Parameter\(Mandatory\s*=\s*\$true\)\]\s*\[string\]\$Sums"), script);
        Assert.Matches(new Regex(@"\[string\]\$Import\b"), script);
        Assert.Matches(new Regex(@"\[string\]\$User\b"), script);
        Assert.DoesNotMatch(new Regex(@"\$(Binary|Sums|Import|User)\s*="), script.Split("param(")[1].Split(")\n")[0]);
    }

    [Theory]
    [InlineData(HostOs.Linux)]
    [InlineData(HostOs.MacOS)]
    public void Posix_install_takes_named_options(HostOs os)
    {
        var script = Script("install", os);

        foreach (var option in new[] { "--binary)", "--sums)", "--import)", "--user)" })
        {
            Assert.Contains(option, script);
        }
    }

    // ---- grant and revoke ------------------------------------------------------------------

    [Theory, MemberData(nameof(AllOs))]
    public void Grant_gives_read_with_inheritance_then_registers_the_project(HostOs os)
    {
        var script = Script("grant", os);

        Assert.Contains(os == HostOs.Windows ? "'service', 'config', '--file'" : "service config --file", script);
        Assert.Contains("--add-project", script);
        Assert.Contains(os == HostOs.Windows ? "[string]$Path" : "--path)", script);
        AssertReadOnlyHelper(script, os);

        var grantAt = script.IndexOf(os == HostOs.Windows ? "Grant-Read -Path $root" : "grant_read \"$root\"", StringComparison.Ordinal);
        Assert.True(grantAt >= 0, $"{os}: grant does not give read access");
        Assert.True(grantAt < script.IndexOf("--add-project", StringComparison.Ordinal), "the Project is registered before access is granted (access must come first)");
    }

    // A Project the service already reads through its folder's own permissions (a D: drive's default
    // Users entry) needs no entry: the walk that writes one into every file takes minutes on a large
    // tree. The script asks the running service first, walks only when it cannot read (or when told
    // to), and still registers the Project after access exists.
    [Theory, MemberData(nameof(AllOs))]
    public void Grant_asks_the_service_before_walking_the_tree(HostOs os)
    {
        var script = Script("grant", os);
        var ask = os == HostOs.Windows ? "Test-ServiceReads -Layout $layout -Root $root" : "service_reads \"$root\"";
        var walk = os == HostOs.Windows ? "Grant-Read -Path $root" : "grant_read \"$root\"";

        var askAt = script.IndexOf(ask, StringComparison.Ordinal);
        var walkAt = script.IndexOf(walk, StringComparison.Ordinal);
        var registerAt = script.IndexOf("--add-project", StringComparison.Ordinal);
        Assert.True(askAt >= 0, $"{os}: grant does not ask the service whether it already reads the root");
        Assert.True(askAt < walkAt, $"{os}: the service is asked before the walk");
        Assert.True(walkAt < registerAt, $"{os}: access still comes before registration");
        // The question goes to the service's own check for this folder, through the nonce door
        // (terroir door access.check, which the script runs elevated); never curl on the tier-1 route,
        // which no longer answers a path outside the registered roots.
        Assert.Contains(os == HostOs.Windows ? "& $Layout.Binary door access.check --path $Root" : "\"$layout_binary\" door access.check --path \"$1\"", script);
        Assert.DoesNotContain("http://terroir/access", script);
        Assert.Contains("readable", script);
        // Only an answer about this folder counts: a service older than ?path= answers with its
        // registered Projects, whose "readable" must not be taken for this folder's.
        Assert.Contains(os == HostOs.Windows ? "Where-Object { $_.kind -eq 'path' }" : "grep -q '\"kind\":\"path\"[^}]*\"readable\":true'", script);
        // A switch forces the walk, for a subfolder with its own restrictive permissions.
        Assert.Contains(os == HostOs.Windows ? "[switch]$Force" : "--force)", script);
        Assert.Contains("no entry added", script);
    }

    // The nonce door's folder (design, slice (c) 2): only an elevated process may write it, and only
    // the service, administrators and SYSTEM (root) may list or read it. Install creates it and
    // upgrade corrects it, so an install made before the door gets the folder, and a folder with
    // wrong access is put right.
    [Theory, MemberData(nameof(AllOs))]
    public void Install_and_upgrade_set_the_nonce_folder(HostOs os)
    {
        var install = Script("install", os).Replace("\r", "");
        var upgrade = Script("upgrade", os).Replace("\r", "");
        var call = os == HostOs.Windows ? "Set-NonceFolder -Layout $layout\n" : "  ensure_nonce_dir\n";

        // Install sets it in a step it shares with migrate.
        Assert.Contains(call, install, os == HostOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Assert.Contains(os == HostOs.Windows ? "Set-ProgramAccess -Layout $layout\n" : "\n  make_folders\n", install);
        Assert.Contains(call, upgrade);
        // Upgrade puts it right before the new binary runs.
        Assert.True(upgrade.IndexOf(call, StringComparison.Ordinal) < upgrade.IndexOf(os == HostOs.Windows ? "Switch-Binary -Layout" : "switch_binary \"$layout_binary.new\"", StringComparison.Ordinal),
            $"{os}: the nonce folder is set before the binary is switched");
    }

    private static string Body(string script, string header)
    {
        var start = script.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no {header}");
        return script[start..script.IndexOf("\n}\n", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void Windows_nonce_folder_is_built_out_of_sight_with_its_final_access_and_renamed_into_place()
    {
        var script = Script("install", HostOs.Windows).Replace("\r", "");
        var set = Body(script, "function Set-NonceFolder");

        // Exactly the three entries, none for Users, no extra entry added after.
        Assert.Contains("Set-FolderAcl -Path $staged -Grants @(\"${admins}:(OI)(CI)F\", \"${system}:(OI)(CI)F\", \"${serviceAccount}:(OI)(CI)M\")", set);
        Assert.DoesNotContain("${users}", set);
        Assert.DoesNotContain("-Add", set);
        Assert.Contains(@"NonceDir  = Join-Path $env:ProgramData 'terroir\config\nonce'", script);
        // Staged under the install root (%ProgramData%\terroir), never under the configuration folder
        // (which hands Users read and list); and never reset or re-permissioned in place.
        Assert.Contains("$staged = Join-Path $Layout.Root \"nonce.new-$suffix\"", set);
        Assert.DoesNotContain("$Layout.ConfigDir", set);
        Assert.DoesNotContain("/reset", set);
        Assert.DoesNotContain("Set-FolderAcl -Path $path", set);
        Assert.DoesNotContain("Set-FolderAcl -Path $Layout.NonceDir", set);
        // Order: an exact folder is left alone; then the new one gets its access; then a wrong one is
        // moved aside; then the new one is moved into place.
        var right = set.IndexOf("Test-NonceFolderRight -Path $path", StringComparison.Ordinal);
        var acl = set.IndexOf("Set-FolderAcl -Path $staged", StringComparison.Ordinal);
        var aside = set.IndexOf("Move-Item -LiteralPath $path -Destination $aside", StringComparison.Ordinal);
        var place = set.IndexOf("Move-Item -LiteralPath $staged -Destination $path", StringComparison.Ordinal);
        Assert.True(right >= 0 && right < acl && acl < aside && aside < place, "order: check, build, aside, place");
        Assert.Contains("Assert-SafeTree -Path $path -AnyOwner", set);

        // The helper that sets the access drops what is inherited and sets the owner.
        var helper = Body(script, "function Set-FolderAcl");
        Assert.Contains("'/inheritance:r'", helper);
        Assert.Contains("'/setowner', $admins", helper);
        // The check that leaves a right folder alone asks for the exact entries and a protected list.
        var check = Body(script, "function Test-NonceFolderRight");
        Assert.Contains("AreAccessRulesProtected", check);
        Assert.Contains("ReparsePoint", check);
        Assert.Contains("2032127", check);
        Assert.Contains("197055", check);
    }

    [Theory]
    [InlineData(HostOs.Linux, "root", "terroir", "stat -c %U:%G:%a")]
    [InlineData(HostOs.MacOS, "wheel", "_terroir", "stat -f %Su:%Sg:%Lp")]
    public void Posix_nonce_folder_is_the_service_users_alone(HostOs os, string group, string account, string stat)
    {
        var script = Script("install", os).Replace("\r", "");
        var ensure = Body(script, "ensure_nonce_dir() {");

        // Made with mode 0700 from its first moment, then given to the service user, then renamed in.
        Assert.Contains("mkdir -m 0700 \"$nd_new\"", ensure);
        Assert.Contains("chown \"$layout_account\":" + group + " \"$nd_new\"", ensure);
        Assert.Contains("chmod 0700 \"$nd_new\"", ensure);
        Assert.Contains("mv \"$nd_new\" \"$layout_nonce_dir\"", ensure);
        // A wrong folder goes aside first, and is deleted after the new one stands.
        Assert.True(ensure.IndexOf("mv \"$layout_nonce_dir\" \"$nd_old\"", StringComparison.Ordinal) < ensure.IndexOf("mv \"$nd_new\" \"$layout_nonce_dir\"", StringComparison.Ordinal));
        Assert.True(ensure.IndexOf("mv \"$nd_new\" \"$layout_nonce_dir\"", StringComparison.Ordinal) < ensure.LastIndexOf("rm -rf \"$nd_old\"", StringComparison.Ordinal));
        // A link in its place is refused, not followed; a folder already exactly right is left alone.
        Assert.Contains("[ ! -L \"$layout_nonce_dir\" ]", ensure);
        Assert.Contains("if nonce_dir_right; then", ensure);
        Assert.Contains(stat + " \"$layout_nonce_dir\")\" = \"$layout_account:" + group + ":700\"", Body(script, "nonce_dir_right() {"));
        Assert.Contains("layout_account=" + account, script);
        // Never the clients group (every client user is in it), no group or other mode, no in-place chmod of the live folder.
        Assert.DoesNotContain("layout_clients", ensure);
        Assert.DoesNotMatch(new Regex(@"07[0-7][1-7]|0730|0770"), ensure);
        Assert.DoesNotContain("chmod 0700 \"$layout_nonce_dir\"", ensure);
    }

    // systemd refuses a sixth start within 10 s by default. Granting several Projects in a row and then
    // upgrading restarts the service more often than that, and a refused start leaves every hook
    // failing closed (seen in CI): each start the scripts ask for clears the limit first.
    [Fact]
    public void Linux_clears_the_start_limit_before_every_start()
    {
        var script = Script("upgrade", HostOs.Linux) + Script("grant", HostOs.Linux) + Script("rollback", HostOs.Linux);

        Assert.Contains("systemctl reset-failed terroir", script);
        foreach (Match start in Regex.Matches(script, @"systemctl (start|try-restart) terroir"))
        {
            var before = script[Math.Max(0, start.Index - 120)..start.Index];
            Assert.Contains("clear_start_limit", before);
        }
    }

    // The shared helper that gives the service read access to a folder: read only, inherited by what
    // is created later, with traverse on the folders above (Linux, macOS; Windows needs none).
    private static void AssertReadOnlyHelper(string script, HostOs os)
    {
        switch (os)
        {
            case HostOs.Windows:
                var line = Assert.Single(script.Split('\n'), l => l.Contains("'/grant', \"${serviceAccount}:", StringComparison.Ordinal));
                Assert.Contains("\"${serviceAccount}:(OI)(CI)RX\")", line);
                break;
            case HostOs.Linux:
                Assert.Contains("setfacl -m \"u:$layout_account:x\" \"$gr_dir\"", script);   // traverse on each parent
                Assert.Contains("setfacl -R -m \"u:$layout_account:rX\" \"$1\"", script);
                Assert.Contains("setfacl -d -m \"u:$layout_account:rX\"", script);   // default entries: files created later stay readable
                Assert.DoesNotMatch(new Regex(@"u:\$layout_account:r?w"), script);
                break;
            default:
                Assert.Contains("chmod +a \"user:$layout_account allow search\" \"$gr_dir\"", script);   // traverse on each parent
                Assert.Contains("file_inherit,directory_inherit", script);
                Assert.DoesNotMatch(new Regex(@"allow [^""]*(write|delete|append)"), script);
                break;
        }
    }

    // ---- the transcripts folder (design, section 1) ------------------------------------------

    [Theory, MemberData(nameof(AllOs))]
    public void Install_takes_a_transcripts_folder(HostOs os)
    {
        var script = Script("install", os);

        if (os == HostOs.Windows)
        {
            Assert.Matches(new Regex(@"param\((?:(?!\n\)).)*\[string\]\$Transcripts\n\)", RegexOptions.Singleline), script);
            Assert.Contains("[-Transcripts <folder>]", script);
        }
        else
        {
            Assert.Contains("--transcripts) [ \"$#\" -ge 2 ] || die \"--transcripts needs a value\"; transcripts=$2", script);
            Assert.Contains("[--transcripts <folder>]", script);
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Transcripts_default_to_the_users_claude_projects_found_at_run_time(HostOs os)
    {
        var script = Script("install", os);

        switch (os)
        {
            case HostOs.Windows:
                // From the -User account (or the one running the script), through its profile record.
                Assert.Contains("$sidValue = (New-Object Security.Principal.NTAccount($User))", script);
                Assert.Contains("Get-CimInstance -ClassName Win32_UserProfile -Filter \"SID='$sidValue'\"", script);
                Assert.Contains("$Transcripts = Join-Path $userProfile[0].LocalPath '.claude\\projects'", script);
                break;
            case HostOs.Linux:
                Assert.Contains("user_home=$(getent passwd \"$user\" | cut -d : -f 6)", script);
                Assert.Contains("transcripts=$user_home/.claude/projects", script);
                break;
            default:
                Assert.Contains("user_home=$(dscl . -read \"/Users/$user\" NFSHomeDirectory", script);
                Assert.Contains("transcripts=$user_home/.claude/projects", script);
                break;
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Install_grants_the_transcripts_read_only_and_goes_on_without_them(HostOs os)
    {
        var script = Script("install", os);

        AssertReadOnlyHelper(script, os);
        Assert.Contains(os == HostOs.Windows ? "Grant-Read -Path $Transcripts" : "grant_read \"$transcripts\"", script);
        Assert.Contains("transcripts.path", script);   // recorded, for uninstall
        // A missing folder is said, not fatal: usage import is a later increment.
        var missing = Assert.Single(script.Split('\n'), l => l.Contains("does not exist; transcripts not granted", StringComparison.Ordinal));
        Assert.Matches(new Regex(@"^\s*(Write-Host|say) "), missing);
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Uninstall_removes_the_transcripts_entries(HostOs os)
    {
        var script = Script("uninstall", os);

        Assert.Contains("transcripts.path", script);
        var removeAt = script.IndexOf(os == HostOs.Windows ? "Remove-ReadOrWarn -Path $granted" : "remove_read \"$granted\"", StringComparison.Ordinal);
        Assert.True(removeAt >= 0, $"{os}: uninstall leaves the transcripts entries");
        if (os == HostOs.Windows)
        {
            // While the service exists: its account name no longer resolves once it is deleted.
            Assert.True(removeAt < script.IndexOf("sc.exe @('delete', $Layout.Service)", StringComparison.Ordinal));
        }
        else
        {
            // Before the configuration folder, which holds the record, is removed.
            Assert.True(removeAt < script.IndexOf("rm -rf \"$layout_binary_dir\" \"$layout_config_dir\"", StringComparison.Ordinal));
        }
    }

    // A scratch folder where sessions keep scripts they run is read by the service, never registered
    // as a Project, and the service is not restarted for it (decision log, 2026-12-09).
    [Theory, MemberData(nameof(AllOs))]
    public void Read_gives_read_to_a_folder_and_registers_nothing(HostOs os)
    {
        var script = Script("read", os);

        AssertReadOnlyHelper(script, os);
        Assert.Contains(os == HostOs.Windows ? "Grant-Read -Path $folder" : "grant_read \"$folder\"", script);
        Assert.Contains(os == HostOs.Windows ? "Remove-Read -Path $folder" : "remove_read \"$folder\"", script);
        Assert.Contains(os == HostOs.Windows ? "Test-ServiceReads -Layout $layout -Root $folder" : "service_reads \"$folder\"", script);
        Assert.DoesNotContain("--add-project", script);
        Assert.DoesNotContain("--remove-project", script);
        Assert.DoesNotContain(os == HostOs.Windows ? "Restart-IfRunning -Layout" : "restart_if_running\n}", script);
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Revoke_unregisters_the_project_and_removes_access(HostOs os)
    {
        var script = Script("revoke", os);

        Assert.Contains("--remove-project", script);
        Assert.Contains(os switch
        {
            HostOs.Windows => "'/remove:g', $Account",
            HostOs.Linux => "setfacl -R -x",
            _ => "chmod -a",
        }, script);
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Writing_service_json_restores_its_owner_and_access(HostOs os)
    {
        // ServiceSettings.Save replaces the file by a rename, so the file takes the temp file's
        // owner and access; the scripts put them back after every write.
        foreach (var action in new[] { "install", "grant", "revoke" })
        {
            var script = Script(action, os);
            if (os == HostOs.Windows)
            {
                Assert.Contains("Protect-File -Path $layout.Config", script);
                Assert.Contains("/reset", script);
            }
            else
            {
                Assert.Contains("protect_config", script);
                Assert.Contains("chmod 0644", script);
                Assert.Contains("chown root:", script);
            }
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Grant_and_revoke_restart_a_running_service(HostOs os)
    {
        // The service reads the Project list at start.
        foreach (var action in new[] { "grant", "revoke" })
        {
            Assert.Contains(os switch
            {
                HostOs.Windows => "Restart-Service",
                HostOs.Linux => "systemctl try-restart terroir",
                _ => "launchctl kickstart -k",
            }, Script(action, os));
        }
    }

    // ---- upgrade, rollback, uninstall --------------------------------------------------------

    [Theory, MemberData(nameof(AllOs))]
    public void Upgrade_keeps_the_previous_binary_checks_health_and_puts_it_back_on_failure(HostOs os)
    {
        var script = Script("upgrade", os);

        Assert.Contains("terroir.previous", script);
        Assert.Contains("/health", script);
        Assert.Contains("--unix-socket", script);
        Assert.Contains("putting the previous binary back", script);
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Rollback_swaps_back_to_the_previous_binary(HostOs os)
    {
        var script = Script("rollback", os);

        Assert.Contains("terroir.previous", script);
        Assert.Contains("no previous binary", script);
        Assert.Contains("/health", script);
    }

    [Fact]
    public void Uninstall_keeps_data_unless_asked()
    {
        foreach (var os in Systems)
        {
            var script = Script("uninstall", os);

            Assert.Contains(os == HostOs.Windows ? "[switch]$RemoveData" : "--remove-data)", script);
            Assert.Contains("data kept in", script);
            Assert.Contains(os == HostOs.Windows ? "if ($RemoveData)" : "if [ \"$remove_data\" = yes ]", script);
        }
    }

    // ---- fix round 1: links planted in ProgramData, and the guarded swap -----------------------

    // The text of one PowerShell function of a script, from its "function X {" line to its closing
    // brace at column 0.
    private static string PsFunction(string script, string name)
    {
        var start = script.IndexOf($"function {name} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"no function {name}");
        var end = script.IndexOf("\n}\n", start, StringComparison.Ordinal);
        return script[start..(end + 3)];
    }

    [Fact]
    public void Windows_install_checks_owner_and_links_before_any_recursive_change()
    {
        var script = Script("install", HostOs.Windows);
        var install = PsFunction(script, "Install-Terroir");

        var firstCheck = install.IndexOf("Assert-SafeTree -Path $layout.Root", StringComparison.Ordinal);
        var binaryCheck = install.IndexOf("Assert-SafeTree -Path $layout.BinaryDir", StringComparison.Ordinal);
        var locked = install.IndexOf("Lock-Folder -Path $layout.Root", StringComparison.Ordinal);
        var secondCheck = install.IndexOf("Assert-SafeTree -Path $layout.Root", locked, StringComparison.Ordinal);
        var firstChange = install.IndexOf("Install-Binary -Layout $layout", StringComparison.Ordinal);
        var firstRecursive = install.IndexOf("Set-FolderAcl", StringComparison.Ordinal);
        Assert.True(binaryCheck >= 0 && firstCheck >= 0 && locked > firstCheck && secondCheck > locked, "check, lock, check again");
        Assert.Contains("New-Item -ItemType Directory -Force -Path $Layout.BinaryDir", PsFunction(script, "Install-Binary"));
        Assert.True(secondCheck < firstChange && secondCheck < firstRecursive, "the checks come before the first change and the first recursive pass");

        // The check: the owner by SID (Administrators, SYSTEM, TrustedInstaller), and no folder or
        // link reparse point anywhere, without walking into one.
        var check = PsFunction(script, "Assert-SafeTree");
        Assert.Contains(".GetOwner([Security.Principal.SecurityIdentifier])", PsFunction(script, "Get-OwnerSid"));
        Assert.Contains("Assert-TrustedOwner -Path $Path -Under $Path", check);
        Assert.Contains("Test-LinkOut -Item $item", check);
        Assert.Contains("$item.PSIsContainer -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)", check);
        Assert.Contains("'S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'", script);

        // The lock is not recursive, and drops what ProgramData passes down.
        var lockFunction = PsFunction(script, "Lock-Folder");
        Assert.DoesNotContain("'/t'", lockFunction);
        Assert.Contains("'/inheritance:r'", lockFunction);

        // Every recursive icacls pass comes after the tree check, and changes links themselves (/l).
        var setAcl = PsFunction(script, "Set-FolderAcl");
        Assert.True(setAcl.IndexOf("Assert-SafeTree -Path $Path", StringComparison.Ordinal) < setAcl.IndexOf("'/t'", StringComparison.Ordinal));
        foreach (var line in script.Split('\n').Where(l => l.Contains("'/t'", StringComparison.Ordinal)))
        {
            Assert.Contains("'/l'", line);
        }
    }

    [Fact]
    public void Windows_install_checks_the_import_source_for_links()
    {
        Assert.Contains("Assert-SafeTree -Path $Import -AnyOwner", PsFunction(Script("install", HostOs.Windows), "Install-Terroir"));
    }

    [Fact]
    public void Windows_uninstall_checks_links_before_deleting_anything()
    {
        var script = Script("uninstall", HostOs.Windows);
        var uninstall = PsFunction(script, "Uninstall-Terroir");

        Assert.Contains("$toDelete += $layout.Root", uninstall);
        var check = uninstall.IndexOf("Assert-SafeTree -Path $folder", StringComparison.Ordinal);
        Assert.True(check >= 0);
        Assert.True(check < uninstall.IndexOf("Unregister-Install -Layout $layout", StringComparison.Ordinal));
        Assert.Contains("sc.exe @('delete', $Layout.Service)", PsFunction(script, "Unregister-Install"));
        Assert.True(check < uninstall.IndexOf("Remove-Tree", StringComparison.Ordinal));
        Assert.Contains("Remove-Tree -Path $layout.Root", uninstall);
        Assert.DoesNotContain("-Recurse", uninstall);

        // The only recursive delete is Remove-Tree's, after its own check.
        var removeTree = PsFunction(script, "Remove-Tree");
        Assert.True(removeTree.IndexOf("Assert-SafeTree -Path $Path", StringComparison.Ordinal) < removeTree.IndexOf("Remove-Item", StringComparison.Ordinal));
        Assert.Single(script.Split('\n'), l => l.Contains("-Recurse -Force", StringComparison.Ordinal) && l.Contains("Remove-Item", StringComparison.Ordinal));
    }

    // The SID of a service's virtual account: S-1-5-80 and the SHA-1 of its upper-case name in
    // UTF-16LE, as five little-endian 32-bit numbers (the same rule gives TrustedInstaller's).
    private static string ServiceSid(string name)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.Unicode.GetBytes(name.ToUpperInvariant()));
        return "S-1-5-80-" + string.Join('-', Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Windows_tree_check_checks_every_item_owner_and_refuses_hard_links()
    {
        var script = Script("install", HostOs.Windows);
        var check = PsFunction(script, "Assert-SafeTree");

        // The owner of every walked item, not only the top folder's, unless -AnyOwner.
        Assert.Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", ServiceSid("TrustedInstaller"));
        Assert.Contains($"$serviceOwner = '{ServiceSid("terroir")}'", script);
        Assert.Contains("Assert-TrustedOwner -Path $item.FullName -Under $Path", check);
        var owner = PsFunction(script, "Assert-TrustedOwner");
        Assert.Contains("$trustedOwners + $serviceOwner", owner);

        // A file with more than one hard link: a recursive ACL pass would rewrite the other name's file.
        Assert.Contains("Test-HardLink -Item $item", check);
        var hardLink = PsFunction(script, "Test-HardLink");
        Assert.Contains("'HardLink'", hardLink);
    }

    public static TheoryData<string> TreeCases() => new(["owned by the user", "plain", "junction inside", "child owned by the user", "trusted owners", "hard link inside"]);

    // Assert-SafeTree run on its own (as the hash check is) on a folder under the test output:
    // a folder the user owns is refused unless -AnyOwner; a junction inside is refused; a hard link
    // inside is refused. A test cannot give a child another owner without elevation, so the owner
    // of each item is read through Get-OwnerSid, which the "child owned" and "trusted owners" cases
    // replace: every item reads as SYSTEM's, but the planted one as a user's.
    [PowerShellTheory, MemberData(nameof(TreeCases))]
    public void Windows_tree_check_refuses_a_foreign_owner_and_a_junction(string scenario)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var dir = Path.Combine(AppContext.BaseDirectory, "scripts-under-test", Guid.NewGuid().ToString("N")[..8]);
        var tree = Path.Combine(dir, "tree");
        Directory.CreateDirectory(Path.Combine(tree, "sub"));
        Directory.CreateDirectory(Path.Combine(dir, "elsewhere"));
        File.WriteAllText(Path.Combine(dir, "target.txt"), "x");
        File.WriteAllText(Path.Combine(tree, "sub", "planted.txt"), "x");
        var ownerOverride = "function Get-OwnerSid { param([string]$Path) if ($Path -like '*planted*') { 'S-1-5-21-1-2-3-1001' } else { 'S-1-5-18' } }\n";
        var setup = scenario switch
        {
            "junction inside" => $"New-Item -ItemType Junction -Path '{Path.Combine(tree, "sub", "link")}' -Target '{Path.Combine(dir, "elsewhere")}' | Out-Null\n",
            "hard link inside" => $"if (-not (Test-Path -LiteralPath '{Path.Combine(tree, "sub", "hard.txt")}')) {{ New-Item -ItemType HardLink -Path '{Path.Combine(tree, "sub", "hard.txt")}' -Target '{Path.Combine(dir, "target.txt")}' | Out-Null }}\n",
            "child owned by the user" => ownerOverride,
            "trusted owners" => ownerOverride.Replace("*planted*", "*nothing-matches*", StringComparison.Ordinal),
            _ => "",
        };
        var call = scenario is "owned by the user" or "child owned by the user" or "trusted owners"
            ? $"Assert-SafeTree -Path '{tree}'"
            : $"Assert-SafeTree -Path '{tree}' -AnyOwner";
        // The message is printed on one line: Windows PowerShell wraps an error record at the
        // console width.
        var script = WithoutLastLine(Script("rollback", HostOs.Windows)) + setup +
            $"try {{ {call}; [Console]::Out.WriteLine('tree ok') }} catch {{ [Console]::Out.WriteLine($_.Exception.Message); exit 1 }}\n";
        try
        {
            var runs = PowerShellTheoryAttribute.All
                .Select(shell => RunTool(shell, script, ".ps1", file => ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file]))
                .ToList();

            Assert.All(runs, run =>
            {
                var all = run.Stdout + run.Stderr;
                switch (scenario)
                {
                    case "plain":
                    case "trusted owners":
                        Assert.True(run.ExitCode == 0, all);
                        Assert.Contains("tree ok", all);
                        break;
                    case "owned by the user":
                        Assert.NotEqual(0, run.ExitCode);
                        Assert.Contains("not by Administrators, SYSTEM, TrustedInstaller or the terroir service", all);
                        break;
                    case "child owned by the user":
                        Assert.NotEqual(0, run.ExitCode);
                        Assert.Contains("planted.txt is owned by S-1-5-21-1-2-3-1001", all);
                        Assert.DoesNotContain("tree ok", all);
                        break;
                    case "hard link inside":
                        Assert.NotEqual(0, run.ExitCode);
                        Assert.Contains("hard.txt has more than one hard link", all);
                        Assert.DoesNotContain("tree ok", all);
                        break;
                    default:
                        Assert.NotEqual(0, run.ExitCode);
                        Assert.Contains("is a reparse point (junction or link) inside", all);
                        Assert.DoesNotContain("tree ok", all);
                        break;
                }
            });
        }
        finally
        {
            // A junction is removed as a link (Directory.Delete on it never enters the target).
            var link = Path.Combine(tree, "sub", "link");
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Swap_sits_inside_the_restore_block(HostOs os)
    {
        var script = Script("upgrade", os);

        if (os == HostOs.Windows)
        {
            var swap = PsFunction(script, "Switch-Binary");
            var tryAt = swap.IndexOf("    try {", StringComparison.Ordinal);
            var stopAt = swap.IndexOf("Stop-TerroirService", StringComparison.Ordinal);
            var firstMove = swap.IndexOf("Move-Item -LiteralPath $Layout.Binary -Destination $Layout.Previous", StringComparison.Ordinal);
            var secondMove = swap.IndexOf("Move-Item -LiteralPath $Incoming -Destination $Layout.Binary", StringComparison.Ordinal);
            var catchAt = swap.IndexOf("    catch {", StringComparison.Ordinal);
            Assert.True(tryAt >= 0 && tryAt < stopAt && stopAt < firstMove && firstMove < secondMove && secondMove < catchAt, "stop and both moves inside try");
            // The restore undoes only what was moved, then starts the service again.
            Assert.Contains("if ($moved -ge 2)", swap);
            Assert.Contains("if ($moved -ge 1)", swap);
            Assert.True(swap.LastIndexOf("Start-Service -Name terroir", StringComparison.Ordinal) > catchAt);
            return;
        }

        var stop = os == HostOs.Linux ? "systemctl stop terroir" : "service_stop";
        var guarded = Assert.Single(script.Split('\n'), l => l.StartsWith("  if " + stop + " && ", StringComparison.Ordinal));
        Assert.Contains("mv -f \"$layout_binary\" \"$layout_previous\" && sb_moved=1", guarded);
        Assert.Contains("mv -f \"$sb_incoming\" \"$layout_binary\" && sb_moved=2", guarded);
        Assert.Contains("[ \"$sb_version\" = \"$sb_expected\" ]; then", guarded);
        Assert.Contains("if [ \"$sb_moved\" -ge 2 ]; then", script);
        Assert.Contains("if [ \"$sb_moved\" -ge 1 ]; then", script);
    }

    [Fact]
    public void Windows_stop_treats_a_lingering_process_as_an_error()
    {
        var stop = PsFunction(Script("upgrade", HostOs.Windows), "Stop-TerroirService");

        Assert.Contains("-not $running.WaitForExit(30000)", stop);
        Assert.Contains("throw \"terroir: the service process $process did not exit within 30 seconds\"", stop);
        Assert.DoesNotContain("SilentlyContinue\n", stop.Replace("Get-Process -Id $process -ErrorAction SilentlyContinue", ""));
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Uninstall_unregisters_and_removes_binary_and_config(HostOs os)
    {
        var script = Script("uninstall", os);

        Assert.Contains(os switch
        {
            HostOs.Windows => "sc.exe @('delete', $Layout.Service)",
            HostOs.Linux => "systemctl disable --now \"$layout_service\"",
            _ => "launchctl bootout",
        }, script);
        if (os == HostOs.Windows)
        {
            Assert.Contains("Remove-Item", script);
        }
        else
        {
            Assert.Contains("rm -rf", script);
        }
    }

    // ---- the command ---------------------------------------------------------------------------

    [Fact]
    public void Unknown_action_is_a_usage_error()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["service", "script", "explode"], output, error, new FakeHost(HostOs.Linux, "/nowhere"));

        Assert.Equal(Program.Usage, code);
        Assert.Contains("explode", error.ToString());
        Assert.Equal("", output.ToString());
    }

    [Theory]
    [InlineData("service", "script")]
    [InlineData("service", "script", "install", "--os", "beos")]
    [InlineData("service", "script", "install", "--os")]
    [InlineData("service", "script", "install", "--extra")]
    public void Bad_script_invocations_are_usage_errors(params string[] args)
    {
        var error = new StringWriter();

        Assert.Equal(Program.Usage, Program.Run(args, new StringWriter(), error, new FakeHost(HostOs.Linux, "/nowhere")));
    }

    [Fact]
    public void For_refuses_an_unknown_action()
    {
        Assert.Throws<ArgumentException>(() => ServiceScripts.For("explode", HostOs.Linux));
    }

    [Theory]
    [InlineData(HostOs.Windows, "install", "Install-Terroir")]
    [InlineData(HostOs.Linux, "grant", "terroir_grant")]
    [InlineData(HostOs.MacOS, "uninstall", "terroir_uninstall")]
    public void The_command_prints_the_script_of_the_current_os(HostOs os, string action, string function)
    {
        var output = new StringWriter();

        var code = Program.Run(["service", "script", action], output, new StringWriter(), new FakeHost(os, "/nowhere"));

        Assert.Equal(Program.Ok, code);
        Assert.Equal(ServiceScripts.For(action, os), output.ToString());
        Assert.Contains(function, output.ToString());
    }

    [Theory]
    [InlineData("windows", HostOs.Windows)]
    [InlineData("linux", HostOs.Linux)]
    [InlineData("macos", HostOs.MacOS)]
    public void Os_option_picks_another_os(string name, HostOs os)
    {
        var output = new StringWriter();

        var code = Program.Run(["service", "script", "rollback", "--os", name], output, new StringWriter(), new FakeHost(HostOs.Linux, "/nowhere"));

        Assert.Equal(Program.Ok, code);
        Assert.Equal(ServiceScripts.For("rollback", os), output.ToString());
    }

    [Fact]
    public void Each_script_holds_only_its_own_action()
    {
        Assert.DoesNotContain("function Uninstall-Terroir", Script("install", HostOs.Windows));
        Assert.DoesNotContain("terroir_uninstall()", Script("install", HostOs.Linux));
        Assert.Contains("terroir_install()", Script("install", HostOs.Linux));
    }

    [Fact]
    public void Service_script_appears_in_help()
    {
        var output = new StringWriter();
        Program.Run(["help"], output, new StringWriter(), new FakeHost(HostOs.Linux, "/nowhere"));

        Assert.Contains("terroir service script <install|grant|revoke|read|upgrade|rollback|uninstall|migrate> [<Project root>] [--os windows|linux|macos]", output.ToString());
    }

    // ---- grant and revoke with the Project root filled in --------------------------------------
    // The grant hint (rule core.project-access, doctor) reads `terroir service script grant "<root>"`:
    // the command prints the script with that root as the default of -Path / --path.

    public static TheoryData<string, HostOs, string> FilledCases()
    {
        var data = new TheoryData<string, HostOs, string>();
        foreach (var action in new[] { "grant", "revoke" })
        {
            data.Add(action, HostOs.Windows, @"D:\work\example");
            data.Add(action, HostOs.Linux, "/home/someone/example");
            data.Add(action, HostOs.MacOS, "/Users/someone/example");
        }

        return data;
    }

    [Theory, MemberData(nameof(FilledCases))]
    public void Grant_and_revoke_print_the_script_with_the_project_root_filled_in(string action, HostOs os, string root)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["service", "script", action, root], output, error, new FakeHost(os, "/nowhere"));

        Assert.True(code == Program.Ok, error.ToString());
        var script = output.ToString();
        Assert.Equal(ServiceScripts.For(action, os, root), script);
        if (os == HostOs.Windows)
        {
            // The root is the default of -Path (a -Path given when run still wins), passed on by name.
            Assert.Contains($"[string]$Path = '{root}'", script);
            Assert.DoesNotContain("[Parameter(Mandatory = $true)][string]$Path", script[..script.IndexOf("function ", StringComparison.Ordinal)]);
            Assert.EndsWith($"$PSBoundParameters['Path'] = $Path\n{(action == "grant" ? "Grant-TerroirAccess" : "Revoke-TerroirAccess")} @PSBoundParameters\n", script);
        }
        else
        {
            Assert.EndsWith($"terroir_{action} --path '{root}' \"$@\"\n", script);
        }

        Assert.Contains($"# Filled in with the Project root {root}", script);
    }

    [Theory]
    [InlineData(HostOs.Windows, @"D:\work\it's", @"[string]$Path = 'D:\work\it''s'")]
    [InlineData(HostOs.Linux, "/home/someone/it's", @"terroir_grant --path '/home/someone/it'\''s' ""$@""")]
    // PowerShell also ends a single-quoted string at the typographic single quotes, legal in a file
    // name: each is doubled too, or a root could close the string and run code, elevated.
    [InlineData(HostOs.Windows, "D:\\work\\a\u2018b", "[string]$Path = 'D:\\work\\a\u2018\u2018b'")]
    [InlineData(HostOs.Windows, "D:\\work\\a\u2019b", "[string]$Path = 'D:\\work\\a\u2019\u2019b'")]
    [InlineData(HostOs.Windows, "D:\\work\\a\u201Ab", "[string]$Path = 'D:\\work\\a\u201A\u201Ab'")]
    [InlineData(HostOs.Windows, "D:\\work\\a\u201Bb", "[string]$Path = 'D:\\work\\a\u201B\u201Bb'")]
    public void A_quote_in_the_project_root_is_escaped(HostOs os, string root, string expected)
    {
        Assert.Contains(expected, ServiceScripts.For("grant", os, root));
    }

    public static TheoryData<string> QuotedRoots() => new(
    [
        @"D:\work\it's",
        "D:\\work\\a\u2018b",
        "D:\\work\\a\u2019b",
        "D:\\work\\a\u201Ab",
        "D:\\work\\a\u201Bb",
        "D:\\x\u2019 + $($env:USERNAME.Length) + \u2019",
        "D:\\x' + $($env:USERNAME.Length) + '",
    ]);

    // The filled-in -Path default must parse, in PowerShell 7 and Windows PowerShell 5.1, as one
    // string constant equal to the root: never an expression with a subexpression that would run.
    [PowerShellTheory, MemberData(nameof(QuotedRoots))]
    public void A_filled_in_root_parses_as_one_string_constant(string root)
    {
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(root));
        foreach (var shell in PowerShellTheoryAttribute.All)
        {
            var run = RunTool(shell, ServiceScripts.For("grant", HostOs.Windows, root), ".ps1", file =>
            [
                "-NoProfile", "-NonInteractive", "-Command",
                ("$text = [IO.File]::ReadAllText('FILE', [Text.Encoding]::UTF8); $t = $null; $e = $null; " +
                 "$ast = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$t, [ref]$e); " +
                 "if ($e.Count) { 'parse errors: ' + (($e | ForEach-Object { $_.Message }) -join '; '); exit 1 }; " +
                 "$p = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'Path' }; " +
                 "$d = $p.DefaultValue; " +
                 "if ($d -isnot [System.Management.Automation.Language.StringConstantExpressionAst]) { 'not a string constant: ' + $d.GetType().Name; exit 2 }; " +
                 "if ($p.Find({ param($n) $n -is [System.Management.Automation.Language.SubExpressionAst] }, $true)) { 'a subexpression'; exit 3 }; " +
                 "$want = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('B64')); " +
                 "if ($d.Value -cne $want) { 'value differs: ' + $d.Value; exit 4 }; exit 0").Replace("FILE", file, StringComparison.Ordinal).Replace("B64", b64, StringComparison.Ordinal),
            ]);

            Assert.True(run.ExitCode == 0, $"{Path.GetFileName(shell)}: exit {run.ExitCode}: {run.Stdout}{run.Stderr}");
        }
    }

    [Theory]
    [InlineData("service", "script", "install", "/home/someone/example")]
    [InlineData("service", "script", "grant", "/home/someone/a", "/home/someone/b")]
    [InlineData("service", "script", "grant", "relative/example")]
    [InlineData("service", "script", "grant", "/home/someone/new\nline")]
    [InlineData("service", "script", "grant", "/home/someone/example", "--os", "windows")]
    public void A_project_root_is_refused_where_it_cannot_be_filled_in(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(Program.Usage, Program.Run(args, output, error, new FakeHost(HostOs.Linux, "/nowhere")));
        Assert.Equal("", output.ToString());
        Assert.NotEqual("", error.ToString());
    }

    [Fact]
    public void A_windows_root_is_filled_in_for_windows()
    {
        var output = new StringWriter();

        var code = Program.Run(["service", "script", "grant", @"\\server\share\example", "--os", "windows"], output, new StringWriter(), new FakeHost(HostOs.Linux, "/nowhere"));

        Assert.Equal(Program.Ok, code);
        Assert.Contains(@"[string]$Path = '\\server\share\example'", output.ToString());
    }

    [PowerShellTheory]
    [InlineData("grant")]
    [InlineData("revoke")]
    public void A_filled_in_windows_script_parses_in_powershell(string action)
    {
        foreach (var shell in PowerShellTheoryAttribute.All)
        {
            var errors = RunTool(shell, ServiceScripts.For(action, HostOs.Windows, @"D:\work\it's\example"), ".ps1", file =>
            [
                "-NoProfile", "-NonInteractive", "-Command",
                $"$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{file}', [ref]$t, [ref]$e); " +
                "$e | ForEach-Object { \"$($_.Extent.StartLineNumber): $($_.Message)\" }; exit $e.Count",
            ]);

            Assert.True(errors.ExitCode == 0, $"{action} ({Path.GetFileName(shell)}): {errors.Stdout}{errors.Stderr}");
        }
    }

    [BashTheory]
    [InlineData("grant")]
    [InlineData("revoke")]
    public void A_filled_in_posix_script_parses_in_sh(string action)
    {
        foreach (var os in new[] { HostOs.Linux, HostOs.MacOS })
        {
            var result = RunTool(BashFactAttribute.Bash!, ServiceScripts.For(action, os, "/home/someone/it's"), ".sh", file => ["--posix", "-n", file]);
            Assert.True(result.ExitCode == 0, $"{os} {action}: {result.Stderr}");
        }
    }

    [Fact]
    public void Windows_functions_take_the_common_parameters_they_are_passed()
    {
        // The script passes @PSBoundParameters on, -Verbose included: its function must accept them.
        foreach (var action in Actions)
        {
            Assert.Equal(2, Regex.Matches(Script(action, HostOs.Windows), Regex.Escape("[CmdletBinding()]")).Count);
        }
    }

    // ---- the hash check, run on its own --------------------------------------------------------
    // Only the helper runs, from the rollback script (it takes no parameter): its last line, the call
    // to its action, is cut off, and the top level above it only sets options and variables.

    public static TheoryData<string> HashCases() => new(["match", "mismatch", "no line"]);

    [PowerShellTheory, MemberData(nameof(HashCases))]
    public void Windows_hash_check_reads_the_line_of_the_binary(string scenario)
    {
        var (binary, sums) = HashFixture(scenario);
        var script = WithoutLastLine(Script("rollback", HostOs.Windows)) +
            $"Confirm-Sha256 -File '{binary}' -Sums '{sums}'\n";

        var runs = PowerShellTheoryAttribute.All
            .Select(shell => RunTool(shell, script, ".ps1", file => ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file]))
            .ToList();
        Directory.Delete(Path.GetDirectoryName(binary)!, recursive: true);

        Assert.All(runs, run => AssertHashOutcome(scenario, run));
    }

    [BashTheory, MemberData(nameof(HashCases))]
    public void Linux_hash_check_reads_the_line_of_the_binary(string scenario)
    {
        var (binary, sums) = HashFixture(scenario);
        var script = WithoutLastLine(Script("rollback", HostOs.Linux)) +
            $"verify_sha256 '{binary.Replace('\\', '/')}' '{sums.Replace('\\', '/')}'\n";

        var run = RunTool(BashFactAttribute.Bash!, script, ".sh", file => ["--posix", file]);
        Directory.Delete(Path.GetDirectoryName(binary)!, recursive: true);

        AssertHashOutcome(scenario, run);
    }

    private static void AssertHashOutcome(string scenario, ToolRun run)
    {
        var all = run.Stdout + run.Stderr;
        switch (scenario)
        {
            case "match":
                Assert.True(run.ExitCode == 0, all);
                Assert.Contains("matches", all);
                break;
            case "mismatch":
                Assert.NotEqual(0, run.ExitCode);
                Assert.Contains("SHA-256 mismatch", all);
                break;
            default:
                Assert.NotEqual(0, run.ExitCode);
                Assert.Contains("no line for terroir-9.9.9-test.exe", all);
                break;
        }
    }

    // A binary, and a SHA256SUMS in sha256sum's format with CRLF line ends (saved on Windows): a line
    // for another file first, then the binary's (binary mode, '*') unless the scenario drops it.
    private static (string Binary, string Sums) HashFixture(string scenario)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "scripts-under-test", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var binary = Path.Combine(dir, "terroir-9.9.9-test.exe");
        File.WriteAllText(binary, "not really a binary\n");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(binary)));
        if (scenario == "mismatch")
        {
            hash = new string('0', 64);
        }

        var sums = Path.Combine(dir, "SHA256SUMS");
        var lines = $"{new string('a', 64)}  terroir-9.9.9-other.exe\r\n";
        if (scenario != "no line")
        {
            lines += $"{hash.ToUpperInvariant()} *terroir-9.9.9-test.exe\r\n";
        }

        File.WriteAllText(sums, lines);
        return (binary, sums);
    }

    private static string WithoutLastLine(string script)
    {
        var trimmed = script.TrimEnd('\n');
        return trimmed[..(trimmed.LastIndexOf('\n') + 1)];
    }

    // ---- syntax --------------------------------------------------------------------------------

    [PowerShellTheory, MemberData(nameof(ActionNames))]
    public void Windows_script_parses_in_powershell(string action)
    {
        // PowerShell 7 and, on Windows, Windows PowerShell 5.1: the script is for both.
        foreach (var shell in PowerShellTheoryAttribute.All)
        {
            var errors = RunTool(shell, Script(action, HostOs.Windows), ".ps1", file =>
            [
                "-NoProfile", "-NonInteractive", "-Command",
                $"$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{file}', [ref]$t, [ref]$e); " +
                "$e | ForEach-Object { \"$($_.Extent.StartLineNumber): $($_.Message)\" }; exit $e.Count",
            ]);

            Assert.True(errors.ExitCode == 0, $"{action} ({Path.GetFileName(shell)}): {errors.Stdout}{errors.Stderr}");
        }
    }

    [BashTheory, MemberData(nameof(ActionNames))]
    public void Posix_scripts_parse_in_bash_and_sh(string action)
    {
        foreach (var os in new[] { HostOs.Linux, HostOs.MacOS })
        {
            foreach (var mode in new[] { "bash", "sh" })
            {
                var result = RunTool(BashFactAttribute.Bash!, Script(action, os), ".sh", file =>
                    mode == "bash" ? ["-n", file] : ["--posix", "-n", file]);

                Assert.True(result.ExitCode == 0, $"{os} {action} ({mode} -n): {result.Stderr}");
            }
        }
    }

    [BashFact]
    public void Posix_scripts_parse_in_sh_when_present()
    {
        var sh = OperatingSystem.IsWindows() ? Path.Combine(Path.GetDirectoryName(BashFactAttribute.Bash!)!, "sh.exe") : "/bin/sh";
        if (!File.Exists(sh))
        {
            return;
        }

        foreach (var os in new[] { HostOs.Linux, HostOs.MacOS })
        {
            foreach (var action in Actions)
            {
                var result = RunTool(sh, Script(action, os), ".sh", file => ["-n", file]);
                Assert.True(result.ExitCode == 0, $"{os} {action} (sh -n): {result.Stderr}");
            }
        }
    }

    private sealed record ToolRun(int ExitCode, string Stdout, string Stderr);

    // Writes the script to a file under the test output (never %TEMP%-sensitive, never run) and
    // runs a syntax-only tool on it.
    private static ToolRun RunTool(string tool, string script, string extension, Func<string, string[]> args)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "scripts-under-test");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + extension);
        File.WriteAllText(file, script);
        try
        {
            var path = extension == ".sh" ? file.Replace('\\', '/') : file;
            var start = new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args(path))
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail($"{tool} did not exit within 60 seconds");
            }

            return new ToolRun(process.ExitCode, stdout.Result, stderr.Result);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string ProductInfoVersion() => Terroir.Core.ProductInfo.Version;
}

/// <summary>A theory that needs bash (see <see cref="BashFactAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BashTheoryAttribute : TheoryAttribute
{
    public BashTheoryAttribute()
    {
        if (BashFactAttribute.Bash is null)
        {
            Skip = "bash not found";
        }
    }
}

/// <summary>
/// A theory that needs PowerShell to parse a script: pwsh on PATH, else Windows PowerShell.
/// Skipped, with the reason shown, only on a machine with neither.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PowerShellTheoryAttribute : TheoryAttribute
{
    /// <summary>Every PowerShell found, pwsh first.</summary>
    public static readonly string[] All = FindAll();

    public static readonly string? Shell = All.FirstOrDefault();

    public PowerShellTheoryAttribute()
    {
        if (Shell is null)
        {
            Skip = "neither pwsh nor Windows PowerShell found";
        }
    }

    private static string[] FindAll()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : ["pwsh"];
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return names
            .Select(n => path.Select(d => Path.Combine(d, n)).FirstOrDefault(File.Exists))
            .OfType<string>()
            .ToArray();
    }
}
