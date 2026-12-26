using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// PowerShell indirections read before a call is judged (audit SEC-A02, decision D1): aliases,
/// Get-Command on a literal, concatenations of literals and functions that pass their arguments on.
/// </summary>
public class PsIndirectionTests
{
    [Theory]
    [InlineData("('gi'+'t')", "git")]
    [InlineData("'gi' + 't'", "git")]
    [InlineData("\"gi\" + 't'", "git")]
    [InlineData("'git'", "git")]
    [InlineData("((('git')))", "git")]
    [InlineData("(Get-Command git).Source", "git")]
    [InlineData("(Get-Command 'git').Path", "git")]
    [InlineData("(gcm git).Definition", "git")]
    [InlineData("(Get-Command -Name git).Name", "git")]
    [InlineData("gcm git", "git")]
    [InlineData("Get-Command git", "git")]
    [InlineData("(Get-Command git)", "git")]
    [InlineData("(Get-Command ('gi'+'t')).Source", "git")]
    public void StaticString_reads_literals(string expression, string expected) =>
        Assert.Equal(expected, PsIndirection.StaticString(expression));

    [Theory]
    [InlineData("('gi'+$x)")]
    [InlineData("\"g$x\"")]
    [InlineData("'gi' + \"`t\"")]
    [InlineData("(& vswhere -latest -find MSBuild.exe)")]
    [InlineData("'gxt' -replace 'x','i'")]
    [InlineData("'ls' | ForEach-Object { 'git' }")]
    [InlineData("(Get-Command $x).Source")]
    [InlineData("(Get-Command git).Parameters")]
    [InlineData("git")]
    [InlineData("")]
    [InlineData("{ git @args }")]
    public void StaticString_refuses_anything_else(string expression) =>
        Assert.Null(PsIndirection.StaticString(expression));

    [Fact]
    public void Aliases_reads_each_form()
    {
        var aliases = PsIndirection.Aliases("Set-Alias g git; sal -Name h -Value hg");
        Assert.Equal("git", aliases["g"]);
        Assert.Equal("hg", aliases["H"]);

        Assert.Equal("git", PsIndirection.Aliases("New-Alias -Name g -Value git")["g"]);
        Assert.Equal("git", PsIndirection.Aliases("nal g git -Force")["g"]);
        Assert.Equal("git", PsIndirection.Aliases("Set-Alias -Value 'git' -Name g -Scope Global")["g"]);
        Assert.Equal("git", PsIndirection.Aliases("set-alias -Name:g -Value:git")["g"]);
    }

    [Fact]
    public void Aliases_marks_an_alias_it_cannot_read()
    {
        // A target held in a variable, or an alias written through the alias: drive.
        Assert.Equal("", PsIndirection.Aliases("Set-Alias g $x")["g"]);
        Assert.Equal("", PsIndirection.Aliases("Set-Item alias:g git")["g"]);
    }

    [Fact]
    public void ArgsFunctions_holds_the_functions_passing_their_arguments_on()
    {
        var names = PsIndirection.ArgsFunctions("function g { git @args }; function s { Get-Date }");
        Assert.Contains("g", names);
        Assert.DoesNotContain("s", names);
        Assert.Contains("f", PsIndirection.ArgsFunctions("filter f { $input | git hash-object --stdin }"));
        Assert.Contains("p", PsIndirection.ArgsFunctions("function p { git $args[0] origin HEAD }"));
    }

    [Fact]
    public void Rewrite_puts_the_alias_target_in_place()
    {
        var rewritten = PsIndirection.Rewrite("Set-Alias g git; g push origin HEAD", out var unreadable);
        Assert.Contains("git push origin HEAD", rewritten);
        Assert.Null(unreadable);
    }

    [Fact]
    public void Rewrite_follows_an_alias_of_an_alias()
    {
        var rewritten = PsIndirection.Rewrite("Set-Alias g git; Set-Alias h g; h push origin HEAD", out var unreadable);
        Assert.Contains("git push origin HEAD", rewritten);
        Assert.Null(unreadable);
    }

    [Fact]
    public void Rewrite_reads_a_function_that_only_forwards_to_one_program()
    {
        var rewritten = PsIndirection.Rewrite("function g { git @args }; g push origin HEAD", out var unreadable);
        Assert.Null(unreadable);
        Assert.Contains("& git push origin HEAD", rewritten);
    }

    [Theory]
    [InlineData("function g { & $x @args }; g push origin HEAD")]
    [InlineData("function g { git @args; Get-Date }; g push origin HEAD")]
    [InlineData("function g { git @args }; function g { Get-Date }; g push origin HEAD")]
    public void Rewrite_refuses_a_function_passing_its_arguments_on(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.NotNull(unreadable);
        Assert.Contains("cannot be read before it runs", unreadable);
    }

    [Theory]
    [InlineData("& (Get-Command git) push origin HEAD")]
    [InlineData("& (gcm git) push origin HEAD")]
    [InlineData("& ('gi'+'t') push origin HEAD")]
    [InlineData("$g = 'gi' + 't'; & $g push origin HEAD")]
    [InlineData("$g = (Get-Command git).Source; & $g push origin HEAD")]
    [InlineData("Set-Alias g git; & g push origin HEAD")]
    [InlineData("$g = 'gi' + 't'; & \"$g\" push origin HEAD")]
    [InlineData("$t = Get-Command git; & $t.Source push origin HEAD")]
    [InlineData("& (gcm git).Source push origin HEAD")]
    public void Rewrite_resolves_the_call_operator(string command)
    {
        var rewritten = PsIndirection.Rewrite(command, out var unreadable);
        Assert.Contains("git push origin HEAD", rewritten);
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("Set-Alias g $x; g push origin HEAD")]
    [InlineData("& { git @args } push origin HEAD")]
    public void Rewrite_refuses_what_it_cannot_read(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.NotNull(unreadable);
    }

    [Theory]
    [InlineData("Set-Alias ll Get-ChildItem; ll")]
    [InlineData("function Show { Get-Date }; Show")]
    [InlineData("$v = 'git'; & $v status")]
    [InlineData("git status")]
    public void Rewrite_leaves_reads_readable(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("$p = (& vswhere -latest -find MSBuild.exe); & $p example.sln")]
    [InlineData("$g = 'gi'; $g += 't'; & $g push origin HEAD")]
    [InlineData("$g = 'ls'; Set-Variable g git; & $g push origin HEAD")]
    [InlineData("$g = 'ls'; $g = 'git'; & $g push origin HEAD")]
    [InlineData("$p = (& vswhere -latest -find MSBuild.exe); & \"$p\" example.sln")]
    [InlineData("$sb = { git @args }; & $sb push origin HEAD")]
    public void UnresolvedCall_names_a_call_through_a_variable_it_cannot_read(string command) =>
        Assert.NotNull(PsIndirection.UnresolvedCall(command));

    [Theory]
    [InlineData("$v = 'git'; & $v status")]
    [InlineData("$p = (& vswhere -latest -find MSBuild.exe); & $p status")]
    [InlineData("$g = 'gi' + 't'; & $g push origin HEAD")]
    [InlineData("git status")]
    public void UnresolvedCall_passes_a_resolved_call_or_a_read(string command) =>
        Assert.Null(PsIndirection.UnresolvedCall(command));

    // Review round 1 (2026-12-16).

    [Theory]
    [InlineData("Set-Alias g git; . g push origin HEAD")]
    [InlineData("Set-Alias g git; return g push origin HEAD")]
    [InlineData("iex ('gi'+'t push origin HEAD')")]
    [InlineData("sal -n g -v git; g push origin HEAD")]
    public void Rewrite_reaches_more_call_forms(string command)
    {
        var rewritten = PsIndirection.Rewrite(command, out var unreadable);
        Assert.Contains("git push origin HEAD", rewritten);
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("function g { git @args }; . g push origin HEAD")]
    [InlineData("${function:g} = { git @args }; g push origin HEAD")]
    [InlineData("$function:g = { git @args }; g push origin HEAD")]
    [InlineData("New-Item function:g -Value { git @args }; g push origin HEAD")]
    [InlineData("Set-Item function:g { git @args }; g push origin HEAD")]
    [InlineData("function g([Parameter(ValueFromRemainingArguments)]$a) { git @a }; g push origin HEAD")]
    [InlineData("function g { param([Parameter(ValueFromRemainingArguments)]$r) git @r }; g push origin HEAD")]
    [InlineData("New-Item -Path alias: -Name g -Value git; g push origin HEAD")]
    [InlineData("ni -Path Alias:\\ -Name g -Value git; g push origin HEAD")]
    [InlineData("Import-Alias aliases.csv; g push origin HEAD")]
    [InlineData("${alias:g} = 'git'; g push origin HEAD")]
    [InlineData("Set-Variable -Name function:g -Value { git @args }; g push origin HEAD")]
    [InlineData("iex ('gi'+$x)")]
    public void The_guard_refuses_a_push_through_a_definition_it_reads_or_not(string command) =>
        Assert.NotNull(Judge(command));

    [Theory]
    [InlineData("sal -n ll -v Get-ChildItem; ll")]
    public void Rewrite_lets_reads_pass_after_a_definition(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    [Fact]
    public void Aliases_prefers_the_cmdlet_parameters_on_a_short_option() =>
        Assert.Equal("Get-ChildItem", PsIndirection.Aliases("sal -n ll -v Get-ChildItem")["ll"]);

    [Theory]
    [InlineData("(Get-Command python -ErrorAction Stop).Source", "python")]
    [InlineData("(Get-Command -CommandType Application git).Source", "git")]
    [InlineData("(gcm -Name:git -ea 0).Path", "git")]
    public void StaticString_skips_Get_Command_parameters(string expression, string expected) =>
        Assert.Equal(expected, PsIndirection.StaticString(expression));

    [Fact]
    public void UnresolvedCall_passes_a_located_tool_read_with_Get_Command_parameters() =>
        Assert.Null(PsIndirection.UnresolvedCall("$py = (Get-Command python -ErrorAction Stop).Source; & $py -m pytest"));

    // Review round 2 (2026-12-16).

    [Theory]
    [InlineData("${function:g} = { git @args }; $o.r = g push origin HEAD")]
    [InlineData("${function:g} = { git @args }; $a[0] = g push origin HEAD")]
    [InlineData("${function:g} = { git @args }; $x ??= g push origin HEAD")]
    [InlineData("${function:g} = { git @args }; $x, $y = g push origin HEAD")]
    [InlineData("${function:g} = { git @args }; Write-Output \"$(g push origin HEAD)\"")]
    [InlineData("${function:g} = { git @args }; Get-ChildItem -Filter \"$(g push)\"")]
    [InlineData("${function:g} = { git @args }; if ($true) { g push origin HEAD }")]
    [InlineData("Set-Item ('func'+'tion:g') { git @args }; g push origin HEAD")]
    [InlineData("Set-Item \"fun`ction:g\" { git @args }; g push origin HEAD")]
    [InlineData("$d='function'; Set-Item \"${d}:g\" { git @args }; g push origin HEAD")]
    [InlineData("$ExecutionContext.InvokeProvider.Item.New('alias:','g','Alias','git',$true); g push origin HEAD")]
    [InlineData("$ExecutionContext.InvokeCommand.InvokeScript('Set-Al'+'ias g git'); g push origin HEAD")]
    [InlineData("[scriptblock]::Create('Set-Alias g git').Invoke(); g push origin HEAD")]
    public void The_guard_refuses_a_push_through_a_definition_it_cannot_read(string command) =>
        Assert.NotNull(Judge(command));

    [Theory]
    [InlineData("Set-Content notes.md $body; dotnet build")]
    [InlineData("git commit -m \"fix(rules): judge iex text\"")]
    [InlineData("git log --grep \"iex fix\"")]
    [InlineData("Write-Output 'iex is risky'")]
    [InlineData("Select-String -Path *.ps1 -Pattern 'Invoke-Expression '")]
    [InlineData("Get-Help Invoke-Expression -Full")]
    public void Rewrite_leaves_reads_and_quoted_text_readable(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    [Fact]
    public void Many_item_cmdlet_words_before_a_drive_are_read_without_a_regex_timeout()
    {
        // A lazy pattern from every cmdlet word to the drive was quadratic (the regex timeout, 200 ms, at 6 KB);
        // 3 KB here stays under the 4096-character reading of one call, past which it is unread (fail closed).
        var command = string.Concat(Enumerable.Repeat("si ", 1000)) + "; alias:g; git status";
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("'x; iex (\"gi\"+$y)'")]
    [InlineData("Write-Output \"; iex $y\"")]
    public void Rewrite_skips_iex_inside_quoted_text(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    // Review round 3 (2026-12-16): rulings R1 to R3 and the iex regression.

    [Theory]
    [InlineData("Set-Item ('ali'+'as:Get-Date') git; Get-Date push origin HEAD")]
    [InlineData("Set-Item ('func'+'tion:g') { git @args } -PassThru | ForEach-Object ScriptBlock | ForEach-Object Invoke push origin HEAD")]
    [InlineData("& Set-Item ('func'+'tion:g') { git @args }; g push origin HEAD")]
    [InlineData("Microsoft.PowerShell.Management\\Set-Item ('func'+'tion:g') { git @args }; g push origin HEAD")]
    [InlineData("Set-Item -fo function:g { git @args }; g push origin HEAD")]
    [InlineData("New-PSDrive -Name F -PSProvider Function -Root ''; Set-Item F:g { git @args }; g push origin HEAD")]
    [InlineData("Set-Location function:; Set-Item g { git @args }; g push origin HEAD")]
    [InlineData("$c='git push origin HEAD'; . iex $c")]
    [InlineData("Write-Output \"$(iex $c)\"")]
    [InlineData("Microsoft.PowerShell.Utility\\Invoke-Expression $c")]
    [InlineData("function g { git @args }; Get-Item function:g | ForEach-Object ScriptBlock | ForEach-Object Invoke push origin HEAD")]
    public void The_guard_refuses_a_push_after_a_definition_it_cannot_read(string command) =>
        Assert.NotNull(Judge(command));

    // Round 4 (2026-12-16), ruling D-c: after a definition the guard cannot read, a later statement is
    // judged at the call site, not refused wholesale.
    [Theory]
    [InlineData("Import-Alias aliases.csv; git status")]
    [InlineData("New-Item -Path alias: -Name g -Value git; Get-ChildItem")]
    [InlineData("${function:g} = { git @args }; git status")]
    [InlineData("${function:g} = { git @args }; $s = git log --oneline -3")]
    [InlineData("if ($x) { Import-Alias aliases.csv }; git status")]
    [InlineData("Copy-Item $src $dst -Force; npm test")]
    public void The_guard_passes_reads_after_a_definition_it_cannot_read(string command) =>
        Assert.Null(Judge(command));

    // The whole remote-writes rule (core checks only) on a PowerShell command: null to allow.
    private static string? Judge(string command) =>
        new Terroir.Core.Rules.RemoteWritesRule(Terroir.Core.Rules.RemoteWritePolicy.Core).Verdict(command, "powershell", _ => null);

    [Fact]
    public void Rewrite_reads_iex_inside_a_subexpression_of_a_string()
    {
        var rewritten = PsIndirection.Rewrite("Write-Output \"$(iex 'git push origin HEAD')\"", out var unreadable);
        Assert.Contains("git push origin HEAD", rewritten);
        Assert.DoesNotContain("iex", rewritten);
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("Import-Alias aliases.csv")]
    [InlineData("Get-ChildItem -Recurse *.cs | ForEach-Object { (Get-Content $_.FullName) -replace 'foo','bar' | Set-Content $_.FullName }")]
    [InlineData("Get-ChildItem *.md | ForEach-Object { Copy-Item $_ backup\\ }")]
    [InlineData("foreach ($f in Get-ChildItem *.txt) { Copy-Item $f.FullName backup\\ }")]
    [InlineData("$path = Join-Path $PWD 'out.txt'; Set-Content $path 'x'; dotnet build")]
    [InlineData("Set-Content \"$env:TEMP\\a.txt\" 'x'; dotnet build")]
    [InlineData("Set-Content \"$PSScriptRoot\\x\" 'y'; npm test")]
    [InlineData("Set-Content -Path (Join-Path $PWD 'a.txt') -Value 'x'; dotnet build")]
    [InlineData("New-Item -ItemType Directory -Force $dir; dotnet build")]
    [InlineData("Set-Content notes.md $body; dotnet build")]
    public void Rewrite_does_not_take_ordinary_file_writes_for_definitions(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    // Round 4 (2026-12-16), rulings D-a and D-b: the call site.

    [Theory]
    [InlineData("mytool build", "git build")]
    [InlineData("g push origin HEAD", "git push origin HEAD")]
    [InlineData("& $env:G push origin HEAD", "git push origin HEAD")]
    [InlineData("& 'g' push", "git push")]
    [InlineData("$r = g push origin HEAD", "git push origin HEAD")]
    [InlineData("if ($true) { g push }", "git push")]
    [InlineData("Write-Output \"$(g push)\"", "git push")]
    [InlineData("return g push", "git push")]
    [InlineData("./g.exe push", "git push")]
    [InlineData("$a = 'push'; g $a origin", "git 'push' origin")]
    [InlineData("$a = 'push'; g @a", "git 'push'")]
    [InlineData("g @a", "git 'value'")]
    [InlineData("$a = 'push','origin'; git @a", "git 'push' 'origin'")]
    [InlineData("$a = @('status'); $a[0] = 'push'; git @a", "git $a")]
    [InlineData("foreach ($a in @(@('fetch'), @('push', 'origin'))) { git @a }", "git 'push' 'origin'")]
    [InlineData("g (Get-Verb) origin", "git 'value' origin")]
    [InlineData("& $env:G (Get-Verb) origin", "git $expr origin")]
    [InlineData("Set-Item $p { x }; Get-Date push", "git push")]
    [InlineData("function Get-Date { git @args }; Get-Date push", "git push")]
    [InlineData("function g { 'x' }; Set-Item $p { x }; g $v", "git $v")]
    [InlineData("throw 1; Get-Date push; trap { Set-Item function:Get-Date { x }; continue }", "git push")]
    [InlineData("Set-Item ('ali'+'as:New-PSDrive') git; New-PSDrive push", "git push")]
    [InlineData("Import-Module x; Invoke-Pester -Path $p", "git -Path:$p")]
    [InlineData("Import-Module x; Write-Output $y", "git $y")]
    [InlineData("Add-Type -Path x.dll; Write-Host $y", "git $y")]
    [InlineData("using module x; Write-Host $y", "git $y")]
    [InlineData("$env:PATH = 'x'; Get-Command push", "git push")]
    [InlineData("./fwd.cmd push", "git push")]
    [InlineData("./build.ps1 -Configuration Release", "git -Configuration Release")]
    [InlineData("git ('pu'+'sh') origin", "git 'push' origin")]
    // A located program is judged by its name, as itself (gate of 2026-12-18).
    [InlineData("& (Join-Path $root 'git.exe') push origin HEAD", "git push origin HEAD")]
    [InlineData("$m = & vswhere -latest -find 'MSBuild\\**\\Bin\\MSBuild.exe' | Select-Object -First 1; & $m x.sln", "MSBuild x.sln")]
    [InlineData("$g = \"$env:X\\git.exe\"; & $g push origin main", "git push origin main")]
    public void CallSiteReading_judges_a_call_as_the_guarded_program(string command, string line)
    {
        var reading = PsIndirection.CallSiteReading(command, ["git"], out var unreadable);
        Assert.Null(unreadable);
        Assert.NotNull(reading);
        Assert.Contains(line, reading.Split(";\n"));
    }

    [Theory]
    [InlineData("dotnet build")]
    [InlineData("Get-Date push origin HEAD")]
    [InlineData("git push origin HEAD")]
    [InlineData("Write-Output 'g push; h push'")]
    [InlineData("$x = 1..3 | ForEach-Object { $_ * 2 }")]
    [InlineData("$h = @{ a = 'b' }")]
    [InlineData("dotnet build -p:Configuration=Release 2>&1")]
    [InlineData("C:\\tools\\MSBuild.exe example.sln")]
    [InlineData("Microsoft.PowerShell.Utility\\Write-Output push")]
    [InlineData("Get-ChildItem *.md | ForEach-Object { (Get-Content $_) -replace 'a','b' | Set-Content $_ }")]
    [InlineData("function Get-Date { 'x' }; Get-Date push")]
    [InlineData("$c = { param($s) $s.Trim() }; & $c $x")]
    public void CallSiteReading_leaves_known_commands_alone(string command)
    {
        Assert.Null(PsIndirection.CallSiteReading(command, ["git"], out var unreadable));
        Assert.Null(unreadable);
    }

    [Fact]
    public void CallSiteReading_judges_each_program_given() =>
        Assert.Equal(["git push", "gh push"], PsIndirection.CallSiteReading("g push", ["git", "gh"], out _)!.Split(";\n"));

    [Fact]
    public void CallSiteReading_refuses_more_unknown_calls_than_it_judges()
    {
        var command = string.Concat(Enumerable.Range(0, 20000).Select(i => $"mytool f{i}.txt; "));
        PsIndirection.CallSiteReading(command, ["git"], out var unreadable);
        Assert.NotNull(unreadable);
    }

    [Fact]
    public void CallSiteReading_judges_a_repeated_call_once()
    {
        var command = string.Concat(Enumerable.Repeat("mytool build; ", 50000));
        Assert.Equal("git build", PsIndirection.CallSiteReading(command, ["git"], out var unreadable));
        Assert.Null(unreadable);
    }

    [Theory]
    [InlineData("$b = -join ('gi','t push origin HEAD'); Set-Item function:g $b; g")]
    [InlineData("$b = Get-Content x.txt -Raw; Set-Item ('func'+'tion:g') -Value $b; g")]
    [InlineData("$b | Set-Item function:g; g")]
    [InlineData("${function:g} = $b; g")]
    [InlineData("Set-Alias $n $t; Get-Date")]
    [InlineData("New-Item function:g -Target $b; g")]
    public void Rewrite_refuses_a_definition_whose_body_it_cannot_read(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.NotNull(unreadable);
        Assert.Contains("body", unreadable);
    }

    [Theory]
    [InlineData("$ExecutionContext.('Invoke'+'Provider').Item.New('function:','g','Function',$b,$true); g")]
    [InlineData("$ExecutionContext.\"Invoke`Provider\".Item.New('function:','g','Function',$b,$true); g")]
    [InlineData("$o.($n).Item.New('function:','g','Function',$b,$true); g")]
    [InlineData("$x = [scriptblock]::Create('Get-Date')")]
    [InlineData("[runspace]::DefaultRunspace.SessionStateProxy.InvokeProvider")]
    public void Rewrite_refuses_the_script_api_with_its_own_reason(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.NotNull(unreadable);
        Assert.Contains("script API", unreadable);
        Assert.DoesNotContain("defines an alias", unreadable);
    }

    [Theory]
    [InlineData("$h.($key)")]
    [InlineData("$tmp = New-TemporaryFile; Set-Content $tmp 'x'; dotnet run")]
    [InlineData("Set-Item function:g 'git status'; g")]
    [InlineData("Get-ChildItem *.md | ForEach-Object { (Get-Content $_) -replace 'a','b' | Set-Content $_ }")]
    public void Rewrite_reads_definitions_whose_body_it_reads(string command)
    {
        PsIndirection.Rewrite(command, out var unreadable);
        Assert.Null(unreadable);
    }

    // Task 3b (2026-12-17): output cmdlets after a signal the command writes, the search path written in
    // any spelling, a location the guard cannot tell.

    [Theory]
    [InlineData("Set-Item ('ali'+'as:Write-Host') git; Write-Host $v origin", "git $v origin")]
    [InlineData("function f { Write-Output $v }; Set-Item ('ali'+'as:Write-Output') git; f", "git $v")]
    [InlineData("Get-ChildItem | Set-Location; Set-Item Get-Date git; Get-Date push", "git push")]
    [InlineData("Set-Location -; Set-Item Get-Date git; Get-Date push", "git push")]
    [InlineData("Push-Location +; Set-Item Get-Date git; Get-Date push", "git push")]
    [InlineData("Set-Location; Set-Item Get-Date git; Get-Date push", "git push")]
    [InlineData("Push-Location -StackName s; Set-Item Get-Date git; Get-Date push", "git push")]
    [InlineData("Add-Type -AssemblyName System.Web; Set-Item ('ali'+'as:Write-Host') git; Write-Host $v", "git $v")]
    public void CallSiteReading_judges_what_task_3b_found(string command, string line)
    {
        var reading = PsIndirection.CallSiteReading(command, ["git"], out var unreadable);
        Assert.Null(unreadable);
        Assert.NotNull(reading);
        Assert.Contains(line, reading.Split(";\n"));
    }

    [Theory]
    [InlineData("$env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("$env:PSModulePath = 'x'; Write-Host hi", "Write-Host")]
    [InlineData("Set-Item ('en'+'v:PATH') x; git status", "git")]
    [InlineData("$n = 'PATH'; Set-Item \"env:$n\" x; npm test", "npm")]
    [InlineData("$n = -join ('PA','TH'); Set-Item \"env:$n\" x; npm test", "npm")]
    [InlineData("[Environment]::SetEnvironmentVariable($n, 'x'); Get-Date", "Get-Date")]
    [InlineData("Set-Location env:; Set-Item PATH x; dotnet", "Set-Item")]
    [InlineData("Get-ChildItem | Set-Location; New-Item -Name PATH -Value x; dotnet", "dotnet")]
    [InlineData("New-PSDrive -Name E -PSProvider Environment -Root ''; Set-Item E:PATH x; dotnet", "dotnet")]
    [InlineData("Set-Item Environment::PATH x; dotnet", "dotnet")]
    [InlineData("$b = -join ('g','it'); Set-Content x\\dotnet.ps1 $b; $env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("Set-Content x\\dotnet.ps1 'git'; Copy-Item $src x\\; $env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("Add-Content x\\dotnet.ps1 'git'; $env:PATH = 'x'; dotnet", "dotnet")]
    // Fix round 1: a written body is not read (C2), the other spellings of the write (C1), a dynamic call (C3).
    [InlineData("Set-Content x\\dotnet.ps1 'git push'; $env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("Set-Content x\\dotnet.ps1 'Write-Output hi'; $env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("[Environment]::'SetEnvironmentVariable'('PATH', 'x'); dotnet", "dotnet")]
    [InlineData("[Environment]::\"SetEnvironmentVariable\"('PATH', 'x'); dotnet", "dotnet")]
    [InlineData("[Environment]::('Set'+'EnvironmentVariable')('PATH', 'x'); dotnet", "dotnet")]
    [InlineData("[Environment]::Set`EnvironmentVariable('PATH', 'x'); dotnet", "dotnet")]
    [InlineData("$env:PATH, $z = 'x', 1; dotnet", "dotnet")]
    [InlineData("$a, ${env:Path} = 1, 'x'; dotnet", "dotnet")]
    [InlineData("foreach ($env:PATH in @('x')) { dotnet }", "dotnet")]
    [InlineData("[ref]$env:PATH; dotnet", "dotnet")]
    [InlineData("$env:PATH ??= 'x'; dotnet", "dotnet")]
    [InlineData("Set-Item env:XYZ x; Rename-Item env:XYZ PATH; dotnet", "dotnet")]
    [InlineData("Copy-Item env:XYZ -Destination PATH; dotnet", "dotnet")]
    [InlineData("$n = -join ('PA','TH'); Move-Item Env:\\XYZ $n; dotnet", "dotnet")]
    [InlineData("$env:PATH = 'x'; Get-Command dotnet | % { & $_ }", "$_")]
    [InlineData("$env:PATH = 'x'; & $tool", "$tool")]
    [InlineData("$env:PATH = 'C:\\Program Files\\nodejs;' + $env:PATH; npm install", "npm")]
    [InlineData("$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';C:\\x'; node", "node")]
    // Fix round 2: any target spelling (C1), built-in cmdlets (N1), persistent environment writes (N3).
    [InlineData("$env:PATH <#c#> = 'x'; dotnet", "dotnet")]
    [InlineData("$env:PATH, [int]$z = 'x', 1; dotnet", "dotnet")]
    [InlineData("($env:PATH) = 'x'; dotnet", "dotnet")]
    [InlineData("$env:PATH, <#c#> $z = 'x', 1; dotnet", "dotnet")]
    [InlineData("$env:PATH `\n= 'x'; dotnet", "dotnet")]
    [InlineData("[string]$Env:Path = 'x'; dotnet", "dotnet")]
    [InlineData("$x = $env:PATH = 'x'; dotnet", "dotnet")]
    [InlineData("${env:P`ATH} = 'x'; dotnet", "dotnet")]
    [InlineData("mytool $env:PATH; dotnet", "dotnet")]
    [InlineData("Clear-Item env:PATH; dotnet", "dotnet")]
    [InlineData("$env:PATH = 'x'; Get-ChildItem", "Get-ChildItem")]
    [InlineData("$env:PATH = 'x'; ls", "ls")]
    [InlineData("$env:PATH = 'x'; Write-Host hi", "Write-Host")]
    [InlineData("$env:PATH = 'x'; echo hi", "echo")]
    [InlineData("$env:PATH = 'x'; sc stop x", "sc")]
    [InlineData("$env:Path = [System.Environment]::GetEnvironmentVariable(\"Path\",\"Machine\") + \";\" + [System.Environment]::GetEnvironmentVariable(\"Path\",\"User\"); node --version", "node")]
    [InlineData("Set-ItemProperty HKCU:\\Environment Path x; dotnet", "dotnet")]
    [InlineData("New-ItemProperty -Path 'HKCU:\\Environment' -Name Path -Value x; dotnet", "dotnet")]
    [InlineData("Set-ItemProperty Registry::HKEY_CURRENT_USER\\Environment Path x; dotnet", "dotnet")]
    [InlineData("Set-ItemProperty 'HKLM:\\SYSTEM\\ControlSet001\\Control\\Session Manager\\Environment' Path x; dotnet", "dotnet")]
    [InlineData("Get-Item HKCU:\\Environment | Set-ItemProperty -Name Path -Value x; dotnet", "dotnet")]
    [InlineData("$k = Get-Content key.txt; Set-ItemProperty $k Path x; dotnet", "dotnet")]
    [InlineData("Set-ItemProperty HKCU:\\Software\\..\\Environment Path x; dotnet", "dotnet")]
    [InlineData("setx PATH C:\\x; dotnet", "dotnet")]
    [InlineData("reg add HKCU\\Environment /v Path /d C:\\x /f; dotnet", "dotnet")]
    [InlineData("reg add $key /v Path /d C:\\x /f; dotnet", "dotnet")]
    [InlineData("reg import env.reg; dotnet", "dotnet")]
    [InlineData("[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true).SetValue('Path', 'x'); dotnet", "dotnet")]
    [InlineData("[Environment]::SetEnvironmentVariable('Path', 'x', 'User'); dotnet", "dotnet")]
    [InlineData("[Environment]::SetEnvironmentVariable('GIT_X', '1', 'Machine'); dotnet", "dotnet")]
    [InlineData("[Environment]::SetEnvironmentVariable('GIT_X', '1', $t); dotnet", "dotnet")]
    public void CallSiteReading_refuses_a_program_the_search_path_may_shadow(string command, string program)
    {
        PsIndirection.CallSiteReading(command, ["git"], out var unreadable);
        Assert.NotNull(unreadable);
        Assert.Contains($"a call of {program} after the command changes the program search path", unreadable);
    }

    [Theory]
    [InlineData("$env:DOTNET_NOLOGO = '1'; dotnet build")]
    [InlineData("Set-Item env:DOTNET_NOLOGO 1; dotnet build")]
    [InlineData("[Environment]::SetEnvironmentVariable('GIT_' + $x, '1'); git status")]
    [InlineData("Set-Content $out 'x'; dotnet build")]
    [InlineData("$tmp = New-TemporaryFile; Set-Content $tmp 'x'; dotnet run")]
    [InlineData("dotnet build; $env:PATH = 'x'")]
    [InlineData("Import-Module x; Write-Output $y")]
    [InlineData("$env:Path = [System.Environment]::GetEnvironmentVariable(\"Path\",\"Machine\") + \";\" + [System.Environment]::GetEnvironmentVariable(\"Path\",\"Machine\"); node --version")]
    // Fix round 2: reads of PATH stay reads (C1), the always-loaded commands are not shadowed (N1).
    [InlineData("$p = $env:PATH; dotnet build")]
    [InlineData("$h = @{ p = $env:PATH }; dotnet build")]
    [InlineData("Write-Output $env:PATH; dotnet build")]
    [InlineData("dotnet build /p:X=$env:PATH")]
    [InlineData("if ($env:PATH -like '*node*') { npm test }")]
    [InlineData("while ($env:Path.Length -gt 0) { break }; npm test")]
    [InlineData("foreach ($p in $env:PATH -split ';') { $p }; dotnet build")]
    [InlineData("$env:PATH -split ';' | Select-String dotnet; dotnet build")]
    [InlineData("$env:PATH.Split(';').Count; dotnet build")]
    [InlineData("Get-Item env:PATH; dotnet build")]
    [InlineData("Write-Output \"$env:PATH\"; dotnet build")]
    [InlineData("$env:PATH = 'x'; Get-Command dotnet | ForEach-Object { $_.Source }")]
    [InlineData("Add-Type -AssemblyName System.Web; Write-Host $q")]
    [InlineData("Set-ItemProperty -Path HKCU:\\Software\\Example -Name X -Value 1; dotnet build")]
    [InlineData("Get-ItemProperty HKCU:\\Environment; dotnet build")]
    [InlineData("$env:PATH = [Environment]::GetEnvironmentVariable('path','machine'); npm install")]
    [InlineData("$env:PATH = 'x'; & 'C:\\tools\\x.exe'")]
    [InlineData("$env:PATH = 'x'; $t = 'C:\\tools\\x.exe'; & $t")]
    [InlineData("Rename-Item a.txt PATH; dotnet build")]
    [InlineData("Write-Output $env:PATH, 1; dotnet build")]
    public void CallSiteReading_leaves_these_alone_after_task_3b(string command)
    {
        PsIndirection.CallSiteReading(command, ["git"], out var unreadable);
        Assert.Null(unreadable);
    }
}
