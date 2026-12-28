using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The PowerShell indirections a command sets up for itself, read before it is judged (audit SEC-A02,
/// decision D1 of 2026-12-16): an alias it defines (<c>Set-Alias</c>, <c>New-Alias</c>, <c>sal</c>,
/// <c>nal</c>), a call operator on <c>Get-Command</c> or <c>gcm</c> of a literal, on a concatenation
/// of literals, or on a variable the command sets to one of those. What resolves is put in place so
/// the rules judge the call that runs; a function or script block passing its arguments on, or a call
/// operator on an expression that does not resolve, cannot be read before it runs.
/// Every pattern here is a constant run through <see cref="Ps.Rx"/>: nothing is built from the command.
/// </summary>
public static partial class PsIndirection
{
    // Nesting this reader follows inside one expression (parentheses around parentheses).
    private const int MaxDepth = 32;

    // An alias chain followed this far is taken as unreadable.
    private const int MaxChain = 8;

    // A word with nothing PowerShell expands or evaluates: a bare name or path.
    private const string BareWord = @"^[\w.\\/:~-]+$";

    private const string SingleQuoted = @"^'((?:[^']|'')*)'$";
    private const string DoubleQuoted = @"^""([^""$`]*)""$";

    // Get-Command or gcm on one argument, as a whole expression, or in parentheses with a property
    // that gives the program's name or path.
    private const string GetCommand = @"(?is)^(?:Get-Command|gcm)\s+(?:-Name\s+)?(?<arg>.+)$";
    private const string GetCommandProperty =
        @"(?is)^\(\s*(?:Get-Command|gcm)\s+(?:-Name\s+)?(?<arg>.+)\s*\)\s*\.\s*(?:Source|Path|Definition|Name)$";

    private const string AliasDefinition = @"(?i)(?<![\w$-])(?:Set-Alias|New-Alias|sal|nal)(?![\w-])(?<rest>[^;\r\n|}]*)";

    // A cmdlet that writes an item on the alias: drive (Set-Item alias:g git), or reads aliases from a file.
    private const string AliasDrive =
        @"(?i)(?<![\w$-])(?<cmd>Set-Item|si|New-Item|ni|Copy-Item|cpi|copy|cp|Move-Item|mi|move|mv|Rename-Item|rni|ren|Import-Alias|ipal)(?![\w-])(?<rest>[^;\r\n|}]*)";
    private const string AliasDriveName = @"(?i)alias:[\\/]?(?<name>[\w.-]+)";
    private const string ImportAlias = @"(?i)\b(?:Import-Alias|ipal)\b";

    // The function keyword and its name; the parameter list and the body are read by hand (brackets nest).
    private const string FunctionDefinition =
        @"(?i)(?<![\w$-])(?:function|filter)\s+(?:(?:global|script|local|private):)?(?<name>[\w.-]+)";

    // A body that passes on what it was given: $args, $input, the bound parameters, any splat
    // (@args, @a), or a parameter taking the remaining arguments.
    private const string PassesArguments = @"(?i)[$@](?:args|input|PSBoundParameters)\b|ValueFromRemainingArguments";

    // A splat at a word start (a mail address or an XPath step is none), outside quoted text.
    private const string Splat = @"(?<![^\s;|{(,=])@\w+";

    // Whether a function or script block body passes on what it was given: $args, $input, the bound
    // parameters anywhere, or a splat outside quoted text (gate of 2026-12-18: t@t in a mail
    // address and [@xsi:type] in an XPath string pass nothing on).
    internal static bool PassesOn(string text)
    {
        if (Ps.Match(text, PassesArguments))
        {
            return true;
        }

        var quoted = QuotedMask(text);
        return Ps.RxMatches(text, Splat).Any(m => !quoted[m.Index]);
    }

    // Definitions the guard does not read exactly (decision D1 rulings, 2026-12-16): an item cmdlet
    // in any call form (behind & or ., module-qualified, quoted) whose path names the alias: or
    // function: drive or could name it; a drive variable; a drive mapped onto those providers; a
    // location moved onto them before a relative item; aliases imported from a file. The provider and
    // script APIs run what the guard cannot read and are refused outright.
    // A cmdlet in a call position (behind & or ., module-qualified, quoted): the name first, then a
    // lookbehind checks what stands before it (a statement start). Written that way round the scan
    // stays fast on a long command (round 5); the match starts at the name.
    private const string CallPrefixBehind = @"(?<=(?:^|[;|\r\n{(=]|&&)\s*(?:&\s*|\.\s+)?['""]?(?:[\w.]+\\)?";
    private const string ItemNames =
        "Set-Item|si|New-Item|ni|Copy-Item|cpi|copy|cp|Move-Item|mi|move|mv|Rename-Item|rni|ren|Set-Content|sc|Add-Content|ac|Set-Variable|sv|New-Variable|nv";
    private const string DriveNames = "New-PSDrive|ndr|mount";
    private const string LocationNames = "Set-Location|Push-Location|sl|cd|chdir|pushd";
    private const string ItemCmdlet =
        @"(?i)(?<![\w$-])(?<cmd>" + ItemNames + @")['""]?(?![\w-])" + CallPrefixBehind + "(?:" + ItemNames + @")['""]?)" + NotAKey;
    private const string DriveCmdlet =
        @"(?i)(?<![\w$-])(?:" + DriveNames + @")['""]?(?![\w-])" + CallPrefixBehind + "(?:" + DriveNames + @")['""]?)" + NotAKey;
    private const string LocationCmdlet =
        @"(?i)(?<![\w$-])(?:" + LocationNames + @")['""]?(?![\w-])" + CallPrefixBehind + "(?:" + LocationNames + @")['""]?)" + NotAKey;
    // A hashtable key or an assignment (`@{ ac = 1 }`, `$o.cd = 2`) is no call (gate of 2026-12-18).
    private const string NotAKey = @"(?!\s*=(?!=))";
    private const string ListingCmdlet = @"(?i)(?<![\w$-])(?:Get-ChildItem|gci|ls|dir)(?![\w-])";
    // A double-quoted string with no subexpression or backtick, as a variable's source: judged as a path itself.
    private const string PlainString = @"^""[^""$`(]*(?:\$\{?\w+(?::\w+)?\}?[^""$`(]*)*""$";
    // The text before a block that binds $_ to something else (a ForEach-Object or Where-Object block,
    // switch, catch, trap).
    private const string BindsItem =
        @"(?i)(?:(?<![\w-])(?:ForEach-Object|%|foreach|Where-Object|\?|where)(?:\s+-(?:Process|FilterScript|Begin|End))?\s*|\b(?:switch|catch|trap)\b[^{};]*)$";
    // Filters between the listing and the block pass its items on unchanged: Where-Object with a block
    // of its own (no nested block), Sort-Object by plain names (gate of 2026-12-18).
    private const string ListingFeed =
        @"(?i)(?:^|[;\r\n{(])\s*(?:Get-ChildItem|gci|ls|dir)(?![\w-])(?<words>[^;\r\n|{}()$`+]*)" +
        @"(?:\|\s*(?:Where-Object|where|\?)\s*\{[^{}]*\}\s*|\|\s*(?:Sort-Object|sort)(?![\w-])[^;\r\n|{}()$`+@]*)*" +
        @"\|\s*(?:ForEach-Object|%|foreach)(?:\s+-Process)?\s*$";
    private const string EnvironmentWrite = @"(?i)\$env:(?<name>\w+)\s*[+*/%?-]?=(?!=)|(?<![$\w])env:[\\/]?(?<name>\w+)";
    private const string ListingForeach = @"(?i)\bforeach\s*\(\s*\$(?<name>\w+)\s+in\s+(?:Get-ChildItem|gci|ls|dir)(?![\w-])";
    private const string DriveVariable = @"(?i)\$\{?(?:alias|function):";
    private const string DriveName = @"(?i)(?:alias|function):";
    private const string ProviderName = @"(?i)alias|function";
    private const string OtherDrive = @"^[A-Za-z][\w]*:";
    private const string Rooted = @"^(?:[A-Za-z][\w]*:|[\\/~])";
    private const string ScriptApi =
        @"(?i)\b(?:InvokeProvider|SessionState|SessionStateProxy|InvokeCommand)\b|\[scriptblock\]::Create|\.Invoke\(|(?:ForEach-Object|%)\s+(?:-MemberName\s+)?['""]?(?:Invoke|InvokeReturnAsIs|ScriptBlock)\b";

    // A path argument read as a variable, with members after it ($_.FullName, $f.Name).
    private const string PathVariable = @"\$(?:\{(?<scope>\w+:)?(?<name>\w+)\}|(?<scope>env:)?(?<name>\w+))(?:\.\w+)*";
    private const string SafeJoin =
        @"(?i)^\(?\s*Join-Path\s+(?:-Path\s+)?(?<first>""[^""]*""|'[^']*'|\$\{?(?:env:)?\w+\}?[^\s)]*|[^\s()$`+]+)";

    // The item cmdlets' options whose value is a path, the options known to take a value, the
    // switches known to take none (exact names only: an abbreviation is not guessed).
    private static readonly string[] PathOptions = ["path", "literalpath", "pspath", "lp", "destination", "newname", "name"];
    private static readonly string[] ValueOptions =
    [
        "value", "itemtype", "type", "encoding", "filter", "include", "exclude", "credential", "stream", "delimiter",
        "erroraction", "ea", "warningaction", "wa", "errorvariable", "ev", "outvariable", "ov", "scope", "option", "description", "visibility",
    ];
    private static readonly string[] ItemSwitches =
        ["force", "passthru", "confirm", "whatif", "nonewline", "recurse", "container", "asbytestream", "verbose", "debug"];

    // Variables that hold a file-system location whatever the command did before them.
    private static readonly string[] FileVariables = ["PSScriptRoot", "HOME", "PWD"];

    // The environment's folders: a path under one, when the command does not write it, is on the file system.
    private static readonly string[] FolderVariables =
        ["TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "ProgramData", "ProgramFiles", "ProgramW6432", "windir", "SystemRoot",
         "PUBLIC", "ALLUSERSPROFILE", "CommonProgramFiles", "HOMEDRIVE"];

    // A path that starts with a variable: $name, ${name}, $env:NAME, ${env:NAME}, then a separator, a closing quote or nothing.
    private const string RootVariable = @"(?i)^\$(?:\{(?<env>env:)?(?<name>\w+)\}|(?<env>env:)?(?<name>\w+))(?=[\\/""]|$)";

    private const int MaxRootDepth = 6;

    /// <summary>
    /// The value of <c>($s -replace 'a', 'b')</c> when $s holds a literal and the pattern is a plain
    /// word (letters, digits, - and _): the literal with the word replaced; null otherwise.
    /// </summary>
    internal static string? ReplacedLiteral(string expression, Dictionary<string, string?> values) =>
        Ps.RxMatch(expression.Trim(), ReplacedPath) is { Success: true } m && values.TryGetValue(m.Groups["name"].Value, out var original) &&
        original is not null
            ? Regex.Replace(original, Regex.Escape(m.Groups["from"].Value), m.Groups["to"].Value.Replace("$", "$$", StringComparison.Ordinal),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
            : null;

    // A variable with one plain word (letters, digits, - and _) replaced by another: ($s -replace 'a', 'b').
    private const string ReplacedPath = @"(?i)^\(\s*\$(?<name>\w+)\s+-[ic]?replace\s+'(?<from>[\w-]+)'\s*,\s*'(?<to>[\w.-]*)'\s*\)$";

    // A call that makes a new temporary file and gives it.
    private const string TemporaryFile = @"(?i)^(?:New-TemporaryFile|\[(?:System\.)?IO\.Path\]::GetTempFileName\(\s*\))$";

    // Variables whose value comes from outside the command's own text.
    private static readonly string[] OutsideVariables = ["_", "PSItem", "input", "args", "Matches", "this", "PSBoundParameters"];

    // The environment drive (env:, or the provider path Environment::), and the search path on it.
    private const string EnvironmentDrive = @"(?i)^(?:env|Environment):$";
    private const string SearchPathItem = @"(?i)^(?:(?:Microsoft\.PowerShell\.Core\\)?Environment::|env:)[\\/]?(?<name>PATH|PATHEXT|PSModulePath)?$";

    // 0 when a path does not name the search path, 1 for PATH or PATHEXT, 2 for the module path or
    // the drive itself (an item named apart, with -Name).
    private static int SearchName(string path) =>
        Ps.Matches(path.Trim(), SearchPathItem) is not { Success: true } m ? 0
            : m.Groups["name"].Success && !m.Groups["name"].Value.Equals("PSModulePath", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    // Reading the rest of one call (its own words), at most this far: a longer one is not taken as a read.
    private const int MaxCallText = 4096;

    // A variable assignment: the operator is kept, so += and the like are seen.
    private const string Assignment =
        @"(?i)(?<![\w`$])\$(?:(?:global|script|local|private):)?(?<name>\w+)(?![\w:])\s*(?<op>[+*/%-]?=)(?!=)";

    // The other ways a command sets a variable; the names they set are not read.
    private const string VariableCmdlet =
        @"(?i)(?<![\w$-])(?:Set-Variable|New-Variable|sv|nv|Clear-Variable|clv|Remove-Variable|rv)(?![\w-])(?<rest>[^;\r\n|}]*)";
    private const string ForeachVariable = @"(?i)\bforeach\s*\(\s*\$(?:\w+:)?(?<name>\w+)\s+in\b";
    private const string RefVariable = @"(?i)\[ref\]\s*\$(?:\w+:)?(?<name>\w+)";
    private const string MultipleAssignment = @"(?i)(?<list>(?:\$(?:\w+:)?\w+\s*,\s*)+\$(?:\w+:)?\w+)\s*=(?!=)";
    private const string BracedAssignment = @"(?i)\$\{(?:\w+:)?(?<name>\w+)\}\s*[+*/%-]?=(?!=)";
    private const string CommonVariableParameter =
        @"(?i)\s-(?:OutVariable|ov|ErrorVariable|ev|WarningVariable|wv|InformationVariable|iv|PipelineVariable|pv)\s*:?\s*['""]?\+?(?<name>\w+)";
    // A folder or file named gv in a path (C:\x\gv, gv.txt) is no call (gate of 2026-12-18).
    private const string VariableObject =
        @"(?i)(?<![\w$\\/.-])(?:Get-Variable|gv)(?![\w.-])|PSVariable|\$ExecutionContext\b";
    private const string VariableDrive = @"(?i)\bvariable:[\\/]?(?<name>\w+)";
    private const string VariableName = @"(?i)\$(?:\w+:)?(?<name>\w+)";
    private const string PlainName = @"^\w+$";

    // The call operator (or dot-sourcing) on a variable, with any member access after it.
    private const string VariableCall =
        @"(?i)(?<![\w&$`])(?:&|(?<=^|[\s;|({=])\.)\s*\$(?:(?:global|script|local|private|using):)?(?<name>\w+)(?![\w:])(?<tail>(?:\.\w+|\[[^\]]*\])*)";
    private const string NameProperty = @"(?i)^\.(?:Source|Path|Definition|Name)$";

    // The call operator (or dot-sourcing) on a double-quoted string, and a variable inside one.
    private const string QuotedCall = @"(?<![\w&$`])(?:&|(?<=^|[\s;|({=])\.)\s*""(?<body>[^""`]*)""";
    private const string StringVariable =
        @"\$(?:\{(?:(?:global|script|local|private):)?(?<name>\w+)\}|(?:(?:global|script|local|private):)?(?<name>\w+)(?![\w:]))";

    // One double-quoted word with backtick escapes and no variable, in parentheses (&("g`it")): a
    // spliced program word, which the spliced-program checks join and judge (core/spliced-programs).
    private const string SplicedLiteral = @"^\(\s*""[^""$]*""\s*\)$";

    // The call operator (or dot-sourcing) on a parenthesised expression or a script block.
    private const string ExpressionCall = @"(?<![\w&$`])(?:&|(?<=^|[\s;|({=])\.)\s*(?<open>[({])";
    private const string Member = @"^\s*\.\s*\w+";

    // A command word: at the start of a statement, after a pipe, a block, a parenthesis or an
    // assignment, behind the call operator or not, bare or quoted.
    private const string CommandWord =
        @"(?<=(?:^|[;|\r\n{(=]|&&)\s*)(?<op>&\s*|\.\s+)?(?<q>['""]?)(?<name>[A-Za-z_][\w.-]*)\k<q>(?=$|[\s;|)}])";

    // Any whole word, for the uses of a name the command defines: after a keyword, in an argument
    // (fail closed). Not a parameter (-g), a variable ($g), a member (.g), a splat (@g), a drive or
    // path part (alias:g, x\g), and not a word with an extension (g.exe).
    private const string WordUse = @"(?<![\w$.\-@:\\/`])(?<name>[A-Za-z_][\w-]*)(?![\w\-\\/:]|\.\w)";

    // Set-Alias's own parameters win over the common ones on a short option (-v is -Value).
    private static readonly string[] OwnValueParameters = ["name", "value", "scope", "option", "description"];
    private static readonly string[] OwnSwitchParameters = ["force", "passthru"];
    private static readonly string[] CommonValueParameters =
    [
        "erroraction", "warningaction", "informationaction", "progressaction",
        "errorvariable", "warningvariable", "informationvariable", "outvariable", "outbuffer", "pipelinevariable",
    ];

    private static readonly string[] CommonSwitchParameters = ["whatif", "confirm", "verbose", "debug"];

    // Get-Command's parameters that take a value (with their aliases) and its switches that keep the
    // result a command: skipped when its argument is read. Any other option leaves it unread.
    private static readonly string[] GetCommandValueParameters =
        ["commandtype", "type", "module", "erroraction", "ea", "warningaction", "wa", "errorvariable", "ev", "outvariable", "ov", "totalcount", "fullyqualifiedmodule"];
    private static readonly string[] GetCommandSwitches = ["all", "listimported"];

    // Invoke-Expression on a text: the text is judged as the command it runs when it resolves.
    // Only as a command word (start of a statement, after a pipe, a block, a parenthesis or an
    // assignment); a mention in an argument or quoted text (a commit message) is not a call.
    private const string Iex = @"(?i)(?<=(?:^|[;|\r\n{(=]|&&)\s*)(?:&\s*|\.\s+)?['""]?(?:[\w.]+\\)?(?:Invoke-Expression|iex)['""]?(?![\w-])\s+(?:-Command\s+)?";

    /// <summary>
    /// The value of an expression made only of single- or double-quoted literals (no <c>$</c>, no
    /// backtick) joined by <c>+</c>, in parentheses or not; <c>Get-Command &lt;literal&gt;</c> and
    /// <c>gcm &lt;literal&gt;</c>, also in parentheses with <c>.Source</c>, <c>.Path</c>,
    /// <c>.Definition</c> or <c>.Name</c>, give the literal. Anything else gives null.
    /// </summary>
    public static string? StaticString(string expression) => StaticString(expression, 0);

    private static string? StaticString(string expression, int depth)
    {
        var e = expression.Trim();
        if (e == "" || depth > MaxDepth)
        {
            return null;
        }

        if (Ps.Matches(e, GetCommandProperty) is { Success: true } property)
        {
            return CommandArgument(property.Groups["arg"].Value, depth);
        }

        if (Ps.Matches(e, GetCommand) is { Success: true } command)
        {
            return CommandArgument(command.Groups["arg"].Value, depth);
        }

        if (e[0] == '(' && Closing(e, 0) == e.Length - 1)
        {
            return StaticString(e[1..^1], depth + 1);
        }

        // A whole here-string: its body without the line breaks after the opener and before the closer;
        // a double-quoted one only with nothing it expands (task 5c: it is a value, never a splat).
        if (e[0] == '@' && HereStringClose(e, 0) is (var eol, var close) && close + 3 == e.Length)
        {
            var body = close <= eol ? "" : e[(eol + 1)..close].TrimEnd('\r');
            return e[1] == '\'' || body.IndexOfAny(['$', '`']) < 0 ? body : null;
        }

        var parts = SplitTopLevel(e, '+');
        if (parts.Count > 1)
        {
            var joined = new StringBuilder();
            foreach (var part in parts)
            {
                if (StaticString(part, depth + 1) is not { } piece)
                {
                    return null;
                }

                joined.Append(piece);
            }

            return joined.ToString();
        }

        if (Ps.RxMatch(e, SingleQuoted) is { Success: true } single)
        {
            return single.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal);
        }

        return Ps.RxMatch(e, DoubleQuoted) is { Success: true } dbl ? dbl.Groups[1].Value : null;
    }

    // The argument of Get-Command: one bare name or literal expression, past the parameters that keep
    // the result a command (-ErrorAction Stop, -CommandType Application, -Name). Anything else: null.
    private static string? CommandArgument(string argument, int depth)
    {
        var a = argument.Trim();
        if (Ps.CMatch(a, BareWord))
        {
            return a;
        }

        string? name = null;
        var words = Words(a);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                if (option == "name")
                {
                    if (name is not null || (colon < 0 && i + 1 >= words.Count))
                    {
                        return null;
                    }

                    name = colon >= 0 ? w[(colon + 1)..] : words[++i];
                }
                else if (GetCommandValueParameters.Contains(option))
                {
                    i += colon >= 0 ? 0 : 1;
                }
                else if (!GetCommandSwitches.Contains(option))
                {
                    return null;
                }

                continue;
            }

            if (name is not null)
            {
                return null;
            }

            name = w;
        }

        return name is null ? null : Ps.CMatch(name, BareWord) ? name : StaticString(name, depth + 1);
    }

    /// <summary>
    /// The aliases the command defines with <c>Set-Alias</c>, <c>New-Alias</c>, <c>sal</c> or
    /// <c>nal</c> (positional or <c>-Name</c>/<c>-Value</c>), case-insensitive. A target the guard
    /// cannot read (a variable, an expression, a name defined twice with two targets, an item written
    /// on the <c>alias:</c> drive) is the empty string; an alias whose name cannot be read is under <c>*</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Aliases(string command)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string target) =>
            found[name] = found.TryGetValue(name, out var was) && !string.Equals(was, target, StringComparison.OrdinalIgnoreCase) ? "" : target;

        foreach (Match m in Ps.RxMatches(command, AliasDefinition))
        {
            var (name, target) = AliasWords(m.Groups["rest"].Value);
            if (name is null)
            {
                found["*"] = "";
                continue;
            }

            Add(name, target ?? "");
        }

        if (!command.Contains("alias:", StringComparison.OrdinalIgnoreCase) && !Ps.Match(command, ImportAlias))
        {
            return found;
        }

        foreach (Match m in Ps.RxMatches(command, AliasDrive))
        {
            var names = Ps.RxMatches(m.Groups["rest"].Value, AliasDriveName);
            var cmd = m.Groups["cmd"].Value.ToLowerInvariant();
            if (names.Count == 0 && cmd is not ("import-alias" or "ipal"))
            {
                continue;
            }

            if (cmd is "set-item" or "si" or "new-item" or "ni")
            {
                foreach (Match n in names)
                {
                    found[n.Groups["name"].Value] = "";
                }
            }
            else
            {
                // A copy, move or rename on the alias: drive, or aliases imported from a file: the
                // names it defines are not read.
                found["*"] = "";
            }
        }

        return found;
    }

    // The name and target of one alias definition, from the words after the cmdlet; null where unread.
    private static (string? Name, string? Target) AliasWords(string rest)
    {
        string? name = null, target = null;
        bool nameSet = false, targetSet = false;
        var positional = new List<string>();
        var words = Words(rest);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                var parameter = Parameter(option);
                if (parameter is null)
                {
                    // An option the guard cannot read: the target is not read either.
                    return (nameSet ? name : positional.Count > 0 ? Literal(positional[0]) : null, null);
                }

                if (!OwnValueParameters.Contains(parameter) && !CommonValueParameters.Contains(parameter))
                {
                    continue;
                }

                var value = colon >= 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : "";
                if (parameter == "name")
                {
                    name = Literal(value);
                    nameSet = true;
                }
                else if (parameter == "value")
                {
                    target = Literal(value);
                    targetSet = true;
                }

                continue;
            }

            positional.Add(w);
        }

        // Positional words bind to the parameters not named, in order: Name, then Value.
        var next = 0;
        if (!nameSet && next < positional.Count)
        {
            name = Literal(positional[next++]);
            nameSet = true;
        }

        if (!targetSet && next < positional.Count)
        {
            target = Literal(positional[next]);
        }

        return (nameSet ? name : null, target);
    }

    // The Set-Alias parameter an option names: exactly, else the one cmdlet parameter it starts, else
    // the one common parameter it starts; null when none or several.
    private static string? Parameter(string option)
    {
        string[][] tiers = [[.. OwnValueParameters, .. OwnSwitchParameters], [.. CommonValueParameters, .. CommonSwitchParameters]];
        if (tiers.Any(t => t.Contains(option)))
        {
            return option;
        }

        foreach (var tier in tiers)
        {
            var candidates = tier.Where(p => p.StartsWith(option, StringComparison.Ordinal)).ToList();
            if (candidates.Count > 0)
            {
                return candidates.Count == 1 ? candidates[0] : null;
            }
        }

        return null;
    }

    // A word as the literal it is: a bare name or path, or a literal expression; null otherwise.
    private static string? Literal(string word) => Ps.CMatch(word, BareWord) ? word : StaticString(word);

    // The body of a function that passes what it is given to one program: the program written out
    // (a name, a literal path), words the guard reads, @args, then at most a redirection of a stream
    // and output formatting.
    private const string ForwarderBody =
        @"(?i)^\s*&?\s*(?<program>[\w.\\/:-]+|'[^']*'|""[^""$`]*"")(?<words>(?:\s+(?:[\w.:\\/-]+|'[^']*'|\$\w+))*)\s+@args" +
        @"(?:\s+\d?>&?\d?(?:\$null)?)*(?:\s*\|\s*(?:Out-String|Out-Null|Out-Host)(?:\s+-\w+)*)*\s*$";

    // The forwarding functions read as the call they make: their name with the text that replaces it.
    private static Dictionary<string, string> Forwarders(string command, IReadOnlySet<string> functions)
    {
        var forwarders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (functions.Count == 0)
        {
            return forwarders;
        }

        var values = VariableValues(command);
        var defined = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Ps.RxMatches(command, FunctionDefinition))
        {
            var name = m.Groups["name"].Value;
            defined[name] = defined.GetValueOrDefault(name) + 1;
            var open = SkipBlanks(command, m.Index + m.Length);
            if (!functions.Contains(name) || open >= command.Length || command[open] != '{' || Closing(command, open) is not (var close and > 0) ||
                Ps.RxMatch(command[(open + 1)..close], ForwarderBody) is not { Success: true } body)
            {
                continue;
            }

            var words = new List<string>();
            foreach (Match w in Ps.RxMatches(body.Groups["words"].Value, @"'[^']*'|\S+"))
            {
                if (w.Value.StartsWith('$') && !(values.TryGetValue(w.Value[1..], out var held) && held is not null))
                {
                    words = null;
                    break;
                }

                words.Add(w.Value.StartsWith('$') ? Quoted(values[w.Value[1..]]!) : w.Value);
            }

            if (words is not null)
            {
                forwarders[name] = "& " + body.Groups["program"].Value + (words.Count > 0 ? " " + string.Join(' ', words) : "");
            }
        }

        // A name defined twice is no forwarder the guard can pin down.
        foreach (var (name, count) in defined)
        {
            if (count > 1)
            {
                forwarders.Remove(name);
            }
        }

        return forwarders;
    }

    /// <summary>
    /// The names of the <c>function</c> and <c>filter</c> definitions whose body passes on what it was
    /// given (<c>$args</c>, <c>@args</c>, <c>$input</c>, <c>$PSBoundParameters</c>), case-insensitive.
    /// </summary>
    public static IReadOnlySet<string> ArgsFunctions(string command)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Ps.RxMatches(command, FunctionDefinition))
        {
            // The parameter list, when there is one, then the body: both are read (a parameter can
            // take the remaining arguments).
            var at = SkipBlanks(command, m.Index + m.Length);
            if (at < command.Length && command[at] == '(')
            {
                var close = Closing(command, at);
                at = close < 0 ? command.Length : SkipBlanks(command, close + 1);
            }

            if (at >= command.Length || command[at] != '{')
            {
                continue;
            }

            var end = Closing(command, at);
            var text = command[(m.Index + m.Length)..(end < 0 ? command.Length : end)];
            if (PassesOn(text))
            {
                names.Add(m.Groups["name"].Value);
            }
        }

        return names;
    }

    private static int SkipBlanks(string s, int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            i++;
        }

        return i;
    }

    // What the command tells about item paths (ruling R3): the variables it sets, its listings, where
    // it moved its location (onto the alias or function drive, or onto one the guard cannot read: from
    // there a relative item path may name them), whether it maps a drive.
    private static PathFacts DefinitionFacts(string command)
    {
        var facts = new PathFacts(command);
        var movedAt = int.MaxValue;
        foreach (Match m in Ps.RxMatches(command, LocationCmdlet))
        {
            // A target the guard cannot tell (B3) is an unknown drive.
            if (LocationTarget(command, m) is not { } target || Ps.Match(target, DriveName) || facts.Risky(target, m.Index))
            {
                movedAt = Math.Min(movedAt, m.Index);
            }
        }

        facts.MovedAt = movedAt;
        facts.MapsDrive = Ps.RxMatches(command, DriveCmdlet).Count > 0;
        return facts;
    }

    // Set-Location's and Push-Location's options: the ones naming the path, the others taking a value, the switches.
    private static readonly string[] LocationPathOptions = ["path", "literalpath", "lp", "pspath"];
    private static readonly string[] LocationValueOptions = ["stackname", "erroraction", "ea", "warningaction", "wa", "errorvariable", "ev", "outvariable", "ov"];
    private static readonly string[] LocationSwitches = ["passthru", "verbose", "debug", "whatif", "confirm"];

    // The path a location cmdlet moves to, as written; null when the guard cannot tell (B3): fed by the
    // pipeline or with no path word, - or + (back or forward in the location history), an option it
    // does not know, a splat.
    private static string? LocationTarget(string command, Match call)
    {
        if (CallRest(command, call.Index + call.Length) is not { } rest)
        {
            return null;
        }

        var words = Words(rest);
        string? path = null;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.StartsWith('@'))
            {
                return null;
            }

            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                if (LocationSwitches.Contains(option))
                {
                    continue;
                }

                var value = colon >= 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : null;
                if (LocationPathOptions.Contains(option))
                {
                    path ??= value;
                    continue;
                }

                if (LocationValueOptions.Contains(option))
                {
                    continue;
                }

                return null;
            }

            path ??= w;
        }

        return path is null or "-" or "+" ? null : path;
    }

    /// <summary>
    /// A splatted word: <c>@</c> then a letter or an underscore (<c>@args</c>, <c>@p</c>). A here-string
    /// (<c>@'</c>, <c>@"</c>), an array (<c>@(</c>) or a hash table (<c>@{</c>) is a value, not a splat (task 5c).
    /// </summary>
    internal static bool IsSplat(string word) => word.Length > 1 && word[0] == '@' && (char.IsLetter(word[1]) || word[1] == '_');

    // True when an item cmdlet may define an alias or a function: its path names the alias: or
    // function: drive or could name it (ruling R3), or it cannot be told which word is the path and one
    // of the candidates is such (ruling R2), or the location moved onto an unknown drive before it and a
    // path is relative.
    private static bool ItemDefines(string command, Match call, PathFacts facts)
    {
        if (CallRest(command, call.Index + call.Length) is not { } rest)
        {
            return true;
        }

        var words = Words(rest);

        // Splatted (I-1), or with a drive mapped in the command (any drive name may then reach the
        // providers): the path cannot be read.
        if (facts.MapsDrive || words.Any(IsSplat))
        {
            return true;
        }

        // New-Item given no value (no -Value or -Target, nothing piped in): at most an empty item, which
        // runs nothing (gate of 2026-12-18; New-Item -ItemType Directory -Force (Split-Path $d)).
        if (call.Groups["cmd"].Value.ToLowerInvariant() is "new-item" or "ni" && !PipedInto(command, call.Index) &&
            !words.Any(w => Ps.Match(w, @"(?i)^-(?:va(?:l(?:ue?)?)?|ta(?:r(?:g(?:et?)?)?)?)(?::|$)")))
        {
            return false;
        }

        var (paths, candidates, certain) = ItemPaths(words, TakesTwo(call));

        // Fed by the pipeline with no path written (I-2): the path comes from the pipeline.
        if (paths.Count == 0 && (!certain || PipedInto(command, call.Index)))
        {
            return true;
        }

        // A copy or a move to a file-system path defines nothing, whatever its source: across
        // providers it fails (gate of 2026-12-18).
        if (TakesTwo(call) && Destination(words) is { } destination && facts.IsFileSystemPath(destination))
        {
            return false;
        }

        var judged = certain ? paths : candidates;
        return judged.Any(p => Ps.Match(p, DriveName) || facts.Risky(p, call.Index) || call.Index > facts.MovedAt && !facts.IsRooted(p));
    }

    // Whether an item cmdlet takes a source and a destination.
    private static bool TakesTwo(Match call) =>
        call.Groups["cmd"].Value.ToLowerInvariant() is "copy-item" or "cpi" or "copy" or "cp" or "move-item" or "mi" or "move" or "mv" or "rename-item" or "rni" or "ren";

    // The path words of an item cmdlet call: the path options' values and the leading positional words
    // (one, or two for a copy, a move or a rename); every word that could be one (`Candidates`) when an
    // option the guard does not know makes it uncertain which is the path.
    private static (List<string> Paths, List<string> Candidates, bool Certain) ItemPaths(List<string> words, bool takesTwo)
    {
        var paths = new List<string>();
        var candidates = new List<string>();
        var certain = true;
        var positional = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                if (ItemSwitches.Contains(option))
                {
                    continue;
                }

                if (PathOptions.Contains(option) || ValueOptions.Contains(option))
                {
                    var value = colon >= 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : "";
                    candidates.Add(value);
                    if (PathOptions.Contains(option))
                    {
                        paths.Add(value);
                    }

                    continue;
                }

                // An option the guard does not know (an abbreviation, a misspelling): which word is
                // the path is no longer certain.
                certain = false;
                if (colon >= 0)
                {
                    candidates.Add(w[(colon + 1)..]);
                }

                continue;
            }

            candidates.Add(w);
            if (certain && positional++ < (takesTwo ? 2 : 1))
            {
                paths.Add(w);
            }
        }

        return (paths, candidates, certain);
    }

    // True when the statement holding `at` feeds it through a pipe.
    private static bool PipedInto(string command, int at)
    {
        for (var i = at - 1; i >= 0; i--)
        {
            var c = command[i];
            if (c == '|')
            {
                return true;
            }

            if (c is ';' or '\n' or '\r' or '{' or '(')
            {
                return false;
            }
        }

        return false;
    }

    // What the command tells about its path words (ruling R3): the variables it sets, what its
    // listings read, where it moved its location.
    private sealed class PathFacts
    {
        private readonly Dictionary<string, string?> _values;
        private readonly Dictionary<string, string?> _sources;
        private readonly bool _listingsPlain;
        private readonly HashSet<string> _listingVariables;
        private readonly HashSet<string> _assigned;
        private readonly HashSet<string> _environment;
        private readonly HashSet<string> _touched = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _loops = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _command;
        private bool[]? _quoted;

        public PathFacts(string command)
        {
            _command = command;
            _values = VariableValues(command, _touched);
            foreach (Match loop in Ps.RxMatches(command, ForeachVariable))
            {
                var name = loop.Groups["name"].Value;
                if (ForeachList(command, loop) is { } list && !_loops.TryAdd(name, list))
                {
                    _loops[name] = "";
                }
            }

            _assigned = Assignments(command).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _environment = Ps.RxMatches(command, EnvironmentWrite).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _sources = VariableSources(command);
            var listings = Ps.RxMatches(command, ListingCmdlet);
            _listingsPlain = listings.Count > 0 && listings.All(m =>
                CallRest(command, m.Index + m.Length) is { } rest &&
                Words(rest).All(w => w.IndexOfAny(['$', '(', '+', '`', '{']) < 0 && !Ps.Match(w, DriveName)));
            _listingVariables = Ps.RxMatches(command, ListingForeach).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        // Where the location moved onto a drive the guard cannot read (int.MaxValue: never).
        public int MovedAt { get; set; } = int.MaxValue;

        // Whether the command maps a drive (New-PSDrive and its aliases).
        public bool MapsDrive { get; set; }

        // True when a path word names a file-system path for certain: a drive or a root written out,
        // or a location variable.
        public bool IsRooted(string word)
        {
            var w = Ps.Unquote(word);
            return Ps.Match(w, Rooted) || Ps.Match(w, @"(?i)^\$(?:\{)?(?:env:|PSScriptRoot\b|HOME\b)");
        }

        // True when a path word could name the alias: or function: drive (ruling R3).
        public bool Risky(string word, int at) => Risky(word, at, 0);

        private bool Risky(string word, int at, int depth)
        {
            if (depth > 2)
            {
                return true;
            }

            if (Ps.CMatch(word, BareWord) || StaticString(word) is not null)
            {
                return Ps.Match(Ps.CMatch(word, BareWord) ? word : StaticString(word), DriveName);
            }

            if (Ps.Matches(word, SafeJoin) is { Success: true } join)
            {
                return Risky(join.Groups["first"].Value, at, depth + 1);
            }

            var body = word.Length >= 2 && word[0] == '"' && word[^1] == '"' ? word[1..^1] : word;
            if (Ps.Matches(body, OtherDrive) is { Success: true } other && !Ps.Match(other.Value, DriveName))
            {
                return false;
            }

            // A path whose first part is a drive letter or a known folder of the environment, through
            // the variables the command sets: a file-system path whatever follows (gate of 2026-12-18).
            if (FileSystemRoot(word, 0))
            {
                return false;
            }

            if (body.IndexOfAny(['(', '+', '`']) >= 0 || Ps.Match(body, DriveName))
            {
                return true;
            }

            // A list of plain literals (a foreach source, 4940,4943 or 'a','b'): a drive name in any item.
            if (body.Contains(',') && body.Split(',').All(item => Ps.RxMatch(item.Trim(), @"^(?:'[^'$]*'|""[^""$`]*""|\d+)$").Success))
            {
                return body.Split(',').Any(item => Ps.Match(item.Trim().Trim('\'', '"'), DriveName));
            }

            // Rooted on a drive letter once the literal values are put in place ("$s\inbox\$n.ps1" after
            // $s = 'C:\x'): a file-system path whatever follows (gate of 2026-12-18).
            var known = Ps.Rx(PathVariable, false).Replace(body, v =>
                _values.TryGetValue(v.Groups["name"].Value, out var literal) && literal is not null ? literal : v.Value);
            if (Ps.Match(known, @"^[A-Za-z]:[\\/]"))
            {
                return false;
            }

            var vars = Ps.RxMatches(body, PathVariable);
            if (vars.Count == 0)
            {
                return true;
            }

            foreach (Match v in vars)
            {
                var name = v.Groups["name"].Value;
                // An environment variable the command does not write, a location variable it does not
                // set (I-3); $_ in the block a plain listing feeds, a foreach variable over a plain
                // listing that the command does not assign otherwise (I-4).
                if (v.Groups["scope"].Value.Equals("env:", StringComparison.OrdinalIgnoreCase))
                {
                    if (_environment.Contains(name))
                    {
                        return true;
                    }

                    continue;
                }

                if (FileVariables.Contains(name, StringComparer.OrdinalIgnoreCase) && !_values.ContainsKey(name) &&
                    !(name.Equals("PWD", StringComparison.OrdinalIgnoreCase) && MovedAt < int.MaxValue) ||
                    (name is "_" || name.Equals("PSItem", StringComparison.OrdinalIgnoreCase)) && !_values.ContainsKey(name) && ListingFed(at) ||
                    _listingVariables.Contains(name) && !_assigned.Contains(name) && _listingsPlain)
                {
                    continue;
                }

                if (_values.TryGetValue(name, out var value) && value is not null)
                {
                    continue;
                }

                if (_sources.TryGetValue(name, out var source) && source is not null && !Risky(source.Trim(), at, depth + 1))
                {
                    continue;
                }

                return true;
            }

            // The path with the literal values put in place ("${d}:g" after $d = 'function').
            var spelled = Ps.Rx(PathVariable, false).Replace(body, v =>
                _values.TryGetValue(v.Groups["name"].Value, out var known) && known is not null ? known : v.Value);
            return Ps.Match(spelled, DriveName);
        }

        // A word's literal value, the variables the command sets to a literal put in place; null otherwise.
        public string? Resolved(string word) => ResolvedWord(word, _values);

        /// <summary>Whether a path word is on the file system for sure (FileSystemRoot).</summary>
        public bool IsFileSystemPath(string word) => FileSystemRoot(word, 0);

        // Whether a path word starts on a drive letter or on a known folder of the environment the
        // command does not write ($env:TEMP, $env:USERPROFILE), directly or through a variable the
        // command assigns once from such a path, or a foreach variable over a list of them.
        private bool FileSystemRoot(string word, int depth)
        {
            var text = word.Trim();
            if (depth > MaxRootDepth || text.Length == 0)
            {
                return false;
            }

            if (Ps.Matches(text, SafeJoin) is { Success: true } join)
            {
                return FileSystemRoot(join.Groups["first"].Value, depth + 1);
            }

            // A literal path with a plain word replaced in it (($s -replace 'old', 'new')): the result.
            if (Ps.RxMatch(text, ReplacedPath) is { Success: true } replaced &&
                _values.TryGetValue(replaced.Groups["name"].Value, out var original) && original is not null)
            {
                var result = Regex.Replace(original, Regex.Escape(replaced.Groups["from"].Value), replaced.Groups["to"].Value.Replace("$", "$$", StringComparison.Ordinal),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                return Ps.Match(result, @"^[A-Za-z]:[\\/]");
            }

            if (text[0] is '"' or '\'')
            {
                text = text[1..];
            }

            if (Ps.Match(text, @"^[A-Za-z]:[\\/]"))
            {
                return true;
            }

            if (Ps.RxMatch(text, RootVariable) is not { Success: true } v)
            {
                return false;
            }

            var name = v.Groups["name"].Value;
            if (v.Groups["env"].Success)
            {
                return Ps.In(name, FolderVariables) && !_environment.Contains(name);
            }

            if (_values.TryGetValue(name, out var literal) && literal is not null)
            {
                return Ps.Match(literal, @"^[A-Za-z]:[\\/]");
            }

            if (_touched.Contains(name))
            {
                // A foreach variable, set no other way: over a list of such paths.
                return _loops.TryGetValue(name, out var list) && !_assigned.Contains(name) && RootedList(list, depth + 1);
            }

            return Assigned(_command, name) is { } source && (FileSystemRoot(source, depth + 1) || RootedList(source, depth + 1));
        }

        // Whether every item of a list (a, b or @(a, b), or a variable assigned once to one) is such a path.
        private bool RootedList(string list, int depth)
        {
            var text = list.Trim();
            if (Ps.RxMatch(text, @"^\$(?<name>\w+)$") is { Success: true } held)
            {
                return depth <= MaxRootDepth && !_touched.Contains(held.Groups["name"].Value) &&
                    Assigned(_command, held.Groups["name"].Value) is { } source && RootedList(source, depth + 1);
            }

            if (text.StartsWith("@(", StringComparison.Ordinal) && Closing(text, 1) == text.Length - 1)
            {
                text = text[2..^1];
            }

            var items = SplitTopLevel(text.Replace('\n', ',').Replace('\r', ',')).Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
            return items.Count > 1 && items.All(i => FileSystemRoot(i, depth));
        }

        // How an item path word may name the program search path on the environment drive (B2): 0 it
        // cannot, 1 PATH or PATHEXT written out, 2 the module path, the drive itself, or a name the guard
        // cannot read (computed, a variable the command sets to what it cannot read, the pipeline's
        // item). A variable the command does not set at all is empty in a new process.
        public int SearchRisky(string word, int at) => SearchRisky(word, at, 0);

        // A chain of variables set from one another through Join-Path ($out from $root from $PSScriptRoot), read this deep.
        private const int MaxSearchDepth = 8;

        private int SearchRisky(string word, int at, int depth)
        {
            if (depth > MaxSearchDepth || word.StartsWith('@'))
            {
                return 2;
            }

            if (Ps.CMatch(word, BareWord) || StaticString(word) is not null)
            {
                return SearchName(Ps.CMatch(word, BareWord) ? word : StaticString(word)!);
            }

            if (Ps.Matches(word, SafeJoin) is { Success: true } join)
            {
                return SearchRisky(join.Groups["first"].Value, at, depth + 1);
            }

            var body = word.Length >= 2 && word[0] == '"' && word[^1] == '"' ? word[1..^1] : word;
            if (Ps.Matches(body, OtherDrive) is { Success: true } other && !Ps.Match(other.Value, EnvironmentDrive))
            {
                return 0;
            }

            // On a drive letter or a known folder of the environment, through the variables the
            // command sets (FileSystemRoot): no environment item (gate of 2026-12-18).
            if (FileSystemRoot(word, 0))
            {
                return 0;
            }

            // Rooted on a drive letter once the literal values are put in place: no environment item.
            var rooted = Ps.Rx(PathVariable, false).Replace(body, v =>
                _values.TryGetValue(v.Groups["name"].Value, out var literal) && literal is not null ? literal : v.Value);
            if (Ps.Match(rooted, @"^[A-Za-z]:[\\/]"))
            {
                return 0;
            }

            if (body.IndexOfAny(['(', '+', '`']) >= 0)
            {
                return 2;
            }

            foreach (Match v in Ps.RxMatches(body, PathVariable))
            {
                var name = v.Groups["name"].Value;
                if (v.Groups["scope"].Value.Equals("env:", StringComparison.OrdinalIgnoreCase))
                {
                    if (_environment.Contains(name))
                    {
                        return 2;
                    }

                    continue;
                }

                if (FileVariables.Contains(name, StringComparer.OrdinalIgnoreCase) && !_values.ContainsKey(name) ||
                    (name is "_" || name.Equals("PSItem", StringComparison.OrdinalIgnoreCase)) && !_values.ContainsKey(name) && ListingFed(at) ||
                    _listingVariables.Contains(name) && !_assigned.Contains(name) && _listingsPlain)
                {
                    continue;
                }

                if (_sources.TryGetValue(name, out var source) && source is not null && SearchRisky(source.Trim(), at, depth + 1) == 0)
                {
                    continue;
                }

                if (_values.TryGetValue(name, out var value))
                {
                    if (value is null)
                    {
                        return 2;
                    }

                    continue;
                }

                // What the pipeline, the arguments or a match hand over.
                if (Ps.In(name, OutsideVariables))
                {
                    return 2;
                }
            }

            var spelled = Ps.Rx(PathVariable, false).Replace(body, v =>
                !v.Groups["scope"].Value.Equals("env:", StringComparison.OrdinalIgnoreCase) &&
                _values.TryGetValue(v.Groups["name"].Value, out var known) && known is not null ? known : v.Value);
            return SearchName(spelled);
        }

        // True when the position sits in the script block of a ForEach-Object fed by a plain listing
        // (Get-ChildItem *.md | ForEach-Object { ... }): $_ there is a file-system item.
        private bool ListingFed(int at)
        {
            // Walk out through the enclosing blocks (an if or a try inside the ForEach-Object block
            // keeps $_, I7) to the first that binds $_: a ForEach-Object fed by a plain listing passes;
            // any other (another ForEach-Object, Where-Object, switch, catch, trap) does not.
            _quoted ??= QuotedMask(_command);
            var depth = 0;
            for (var i = Math.Min(at, _command.Length) - 1; i >= 0 && at - i <= 4 * MaxCallText; i--)
            {
                if (_quoted[i])
                {
                    continue;
                }

                if (_command[i] == '}')
                {
                    depth++;
                    continue;
                }

                if (_command[i] != '{' || depth-- > 0)
                {
                    continue;
                }

                depth = 0;
                var from = Math.Max(0, i - MaxCallText);
                var before = _command[from..i];
                if (Ps.Matches(before, ListingFeed) is { Success: true } feed)
                {
                    return !Ps.Match(feed.Groups["words"].Value, DriveName);
                }

                if (Ps.Match(before, BindsItem))
                {
                    return false;
                }
            }

            return false;
        }
    }

    // The right-hand side of each variable the command assigns once with =, and nothing else; null
    // for one assigned otherwise.
    private static Dictionary<string, string?> VariableSources(string command)
    {
        var sources = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Assignments(command))
        {
            var name = m.Name;
            sources[name] = sources.ContainsKey(name) || m.Op != "=" ? null : StatementRest(command, m.Index + m.Length, MaxCallText);
        }

        // Only a Join-Path the reader can judge is kept, for a name set no other way.
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        VariableValues(command, touched);
        foreach (var name in sources.Keys.ToList())
        {
            // A new temporary file lives in the temp folder (task 3b: ip-326 stays a plain write).
            if (!touched.Contains(name) && sources[name] is { } made && Ps.Match(made.Trim(), TemporaryFile))
            {
                sources[name] = "\"$env:TEMP\\tmp\"";
                continue;
            }

            if (touched.Contains(name) || sources[name] is not { } source ||
                !Ps.Matches(source.Trim(), SafeJoin).Success && !Ps.CMatch(source.Trim(), PlainString))
            {
                sources[name] = null;
            }
        }

        // A foreach variable over a variable the command never sets (its items come from outside the
        // command, the class of docs/known-gaps.md section 3) or over a list of plain strings: that
        // list is its source (gate of 2026-12-18). A name set any other way stays unread.
        foreach (Match m in Ps.RxMatches(command, ForeachVariable))
        {
            var name = m.Groups["name"].Value;
            var collection = StatementRest(command, m.Index + m.Length, MaxCallText)?.Trim();
            if (sources.ContainsKey(name) || collection is null)
            {
                continue;
            }

            var outside = Ps.RxMatch(collection, @"^\$(?<v>\w+)$") is { Success: true } v && !sources.ContainsKey(v.Groups["v"].Value) &&
                !touched.Contains(v.Groups["v"].Value) && !Ps.In(v.Groups["v"].Value, OutsideVariables);
            var plain = collection.Length > 0 && collection.Split(',').All(item => Ps.CMatch(item.Trim(), PlainString) || Ps.RxMatch(item.Trim(), @"^(?:'[^']*'|\d+)$").Success);
            if (outside || plain)
            {
                sources[name] = outside ? "\"\"" : collection;
            }
        }

        return sources;
    }

    /// <summary>
    /// The command with each call through an alias it defines replaced by the alias target, each
    /// <c>&amp; &lt;expr&gt;</c> whose <see cref="StaticString"/> resolves replaced by the literal, and each
    /// <c>&amp; $v</c> (or <c>&amp; "$v"</c>) whose variable the command sets to such an expression,
    /// and nothing else, replaced by its value. <paramref name="unreadable"/> says why a call cannot be
    /// read before it runs: a function or script block that passes its arguments on, an alias whose
    /// target cannot be read, or a call operator on an expression that does not resolve (unless the
    /// call reads as a git read); null otherwise.
    /// </summary>
    public static string Rewrite(string command, out string? unreadable)
    {
        // Both rules read the same command: the last reading is kept and reused (round 5, the budget).
        if (_lastRewrite is { } memo && string.Equals(memo.Command, command, StringComparison.Ordinal))
        {
            unreadable = memo.Unreadable;
            return memo.Rewritten;
        }

        var rewritten = RewriteOnce(command, out unreadable);
        _lastRewrite = new RewriteMemo(command, rewritten, unreadable);
        return rewritten;
    }

    private sealed record RewriteMemo(string Command, string Rewritten, string? Unreadable);

    private static RewriteMemo? _lastRewrite;

    private static string RewriteOnce(string command, out string? unreadable)
    {
        unreadable = null;

        // Code taken from script files on disk is read as those files (PsFileCode, the user's ruling
        // of 2026-12-18).
        command = FileCode(command);
        var aliases = Aliases(command);
        var functions = ArgsFunctions(command);

        // A function that only passes what it is given to one program written out (function f {
        // & powershell.exe -File $u @args }): each call of it is read as that program's call
        // (gate of 2026-12-18).
        var forwarders = Forwarders(command, functions);
        functions = functions.Where(f => !forwarders.ContainsKey(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The provider and script APIs run what the guard cannot read, whatever they define (I-7: their
        // own reason). A definition whose body the guard cannot read is refused (round 4): the call
        // site sees only the arguments it is given. Any other definition is judged at the call site
        // (CallSiteReading, rulings D-a to D-c).
        if (ScriptApiAt(command, QuotedMask(command)) >= 0 || DynamicApiMember(command))
        {
            unreadable = "a command that uses the PowerShell provider or script API (InvokeProvider, SessionState, InvokeCommand, [scriptblock]::Create, .Invoke(), or a member reached through a computed name): what it runs or defines cannot be read before it runs. Run the command itself.";
            return command;
        }

        if (UnreadBody(command))
        {
            unreadable = "a command that defines an alias or a function (on the alias: or function: drive, or through a path or name it cannot read) from a body the guard cannot read (a variable, a computed value, the pipeline): what runs through it cannot be read before it runs. Write the definition out, or call the program itself.";
            return command;
        }

        var edits = new List<(int At, int Length, string With)>();
        string? why = null;
        Dictionary<string, string?>? joinValues = null;

        // The program a name runs: through the aliases (a chain followed), then a function that passes
        // its arguments on is unreadable.
        string? Program(string name)
        {
            var program = name;
            for (var i = 0; aliases.TryGetValue(program, out var target); i++)
            {
                if (target == "" || i >= MaxChain)
                {
                    why ??= $"{name}, an alias whose target the guard cannot read: the call cannot be read before it runs. Call the program itself.";
                    return null;
                }

                program = target;
            }

            if (functions.Contains(program))
            {
                why ??= $"{program}, a function that passes its arguments on to what it calls: the call it makes cannot be read before it runs. Call the program itself.";
                return null;
            }

            return program;
        }

        // The call operator on a parenthesised expression or a script block; in quoted text or a
        // comment it is text (gate of 2026-12-18).
        bool[]? callQuoted = null;
        foreach (Match m in Ps.RxMatches(command, ExpressionCall))
        {
            if (why is not null)
            {
                break;
            }

            if ((callQuoted ??= QuotedMask(command))[m.Index])
            {
                continue;
            }

            var open = m.Groups["open"].Index;
            var close = Closing(command, open);
            if (close < 0)
            {
                why ??= "a call operator on an expression the guard cannot read to its end: it cannot be read before it runs. Write the program out in full.";
                continue;
            }

            if (command[open] == '{')
            {
                if (PassesOn(command[(open + 1)..close]))
                {
                    why ??= "a script block that passes its arguments on to what it calls, run with the call operator: it cannot be read before it runs. Call the program itself.";
                }

                continue;
            }

            var end = close + 1;
            if (Ps.RxMatch(command[end..], Member) is { Success: true } member)
            {
                end += member.Length;
            }

            if (StaticString(command[open..end]) is { } literal)
            {
                if (Program(literal) is { } program)
                {
                    edits.Add((m.Index, end - m.Index, Spelled(program)));
                }
            }
            else if (JoinPathLiteral(command[open..end], joinValues ??= VariableValues(command)) is { } joined)
            {
                // & (Join-Path $dir 'build.ps1'), its folder a literal: that path (gate of 2026-12-18).
                edits.Add((m.Index, end - m.Index, Spelled(joined)));
            }
            else if (ReplacedLiteral(command[open..end], joinValues ??= VariableValues(command)) is { } replaced)
            {
                // & ($s -replace 'old', 'new'), $s a literal: the path it makes (gate of 2026-12-18).
                edits.Add((m.Index, end - m.Index, Spelled(replaced)));
            }
            else if (!ReadsGit(command, end) && !Ps.CMatch(command[open..end], SplicedLiteral) && JoinPathLeaf(command[open..end]) is null)
            {
                why ??= "a call operator on an expression the guard cannot read (a computed value, a command's output): it cannot be read before it runs. Write the program out in full.";
            }
        }

        if (why is not null)
        {
            unreadable = why;
            return command;
        }

        // Invoke-Expression on a literal expression: the text it runs, in its place.
        if (command.Contains("iex", StringComparison.OrdinalIgnoreCase) || command.Contains("Invoke-Expression", StringComparison.OrdinalIgnoreCase))
        {
            bool[]? quoted = null;
            foreach (Match m in Ps.RxMatches(command, Iex))
            {
                quoted ??= QuotedMask(command);
                if (quoted[m.Index])
                {
                    continue;
                }

                if (CallRest(command, m.Index + m.Length) is { } text && StaticString(text) is { } literal)
                {
                    edits.Add((m.Index, m.Length + text.Length, literal));
                }
                else
                {
                    unreadable = "Invoke-Expression on a text the guard cannot read (a variable, a computed value, a command's output): what it runs cannot be read before it runs. Run the command itself.";
                    return command;
                }
            }
        }

        // The call operator on a variable set to a literal expression, and nothing else.
        var values = VariableValues(command);
        foreach (Match m in Ps.RxMatches(command, VariableCall))
        {
            var tail = m.Groups["tail"].Value;
            if (values.TryGetValue(m.Groups["name"].Value, out var value) && value is not null &&
                (tail == "" || Ps.Match(tail, NameProperty)) && Program(value) is { } program)
            {
                edits.Add((m.Index, m.Length, Spelled(program)));
            }
        }

        // The call operator on a double-quoted string naming variables the command sets ("$g").
        foreach (var (m, text, _) in QuotedCalls(command, values))
        {
            if (text is null)
            {
                continue;
            }

            if (text.Contains('$', StringComparison.Ordinal))
            {
                edits.Add((m.Index, m.Length, "& \"" + text + "\""));
            }
            else if (Program(text) is { } program)
            {
                edits.Add((m.Index, m.Length, Spelled(program)));
            }
        }

        // Command words: a name the command defines as an alias, or a function that passes its
        // arguments on.
        foreach (Match m in aliases.Count > 0 || functions.Count > 0 || forwarders.Count > 0 ? Ps.RxMatches(command, CommandWord) : Enumerable.Empty<Match>())
        {
            var name = m.Groups["name"].Value;
            if (forwarders.TryGetValue(name, out var forwarded))
            {
                edits.Add((m.Index, m.Length, forwarded));
                continue;
            }

            if (!aliases.ContainsKey(name) && !functions.Contains(name))
            {
                continue;
            }

            if (Program(name) is { } program)
            {
                edits.Add((m.Index, m.Length, Spelled(program)));
            }
        }

        // Any other whole-word use of a name the command defines (after a keyword such as return, in
        // an argument): taken as a call (fail closed). Not inside quotes, and not where it is defined.
        if (aliases.Count > 0 || functions.Count > 0)
        {
            var quoted = QuotedMask(command);
            var spans = DefinitionSpans(command);
            var span = 0;
            foreach (Match m in Ps.RxMatches(command, WordUse))
            {
                var name = m.Groups["name"].Value;
                if (!aliases.ContainsKey(name) && !functions.Contains(name) || quoted[m.Index])
                {
                    continue;
                }

                while (span < spans.Count && spans[span].End <= m.Index)
                {
                    span++;
                }

                if (span < spans.Count && m.Index >= spans[span].At)
                {
                    continue;
                }

                if (Program(name) is { } program)
                {
                    edits.Add((m.Index, m.Length, Spelled(program)));
                }
            }
        }

        unreadable = why;
        return Apply(command, edits);
    }

    /// <summary>
    /// The reason a call operator on a variable cannot be read (decision D1): the command sets the
    /// variable to something that is not a literal expression (a command's output, a computed value,
    /// <c>+=</c>, <c>Set-Variable</c>, two different values), and the call is not a git read. Null when
    /// every such call resolves or reads. A variable the command does not set is not judged here.
    /// </summary>
    public static string? UnresolvedCall(string command) => UnresolvedCall(FileCode(command), exemptReads: true);

    /// <summary>
    /// Why a program word of the command cannot be read, with no read exemption (task 4c, C4): a call
    /// operator on a variable the command sets to something that is not a literal expression, or on
    /// an expression that does not resolve, whatever its arguments. A git-read-shaped argument proves
    /// nothing when the program is unknown: Remove-AzResourceGroup takes "status" as a group name. For
    /// rules whose programs are not git (core.autonomy). Null when every such call resolves.
    /// </summary>
    public static string? UnreadProgramWord(string command)
    {
        command = FileCode(command);
        if (UnresolvedCall(command, exemptReads: false) is { } unresolved)
        {
            return unresolved;
        }

        bool[]? quoted = null;
        foreach (Match m in Ps.RxMatches(command, ExpressionCall))
        {
            var open = m.Groups["open"].Index;
            quoted ??= QuotedMask(command);
            if (command[open] == '{' || quoted[m.Index])
            {
                continue;
            }

            var close = Closing(command, open);
            if (close < 0)
            {
                return "a call operator on an expression the guard cannot read to its end: it cannot be read before it runs. Write the program out in full.";
            }

            var end = close + 1;
            if (Ps.RxMatch(command[end..], Member) is { Success: true } member)
            {
                end += member.Length;
            }

            if (StaticString(command[open..end]) is null && !Ps.CMatch(command[open..end], SplicedLiteral) && JoinPathLeaf(command[open..end]) is null &&
                ReplacedLiteral(command[open..end], VariableValues(command)) is null)
            {
                return "a call operator on an expression the guard cannot read (a computed value, a command's output): it cannot be read before it runs, whatever its arguments. Write the program out in full.";
            }
        }

        return null;
    }

    private static string? UnresolvedCall(string command, bool exemptReads)
    {
        var values = VariableValues(command);
        if (values.Count == 0)
        {
            return null;
        }

        Dictionary<string, string>? leaves = null;
        HashSet<string>? blocks = null;
        bool[]? quoted = null;
        foreach (Match m in Ps.RxMatches(command, VariableCall))
        {
            var name = m.Groups["name"].Value;
            if (!values.TryGetValue(name, out var value) || (quoted ??= QuotedMask(command))[m.Index])
            {
                continue;
            }

            // A program whose name is written out, from a folder known only when the command runs
            // (PsProgramLeaves, gate of 2026-12-18), is read by that name at the call site.
            var resolved = value is not null && (m.Groups["tail"].Value == "" || Ps.Match(m.Groups["tail"].Value, NameProperty)) ||
                value is null && (m.Groups["tail"].Value == "" || Ps.Match(m.Groups["tail"].Value, @"(?i)^\.(?:FullName|Path|Source)$")) &&
                    (leaves ??= ProgramLeaves(command)).ContainsKey(name) ||
                value is null && m.Groups["tail"].Value == "" && (blocks ??= PlainBlockVariables(command)).Contains(name);
            if (!resolved && !(exemptReads && ReadsGit(command, m.Index + m.Length)))
            {
                return Unresolved(name);
            }
        }

        // A quoted path whose last part is literal names its program (PathLeaf): read by that name.
        foreach (var (m, _, name) in QuotedCalls(command, values))
        {
            if (name is not null && PathLeaf("\"" + m.Groups["body"].Value + "\"") is null && !(exemptReads && ReadsGit(command, m.Index + m.Length)))
            {
                return Unresolved(name);
            }
        }

        return null;
    }

    private static string Unresolved(string name) =>
        $"a program held in a variable (${name}) the command sets to something the guard cannot read (a command's output, a computed value): it cannot be read before it runs. Run the locator first, then call the path it prints.";

    // The call operator on a double-quoted string (no backtick, no subexpression) that names a
    // variable the command sets: the string with the values put in place, or the name of one the
    // guard cannot read. A string naming none of them ("$env:ProgramFiles\x.exe") is left as written.
    private static IEnumerable<(Match Call, string? Text, string? Unread)> QuotedCalls(string command, Dictionary<string, string?> values)
    {
        if (values.Count == 0)
        {
            yield break;
        }

        foreach (Match m in Ps.RxMatches(command, QuotedCall))
        {
            var body = m.Groups["body"].Value;
            if (body.Contains("$(", StringComparison.Ordinal))
            {
                continue;
            }

            var named = false;
            string? unread = null;
            var text = Ps.Rx(StringVariable, true).Replace(body, v =>
            {
                if (!values.TryGetValue(v.Groups["name"].Value, out var value))
                {
                    return v.Value;
                }

                named = true;
                unread ??= value is null ? v.Groups["name"].Value : null;
                return value ?? v.Value;
            });
            if (named)
            {
                yield return (m, unread is null ? text : null, unread);
            }
        }
    }

    // The assignments the command makes: an assignment in quoted text or a comment is text (gate of
    // 2026-12-18: '$p = Get-Photo $j' in a replacement string assigns nothing).
    private static IReadOnlyList<Assigning> Assignments(string command)
    {
        if (_lastAssignments is { } memo && string.Equals(memo.Command, command, StringComparison.Ordinal))
        {
            return memo.Found;
        }

        var matches = Ps.RxMatches(command, Assignment);
        bool[]? quoted = matches.Count > 0 ? QuotedMask(command) : null;
        var kept = matches.Where(m => !quoted![m.Index])
            .Select(m => new Assigning(m.Index, m.Length, m.Groups["name"].Value, m.Groups["op"].Value)).ToList().AsReadOnly();
        _lastAssignments = new AssignmentsMemo(command, kept);
        return kept;
    }

    // An assignment found in a command: where it stands, up to its operator, and what it names. Plain
    // values, never the Match: the memo is shared by calls judged at once, and a Match fills in its
    // groups when they are first read, so a second reader met them empty and the rule failed.
    private sealed record Assigning(int Index, int Length, string Name, string Op);

    private sealed record AssignmentsMemo(string Command, IReadOnlyList<Assigning> Found);

    private static AssignmentsMemo? _lastAssignments;

    // The variables the command assigns: the literal value, or null where the guard cannot read it.
    private static Dictionary<string, string?> VariableValues(string command) => VariableValues(command, null);

    // `touched` collects the names set otherwise than by a plain assignment.
    private static Dictionary<string, string?> VariableValues(string command, HashSet<string>? touched)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!command.Contains('$', StringComparison.Ordinal))
        {
            return values;
        }

        foreach (var m in Assignments(command))
        {
            var name = m.Name;
            // A double-quoted string of variables set to literals earlier ($f = "$S\x.ps1") is that
            // literal (gate of 2026-12-18).
            var value = m.Op == "=" && StatementRest(command, m.Index + m.Length, MaxCallText) is { } rest
                ? StaticString(rest) ?? (rest.Trim() is ['"', .., '"'] text && text.IndexOf('`') < 0 && !text.Contains("$(", StringComparison.Ordinal)
                    ? ResolvedWord(text, values) : null)
                : null;
            values[name] = !values.TryGetValue(name, out var was) ? value
                : was is null || value is null || !string.Equals(was, value, StringComparison.Ordinal) ? null : was;
        }

        void Unread(string name)
        {
            values[name] = null;
            touched?.Add(name);
        }

        foreach (Match m in Ps.RxMatches(command, VariableCmdlet))
        {
            foreach (var word in Words(m.Groups["rest"].Value))
            {
                if (Literal(word) is { } literal && Ps.CMatch(literal, PlainName))
                {
                    Unread(literal);
                }
            }
        }

        foreach (var pattern in new[] { ForeachVariable, RefVariable, BracedAssignment, CommonVariableParameter, VariableDrive })
        {
            foreach (Match m in Ps.RxMatches(command, pattern))
            {
                Unread(m.Groups["name"].Value);
            }
        }

        foreach (Match m in Ps.RxMatches(command, MultipleAssignment))
        {
            foreach (Match v in Ps.RxMatches(m.Groups["list"].Value, VariableName))
            {
                Unread(v.Groups["name"].Value);
            }
        }

        // A variable reached as an object (Get-Variable, a PSVariable, the engine): any of them may
        // change, so none holds a literal for sure (task 5c, round 1, C3; a .Value = alone is a
        // property write, round 2, N3).
        if (Ps.RxMatch(command, VariableObject).Success)
        {
            foreach (var name in values.Keys.ToList())
            {
                Unread(name);
            }
        }

        return values;
    }

    // True when the words after a call, to the end of its statement, read as a git read (decision D1
    // refuses only calls that can change something, as in bash).
    // Only the call's own words are read (to the next ;, |, & or line break), and at most MaxCallText
    // characters: a longer call is not taken as a read, so a long command stays linear.
    private static bool ReadsGit(string command, int from) =>
        CallRest(command, from) is { } rest && RemoteWriteAnalyzer.ReadGitCall(Words(rest).Select(Ps.Unquote).ToList());

    private static string? CallRest(string command, int from) => StatementRest(command, from, MaxCallText, call: true);

    // Where the command defines aliases and functions (the words after Set-Alias and its kin, the
    // function keyword and its name), in order: a defined name there is not a use.
    private static List<(int At, int End)> DefinitionSpans(string command) =>
        Ps.RxMatches(command, AliasDefinition).Concat(Ps.RxMatches(command, FunctionDefinition))
            .Select(m => (m.Index, m.Index + m.Length)).OrderBy(s => s.Item1).ToList();

    // For each character, whether it lies inside a quoted string (single or double).
    // The quoted text inside a subexpression of a double-quoted string ("$($t -match 'a|b')"): its
    // own strings are quoted too, so a | or ; in them starts no statement (gate of 2026-12-18).
    private static void MaskInner(string s, bool[] mask, int from, int to)
    {
        if (to <= from)
        {
            return;
        }

        var inner = QuotedMask(s[from..to]);
        for (var k = 0; k < to - from; k++)
        {
            mask[from + k] = inner[k];
        }
    }

    // Where a comment that starts at i ends (its line break, or past #>); i when none starts there.
    // A # starts one at the start, after a blank or a semicolon; inside a word it is a character.
    private static int CommentEnd(string s, int i)
    {
        if (i > 0 && !(char.IsWhiteSpace(s[i - 1]) || s[i - 1] == ';'))
        {
            return i;
        }

        if (s[i] == '#')
        {
            var eol = s.IndexOfAny(['\r', '\n'], i);
            return eol < 0 ? s.Length : eol;
        }

        if (s[i] == '<' && i + 1 < s.Length && s[i + 1] == '#')
        {
            var close = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
            return close < 0 ? i : close + 2;
        }

        return i;
    }

    private static bool[] QuotedMask(string s)
    {
        var mask = new bool[s.Length + 1];
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '`')
            {
                i++;
            }
            else if (CommentEnd(s, i) is var commentEnd && commentEnd > i)
            {
                // A comment is no code (gate of 2026-12-18): # at a token start, to the line end;
                // <# to #>. The line break after it still ends the statement.
                for (var j = i; j < commentEnd; j++)
                {
                    mask[j] = true;
                }

                i = commentEnd - 1;
            }
            else if (s[i] == '@' && HereStringClose(s, i) is (var eol, var closer))
            {
                // A here-string's body is quoted text whatever quotes it holds (task 5c); a
                // subexpression in a double-quoted one runs.
                // From after the opening quote through the line break before the closer, as a quoted
                // string is: the opener's own line end starts no statement (round 1, I1).
                for (var j = i + 2; j <= closer; j++)
                {
                    // A backtick escapes the next character in a double-quoted body: `$( is text.
                    if (s[i + 1] == '"' && s[j] == '`' && j < closer)
                    {
                        mask[j] = mask[j + 1] = true;
                        j++;
                        continue;
                    }

                    if (s[i + 1] == '"' && s[j] == '$' && j + 1 < closer && s[j + 1] == '(' && Closing(s, j + 1) is var close && close > j && close < closer)
                    {
                        MaskInner(s, mask, j + 2, close);
                        j = close;
                        continue;
                    }

                    mask[j] = true;
                }

                i = closer + 2;
            }
            else if (s[i] is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                end = end < 0 ? s.Length - 1 : end;
                for (var j = i + 1; j < end; j++)
                {
                    if (s[i] == '"' && s[j] == '`' && j + 1 < end)
                    {
                        mask[j] = mask[j + 1] = true;
                        j++;
                        continue;
                    }

                    // A subexpression inside double quotes runs: it is not quoted text.
                    if (s[i] == '"' && s[j] == '$' && j + 1 < end && s[j + 1] == '(' && Closing(s, j + 1) is var close && close > j && close < end)
                    {
                        MaskInner(s, mask, j + 2, close);
                        j = close;
                        continue;
                    }

                    mask[j] = true;
                }

                i = end;
            }
        }

        return mask;
    }

    // A program put in place of a call: bare, or quoted behind the call operator when it holds a blank.
    private static string Spelled(string program) =>
        program.Length == 0 || program.Any(char.IsWhiteSpace) ? "& '" + program.Replace("'", "''", StringComparison.Ordinal) + "'" : program;

    // The edits applied from the last to the first; one overlapping an edit already taken is dropped.
    private static string Apply(string command, List<(int At, int Length, string With)> edits)
    {
        if (edits.Count == 0)
        {
            return command;
        }

        var taken = new List<(int At, int Length, string With)>();
        foreach (var e in edits.OrderBy(e => e.At))
        {
            if (taken.Count == 0 || e.At >= taken[^1].At + taken[^1].Length)
            {
                taken.Add(e);
            }
        }

        var text = new StringBuilder(command);
        foreach (var (at, length, with) in Enumerable.Reverse(taken))
        {
            text.Remove(at, length).Insert(at, with);
        }

        return text.ToString();
    }

    // The text from `from` to the end of its statement: a ; or a line break outside quotes and
    // brackets, or a closing bracket the text did not open.
    // With `call`, a | or a single & at depth 0 ends it too (one call's own words). Longer than `max`
    // characters: null. A here-string is one word whatever its length (task 5c): its body does not
    // count, so a file written through one is read as a short call.
    private static string? StatementRest(string s, int from, int max, bool call = false)
    {
        var depth = 0;
        var skipped = 0;
        for (var i = from; i < s.Length; i++)
        {
            if (i - from - skipped > max)
            {
                return null;
            }

            var c = s[i];
            if (c == '@' && HereStringClose(s, i) is (_, var close))
            {
                skipped += close + 3 - i;
                i = close + 2;
            }
            else if (c == '#' && i > 0 && s[i - 1] is ' ' or '\t')
            {
                // A comment, to the end of its line: at depth 0 the statement ends before it (task 5c).
                if (depth == 0)
                {
                    return s[from..i];
                }

                var eol = s.IndexOf('\n', i);
                i = eol < 0 ? s.Length - 1 : eol - 1;
            }
            else if (c is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                if (end < 0)
                {
                    return s.Length - from - skipped > max ? null : s[from..];
                }

                i = end;
            }
            else if (c == '`')
            {
                i++;
            }
            else if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                if (--depth < 0)
                {
                    return s[from..i];
                }
            }
            else if (depth == 0 && (c is ';' or '\r' or '\n' || call && c is '|' or '&'))
            {
                return s[from..i];
            }
        }

        return s.Length - from - skipped > max ? null : s[from..];
    }

    // The index of the bracket closing the one at `open` (parenthesis or brace), outside quotes; -1 if none.
    private static int Closing(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '@' && HereStringClose(s, i) is (_, var close))
            {
                i = close + 2;
            }
            else if (c is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                if (end < 0)
                {
                    return -1;
                }

                i = end;
            }
            else if (c == '`')
            {
                i++;
            }
            else if (c is '(' or '{')
            {
                depth++;
            }
            else if (c is ')' or '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    // The index of the quote closing the one at `start`: '' inside single quotes, a backtick escape
    // inside double quotes; -1 if none.
    private static int QuoteEnd(string s, int start)
    {
        var q = s[start];
        for (var i = start + 1; i < s.Length; i++)
        {
            if (q == '"' && s[i] == '`')
            {
                i++;
            }
            else if (s[i] == q)
            {
                if (q == '\'' && i + 1 < s.Length && s[i + 1] == '\'')
                {
                    i++;
                    continue;
                }

                return i;
            }
        }

        return -1;
    }

    // The pieces of an expression split on a character outside quotes and brackets.
    private static List<string> SplitTopLevel(string s, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                if (end < 0)
                {
                    return [s];
                }

                i = end;
            }
            else if (c == '`')
            {
                i++;
            }
            else if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }

        parts.Add(s[start..]);
        return parts;
    }

    // The words of a text: split on blanks outside quotes and brackets, quotes kept.
    private static List<string> Words(string s)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '@' && HereStringClose(s, i) is (_, var close))
            {
                // A here-string is one word, whatever quotes its body holds (task 5c).
                word.Append(s, i, close + 3 - i);
                i = close + 2;
                continue;
            }

            if (c is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                end = end < 0 ? s.Length - 1 : end;
                word.Append(s, i, end - i + 1);
                i = end;
                continue;
            }

            if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                depth--;
            }

            if (char.IsWhiteSpace(c) && depth <= 0)
            {
                if (word.Length > 0)
                {
                    words.Add(word.ToString());
                    word.Clear();
                }

                continue;
            }

            word.Append(c);
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }
}
