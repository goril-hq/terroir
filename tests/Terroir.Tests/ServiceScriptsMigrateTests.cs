using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The migrate action, from the service of the name before to terroir. The script itself is never
/// run here: single functions are, taken from it without its last line (the call), on folders under
/// the test output, with every command that reaches the system (services, accounts, access lists)
/// replaced. The service names of the PowerShell runs are made up, so a command that was forgotten
/// finds nothing. The real run is CI's service-install job.
/// </summary>
public partial class ServiceScriptsTests
{
    private static string ShFunction(string script, string name)
    {
        var start = script.IndexOf($"\n{name}() {{\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"no function {name}");
        return script[start..(script.IndexOf("\n}\n", start, StringComparison.Ordinal) + 3)];
    }

    // A host may wrap a warning at the width of its console, at a space it keeps: a longer path moves the wrap.
    private static string Unwrapped(string text) => text.Replace(" \n", " ");

    private static void InOrder(string text, params string[] parts)
    {
        var at = 0;
        foreach (var part in parts)
        {
            var next = text.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(next >= 0, $"'{part}' is missing, or before what should come first, in:\n{text}");
            at = next + part.Length;
        }
    }

    // ---- the text ---------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_refuses_a_terroir_folder_without_the_marker(HostOs os)
    {
        var script = Script("migrate", os);

        Assert.Contains("migrated-from-apdlc", script);
        if (os == HostOs.Windows)
        {
            // Who made a folder is checked before the marker in it is looked at.
            InOrder(PsFunction(script, "Get-MigrationStage"), "Assert-ClosedLayout -Layout $Layout", "no run of this script left them", "Read-Stage");
        }
        else
        {
            InOrder(ShFunction(script, "migration_stage"), "check_layout", "left by no run of this script", "read_stage");
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_checks_health_before_it_removes_the_old_service(HostOs os)
    {
        var script = Script("migrate", os);

        if (os == HostOs.Windows)
        {
            InOrder(PsFunction(script, "Invoke-Migration"), "Get-MigrationPlan", "Install-FromLegacy", "Start-Migrated", "-Stage 'healthy'", "Complete-Migration");
            InOrder(PsFunction(script, "Move-ApdlcToTerroir"), "Invoke-Guarded", "doctor");
            Assert.Contains("Confirm-Migrated", PsFunction(script, "Start-Migrated"));
            Assert.Contains("'door', 'control.read'", PsFunction(script, "Confirm-Migrated"));
        }
        else
        {
            InOrder(ShFunction(script, "terroir_migrate"), "    none)", "make_plan", "install_from_legacy", "start_migrated", "write_stage healthy", "complete_migration", "doctor");
            Assert.Contains("confirm_migrated", ShFunction(script, "start_migrated"));
            Assert.Contains("door control.read", ShFunction(script, "confirm_migrated"));
        }
    }

    // Once terroir may have run, its data root is the live one: neither a stop of apdlc nor a copy.
    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_rerun_after_the_copy_skips_the_stop_and_the_copy(HostOs os)
    {
        var script = Script("migrate", os);
        var body = os == HostOs.Windows ? PsFunction(script, "Invoke-Migration") : ShFunction(script, "terroir_migrate");
        var start = body.IndexOf(os == HostOs.Windows ? "elseif ($stage -eq 'started')" : "    started)", StringComparison.Ordinal);
        var end = body.IndexOf(os == HostOs.Windows ? "    else {" : "    none)", start, StringComparison.Ordinal);
        var resume = body[start..end];

        Assert.Contains(os == HostOs.Windows ? "Start-Migrated" : "start_migrated", resume);
        Assert.Contains(os == HostOs.Windows ? "Assert-AuditCarried" : "check_audit_carried", resume);
        foreach (var step in new[] { "Install-FromLegacy", "Copy-DataRoot", "Stop-TerroirService", "install_from_legacy", "copy_data", "stop_service" })
        {
            Assert.DoesNotContain(step, resume);
        }
    }

    // The old data root is renamed; what deletes a data root is reached only for terroir's own copy
    // that never ran.
    // Without a scope the uninstall fails for a Project's install, and an updated clone still registered
    // as apdlc is not added again: the marketplace goes first, and "." is no source for Claude Code.
    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_ends_with_the_plugin_steps_in_an_order_that_works(HostOs os)
    {
        var script = Script("migrate", os);

        InOrder(script,
            "in each Project: claude plugin uninstall apdlc-core --scope project",
            "claude plugin marketplace remove apdlc, then update your clone of the repository and, in it, claude plugin marketplace add ./",
            "in each Project: claude plugin install terroir-core@terroir --scope project",
            "open no session there before claude plugin list shows terroir-core enabled");
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_never_deletes_the_old_data_root(HostOs os)
    {
        var script = Script("migrate", os);

        if (os == HostOs.Windows)
        {
            Assert.Contains("Remove-Side -Layout $Old -Projects $projects -DataTo $aside", PsFunction(script, "Complete-Migration"));
            Assert.Contains("Get-AsidePath -Layout $Old -What 'migrated'", PsFunction(script, "Complete-Migration"));
            Assert.DoesNotContain("$Old.Data", string.Join('\n', script.Split('\n').Where(l => l.Contains("Remove", StringComparison.Ordinal))));
        }
        else
        {
            InOrder(ShFunction(script, "complete_migration"), "migrated)", "legacy take_away \"$mg_staging/old.projects\" \"$cp_aside\"");
            Assert.DoesNotContain("$mg_old_data", string.Join('\n', script.Split('\n').Where(l => l.Contains("rm ", StringComparison.Ordinal))));
        }
    }

    [Theory, MemberData(nameof(AllOs))]
    public void Migrate_shares_the_steps_of_install_and_uninstall(HostOs os)
    {
        var migrate = Script("migrate", os);
        var shared = os == HostOs.Windows
            ? new[] { ("install", "function Set-ProgramAccess"), ("install", "function Set-DataAndRunAccess"), ("uninstall", "function Unregister-Install") }
            : [("install", "\nmake_folders() {"), ("install", "\nprotect_data() {"), ("uninstall", "\nunregister_install() {")];

        foreach (var (action, function) in shared)
        {
            Assert.Contains(function, migrate);
            Assert.Contains(function, Script(action, os));
        }

        // The names before the rename are in the migrate script alone.
        foreach (var action in Actions.Where(a => a != "migrate"))
        {
            Assert.DoesNotContain("legacy_layout", Script(action, os));
            Assert.DoesNotContain("Get-LegacyLayout", Script(action, os));
        }
    }

    [Fact]
    public void Migrate_names_the_account_of_the_old_windows_service()
    {
        Assert.Contains($"$legacyOwner = '{ServiceSid("apdlc")}'", Script("migrate", HostOs.Windows));
    }

    // ---- POSIX: the functions of the Linux script on a made-up machine -------------------------

    // Everything below $root; the state of the system is files there: run.<service> (it runs),
    // enabled.<service>, account.<name>, group.<name>. FAIL names the step that fails.
    private const string LinuxMachine = """
        root=$1
        FAIL=${2:-}
        layout_binary_dir=$root/opt/terroir; layout_binary=$layout_binary_dir/terroir
        layout_config_dir=$root/etc/terroir; layout_config=$layout_config_dir/service.json
        layout_nonce_dir=$layout_config_dir/nonce; layout_transcripts_record=$layout_config_dir/transcripts.path
        layout_data=$root/var/terroir; layout_run=$root/run/terroir; layout_socket=$layout_run/terroir.sock
        layout_unit=$root/unit/terroir.service; layout_link=$root/bin/terroir
        legacy_layout() {
          layout_service=apdlc; layout_account=apdlc; layout_clients=apdlc-clients
          layout_binary_dir=$root/opt/apdlc; layout_binary=$layout_binary_dir/apdlc
          layout_config_dir=$root/etc/apdlc; layout_config=$layout_config_dir/service.json
          layout_transcripts_record=$layout_config_dir/transcripts.path
          layout_data=$root/var/apdlc; layout_run=$root/run/apdlc; layout_socket=$layout_run/apdlc.sock
          layout_unit=$root/unit/apdlc.service; layout_link=$root/bin/apdlc
        }
        sleep() { :; }
        pgrep() { return 1; }
        sync() { :; }
        # Modes mean nothing in this folder on Windows, where mkdir -m may be refused.
        mkdir() { [ "$1" != -m ] || shift 2; command mkdir "$@"; }
        chown() { :; }
        setfacl() { :; }
        getfacl() { :; }
        ln() { :; }
        usermod() { :; }
        userdel() { rm -f "$root/account.$1" "$root/group.$1"; }
        groupdel() { rm -f "$root/group.$1"; }
        groupadd() { touch "$root/group.$2"; }
        useradd() { for last in "$@"; do :; done; [ "$FAIL" != useradd ] || return 9; touch "$root/account.$last" "$root/group.$last"; }
        getent() { [ -f "$root/group.$2" ] && echo "$2:x:900:someone"; }
        id() { [ "$#" -eq 2 ] || { command id "$@"; return; }; [ "$2" = root ] || [ -f "$root/account.$2" ] || return 1; command id -u; }
        stat() { case "$2" in %u) echo "${OWNER:-0}" ;; %a) echo "${MODE:-755}" ;; %d) echo 1 ;; %U:%G:%a) echo terroir:root:700 ;; esac; }
        install() {
          while [ "$#" -gt 0 ]; do
            case "$1" in -d) shift ;; -o | -g | -m) shift 2 ;; *) mkdir -p "$1"; shift ;; esac
          done
        }
        cmp() { [ "$FAIL" != copy ] || return 1; command cmp "$@"; }
        systemctl() {
          echo "systemctl $*" >> "$root/calls"
          for name in "$@"; do :; done
          case "$1 ${2:-}" in
            "is-active --quiet") [ -f "$root/run.$name" ] ;;
            "enable --now") touch "$root/enabled.$name"; [ "$FAIL" != "start $name" ] || return 1; touch "$root/run.$name" ;;
            "disable --now") rm -f "$root/enabled.$name" "$root/run.$name" ;;
            "enable $name") touch "$root/enabled.$name" ;;
            "disable $name") rm -f "$root/enabled.$name" ;;
            "start $name") [ "$FAIL2" != "start $name" ] || return 1; touch "$root/run.$name" ;;
            "stop $name") rm -f "$root/run.$name" ;;
            "cat $name") cat "$root/unit/$name.service" 2>/dev/null ;;
          esac
        }
        # A service answers with the state of its own data root, as the real one does.
        curl() {
          for arg in "$@"; do case "$arg" in *.sock) socket=$arg ;; esac; done
          name=$(basename "$socket" .sock)
          [ -f "$root/run.$name" ] || return 7
          version=0.4.0
          [ "$FAIL" != version ] || [ "$name" = apdlc ] || version=0.3.9
          printf '{"status":"ok","product":"%s","version":"%s","install":"service","mode":"shadow","kill":"%s","revoked":2,"secrets":1}\n' "$name" "$version" "$(cat "$root/var/$name/control.json")"
        }
        FAIL2=${3:-}
        mkdir -p "$root/opt/apdlc" "$root/etc/apdlc" "$root/var/apdlc/audit/2026" "$root/run/apdlc" "$root/unit" "$root/bin" "$root/staging"
        echo '{ "socket": null, "projects": [] }' > "$root/etc/apdlc/service.json"
        echo old > "$root/opt/apdlc/apdlc"
        echo "ExecStart=$root/opt/apdlc/apdlc serve --service" > "$root/unit/apdlc.service"
        echo '{"seq":1}' > "$root/var/apdlc/audit/2026/a.jsonl"
        printf all > "$root/var/apdlc/control.json"
        echo x > "$root/var/apdlc/control.kill.1"
        echo secret > "$root/var/apdlc/secrets.json"
        touch "$root/run.apdlc" "$root/enabled.apdlc" "$root/account.apdlc" "$root/group.apdlc" "$root/group.apdlc-clients"
        cat > "$root/terroir-new" <<'PROGRAM'
        #!/bin/sh
        case "$1 $2" in
          "version ") echo "terroir 0.4.0" ;;
          "door "*) [ ! -f "$(dirname "$0")/../../door.closed" ] || exit 1; echo '{}' ;;
          "service config") while [ "$#" -gt 0 ]; do case "$1" in --from) from=$2 ;; --file) to=$2 ;; esac; shift; done; cp "$from" "$to"; echo "port 27613"; echo default-socket ;;
        esac
        PROGRAM
        chmod +x "$root/terroir-new"
        (cd "$root" && sha256sum terroir-new | sed 's/ \*/  /' > SUMS)
        mg_staging=$root/staging; mg_program=$root/terroir-new; mg_sums=$root/SUMS; mg_clients=someone; mg_transcripts=
        mg_old_data=$root/var/apdlc; mg_expected=0.4.0; mg_phase=checking
        cp "$root/etc/apdlc/service.json" "$mg_staging/new.json"; : > "$mg_staging/new.settings"
        [ "$FAIL" != door ] || touch "$root/door.closed"
        [ "$FAIL" != binary ] || echo changed >> "$mg_program"
        show() { [ ! -e "$root/$1" ] || echo "HAS $1"; }

        """;

    // dash where it is (the sh of Debian and Ubuntu, also in Git for Windows), else bash as a POSIX shell.
    private static readonly string? Dash = OperatingSystem.IsWindows()
        ? BashFactAttribute.Bash is { } bash ? new[] { Path.Combine(Path.GetDirectoryName(bash)!, "dash.exe"), Path.Combine(Path.GetDirectoryName(bash)!, "..", "usr", "bin", "dash.exe") }.FirstOrDefault(File.Exists) : null
        : new[] { "/bin/dash", "/usr/bin/dash" }.FirstOrDefault(File.Exists);

    private static string PosixShell => Dash ?? BashFactAttribute.Bash!;

    private static string[] ShellArgs => Dash is null ? ["--posix"] : [];

    // Runs functions of the Linux migrate script on that machine and gives back the folder and output.
    private static void OnLinuxMachine(string body, Action<string, ToolRun> check, string fail = "", string failOld = "", HostOs os = HostOs.Linux)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "scripts-under-test", "m" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            var script = WithoutLastLine(Script("migrate", os)) + LinuxMachine.Replace("\r", "") + body.Replace("\r", "") + "\n";
            check(root, RunTool(PosixShell, script, ".sh", file => [.. ShellArgs, file, root.Replace('\\', '/'), fail, failOld]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool Has(string root, string path) => Path.Exists(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));

    private static string[] SetAside(string root, string pattern) => Directory.GetDirectories(Path.Combine(root, "var"), pattern);

    private const string Migrate = """
        trap migrate_exit EXIT
        mg_before=$(wait_answer "$root/run/apdlc/apdlc.sock")
        mg_phase=guarded
        install_from_legacy
        : > "$mg_staging/projects"
        echo "STAGE $(read_stage)"; show run.apdlc; show enabled.apdlc; show run.terroir
        start_migrated "$layout_socket" "$mg_expected" "$mg_before" "$mg_staging/projects"
        write_stage healthy
        """;

    [BashFact]
    public void Linux_migration_carries_everything_and_keeps_the_old_data_renamed()
    {
        OnLinuxMachine(Migrate + """

            mg_phase=completing
            complete_migration
            mg_phase=finished
            """, (root, run) =>
        {
            Assert.True(run.ExitCode == 0, run.Stdout + run.Stderr);
            // Between the copy and the start: handed over, nothing running, the old one not enabled.
            Assert.Contains("STAGE started", run.Stdout);
            Assert.DoesNotContain("HAS ", run.Stdout);

            var kept = Assert.Single(SetAside(root, "apdlc.migrated-*"));
            Assert.Matches(@"apdlc\.migrated-\d{8}T\d{6}Z$", kept);
            foreach (var data in new[] { Path.Combine(root, "var", "terroir"), kept })
            {
                Assert.Equal("{\"seq\":1}\n", File.ReadAllText(Path.Combine(data, "audit", "2026", "a.jsonl")));
                Assert.Equal("all", File.ReadAllText(Path.Combine(data, "control.json")));
                Assert.True(File.Exists(Path.Combine(data, "control.kill.1")));
                Assert.Equal("secret\n", File.ReadAllText(Path.Combine(data, "secrets.json")));
            }

            Assert.Equal("done\n", File.ReadAllText(Path.Combine(root, "etc", "terroir", "migrated-from-apdlc")));
            Assert.All(["run.terroir", "enabled.terroir", "account.terroir"], p => Assert.True(Has(root, p), p));
            Assert.All(["run.apdlc", "enabled.apdlc", "account.apdlc", "group.apdlc-clients", "opt/apdlc", "etc/apdlc", "var/apdlc", "unit/apdlc.service"],
                p => Assert.False(Has(root, p), p));
        });
    }

    // Whatever step fails: apdlc runs and is enabled again with its data as it was, terroir is gone,
    // and only a data root terroir may have written to is set aside instead of deleted.
    [BashTheory]
    [InlineData("useradd", false)]
    [InlineData("binary", false)]
    [InlineData("copy", false)]
    [InlineData("start terroir", true)]
    [InlineData("version", true)]
    [InlineData("door", true)]
    public void Linux_migration_goes_back_when_a_step_fails(string step, bool mayHaveRun)
    {
        OnLinuxMachine(Migrate, (root, run) =>
        {
            Assert.True(run.ExitCode != 0, run.Stdout + run.Stderr);
            Assert.Contains("the migration failed (above) and apdlc runs again with its own data", run.Stderr);
            Assert.All(["run.apdlc", "enabled.apdlc", "account.apdlc", "opt/apdlc/apdlc", "etc/apdlc/service.json", "var/apdlc/audit/2026/a.jsonl"],
                p => Assert.True(Has(root, p), p + "\n" + run.Stderr));
            Assert.All(["run.terroir", "enabled.terroir", "account.terroir", "group.terroir-clients", "opt/terroir", "etc/terroir", "var/terroir", "unit/terroir.service", "staging"],
                p => Assert.False(Has(root, p), p + "\n" + run.Stderr));
            Assert.Equal(mayHaveRun ? 1 : 0, SetAside(root, "terroir.rolled-back-*").Length);
            Assert.Empty(SetAside(root, "apdlc.migrated-*"));
        }, fail: step);
    }

    [BashFact]
    public void Linux_migration_says_loudly_when_the_old_service_does_not_start_again()
    {
        OnLinuxMachine(Migrate, (root, run) =>
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("NO SERVICE IS RUNNING", run.Stderr);
            Assert.Contains("sudo systemctl start apdlc", run.Stderr);
            Assert.DoesNotContain("apdlc runs again", run.Stderr);
            // Nothing is taken away then: the stage says what the next run has to undo.
            Assert.Equal("rolling-back\n", File.ReadAllText(Path.Combine(root, "etc", "terroir", "migrated-from-apdlc")));
            Assert.True(Has(root, "var/terroir/control.json"));
            Assert.True(Has(root, "var/apdlc/control.json"));
        }, fail: "version", failOld: "start apdlc");
    }

    // A failure after the check never goes back: terroir holds the newer data.
    [BashFact]
    public void Linux_migration_does_not_go_back_once_terroir_passed()
    {
        OnLinuxMachine(Migrate + "\nfalse\n", (root, run) =>
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("terroir runs and keeps the machine guarded, but apdlc is not removed", run.Stderr);
            Assert.True(Has(root, "run.terroir"));
            Assert.False(Has(root, "run.apdlc"));
            Assert.Equal("healthy\n", File.ReadAllText(Path.Combine(root, "etc", "terroir", "migrated-from-apdlc")));
        });
    }

    [BashTheory]
    [InlineData("", "STAGE none", null)]
    [InlineData("mkdir -p \"$layout_config_dir\"; write_stage started", "STAGE started", null)]
    [InlineData("mkdir -p \"$layout_config_dir\"", null, "left by no run of this script")]
    [InlineData("mkdir -p \"$layout_binary_dir\"", null, "left by no run of this script")]
    [InlineData("mkdir -p \"$layout_data\"", null, "belongs to neither root nor terroir")]
    [InlineData("touch \"$root/account.terroir\"", null, "the account terroir")]
    [InlineData("touch \"$root/group.terroir-clients\"", null, "the group terroir-clients")]
    // The stranger is no user of a test machine: the made-up id gives root the id of who runs the test.
    [InlineData("mkdir -p \"$layout_config_dir\"; write_stage started; OWNER=54321", null, "is owned by uid 54321, not by root")]
    [InlineData("mkdir -p \"$layout_config_dir\"; write_stage started; MODE=775", null, "may be changed by others than its owner")]
    [InlineData("mkdir -p \"$layout_config_dir\"; write_stage nonsense", null, "holds no stage this script knows")]
    public void Linux_reads_the_stage_only_from_what_a_run_left(string setup, string? stage, string? refusal)
    {
        OnLinuxMachine(setup + "\nms=$(migration_stage)\necho \"STAGE $ms\"\n", (_, run) =>
        {
            if (refusal is null)
            {
                Assert.True(run.ExitCode == 0, run.Stderr);
                Assert.Contains(stage!, run.Stdout);
            }
            else
            {
                Assert.NotEqual(0, run.ExitCode);
                Assert.Contains(refusal, run.Stderr);
                Assert.DoesNotContain("STAGE", run.Stdout);
            }
        });
    }

    [BashFact]
    public void Linux_names_the_old_variables_and_prints_no_value()
    {
        OnLinuxMachine("""
            APDLC_MODE=hidden-one; export APDLC_MODE
            cat >> "$root/unit/apdlc.service" <<'EOF'
            Environment="APDLC_PACKS=hidden-two" APDLC_PORT=hidden-three
            # Environment=APDLC_COMMENTED=no
            EOF
            check_no_legacy_variables
            """, (_, run) =>
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("APDLC_MODE (this shell)", run.Stderr);
            Assert.Contains("APDLC_PACKS (its systemd unit)", run.Stderr);
            Assert.Contains("APDLC_PORT (its systemd unit)", run.Stderr);
            Assert.DoesNotContain("hidden", run.Stdout + run.Stderr);
            Assert.DoesNotContain("APDLC_COMMENTED", run.Stderr);
        });
    }

    [BashTheory]
    [InlineData("{ \"socket\": \"/srv/own.sock\", \"mode\": \"shadow\" }", "/srv/own.sock")]
    [InlineData("{\n  \"mode\": \"shadow\",\n  \"socket\": \"/srv/own.sock\"\n}", "/srv/own.sock")]
    [InlineData("{\n  // \"socket\": \"/srv/commented.sock\"\n  \"socket\": null\n}", "DEFAULT")]
    public void Linux_reads_a_custom_socket_without_the_program(string json, string expected)
    {
        OnLinuxMachine($"cat > \"$layout_config.t\" 2>/dev/null || mkdir -p \"$layout_config_dir\"\ncat > \"$layout_config\" <<'EOF'\n{json}\nEOF\nlayout_socket=DEFAULT\necho \"SOCKET $(socket_of)\"\n",
            (_, run) => Assert.True(run.Stdout.Contains($"SOCKET {expected}\n", StringComparison.Ordinal), run.Stdout + run.Stderr));
    }

    // ---- Windows: single functions, both PowerShells -------------------------------------------

    private const string WindowsMachine = """
        # The real ones, for a test that needs them.
        $native = ${function:Invoke-Native}
        $closeTree = ${function:Close-Tree}
        $removeEntry = ${function:Remove-Entry}
        $serviceNames = @{ Old = 'terroir-test-old'; New = 'terroir-test-new' }
        $state = @{}
        $calls = New-Object Collections.ArrayList
        $versions = @{ 'terroir-test-old' = '0.3.1'; 'terroir-test-new' = '0.4.0' }
        function New-TestLayout {
            param([string]$Root, [string]$Service, [string]$Owner)
            New-Object PSObject -Property @{
                Service = $Service; Account = "NT SERVICE\$Service"; Owner = $Owner
                BinaryDir = "$Root\bin-$Service"; Binary = "$Root\bin-$Service\program.exe"
                Root = "$Root\$Service"; ConfigDir = "$Root\$Service\config"; Config = "$Root\$Service\config\service.json"
                NonceDir = "$Root\$Service\config\nonce"; TranscriptsRecord = "$Root\$Service\config\transcripts.path"
                Data = "$Root\$Service\data"; RunDir = "$Root\$Service\run"; Socket = "$Root\$Service\run\s.sock"
            }
        }
        function Get-Service { param($Name, $ErrorAction) if ($Name -eq 'terroir') { $Name = $new.Service }; if ($state.ContainsKey($Name)) { New-Object PSObject -Property @{ Name = $Name; Status = $state[$Name] } } }
        function Start-Service { param($Name) if ($Name -eq 'terroir') { $Name = $new.Service }; [void]$calls.Add("start $Name"); if ($failStart -contains $Name) { throw "cannot start $Name" }; $state[$Name] = 'Running' }
        function Stop-Service { param($Name, [switch]$Force) throw 'the real stop is not for a test' }
        function Restart-Service { param($Name, [switch]$Force) [void]$calls.Add("restart $Name") }
        function New-Service { throw 'not for a test' }
        function Set-Service { throw 'not for a test' }
        function Get-CimInstance { throw 'not for a test' }
        function Set-ItemProperty { throw 'not for a test' }
        function Set-MachinePath { throw 'not for a test' }
        function Stop-TerroirService { param([string]$Name = 'terroir') if ($Name -eq 'terroir') { $Name = $new.Service }; [void]$calls.Add("stop $Name"); $state[$Name] = 'Stopped' }
        function Register-TerroirService { param($Layout, $StartupType) [void]$calls.Add("register $($Layout.Service) $StartupType"); $state[$Layout.Service] = 'Stopped' }
        function Unregister-Install { param($Layout) [void]$calls.Add("unregister $($Layout.Service)"); $state.Remove($Layout.Service) }
        function Invoke-Native { param([string]$File, [string[]]$Arguments = @()) [void]$calls.Add("native $(Split-Path -Leaf $File) $($Arguments -join ' ')"); if ($failNative -and "$Arguments" -like $failNative) { throw "failed: $Arguments" } }
        function Protect-File { param([string]$Path) }
        function Close-Tree { param([string]$Path) [void]$calls.Add('close') }
        function Remove-Entry { param([string]$Path, [string]$Sid) [void]$calls.Add("entry $Sid") }
        function Lock-Folder { param([string]$Path, [string[]]$Grants) New-Item -ItemType Directory -Force -Path $Path | Out-Null }
        function Set-ProgramAccess { param($Layout) }
        function Set-DataAndRunAccess { param($Layout, $UserSids) [void]$calls.Add("access $UserSids") }
        function Add-BinaryToPath { param($Layout) }
        function Install-Binary { param($Layout, $Binary, $Sums) [IO.File]::WriteAllText($Layout.Binary, 'new') }
        function Get-OwnerSid { param([string]$Path) if ($foreign -and $Path -like $foreign) { 'S-1-5-21-1-2-3-1001' } else { 'S-1-5-32-544' } }
        $closed = ${function:Assert-Closed}
        function Assert-Closed { param([string]$Path, [string[]]$Writer = @()) $o = Get-OwnerSid -Path $Path; if ($o -ne 'S-1-5-32-544') { throw "terroir: $Path is owned by $o" } }
        function Wait-Answer {
            param([string]$Socket, [int]$Tries = 30)
            $name = if ($Socket -eq $new.Socket) { $new.Service } else { $old.Service }
            if ($state[$name] -ne 'Running') { throw "terroir: no answer from /health on $Socket" }
            $data = if ($name -eq $new.Service) { $new.Data } else { $old.Data }
            $product = if ($name -eq $new.Service) { 'terroir' } else { $old.Service }
            New-Object PSObject -Property @{ product = $product; version = $versions[$name]; install = 'service'; mode = 'shadow'; kill = [IO.File]::ReadAllText("$data\control.json"); revoked = 2; secrets = 1 }
        }
        function Say { param([string]$Text) [Console]::Out.WriteLine($Text) }
        function Test-Run { param([scriptblock]$Block) try { & $Block; Say 'OK' } catch { Say "REFUSED $($_.Exception.Message)" } }
        $failStart = @(); $failNative = ''; $foreign = ''
        $new = New-TestLayout -Root $root -Service $serviceNames.New -Owner $serviceOwner
        $old = New-TestLayout -Root $root -Service $serviceNames.Old -Owner $legacyOwner
        foreach ($folder in "$($old.Data)\audit\2026", "$($old.Data)\empty", $old.ConfigDir, $old.RunDir, $old.BinaryDir) { New-Item -ItemType Directory -Force -Path $folder | Out-Null }
        [IO.File]::WriteAllText("$($old.Data)\audit\2026\a.jsonl", "{""seq"":1}`n")
        [IO.File]::WriteAllText("$($old.Data)\control.json", 'all')
        [IO.File]::WriteAllText("$($old.Data)\control.kill.1", 'x')
        [IO.File]::WriteAllText("$($old.Data)\secrets.json", 'secret')
        [IO.File]::WriteAllText($old.Config, '{ "socket": null, "projects": [] }')
        [IO.File]::WriteAllText($old.Binary, 'old')
        $state[$old.Service] = 'Running'
        [IO.File]::WriteAllText("$root\plan.json", '{ "socket": null, "projects": [] }')
        $plan = New-Object PSObject -Property @{ Binary = 'b'; Sums = 's'; Expected = '0.4.0'; Settings = "$root\plan.json"; Projects = @(); Socket = $new.Socket; Before = $null; Transcripts = ''; Clients = @('S-1-5-21-9') }

        """;

    // Every case in one process per PowerShell: starting one takes a second.
    private static void OnWindowsMachine(string body, Action<string, string> check)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var shell in PowerShellTheoryAttribute.All)
        {
            var root = Path.Combine(AppContext.BaseDirectory, "scripts-under-test", "w" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            try
            {
                var script = WithoutLastLine(WindowsDefinitions()) + $"$root = '{root}'\n" + WindowsMachine.Replace("\r", "") + body.Replace("\r", "") + "\n";
                var run = RunTool(shell, script, ".ps1", file => ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file]);
                check(root, $"{Path.GetFileName(shell)}\n{run.Stdout}{run.Stderr}".Replace("\r", ""));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // The script without its param block, which asks for a binary, and (by the caller) its call.
    private static string WindowsDefinitions()
    {
        var script = Script("migrate", HostOs.Windows);
        return script[script.IndexOf("Set-StrictMode", StringComparison.Ordinal)..];
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_install_from_the_old_one_copies_all_and_hands_over(string _)
    {
        OnWindowsMachine("""
            Test-Run { Install-FromLegacy -New $new -Old $old -Plan $plan }
            Say "STAGE $(Read-Stage -Layout $new)"
            Say "SAME $((@(Get-TreeList -Path $old.Data) -join '|') -ceq (@(Get-TreeList -Path $new.Data) -join '|')) $(@(Get-TreeList -Path $new.Data).Count)"
            Say "CALLS $($calls -join '; ')"
            Test-Run { Start-Migrated -Layout $new -Socket $new.Socket -Expected '0.4.0' -Before (New-Object PSObject -Property @{ mode = 'shadow'; kill = 'all'; revoked = 2; secrets = 1 }) }
            Test-Run { Start-Migrated -Layout $new -Socket $new.Socket -Expected '0.4.1' }
            Test-Run { Confirm-Migrated -Layout $new -Socket $new.Socket -Expected '0.4.0' -Before (New-Object PSObject -Property @{ kill = 'off' }) }
            $failNative = 'door control.read'
            Test-Run { Confirm-Migrated -Layout $new -Socket $new.Socket -Expected '0.4.0' }
            """, (_, output) =>
        {
            InOrder(output, "OK", "STAGE started", "SAME True 7",
                "stop terroir-test-old", "register terroir-test-new Manual", "access *S-1-5-21-9", "native sc.exe config terroir-test-old start= demand",
                "OK",
                "REFUSED terroir: /health on", "reports version '0.4.0', expected '0.4.1'",
                "REFUSED", "reports kill 'all', expected 'off'",
                "REFUSED failed: door control.read");
        });
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_copy_refuses_links_and_an_incomplete_copy(string _)
    {
        OnWindowsMachine("""
            $foreign = '*control.kill.1'
            Test-Run { Copy-DataRoot -From $old.Data -To "$root\copy1" }
            $foreign = ''
            function Copy-Item { param([string]$LiteralPath, [string]$Destination, [switch]$Recurse, [switch]$Force) if ($LiteralPath -notlike '*secrets.json') { Microsoft.PowerShell.Management\Copy-Item -LiteralPath $LiteralPath -Destination $Destination -Recurse -Force } }
            Test-Run { Copy-DataRoot -From $old.Data -To "$root\copy2" }
            New-Item -ItemType Junction -Path "$($old.Data)\audit\out" -Target $old.ConfigDir | Out-Null
            Test-Run { Copy-DataRoot -From $old.Data -To "$root\copy3" }
            Say "COPY1 $(Test-Path "$root\copy1") COPY3 $(Test-Path "$root\copy3")"
            [IO.Directory]::Delete("$($old.Data)\audit\out")
            """, (_, output) => InOrder(output,
                "REFUSED", "control.kill.1 is owned by S-1-5-21-1-2-3-1001",
                "REFUSED", "is not the same as the original",
                "REFUSED", "is a reparse point (junction or link) inside",
                "COPY1 False COPY3 False"));
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_reads_the_stage_only_from_what_a_run_left(string _)
    {
        OnWindowsMachine("""
            function Assert-ServiceCommand { param($Layout, [switch]$AnyAccount) }
            Test-Run { Say "STAGE $(Get-MigrationStage -Layout $new)" }
            New-Item -ItemType Directory -Path $new.Root | Out-Null
            Test-Run { Get-MigrationStage -Layout $new }
            Test-Run { New-MarkedRoot -Layout $new }
            [IO.Directory]::Delete($new.Root)
            Test-Run { New-MarkedRoot -Layout $new }
            foreach ($stage in $migrationStages) {
                Set-MigrationStage -Layout $new -Stage $stage
                Test-Run { Say "STAGE $(Get-MigrationStage -Layout $new)" }
            }
            Set-MigrationStage -Layout $new -Stage 'nonsense'
            Test-Run { Get-MigrationStage -Layout $new }
            Set-MigrationStage -Layout $new -Stage 'started'
            $foreign = "*\$($new.Service)"
            Test-Run { Get-MigrationStage -Layout $new }
            Say "UNTRUSTED '$(Read-Stage -Layout $new 3>$null)'"
            Say "LEFT $(@(Get-ChildItem -LiteralPath $root -Filter '*.new-*').Count)"
            """, (_, output) => InOrder(output,
                "STAGE none", "OK",
                "REFUSED", "no run of this script left them",
                "REFUSED",
                "OK",
                "STAGE preparing", "STAGE started", "STAGE rolling-back", "STAGE healthy", "STAGE done",
                "REFUSED", "holds no stage this script knows",
                "REFUSED", "is owned by S-1-5-21-1-2-3-1001",
                "UNTRUSTED 'unknown'", "LEFT 0"));
    }

    // The real access check, on a folder this test closes: only the owner is read as an
    // administrator's, which a test cannot make it.
    [PowerShellTheory, InlineData("")]
    public void Windows_refuses_a_folder_users_may_change(string _)
    {
        OnWindowsMachine("""
            $folder = "$root\checked"
            New-Item -ItemType Directory -Path $folder | Out-Null
            $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            function Set-Access { param([string[]]$Grant) & icacls.exe $folder /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' /grant:r $Grant | Out-Null; if ($LASTEXITCODE) { throw 'icacls' } }
            Set-Access "*${me}:(RX)"
            Test-Run { & $closed -Path $folder }
            foreach ($right in 'W', 'M', '(DC)', '(WD)', '(AD)', '(WDAC)', '(WO)', '(D)') {
                Set-Access "*${me}:$right"
                Test-Run { & $closed -Path $folder }
            }
            Test-Run { & $closed -Path $folder -Writer $me }
            & icacls.exe $folder /reset | Out-Null
            Set-Access "*${me}:(OI)(IO)(R,W)"
            & icacls.exe $folder /grant "*${me}:(RX)" | Out-Null
            Test-Run { & $closed -Path $folder }
            & icacls.exe $folder /reset | Out-Null
            """, (_, output) =>
        {
            var lines = output.Split('\n').Where(l => l is "OK" || l.StartsWith("REFUSED", StringComparison.Ordinal)).ToList();
            Assert.Equal(11, lines.Count);
            Assert.Equal("OK", lines[0]);
            Assert.All(lines[1..9], l => Assert.Contains("not an administrator, may change", l));
            Assert.All(lines[9..], l => Assert.Equal("OK", l));
        });
    }

    [PowerShellTheory]
    [InlineData("preparing", 0)]
    [InlineData("started", 1)]
    [InlineData("rolling-back", 1)]
    public void Windows_goes_back_to_the_old_service(string stage, int aside)
    {
        OnWindowsMachine($$"""
            Install-FromLegacy -New $new -Old $old -Plan $plan
            Set-MigrationStage -Layout $new -Stage '{{stage}}'
            [IO.File]::WriteAllText("$($new.Data)\control.json", 'off')
            Test-Run { Undo-Migration -New $new -Old $old }
            Say "OLD $($state[$old.Service]) NEW $($state.ContainsKey($new.Service)) ROOT $(Test-Path $new.Root) BIN $(Test-Path $new.BinaryDir)"
            Say "DATA $([IO.File]::ReadAllText("$($old.Data)\control.json"))"
            $kept = @(Get-ChildItem -LiteralPath $root -Filter "$($new.Service).rolled-back-*")
            Say "ASIDE $($kept.Count)"
            Say "CALLS $($calls -join '; ')"
            """, (_, output) =>
        {
            InOrder(output, "OK", "OLD Running NEW False ROOT False BIN False", "DATA all", $"ASIDE {aside}", "native sc.exe config terroir-test-new start= demand; stop terroir-test-new; native sc.exe config terroir-test-old start= auto; start terroir-test-old", "unregister terroir-test-new");
            Assert.Equal(aside == 1, output.Contains("THE KILL SWITCH OR A REVOCATION MAY HAVE CHANGED", StringComparison.Ordinal));
        });
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_never_goes_back_from_a_terroir_that_passed_and_says_when_nothing_runs(string _)
    {
        OnWindowsMachine("""
            Install-FromLegacy -New $new -Old $old -Plan $plan
            $calls.Clear()
            Set-MigrationStage -Layout $new -Stage 'healthy'
            Test-Run { Undo-Migration -New $new -Old $old }
            Say "CALLS '$($calls -join '; ')'"
            Set-MigrationStage -Layout $new -Stage 'started'
            $failStart = @($old.Service)
            Test-Run { Undo-Migration -New $new -Old $old }
            Say "STAGE $(Read-Stage -Layout $new) $(Test-Path "$($new.Data)\control.json")"
            """, (_, output) => InOrder(output, "OK", "CALLS ''", "REFUSED terroir: NO SERVICE IS RUNNING", "Start-Service terroir-test-old", "STAGE rolling-back True"));
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_completion_renames_the_old_data_and_can_be_run_again(string _)
    {
        OnWindowsMachine("""
            function Convert-Settings { param($Program, $Old, $To) New-Object PSObject -Property @{ projects = @() } }
            Install-FromLegacy -New $new -Old $old -Plan $plan
            Set-MigrationStage -Layout $new -Stage 'healthy'
            [IO.File]::WriteAllText("$($new.Data)\newer", 'n')
            function Remove-Tree { param([string]$Path, [string[]]$AlsoOwner) throw 'interrupted' }
            Test-Run { Complete-Migration -New $new -Old $old -Staging $root }
            Say "STAGE $(Read-Stage -Layout $new)"
            function Remove-Tree { param([string]$Path, [string[]]$AlsoOwner) if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force } }
            Test-Run { Complete-Migration -New $new -Old $old -Staging $root }
            Say "STAGE $(Read-Stage -Layout $new)"
            $kept = @(Get-ChildItem -LiteralPath $root -Filter "$($old.Service).*")
            Say "KEPT $($kept.Count) $($kept[0].Name) $([IO.File]::ReadAllText("$($kept[0].FullName)\audit\2026\a.jsonl"))"
            Say "OLD $(Test-Path $old.Root) $(Test-Path $old.BinaryDir) $($state.ContainsKey($old.Service)) NEW $(Test-Path "$($new.Data)\newer")"
            """, (_, output) =>
        {
            InOrder(output, "REFUSED interrupted", "STAGE healthy", "OK", "STAGE done", "KEPT 1 terroir-test-old.migrated-", "{\"seq\":1}", "OLD False False False NEW True");
            Assert.Matches(@"KEPT 1 terroir-test-old\.migrated-\d{8}T\d{6}Z ", output);
        });
    }

    // C1: the account of a deleted service maps to nothing, and icacls then refuses its SID. The real
    // icacls, on real files with entries for such a SID, passed down and of their own. What the
    // administrators would own and read is this test's account's.
    [PowerShellTheory, InlineData("")]
    public void Windows_closes_the_old_data_to_an_account_that_is_gone(string _)
    {
        OnWindowsMachine("""
            ${function:Invoke-Native} = $native; ${function:Close-Tree} = $closeTree; ${function:Remove-Entry} = $removeEntry
            $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            $admins = "*$me"
            $gone = 'S-1-5-80-1-2-3-4-5'
            function Add-TestEntry { param($Path, $Sid, $Right, $Inherit) $a = Get-Access $Path; $a.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($Sid)), $Right, $Inherit, 'None', 'Allow'))); Set-Access $Path $a }
            Add-TestEntry $old.Data $gone 'Modify' 'ContainerInherit, ObjectInherit'
            Add-TestEntry $old.Data 'S-1-5-32-545' 'ReadAndExecute' 'ContainerInherit, ObjectInherit'
            Add-TestEntry "$($old.Data)\control.json" $gone 'Read' 'None'
            Add-TestEntry "$($old.Data)\audit" $gone 'Read' 'ContainerInherit, ObjectInherit'
            function Get-Sids { param($Path) @(foreach ($item in @(Get-Item $Path) + @(Get-ChildItem $Path -Recurse)) { (Get-Access $item.FullName).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value } }) | Sort-Object -Unique }
            Say "BEFORE $((Get-Sids $old.Data) -contains $gone)"
            & icacls.exe $old.Data /q /remove:g "*$gone" 2>&1 | Out-Null
            Say "ICACLS FAILS $($LASTEXITCODE -ne 0)"
            Close-Tree -Path $old.Data
            Test-Run { Move-DataAside -Layout $old -To "$root\kept" }
            Say "AFTER $(((Get-Sids "$root\kept") -join ',') -eq ((@($me, 'S-1-5-18') | Sort-Object) -join ','))"
            Say "FILE $([IO.File]::ReadAllText("$root\kept\audit\2026\a.jsonl"))"
            Add-TestEntry $old.ConfigDir $gone 'Read' 'ContainerInherit, ObjectInherit'
            Test-Run { Remove-Entry -Path $old.ConfigDir -Sid $gone; Remove-Entry -Path $old.ConfigDir -Sid $gone }
            Say "ENTRY $((Get-Sids $old.ConfigDir) -contains $gone)"
            """, (_, output) => InOrder(output, "BEFORE True", "ICACLS FAILS True", "OK", "AFTER True", "FILE {\"seq\":1}", "OK", "ENTRY False"));
    }

    // N1: some tools leave a list whose entries are not in the usual order, and .NET refuses to edit its
    // rules. Real lists, for an account that exists and one that is gone; then each way out in turn, down
    // to the command that the user is told to type.
    [PowerShellTheory, InlineData("")]
    public void Windows_takes_its_entry_off_a_folder_whatever_the_access_list(string _)
    {
        OnWindowsMachine("""
            $stub = ${function:Invoke-Native}
            ${function:Remove-Entry} = $removeEntry
            $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            function New-Odd { param($Name, $Sid)
                $path = "$root\it's $Name"
                New-Item -ItemType Directory $path | Out-Null
                [IO.File]::WriteAllText("$path\f", 'x')
                $a = New-Object Security.AccessControl.DirectorySecurity
                $a.SetSecurityDescriptorSddlForm("D:P(A;OICI;FA;;;$me)(A;OICI;0x1200a9;;;$Sid)(D;OICI;WD;;;S-1-5-32-546)", 'Access')
                Set-Access $path $a
                $path
            }
            # The built-in Administrator, whom CI runs as, stands in SDDL as LA, not as its SID.
            function Show { param($Path) foreach ($p in $Path, "$Path\f") { (Get-Access $p).GetSecurityDescriptorSddlForm('Access') -replace [regex]::Escape($me), 'ME' -replace ';;;LA\)', ';;;ME)' } }
            function Side { param($Sid) New-Object PSObject -Property @{ Service = 'some'; Owner = $Sid; Account = 'some' } }
            $live = 'S-1-5-19'; $gone = 'S-1-5-80-1-2-3-4-5'
            foreach ($sid in $live, $gone) {
                $odd = New-Odd "raw $sid" $sid
                Say "ODD $(-not (Get-Access $odd).AreAccessRulesCanonical)"
                Remove-ForeignEntry -Layout (Side $sid) -Path $odd
                Say "RAW $((Show $odd) -join ' | ')"
            }

            function Remove-Entry { param($Path, $Sid) throw 'refused' }
            ${function:Invoke-Native} = $native
            $odd = New-Odd 'icacls' $live
            Remove-ForeignEntry -Layout (Side $live) -Path $odd
            Say "ICACLS $((Show $odd) -join ' | ')"

            $odd = New-Odd 'by hand' $gone
            $said = (Remove-ForeignEntry -Layout (Side $gone) -Path $odd 3>&1 | Out-String -Width 9999)
            Say $said
            $line = $said.Substring($said.IndexOf('$f = ')).Trim()
            powershell.exe -NoProfile -EncodedCommand ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($line))) 2>&1 | Out-Null
            Say "HAND $((Show $odd) -join ' | ')"

            ${function:Invoke-Native} = $stub
            function Test-Entry { param($Path, $Sid) throw 'no right to read it' }
            $calls.Clear()
            Test-Run { Remove-Side -Layout $new -Projects @($odd) }
            Say "CALLS $($calls -join '; ')"
            """, (_, output) =>
        {
            const string clean = "D:PAI(A;OICI;FA;;;ME)(D;OICI;WD;;;BG) | D:AI(A;ID;FA;;;ME)(D;ID;WD;;;BG)";
            InOrder(output, "ODD True", "RAW " + clean, "ODD True", "RAW " + clean, "ICACLS D:PAI(A;OICI;FA;;;ME)(D;OICI;WD;;;BG)",
                "could not be removed", "HAND " + clean, "no right to read it", "OK", "CALLS unregister terroir-test-new");
        });
    }

    // N1, the other way: a folder that cannot be opened to terroir does not undo the migration either.
    [PowerShellTheory, InlineData("")]
    public void Windows_goes_on_when_a_project_cannot_be_opened(string _)
    {
        OnWindowsMachine("""
            New-Item -ItemType Directory "$root\project" | Out-Null
            $plan.Projects = @("$root\project"); $plan.Transcripts = "$root\project"
            function Test-Entry { param($Path, $Sid) $true }
            $failNative = '*/grant*'
            Test-Run { Install-FromLegacy -New $new -Old $old -Plan $plan }
            Say "STAGE $(Read-Stage -Layout $new) $(Test-Path $new.TranscriptsRecord)"
            function Confirm-Migrated { }
            function Test-ServiceReads { param($Layout, $Root) $false }
            Test-Run { Start-Migrated -Layout $new -Socket $new.Socket -Expected 'x' -Projects $plan.Projects }
            Say "CALLS $($calls -join '; ')"
            """, (_, output) =>
        {
            InOrder(output, "could not be given read", "OK", "STAGE started False", "could not be given read", "OK");
            Assert.DoesNotContain("restart", output[output.IndexOf("CALLS", StringComparison.Ordinal)..]);
        });
    }

    // M1: on the disk before the marker says so; and a run that goes on reads them ready to go back.
    [Fact]
    public void A_damaged_binary_or_configuration_goes_back()
    {
        var windows = Script("migrate", HostOs.Windows);
        InOrder(PsFunction(windows, "Install-FromLegacy"), "$New.Binary, $New.Config", "Write-ToDisk", "-Stage 'started'");
        InOrder(PsFunction(windows, "Invoke-Migration"), "going on with the data", "$Run.Guarded = $true", "ReadAllText($New.Config)", "Get-BinaryVersion -Path $New.Binary", "Assert-AuditCarried");
        foreach (var os in new[] { HostOs.Linux, HostOs.MacOS })
        {
            InOrder(ShFunction(Script("migrate", os), "terroir_migrate"), "going on with the data", "mg_phase=guarded", "read_settings \"$layout_binary\"", "binary_version \"$layout_binary\"", "check_audit_carried");
        }
    }

    // M5: a refusal does not ask to go on with a migration that never began.
    [PowerShellTheory, InlineData("")]
    public void Windows_says_that_a_refusal_changed_nothing(string _)
    {
        OnWindowsMachine("""
            $run = @{ Guarded = $false; Staging = "$root\staging" }
            Test-Run { Invoke-Guarded -New $new -Old $old -Run $run -Action { throw 'refusal' } }
            $state.Remove($old.Service)
            Say 'NOT INSTALLED'
            Test-Run { Invoke-Guarded -New $new -Old $old -Run $run -Action { throw 'refusal' } }
            """, (_, output) =>
        {
            InOrder(output, "nothing was changed", "NOT INSTALLED", "nothing was changed");
            Assert.DoesNotContain("not finished", output);
            Assert.DoesNotContain("NO SERVICE", output);
        });
    }

    [BashFact]
    public void Linux_goes_on_when_a_project_cannot_be_opened()
    {
        OnLinuxMachine("""
            mkdir -p "$root/project"
            grant_read() { return 1; }
            service_reads() { return 1; }
            mg_transcripts=$root/project
            mg_phase=guarded
            install_from_legacy
            echo "$root/project" > "$mg_staging/projects"
            echo "STAGE $(read_stage)"
            start_migrated "$layout_socket" 0.4.0 "" "$mg_staging/projects"
            echo WENT ON
            grep -c restart "$root/calls" || true
            setfacl() { case "$*" in "-R "*) return 1 ;; esac; }
            remove_read "$root/project" || echo SAID
            """, (_, run) =>
        {
            InOrder(run.Stdout, "STAGE started", "WENT ON\n0\nSAID");
            Assert.Contains("could not be given read on all of", run.Stderr);
        });
        var revoke = ShFunction(Script("revoke", HostOs.Linux), "terroir_revoke");
        InOrder(revoke, "elif ! remove_read \"$root\"", "say \"WARNING", "restart_if_running", "|| die");
    }

    // M4 and M5.
    [BashFact]
    public void Linux_only_mentions_settings_and_says_that_a_refusal_changed_nothing()
    {
        OnLinuxMachine("""
            mkdir -p "$root/project/.claude"
            printf '{ "permissions": { "allow": ["Bash(APDLC_DATA=hidden x)"] } }\n' > "$root/project/.claude/settings.json"
            echo "$root/project" > "$mg_staging/projects"
            check_no_legacy_variables "$mg_staging/projects"
            echo PASSED
            show_state
            rm -r "$root/opt/apdlc" "$root/run.apdlc"
            show_state
            """, (_, run) =>
        {
            Assert.True(run.Stdout.Contains("PASSED", StringComparison.Ordinal), run.Stderr);
            Assert.Contains("settings.json names APDLC_DATA", run.Stderr);
            Assert.Contains("apdlc does not run", run.Stderr);
            foreach (var absent in new[] { "hidden", "not finished", "NO SERVICE" })
            {
                Assert.DoesNotContain(absent, run.Stderr);
            }
        });
    }

    // An access list is never edited by the name of an account that may be gone.
    [Fact]
    public void Windows_names_no_deleted_account_to_icacls()
    {
        var uninstall = Script("uninstall", HostOs.Windows);
        Assert.DoesNotContain("remove one with: icacls", uninstall);
        var side = PsFunction(Script("migrate", HostOs.Windows), "Remove-Side");
        InOrder(side, "Remove-ForeignEntry -Layout $Layout -Path $root", "Unregister-Install", "Move-DataAside");
        Assert.DoesNotContain("Remove-Read", side);
        Assert.DoesNotContain("/remove:g", PsFunction(Script("migrate", HostOs.Windows), "Move-DataAside"));
        Assert.Contains("setfacl -R -x u:$account_id", Script("uninstall", HostOs.Linux));
    }

    // I1: whatever fails, terroir is stopped and apdlc started, and all that failed is said.
    [PowerShellTheory]
    [InlineData("function Set-MigrationStage { throw 'disk full' }", "the marker: disk full")]
    [InlineData("$failNative = '*start= *'", "the start type of terroir-test-old, which will not start with Windows")]
    [InlineData("function Stop-TerroirService { param($Name) [void]$calls.Add('stop'); throw 'did not exit' }", "the stop of terroir: did not exit")]
    public void Windows_undo_tries_every_step(string failure, string said)
    {
        OnWindowsMachine($$"""
            Install-FromLegacy -New $new -Old $old -Plan $plan
            $state[$new.Service] = 'Running'
            $calls.Clear()
            {{failure}}
            Test-Run { Undo-Migration -New $new -Old $old }
            Say "CALLS $($calls -join '; ')"
            Say "OLD $($state[$old.Service])"
            """, (_, output) =>
        {
            Assert.Contains(said, output);
            InOrder(output[output.IndexOf("CALLS", StringComparison.Ordinal)..], "stop", "start terroir-test-old", "OLD Running");
        });
    }

    // I2: only a marker that says so makes the undo delete data.
    [PowerShellTheory]
    [InlineData("$foreign = '*migrated-from-apdlc'")]
    [InlineData("[IO.File]::WriteAllText(\"$($new.ConfigDir)\\$markerName\", '')")]
    [InlineData("[IO.File]::Delete(\"$($new.ConfigDir)\\$markerName\")")]
    public void Windows_undo_deletes_no_data_on_a_marker_it_cannot_trust(string damage)
    {
        OnWindowsMachine($$"""
            Install-FromLegacy -New $new -Old $old -Plan $plan
            [IO.File]::WriteAllText("$($new.Data)\audit\new.jsonl", 'days of work')
            {{damage}}
            Test-Run { Undo-Migration -New $new -Old $old }
            $kept = @(Get-ChildItem -LiteralPath $root -Filter "$($new.Service).rolled-back-*")
            Say "KEPT $($kept.Count) $(if ($kept) { [IO.File]::ReadAllText("$($kept[0].FullName)\audit\new.jsonl") })"
            """, (_, output) => InOrder(output, "OK", "KEPT 1 days of work"));
    }

    // I3: a failed undo and the state of the machine are said as warnings, an error is thrown, and the
    // staging folder that cannot be deleted (minor 4) hides neither.
    [PowerShellTheory, InlineData("")]
    public void Windows_says_the_state_of_the_machine_when_it_does_not_finish(string _)
    {
        OnWindowsMachine("""
            $run = @{ Guarded = $false; Staging = "$root\staging" }
            New-Item -ItemType Directory $run.Staging | Out-Null
            function Remove-Tree { param([string]$Path, [string[]]$AlsoOwner) throw 'in use' }
            Test-Run { Invoke-Guarded -New $new -Old $old -Run $run -Action { Say 'FINISHED' } }
            $failStart = @($old.Service)
            Test-Run { Invoke-Guarded -New $new -Old $old -Run $run -Action { $run.Changed = $run.Guarded = $true; $state[$old.Service] = 'Stopped'; throw 'first cause' } }
            Say "HOSTS $(Test-StartedForScript @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'x.ps1')) $(Test-StartedForScript @('-NoProfile')) $(Test-StartedForScript @()) $(Test-StartedForScript @('-NoExit', '-Command', 'x')) $(Test-StartedForScript @('-Command', 'x'))"
            """, (_, output) => InOrder(Unwrapped(output), "FINISHED", "staging could not be deleted (in use)", "OK",
                "first cause", "NO SERVICE IS RUNNING", "state of the machine: terroir-test-old is Stopped, terroir-test-new is not installed", "NO SERVICE IS RUNNING", "REFUSED terroir: the migration did not finish",
                "HOSTS True False False False True"));
    }

    // I3: a real Ctrl+C, sent to the script in a console of its own, while apdlc is stopped. PowerShell
    // runs no catch then, and without help ends with exit code 0.
    [PowerShellTheory, InlineData("")]
    public void Windows_ctrl_c_goes_back_says_the_state_and_exits_non_zero(string _)
    {
        OnWindowsMachine("""
            [IO.File]::WriteAllText("$root\send.ps1", @'
            param($Shell, $Script, $Ready)
            Add-Type @"
            using System; using System.Runtime.InteropServices;
            public static class Keys {
              [DllImport("kernel32")] public static extern bool FreeConsole();
              [DllImport("kernel32")] public static extern bool AttachConsole(uint id);
              [DllImport("kernel32")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
              [DllImport("kernel32")] public static extern bool GenerateConsoleCtrlEvent(uint what, uint group);
            }
            "@
            [void][Keys]::SetConsoleCtrlHandler([IntPtr]::Zero, $false)
            $p = Start-Process $Shell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$Script`"" -WindowStyle Hidden -PassThru
            $handle = $p.Handle
            for ($i = 0; $i -lt 150 -and -not (Test-Path $Ready); $i++) { Start-Sleep -Milliseconds 200 }
            Start-Sleep 1
            [void][Keys]::FreeConsole()
            [void][Keys]::AttachConsole($p.Id)
            [void][Keys]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
            [void][Keys]::GenerateConsoleCtrlEvent(0, 0)
            if (-not $p.WaitForExit(30000)) { $p.Kill(); $p.WaitForExit() }
            [IO.File]::WriteAllText("$Ready.exit", "$($p.ExitCode)")
            '@)
            $source = [IO.File]::ReadAllText($PSCommandPath)
            $source = $source.Substring(0, $source.IndexOf('[IO.File]::WriteAllText("$root\send' + '.ps1"')) + @'
            function Write-Warning { param($Message) [IO.File]::AppendAllText("$root\log", "$Message`n") }
            $run = @{ Guarded = $false; Staging = "$root\staging" }
            Invoke-Guarded -New $new -Old $old -Run $run -Action { $run.Changed = $run.Guarded = $true; $state[$old.Service] = 'Stopped'; [IO.File]::WriteAllText("$root\ready", ''); Start-Sleep 60 }
            [IO.File]::AppendAllText("$root\log", 'WENT ON')
            '@
            [IO.File]::WriteAllText("$root\victim.ps1", $source)
            $shell = (Get-Process -Id $PID).Path
            & $shell -NoProfile -ExecutionPolicy Bypass -File "$root\send.ps1" -Shell $shell -Script "$root\victim.ps1" -Ready "$root\ready"
            Say "EXIT $([IO.File]::ReadAllText("$root\ready.exit"))"
            Say ([IO.File]::ReadAllText("$root\log"))
            """, (_, output) =>
        {
            InOrder(output, "EXIT 130", "terroir-test-old runs again", "state of the machine: terroir-test-old is Running", "run this script again");
            Assert.DoesNotContain("WENT ON", output);
        });
    }

    // I5, and the clients that no longer exist (minor 1).
    [PowerShellTheory, InlineData("")]
    public void Windows_looks_in_the_files_that_set_variables_and_skips_unknown_clients(string _)
    {
        OnWindowsMachine("""
            New-Item -ItemType Directory "$root\project\.claude" | Out-Null
            [IO.File]::WriteAllText("$root\project\.claude\settings.json", "{ ""env"": { ""APDLC_PORT"": ""hidden-1"" },`n ""permissions"": { ""allow"": [ ""Bash(APDLC_NOTED=x run)"" ] }, ""x"": ""`$APDLC_USED"" }")
            [IO.File]::WriteAllText("$root\project\.bashrc", "export APDLC_MODE=hidden-2`n# APDLC_OLD=1`necho `${APDLC_READ:-x}`n")
            Say "FOUND $(@(Get-LegacyVariables -Old $old -Projects @("$root\project")) -join ', ')"
            Say "FILES $(@(Get-LegacyNamesInFiles -Folder "$root\project" -Files @('.bashrc', 'absent')) -join ', ')"
            function Get-SocketClients { param($Layout) 'S-1-5-32-545'; 'S-1-5-21-1-2-3-1001' }
            function Get-MachineSid { 'S-1-5-21-1-2-3' }
            Say "CLIENTS $(@(Get-KnownClients -Layout $old) -join ',')."
            foreach ($machine in 'S-1-5-21-1-2-33', '') {
                function Get-MachineSid { $machine }
                Test-Run { Get-KnownClients -Layout $old }
            }
            """, (_, output) =>
        {
            InOrder(output, "APDLC_PORT (env in", "FILES APDLC_MODE (", "CLIENTS S-1-5-32-545.",
                "REFUSED terroir: the account S-1-5-21-1-2-3-1001", "REFUSED terroir: the account S-1-5-21-1-2-3-1001");
            foreach (var absent in new[] { "hidden", "APDLC_NOTED", "APDLC_USED", "APDLC_OLD", "APDLC_READ" })
            {
                Assert.DoesNotContain(absent, output);
            }

            Assert.Contains("S-1-5-21-1-2-3-1001", output);
        });
    }

    // Minor 2: a run that goes on compares the audit it finds, which may have grown.
    [PowerShellTheory, InlineData("")]
    public void Windows_going_on_compares_the_audit_that_was_copied(string _)
    {
        OnWindowsMachine("""
            Copy-DataRoot -From $old.Data -To "$root\copy"
            $file = "$root\copy\audit\2026\a.jsonl"
            Test-Run { Assert-AuditCarried -From $old.Data -To "$root\copy" }
            [IO.File]::AppendAllText($file, "{""seq"":2}`n")
            Test-Run { Assert-AuditCarried -From $old.Data -To "$root\copy" }
            [IO.File]::WriteAllText($file, "`0`0`0`0`0`0`0`0`0`0`0`0`0`0")
            Test-Run { Assert-AuditCarried -From $old.Data -To "$root\copy" }
            [IO.File]::WriteAllText($file, '')
            Test-Run { Assert-AuditCarried -From $old.Data -To "$root\copy" }
            """, (_, output) =>
        {
            Assert.Equal(2, output.Split('\n').Count(l => l == "OK"));
            Assert.Equal(2, output.Split('\n').Count(l => l.Contains("the copy was damaged", StringComparison.Ordinal)));
        });
        InOrder(PsFunction(Script("migrate", HostOs.Windows), "Copy-DataRoot"), "Write-ToDisk", "Get-TreeList");
    }

    // Minors 5, 6, 7 and 10.
    [PowerShellTheory, InlineData("")]
    public void Windows_waits_for_the_service_to_go_and_names_what_earlier_runs_left(string _)
    {
        OnWindowsMachine("""
            $script:asked = 0
            function Test-Registered { param($Layout) $script:asked++; $script:asked -lt 4 }
            function Start-Sleep { param($Seconds, $Milliseconds) }
            Test-Run { Remove-Side -Layout $new }
            Say "ASKED $($script:asked)"
            function Test-Registered { param($Layout) $true }
            Test-Run { Remove-Side -Layout $new }
            New-Item -ItemType Directory "$($old.Root).removed-1", "$($new.BinaryDir).migrate-2", "$($old.Root).migrated-3" | Out-Null
            Show-Leftovers -New $new -Old $old 6>&1 | ForEach-Object { Say "LEFT $_" }
            function Test-Registered { param($Layout) $false }
            function Assert-ServiceCommand { param($Layout) }
            function Convert-Settings { param($Program, $Old, $To) New-Object PSObject -Property @{ projects = @() } }
            [IO.Directory]::Delete($old.Data, $true)
            New-Item -ItemType Directory $new.ConfigDir | Out-Null
            Complete-Migration -New $new -Old $old -Staging $root 6>&1 | ForEach-Object { Say "DONE $_" }
            function Test-Registered { param($Layout) $true }
            foreach ($folder in $old.Data, $old.RunDir, $old.ConfigDir, $old.BinaryDir) { New-Item -ItemType Directory -Force $folder | Out-Null }
            foreach ($file in $old.Binary, $old.Config) { [IO.File]::WriteAllText($file, 'x') }
            function Assert-ClosedLayout { param($Layout) Get-Item -LiteralPath "$root\went-away" -ErrorAction Stop }
            Test-Run { Assert-LegacyInstall -Old $old }
            """, (_, output) =>
        {
            InOrder(output, "OK", "ASKED 5", "REFUSED terroir: Windows still lists", "LEFT terroir: left by a run", "removed-1", "migrate-2",
                "renamed by an earlier run", "migrated-3", "went away while it was being checked", "run this again");
            Assert.DoesNotContain("migrated-3", output.Split('\n').Single(l => l.StartsWith("LEFT", StringComparison.Ordinal)));
        });
    }

    // ---- the same on Linux and macOS ---------------------------------------------------------

    [BashTheory]
    [InlineData("OWNER=54321")]
    [InlineData(": > \"$layout_config_dir/migrated-from-apdlc\"")]
    [InlineData("rm \"$layout_config_dir/migrated-from-apdlc\"")]
    public void Linux_undo_deletes_no_data_on_a_marker_it_cannot_trust(string damage)
    {
        OnLinuxMachine($"mg_phase=guarded\ninstall_from_legacy\necho days > \"$layout_data/audit/new.jsonl\"\n{damage}\nset +e\nundo_migration\n", (root, run) =>
        {
            Assert.True(Has(root, "run.apdlc"), run.Stderr);
            var kept = Assert.Single(SetAside(root, "terroir.rolled-back-*"));
            Assert.Equal("days\n", File.ReadAllText(Path.Combine(kept, "audit", "new.jsonl")));
        });
    }

    [BashFact]
    public void Linux_keeps_the_marker_when_the_new_one_cannot_be_written_and_goes_on()
    {
        OnLinuxMachine("""
            mg_phase=guarded
            install_from_legacy
            chmod() { case "$*" in *migrated-from-apdlc.new*) return 1 ;; esac; }
            set +e
            write_stage healthy && echo WRITTEN
            echo "STAGE $(read_stage)"
            undo_migration
            show run.apdlc
            """, (_, run) =>
        {
            Assert.DoesNotContain("WRITTEN", run.Stdout);
            InOrder(run.Stdout, "STAGE started", "HAS run.apdlc");
            Assert.Contains("the marker could not be written", run.Stderr);
        });
    }

    [BashFact]
    public void Linux_going_on_compares_the_audit_that_was_copied()
    {
        OnLinuxMachine("""
            mkdir -p "$layout_data"
            cp -R "$mg_old_data/." "$layout_data/"
            echo '{"seq":2}' >> "$layout_data/audit/2026/a.jsonl"
            check_audit_carried "$mg_old_data" "$layout_data" && echo GROWN
            printf '\0\0\0\0\0\0\0\0\0\0\0' > "$layout_data/audit/2026/a.jsonl"
            check_audit_carried "$mg_old_data" "$layout_data"
            echo MISSED
            """, (_, run) =>
        {
            Assert.Contains("GROWN", run.Stdout);
            Assert.DoesNotContain("MISSED", run.Stdout);
            Assert.Contains("the copy was damaged", run.Stderr);
        });
    }

    [BashFact]
    public void Linux_looks_at_the_users_and_the_projects_for_old_variables()
    {
        OnLinuxMachine("""
            mkdir -p "$root/home/.claude" "$root/project/.claude"
            home_of() { echo "$root/home"; }
            running_variables() { printf 'APDLC_LIVE=hidden\n' | legacy_names "a running program of $1"; }
            touch "$root/account.someone"
            printf 'export APDLC_MODE=hidden\n# APDLC_NOTED=1\necho "${APDLC_READ:-}"\n' > "$root/home/.bashrc"
            printf '{ "env": { "APDLC_PORT": "hidden" } }\n' > "$root/home/.claude/settings.json"
            printf '{ "env": { "APDLC_DATA": "hidden" } }\n' > "$root/project/.claude/settings.local.json"
            echo "$root/project" > "$mg_staging/projects"
            check_no_legacy_variables "$mg_staging/projects"
            """, (_, run) =>
        {
            Assert.NotEqual(0, run.ExitCode);
            foreach (var name in new[] { "APDLC_LIVE (a running", "APDLC_MODE (", "names APDLC_PORT", "names APDLC_DATA" })
            {
                Assert.Contains(name, run.Stderr);
            }

            foreach (var absent in new[] { "hidden", "APDLC_NOTED", "APDLC_READ" })
            {
                Assert.DoesNotContain(absent, run.Stderr);
            }
        });
    }

    [BashFact]
    public void Linux_skips_a_client_that_is_no_local_account_and_says_the_state()
    {
        OnLinuxMachine("""
            echo "KNOWN '$(known_clients)'"
            mkdir -p "$root/etc/apdlc.removed.1"
            show_leftovers
            usermod() { return 6; }
            mg_phase=guarded
            install_from_legacy
            echo "STAGE $(read_stage)"
            show_state
            """, (_, run) =>
        {
            InOrder(run.Stdout, "KNOWN ''", "safe to delete", "apdlc.removed.1", "could not join", "STAGE started");
            InOrder(run.Stderr, "someone may connect to apdlc but is no account of this machine", "state of the machine: apdlc does not run, terroir does not run", "NO SERVICE IS RUNNING");
        });
    }

    // I4: the two functions of the macOS script with a launchd that answers "in progress" and lets go of
    // the daemon five questions later.
    [BashFact]
    public void MacOS_waits_for_a_daemon_that_is_still_going_down()
    {
        OnLinuxMachine("""
            layout_plist=$root/terroir.plist; layout_rundir_plist=$root/rundir.plist
            legacy_layout() { layout_service=apdlc; layout_account=apdlc; layout_plist=$root/apdlc.plist; layout_rundir_plist=$root/rundir.plist; }
            pgrep() { return 1; }
            echo 1000 > "$root/loaded"
            launchctl() {
              echo "$*" >> "$root/launchctl"
              left=$(cat "$root/loaded")
              case "$1" in
                bootout) echo 5 > "$root/loaded"; return 36 ;;
                print) [ "$left" -gt 0 ] || return 113; [ "$left" -gt 100 ] || echo $((left - 1)) > "$root/loaded" ;;
                bootstrap) case "$3" in *apdlc.plist) [ "$left" -eq 0 ] || return 37; echo 1000 > "$root/loaded" ;; esac ;;
              esac
            }
            legacy stop_service
            echo "STOPPED $(cat "$root/loaded")"
            echo 1000 > "$root/loaded"
            check_stopped() { die 'still there'; }
            set +e
            legacy stop_service
            legacy start_legacy
            echo "LOADED $(cat "$root/loaded")"
            grep -c 'bootstrap system .*apdlc.plist' "$root/launchctl"
            """, (_, run) => Assert.True(run.Stdout.Contains("STOPPED 0\nLOADED 1000\n1\n", StringComparison.Ordinal), run.Stdout + run.Stderr), os: HostOs.MacOS);
    }

    [PowerShellTheory, InlineData("")]
    public void Windows_names_the_old_variables_and_reads_a_custom_socket(string _)
    {
        OnWindowsMachine("""
            $env:APDLC_TEST_ONLY = 'hidden-value'
            Test-Run { Assert-NoLegacyVariables -Old $old }
            Say "SOCKET $((Get-SocketOf -Layout $old) -eq $old.Socket)"
            [IO.File]::WriteAllText($old.Config, "{`n  // ""socket"": ""D:\\no"",`n  ""socket"": ""D:\\own\\s.sock"" }")
            Say "SOCKET $(Get-SocketOf -Layout $old)"
            """, (_, output) =>
        {
            InOrder(output, "REFUSED", "APDLC_TEST_ONLY (process)", "SOCKET True", @"SOCKET D:\own\s.sock");
            Assert.DoesNotContain("hidden-value", output);
        });
    }
}
