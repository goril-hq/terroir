#### header
# terroir {{version}}: service script {{action}} for Windows (PowerShell 5.1 or 7).
# Printed by `terroir service script {{action}}`. It holds no value of the machine that printed it:
# every path comes from its parameters or from this machine's ProgramFiles and ProgramData.
# Save it, read it, then run it in an elevated PowerShell (Run as administrator):
{{usage}}
# If the execution policy refuses a saved script: powershell -ExecutionPolicy Bypass -File <script> ...
#### common
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Well-known SIDs, so the script works whatever the language of Windows.
$admins = '*S-1-5-32-544'
$system = '*S-1-5-18'
$users = '*S-1-5-32-545'
$serviceAccount = 'NT SERVICE\terroir'

function Assert-Elevated {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'terroir: run this script elevated (Run as administrator).'
    }
}

# The install layout (design, section 1 and 2a), from this machine's variables.
function Get-TerroirLayout {
    foreach ($name in 'ProgramFiles', 'ProgramData', 'SystemRoot') {
        if (-not [Environment]::GetEnvironmentVariable($name)) {
            throw "terroir: the variable $name is not set"
        }
    }

    New-Object PSObject -Property @{
        Service   = 'terroir'
        Account   = $serviceAccount
        Owner     = $serviceOwner
        BinaryDir = Join-Path $env:ProgramFiles 'terroir'
        Binary    = Join-Path $env:ProgramFiles 'terroir\terroir.exe'
        Previous  = Join-Path $env:ProgramFiles 'terroir\terroir.previous.exe'
        Root      = Join-Path $env:ProgramData 'terroir'
        ConfigDir = Join-Path $env:ProgramData 'terroir\config'
        NonceDir  = Join-Path $env:ProgramData 'terroir\config\nonce'
        Config    = Join-Path $env:ProgramData 'terroir\config\service.json'
        TranscriptsRecord = Join-Path $env:ProgramData 'terroir\config\transcripts.path'
        Data     = Join-Path $env:ProgramData 'terroir\data'
        RunDir    = Join-Path $env:ProgramData 'terroir\run'
        Socket    = Join-Path $env:ProgramData 'terroir\run\terroir.sock'
    }
}

# Runs a program and stops the script when it fails. Its standard error is kept with its output
# (Windows PowerShell would otherwise turn it into a terminating error).
function Invoke-Native {
    param(
        [Parameter(Mandatory = $true)][string]$File,
        [string[]]$Arguments = @()
    )
    $ErrorActionPreference = 'Continue'
    $output = & $File @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "terroir: $File $($Arguments -join ' ') failed (exit $LASTEXITCODE): $($output -join ' ')"
    }

    $output
}

function Assert-File {
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string]$What)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "terroir: $What not found: $Path"
    }

    (Resolve-Path -LiteralPath $Path).ProviderPath
}

function Assert-Installed {
    if (-not (Get-Service -Name terroir -ErrorAction SilentlyContinue)) {
        throw 'terroir: the service terroir is not installed (run the install script first)'
    }
}

# Compares a file's SHA-256 with its line in SHA256SUMS (found by the file name, by default the
# file's own). No line, or another hash, stops the script. The hash catches a corrupt or swapped
# download; it is no proof of origin (no signature, no attestation for this repository).
function Confirm-Sha256 {
    param(
        [Parameter(Mandatory = $true)][string]$File,
        [Parameter(Mandatory = $true)][string]$Sums,
        [string]$Name
    )
    if (-not $Name) {
        $Name = Split-Path -Leaf $File
    }

    $expected = $null
    foreach ($line in Get-Content -LiteralPath $Sums) {
        if ($line -match '^([0-9a-fA-F]{64}) [ *](.+?)\s*$' -and $Matches[2] -eq $Name) {
            $expected = $Matches[1].ToLowerInvariant()
        }
    }

    if (-not $expected) {
        throw "terroir: no line for $Name in $Sums"
    }

    $actual = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "terroir: SHA-256 mismatch for $File (expected $expected, got $actual)"
    }

    Write-Host "terroir: the SHA-256 of $Name matches $Sums"
}

# A file written by an elevated user may be owned by that user, and an owner may rewrite a file's
# access even when not elevated. The file is given to the administrators and its access reset to
# what its folder passes down. (`service config` keeps the owner and access service.json had; this
# sets them right, whatever they were.)
function Protect-File {
    param([Parameter(Mandatory = $true)][string]$Path)
    Invoke-Native icacls.exe @($Path, '/setowner', $admins, '/q') | Out-Null
    Invoke-Native icacls.exe @($Path, '/reset', '/q') | Out-Null
}

# Gives a folder and everything in it to the administrators, drops what it inherits, and sets
# exactly the given entries (which its contents then inherit). Each -Add entry is added on its own,
# after, so two entries for one account do not replace each other.
function Set-FolderAcl {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string[]]$Grants,
        [string[]]$Add = @()
    )
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    # The folder itself first (an elevated user may own what it just created), then its tree is
    # checked for links before the recursive passes; /l changes a link itself, never its target.
    Invoke-Native icacls.exe @($Path, '/setowner', $admins, '/l', '/q') | Out-Null
    Assert-SafeTree -Path $Path
    Invoke-Native icacls.exe @($Path, '/setowner', $admins, '/t', '/c', '/l', '/q') | Out-Null
    Invoke-Native icacls.exe @($Path, '/reset', '/t', '/c', '/l', '/q') | Out-Null
    Invoke-Native icacls.exe (@($Path, '/inheritance:r', '/q', '/grant:r') + $Grants) | Out-Null
    foreach ($entry in $Add) {
        Invoke-Native icacls.exe @($Path, '/q', '/grant', $entry) | Out-Null
    }
}

# Owners trusted for a folder found already there: Administrators, SYSTEM, TrustedInstaller.
$trustedOwners = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')

# NT SERVICE\terroir (S-1-5-80 and the SHA-1 of the name TERROIR): it owns what the service created,
# found inside the folders on a re-run. Written out, as the account may not exist yet.
$serviceOwner = 'S-1-5-80-3035041428-3774866122-2653868220-2715525614-1088668436'

# Refuses a folder this script is about to change recursively (or delete) when another account may
# have prepared it: an item anywhere in it (the folder included) owned by another account than the
# trusted ones, a reparse point (junction, symbolic link, mount point), which a recursive change as
# administrator could follow out of the folder, or a file with more than one hard link, whose
# other name may be outside (a hard link is no reparse point, and its owner is its target's). The
# walk never enters a reparse point. A missing folder passes. -AnyOwner skips the owner checks;
# -AlsoOwner names one more trusted owner (migrate: the account of the apdlc service).
function Assert-SafeTree {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$AnyOwner,
        [string[]]$AlsoOwner = @()
    )
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $top = Get-Item -LiteralPath $Path -Force
    if ($top.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "terroir: $Path is a reparse point (junction or link); remove it, and find out who created it, before running this script"
    }

    if (Test-HardLink -Item $top) {
        throw "terroir: $Path has more than one hard link; remove it, and find out who created it, before running this script"
    }

    if (-not $AnyOwner) {
        Assert-TrustedOwner -Path $Path -Under $Path -AlsoOwner $AlsoOwner
    }

    $folders = New-Object System.Collections.Stack
    $folders.Push($top.FullName)
    while ($folders.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $folders.Pop() -Force) {
            if (Test-LinkOut -Item $item) {
                throw "terroir: $($item.FullName) is a reparse point (junction or link) inside $Path; remove it, and find out who created it, before running this script"
            }

            if (Test-HardLink -Item $item) {
                throw "terroir: $($item.FullName) has more than one hard link, inside $Path; remove it, and find out who created it, before running this script"
            }

            if (-not $AnyOwner) {
                Assert-TrustedOwner -Path $item.FullName -Under $Path -AlsoOwner $AlsoOwner
            }

            if ($item.PSIsContainer -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                $folders.Push($item.FullName)
            }
        }
    }
}

# The owner of a file or folder, as a SID.
function Get-OwnerSid {
    param([Parameter(Mandatory = $true)][string]$Path)
    (Get-Acl -LiteralPath $Path).GetOwner([Security.Principal.SecurityIdentifier]).Value
}

function Assert-TrustedOwner {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Under,
        [string[]]$AlsoOwner = @()
    )
    $owner = Get-OwnerSid -Path $Path
    if (($trustedOwners + $serviceOwner + $AlsoOwner) -notcontains $owner) {
        $where = if ($Path -eq $Under) { '' } else { ", inside $Under" }
        throw "terroir: $Path is owned by $owner, not by Administrators, SYSTEM, TrustedInstaller or the terroir service$where; remove it, and find out who created it, before running this script"
    }
}

# A file with more than one hard link. PowerShell 5.1 and 7 both report LinkType HardLink from the
# file's link count (NumberOfLinks of GetFileInformationByHandle). A reparse point (the service's
# socket) is left to Test-LinkOut.
function Test-HardLink {
    param([Parameter(Mandatory = $true)]$Item)
    -not $Item.PSIsContainer -and -not ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and [string]$Item.LinkType -eq 'HardLink'
}

# A reparse point a recursive pass could follow out of its folder: any folder one (junction, mount
# point, folder link) and a file symbolic link. Other file reparse points stay: the service's own
# socket is one (a Windows AF_UNIX socket file), and they lead nowhere.
function Test-LinkOut {
    param([Parameter(Mandatory = $true)]$Item)
    if (-not ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        return $false
    }

    $Item.PSIsContainer -or @('SymbolicLink', 'Junction') -contains [string]$Item.LinkType
}

# Creates (or takes) a folder and closes it at once, without touching its contents: owner
# Administrators, nothing inherited (ProgramData lets every user create folders), only the given
# entries. Then nobody else can add a link to it before the recursive passes.
function Lock-Folder {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string[]]$Grants
    )
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    Invoke-Native icacls.exe @($Path, '/setowner', $admins, '/l', '/q') | Out-Null
    Invoke-Native icacls.exe (@($Path, '/inheritance:r', '/q', '/grant:r') + $Grants) | Out-Null
}

# Deletes a folder this script owns, after Assert-SafeTree, so the delete cannot follow a link out
# of it.
function Remove-Tree {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string[]]$AlsoOwner = @()
    )
    if (Test-Path -LiteralPath $Path) {
        Assert-SafeTree -Path $Path -AlsoOwner $AlsoOwner
        Remove-Item -LiteralPath $Path -Recurse -Force
    }
}

function Get-BinaryVersion {
    param([Parameter(Mandatory = $true)][string]$Path)
    ((Invoke-Native $Path @('version')) -join '').Trim() -replace '^terroir\s+', ''
}

# Waits for a service to answer /health on its socket; returns the answer, read from its JSON.
function Wait-Answer {
    param(
        [Parameter(Mandatory = $true)][string]$Socket,
        [int]$Tries = 30
    )
    $ErrorActionPreference = 'Continue'
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    for ($try = 0; $try -lt $Tries; $try++) {
        $answer = & $curl -sSf --max-time 3 --unix-socket $Socket http://terroir/health 2>$null
        if ($LASTEXITCODE -eq 0 -and $answer) {
            return (($answer -join "`n") | ConvertFrom-Json)
        }

        Start-Sleep -Seconds 1
    }

    throw "terroir: no answer from /health on $Socket within $Tries seconds"
}

# Waits for the service to answer /health on its socket; returns the version it reports.
function Wait-Health {
    param([Parameter(Mandatory = $true)][string]$Socket)
    [string](Wait-Answer -Socket $Socket).version
}

# Stops the service (migrate also stops apdlc) and waits for its process to be gone.
function Stop-TerroirService {
    param([string]$Name = 'terroir')
    $process = (Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'").ProcessId
    Stop-Service -Name $Name -Force
    # The binary stays locked until the process is gone; a process still there after 30 seconds is
    # an error (the caller restores), not something to step over.
    if ($process) {
        $running = Get-Process -Id $process -ErrorAction SilentlyContinue
        if ($running -and -not $running.WaitForExit(30000)) {
            throw "terroir: the service process $process did not exit within 30 seconds"
        }
    }
}

# True when a folder is exactly the nonce folder's access: a real folder (no link), owned by the
# administrators, inheritance removed, and exactly Administrators Full, SYSTEM Full and the service
# Modify, each inherited by what the folder holds, nothing else. Anything else, or anything this
# cannot read, is false (the folder is then replaced).
function Test-NonceFolderRight {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            return $false
        }

        $acl = Get-Acl -LiteralPath $Path -ErrorAction Stop
        $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
        if ($owner -ne 'S-1-5-32-544' -or -not $acl.AreAccessRulesProtected) {
            return $false
        }

        # Full control, Modify (with Synchronize), and both inherit flags (container and object).
        $want = @{ 'S-1-5-32-544' = 2032127; 'S-1-5-18' = 2032127; $serviceOwner = 197055 }
        $rules = @($acl.Access)
        if ($rules.Count -ne $want.Count) {
            return $false
        }

        foreach ($rule in $rules) {
            $sid = $rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
            if ($rule.AccessControlType -ne 'Allow' -or $rule.IsInherited -or [int]$rule.InheritanceFlags -ne 3 -or [int]$rule.PropagationFlags -ne 0 `
                    -or -not $want.ContainsKey($sid) -or [int]$rule.FileSystemRights -ne $want[$sid]) {
                return $false
            }
        }

        return $true
    }
    catch {
        return $false
    }
}

# The nonce door's folder (design, slice (c) 2): only an elevated process can write in it, and only
# administrators, SYSTEM and the service can list or read it, so a session that cannot elevate
# cannot see a nonce's name, let alone send the call first. Exactly three entries, none inherited
# (no Users, no CREATOR OWNER): the door refuses a folder that grants list or read to any other
# account. Install creates it; upgrade creates or corrects it.
# A folder that is already exactly right is left alone (a reset would hand back the Users entry the
# configuration folder passes down, for as long as it took). Otherwise the folder is built out of
# sight, staged under the install root (%ProgramData%\terroir, not the data root) with a random name,
# given its final access there while still empty, and only then renamed into place: the nonce
# folder never lists for Users. A wrong folder in place is
# first renamed aside (a link is refused), then deleted once the new one stands; a handle a session
# held open on it dies with the old folder, as nothing can be revoked on a handle in place.
function Set-NonceFolder {
    param([Parameter(Mandatory = $true)]$Layout)
    $path = $Layout.NonceDir
    if ((Test-Path -LiteralPath $path) -and (Test-NonceFolderRight -Path $path)) {
        return
    }

    $suffix = [Guid]::NewGuid().ToString('N')
    $staged = Join-Path $Layout.Root "nonce.new-$suffix"
    Set-FolderAcl -Path $staged -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${serviceAccount}:(OI)(CI)M")
    $aside = $null
    try {
        if (Test-Path -LiteralPath $path) {
            Assert-SafeTree -Path $path -AnyOwner
            $aside = Join-Path $Layout.Root "nonce.old-$suffix"
            Move-Item -LiteralPath $path -Destination $aside
        }

        Move-Item -LiteralPath $staged -Destination $path
    }
    catch {
        # Put things back as they were, then stop.
        if ($aside -and -not (Test-Path -LiteralPath $path)) {
            Move-Item -LiteralPath $aside -Destination $path
        }

        Remove-Tree -Path $staged
        throw
    }

    if ($aside) {
        Assert-SafeTree -Path $aside -AnyOwner
        Invoke-Native icacls.exe @($aside, '/setowner', $admins, '/t', '/c', '/l', '/q') | Out-Null
        Invoke-Native icacls.exe @($aside, '/grant', "${admins}:(OI)(CI)F", '/t', '/c', '/l', '/q') | Out-Null
        Remove-Tree -Path $aside
    }
}

# True when the running service, as itself, can list a folder: its own /access check, asked over
# the nonce door (terroir door access.check, run elevated like this script). False when the service is
# not running or the door does not open, so the caller then grants.
function Test-ServiceReads {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Root
    )
    if ((Get-Service -Name terroir).Status -ne 'Running') {
        return $false
    }
    $ErrorActionPreference = 'Continue'
    $answer = & $Layout.Binary door access.check --path $Root 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $answer) {
        return $false
    }
    # Only an answer about this folder counts: a service older than ?path= answers with its
    # registered Projects instead, and the caller then grants.
    $entry = @(($answer -join "`n") | ConvertFrom-Json) | Where-Object { $_.kind -eq 'path' } | Select-Object -First 1
    return [bool]($entry -and $entry.readable -eq $true)
}

function Restart-IfRunning {
    param([Parameter(Mandatory = $true)]$Layout)
    if ((Get-Service -Name terroir).Status -eq 'Running') {
        Write-Host 'terroir: restarting the service, which reads its Projects at start'
        Restart-Service -Name terroir -Force
        Wait-Health -Socket $Layout.Socket | Out-Null
    }
}

# Puts -Incoming in place of the running binary, which becomes the previous one, and checks that
# /health then reports -Expected. On failure the binaries go back as they were (the incoming one is
# deleted, or kept as the previous one with -KeepIncoming) and the script stops.
function Switch-Binary {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Incoming,
        [Parameter(Mandatory = $true)][string]$Expected,
        [switch]$KeepIncoming
    )
    # Every step, the stop and both moves included, is inside the guarded block: whatever fails, the
    # restore below puts back what was moved and starts the service again (a stopped service blocks
    # every hook).
    $moved = 0
    try {
        Stop-TerroirService
        Move-Item -LiteralPath $Layout.Binary -Destination $Layout.Previous -Force
        $moved = 1
        Move-Item -LiteralPath $Incoming -Destination $Layout.Binary -Force
        $moved = 2
        Start-Service -Name terroir
        $version = Wait-Health -Socket $Layout.Socket
        if ($version -ne $Expected) {
            throw "terroir: /health reports $version, expected $Expected"
        }

        Write-Host "terroir: the service runs $version"
    }
    catch {
        $failure = $_
        Write-Warning "$($failure.Exception.Message); putting the previous binary back"
        try {
            Stop-TerroirService
        }
        catch {
            Write-Warning "$($_.Exception.Message)"
        }

        if ($moved -ge 2) {
            Move-Item -LiteralPath $Layout.Binary -Destination $Incoming -Force
        }

        if ($moved -ge 1) {
            Move-Item -LiteralPath $Layout.Previous -Destination $Layout.Binary -Force
        }

        if (Test-Path -LiteralPath $Incoming) {
            if ($KeepIncoming) {
                Move-Item -LiteralPath $Incoming -Destination $Layout.Previous -Force
            }
            else {
                Remove-Item -LiteralPath $Incoming -Force
            }
        }

        Start-Service -Name terroir
        throw $failure
    }
}

function Get-MachinePath {
    $key = Get-Item -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
}

# The machine PATH is read and written unexpanded, so entries such as %SystemRoot% stay as they are.
function Set-MachinePath {
    param([Parameter(Mandatory = $true)][string[]]$Entries)
    Set-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment' -Name Path -Type ExpandString -Value ($Entries -join ';')
}

function Resolve-ProjectRoot {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "terroir: $Path is not a folder"
    }

    $root = (Resolve-Path -LiteralPath $Path).ProviderPath
    if ($root.Length -gt 3) {
        $root = $root.TrimEnd('\')
    }

    $root
}

# Read-only access for the service to a folder (a Project root, the transcripts), inherited by
# everything under it. Every account, the service's included, may pass through folders it cannot
# list (the right to bypass traverse checking), so the folders above need no entry.
function Grant-Read {
    param([Parameter(Mandatory = $true)][string]$Path)
    Invoke-Native icacls.exe @($Path, '/q', '/grant', "${serviceAccount}:(OI)(CI)RX") | Out-Null
}

function Remove-Read {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string]$Account = $serviceAccount
    )
    Invoke-Native icacls.exe @($Path, '/q', '/remove:g', $Account) | Out-Null
}

# A value as one single-quoted string, for a line that a person pastes into an elevated PowerShell:
# nothing in it is expanded. PowerShell also ends such a string at the typographic quotes U+2018 to
# U+201B, so each is doubled like the plain one. Null for a value with a control character: without it,
# it would be another path.
function ConvertTo-Quoted {
    param([Parameter(Mandatory = $true)][string]$Value)
    if ($Value -notmatch '[\x00-\x1f\x7f-\x9f\u2028\u2029]') {
        "'" + ($Value -replace '([\x27\u2018-\u201b])', '$1$1') + "'"
    }
}

$noCommand = '(no command is given: the path holds a control character)'

# Warns in one line, whatever a path in it holds: a line break in a name makes no line of its own.
function Write-OneLineWarning {
    param([Parameter(Mandatory = $true)][string]$Text)
    Write-Warning ($Text -replace '[\x00-\x1f\x7f-\x9f\u2028\u2029]', '?')
}

# A line to type in Windows PowerShell that takes an account out of the access list of a folder. It
# works in any order of the list and for an account that is gone, where icacls fails.
function Get-RemoveCommand {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Sid
    )
    $quoted = ConvertTo-Quoted $Path
    if (-not $quoted) {
        return $noCommand
    }

    "`$f = Get-Item -LiteralPath $quoted -Force; `$a = `$f.GetAccessControl('Access'); `$a.SetSecurityDescriptorSddlForm((`$a.GetSecurityDescriptorSddlForm('Access') -replace '\([^()]*;$Sid\)', ''), 'Access'); `$f.SetAccessControl(`$a)"
}

# The same as Remove-Read on a folder that is not ours, as one step among others: a failure is said
# with what to type, and the steps after it still run. True when the entry is gone.
function Remove-ReadOrWarn {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Account,
        [Parameter(Mandatory = $true)][string]$Sid,
        [Parameter(Mandatory = $true)][string]$Done
    )
    try {
        Remove-Read -Path $Path -Account $Account
        Write-Host $Done
        $true
    }
    catch {
        Write-OneLineWarning "terroir: the entry of $Account on $Path could not be removed ($($_.Exception.Message)). Remove it yourself, in an elevated Windows PowerShell: $(Get-RemoveCommand -Path $Path -Sid $Sid)"
        $false
    }
}

#### install-steps
# The steps of an install that migrate takes too.

# The binary: checked, copied next to its place, checked again there (the source could change after
# the check), then put in place.
function Install-Binary {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums
    )
    Confirm-Sha256 -File $Binary -Sums $Sums
    New-Item -ItemType Directory -Force -Path $Layout.BinaryDir | Out-Null
    $staging = Join-Path $Layout.BinaryDir 'terroir.new.exe'
    Copy-Item -LiteralPath $Binary -Destination $staging -Force
    Confirm-Sha256 -File $staging -Sums $Sums -Name (Split-Path -Leaf $Binary)
    Move-Item -LiteralPath $staging -Destination $Layout.Binary -Force
}

# Registers the service without starting it. The account NT SERVICE\terroir exists only once the
# service does, and the folder entries name it, so this comes before them.
function Register-TerroirService {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [string]$StartupType = 'Automatic'
    )
    $command = '"{0}" serve --service' -f $Layout.Binary
    New-Service -Name terroir -BinaryPathName $command -DisplayName 'terroir' -Description 'terroir policy service for Claude Code' -StartupType $StartupType | Out-Null
    Invoke-Native sc.exe @('sidtype', 'terroir', 'unrestricted') | Out-Null
    Invoke-Native sc.exe @('config', 'terroir', 'obj=', $serviceAccount) | Out-Null
    # Restart on failure, an error exit included.
    Invoke-Native sc.exe @('failure', 'terroir', 'reset=', '86400', 'actions=', 'restart/5000/restart/5000/restart/60000') | Out-Null
    Invoke-Native sc.exe @('failureflag', 'terroir', '1') | Out-Null
    # The service writes its log to the Application log under this source.
    if (-not [System.Diagnostics.EventLog]::SourceExists('terroir')) {
        [System.Diagnostics.EventLog]::CreateEventSource('terroir', 'Application')
    }
}

# Binary and configuration (design, section 1): written by administrators only, read by the service
# and users. The door's folder is not readable by users, though the configuration folder above is.
function Set-ProgramAccess {
    param([Parameter(Mandatory = $true)]$Layout)
    Set-FolderAcl -Path $Layout.BinaryDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(OI)(CI)RX", "${serviceAccount}:(OI)(CI)RX")
    Set-FolderAcl -Path $Layout.ConfigDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(OI)(CI)RX", "${serviceAccount}:(OI)(CI)RX")
    Set-NonceFolder -Layout $Layout
}

# The data root, for the service and administrators only; and the socket folder, written by the
# service, whose socket inherits the folder's entries: they decide who connects, each named user,
# who cannot create a file there.
function Set-DataAndRunAccess {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [string[]]$UserSids = @()
    )
    Set-FolderAcl -Path $Layout.Data -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${serviceAccount}:(OI)(CI)M")
    $connect = @($UserSids | Where-Object { $_ } | ForEach-Object { "${_}:(OI)(IO)(R,W)" })
    Set-FolderAcl -Path $Layout.RunDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${serviceAccount}:(OI)(CI)M") -Add $connect
}

# Claude Code's transcripts (for usage import, a later step): read only, and nothing else of the
# user's profile. The granted folder is recorded for uninstall.
function Grant-Transcripts {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Transcripts
    )
    $Transcripts = (Resolve-Path -LiteralPath $Transcripts).ProviderPath
    Grant-Read -Path $Transcripts
    [IO.File]::WriteAllText($Layout.TranscriptsRecord, $Transcripts + "`n", (New-Object Text.UTF8Encoding($false)))
    Protect-File -Path $Layout.TranscriptsRecord
    Write-Host "terroir: the service may read the transcripts in $Transcripts (read only)"
}

function Add-BinaryToPath {
    param([Parameter(Mandatory = $true)]$Layout)
    $entries = @((Get-MachinePath) -split ';' | Where-Object { $_ })
    if ($entries -notcontains $Layout.BinaryDir) {
        Set-MachinePath -Entries ($entries + $Layout.BinaryDir)
        Write-Host "terroir: added $($Layout.BinaryDir) to the machine PATH (new terminals see it after you sign in again)"
    }
}

#### install
# Usage:
#   .\terroir-install.ps1 -Binary <terroir-<version>-win-<arch>.exe> -Sums <SHA256SUMS> [-Import <old data root>] [-User <account>] [-Transcripts <folder>]
# Installs terroir as the Windows service terroir, run by the virtual account NT SERVICE\terroir.
# -User names the account whose sessions may connect to the socket (by default the account running
# this script). -Import copies audit, claims and control state from an earlier data root.
# -Transcripts names Claude Code's transcripts folder the service may read (by default
# .claude\projects in that account's profile folder).
function Install-Terroir {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums,
        [string]$Import,
        [string]$User,
        [string]$Transcripts
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    $Binary = Assert-File -Path $Binary -What 'the binary'
    $Sums = Assert-File -Path $Sums -What 'the SHA256SUMS file'
    if (Get-Service -Name terroir -ErrorAction SilentlyContinue) {
        throw 'terroir: the service terroir exists already; run the upgrade script, or the uninstall script first'
    }

    if ($Import) {
        if (-not (Test-Path -LiteralPath $Import -PathType Container)) {
            throw "terroir: $Import is not a folder"
        }

        if ((Test-Path -LiteralPath $layout.Data) -and @(Get-ChildItem -LiteralPath $layout.Data -Force).Count -gt 0) {
            throw "terroir: $($layout.Data) is not empty; import only into a new install"
        }

        # The copy would follow a link in the old data root and bring its target in.
        Assert-SafeTree -Path $Import -AnyOwner
    }

    if (-not $User) {
        $User = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    }

    try {
        $sidValue = (New-Object Security.Principal.NTAccount($User)).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    catch {
        throw "terroir: no account named $User"
    }

    $userSid = '*' + $sidValue
    if (-not $Transcripts) {
        # The account's own profile folder, as Windows records it (never a path written here).
        $userProfile = @(Get-CimInstance -ClassName Win32_UserProfile -Filter "SID='$sidValue'")
        if ($userProfile.Count -gt 0 -and $userProfile[0].LocalPath) {
            $Transcripts = Join-Path $userProfile[0].LocalPath '.claude\projects'
        }
    }

    # Before any change: a folder of the layout found already there must be the administrators' and
    # hold no link, since the passes below change whole trees as administrator. ProgramData lets
    # every user create a folder, so its terroir folder is then closed at once (without touching its
    # contents) and checked again, which leaves no moment to slip a link in.
    Assert-SafeTree -Path $layout.BinaryDir
    Assert-SafeTree -Path $layout.Root
    Lock-Folder -Path $layout.Root -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(RX)")
    Assert-SafeTree -Path $layout.Root

    Install-Binary -Layout $layout -Binary $Binary -Sums $Sums
    Register-TerroirService -Layout $layout
    Set-FolderAcl -Path $layout.Root -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(RX)", "${serviceAccount}:(RX)")
    Set-ProgramAccess -Layout $layout

    if (-not $Transcripts) {
        Write-Host "terroir: no profile folder found for $User; transcripts not granted (usage import comes in a later version)"
    }
    elseif (-not (Test-Path -LiteralPath $Transcripts -PathType Container)) {
        Write-Host "terroir: $Transcripts does not exist; transcripts not granted (usage import comes in a later version)"
    }
    else {
        Grant-Transcripts -Layout $layout -Transcripts $Transcripts
    }

    if ($Import) {
        New-Item -ItemType Directory -Force -Path $layout.Data | Out-Null
        foreach ($item in 'audit', 'claims', 'control.json', 'control-log.jsonl') {
            $source = Join-Path $Import $item
            if (Test-Path -LiteralPath $source) {
                Copy-Item -LiteralPath $source -Destination $layout.Data -Recurse -Force
                Write-Host "terroir: imported $item"
            }
        }
    }
    else {
        Write-Host 'terroir: the service starts with an empty data root (no -Import)'
    }

    Set-DataAndRunAccess -Layout $layout -UserSids $userSid
    Write-Host "terroir: the socket accepts $User and administrators"

    if (-not (Test-Path -LiteralPath $layout.Config)) {
        $defaults = @'
{
  "port": 27613,
  "mode": "shadow",
  "packs": [],
  "projects": []
}
'@
        [IO.File]::WriteAllText($layout.Config, ($defaults -replace "`r", '') + "`n", (New-Object Text.UTF8Encoding($false)))
        Write-Host "terroir: wrote $($layout.Config) (mode shadow, no Project yet)"
    }

    Protect-File -Path $layout.Config

    Add-BinaryToPath -Layout $layout
    Start-Service -Name terroir
    $version = Wait-Health -Socket $layout.Socket
    Write-Host "terroir: the service runs $version on $($layout.Socket)"
    Write-Host 'terroir: next, give it each Project with the grant script'
    & $layout.Binary doctor
}

#### grant
# Usage:
#   .\terroir-grant.ps1 -Path <Project root> [-Force]
# Gives the service read access to a Project root (inherited by everything under it, worktrees and
# new clones included), then registers the Project in service.json and restarts the service. When
# the running service already reads the root through the folder's own permissions (on a data drive,
# its default Users entry), no entry is added: writing one into every file takes minutes on a large
# tree. -Force adds it anyway, for a subfolder that has its own restrictive permissions.
function Grant-TerroirAccess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$Force
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    Assert-Installed
    $root = Resolve-ProjectRoot -Path $Path
    if (-not $Force -and (Test-ServiceReads -Layout $layout -Root $root)) {
        Write-Host "terroir: the service already reads $root through the folder's own permissions; no entry added (-Force adds one)"
    }
    else {
        Write-Host "terroir: giving the service read on $root and everything under it (a large tree takes minutes)"
        Grant-Read -Path $root
        Write-Host "terroir: the service may read $root"
    }
    Invoke-Native $layout.Binary @('service', 'config', '--file', $layout.Config, '--add-project', $root)
    Protect-File -Path $layout.Config
    Restart-IfRunning -Layout $layout
}

#### revoke
# Usage:
#   .\terroir-revoke.ps1 -Path <Project root>
# Unregisters a Project from service.json, removes the service's access to it, and restarts the
# service.
function Revoke-TerroirAccess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    Assert-Installed
    $root = $Path
    if (Test-Path -LiteralPath $Path -PathType Container) {
        $root = Resolve-ProjectRoot -Path $Path
    }

    Invoke-Native $layout.Binary @('service', 'config', '--file', $layout.Config, '--remove-project', $root)
    Protect-File -Path $layout.Config
    $removed = $true
    if (Test-Path -LiteralPath $root -PathType Container) {
        $removed = Remove-ReadOrWarn -Path $root -Account $serviceAccount -Sid $serviceOwner -Done "terroir: the service may no longer read $root"
    }

    # Whatever came of it, the service must learn that the Project is gone.
    Restart-IfRunning -Layout $layout
    if (-not $removed) {
        throw 'terroir: the Project is unregistered, but the service may still read it (above)'
    }
}

#### read
# Usage:
#   .\terroir-read.ps1 -Path <folder> [-Remove]
# Gives the service read access to a folder that is not a Project but holds scripts that sessions
# run: Claude Code's scratchpads (the claude folder of your temporary folder) or the desktop app's
# side-session notes. A script a command runs is read before it runs, and one the service cannot
# read is refused. Nothing is registered and the service keeps running. -Remove takes the access
# away.
function Grant-TerroirRead {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$Remove
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    Assert-Installed
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "terroir: $Path is not a folder"
    }
    $folder = (Resolve-Path -LiteralPath $Path).ProviderPath
    if ($Remove) {
        Remove-Read -Path $folder
        Write-Host "terroir: the service may no longer read $folder"
        return
    }
    if (Test-ServiceReads -Layout $layout -Root $folder) {
        Write-Host "terroir: the service already reads $folder; no entry added"
        return
    }
    Grant-Read -Path $folder
    Write-Host "terroir: the service may read $folder"
}

#### upgrade
# Usage:
#   .\terroir-upgrade.ps1 -Binary <terroir-<version>-win-<arch>.exe> -Sums <SHA256SUMS>
# Checks the new binary's hash, stops the service, keeps the running binary as terroir.previous.exe,
# puts the new one in place, starts, and checks /health reports the new version; on failure the
# previous binary is put back.
function Update-Terroir {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    Assert-Installed
    $Binary = Assert-File -Path $Binary -What 'the binary'
    $Sums = Assert-File -Path $Sums -What 'the SHA256SUMS file'
    Confirm-Sha256 -File $Binary -Sums $Sums
    $staging = Join-Path $layout.BinaryDir 'terroir.new.exe'
    Copy-Item -LiteralPath $Binary -Destination $staging -Force
    Confirm-Sha256 -File $staging -Sums $Sums -Name (Split-Path -Leaf $Binary)
    Protect-File -Path $staging
    $expected = Get-BinaryVersion -Path $staging
    # An install made before the nonce door has no folder for it, or one with the wrong access.
    Set-NonceFolder -Layout $layout
    Switch-Binary -Layout $layout -Incoming $staging -Expected $expected
}

#### rollback
# Usage:
#   .\terroir-rollback.ps1
# Swaps the running binary and terroir.previous.exe, starts, and checks /health reports the previous
# version; on failure the binaries go back as they were.
function Restore-TerroirPrevious {
    [CmdletBinding()]
    param(
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    Assert-Installed
    if (-not (Test-Path -LiteralPath $layout.Previous -PathType Leaf)) {
        throw "terroir: no previous binary at $($layout.Previous) (nothing to roll back to)"
    }

    $staging = Join-Path $layout.BinaryDir 'terroir.rollback.exe'
    Move-Item -LiteralPath $layout.Previous -Destination $staging -Force
    $expected = Get-BinaryVersion -Path $staging
    Switch-Binary -Layout $layout -Incoming $staging -Expected $expected -KeepIncoming
}

#### uninstall-steps
# Takes the service of a layout off the machine (migrate also gives it the layout of apdlc): its
# entry on the transcripts, the service, its event source and the PATH entry. The folders stay.
# What is gone already is passed over, so a run that stopped half way can be finished.
function Unregister-Install {
    param([Parameter(Mandatory = $true)]$Layout)
    $service = Get-Service -Name $Layout.Service -ErrorAction SilentlyContinue
    # The transcripts folder the install granted (recorded there), while the service exists: its
    # account name resolves only until the service is deleted.
    if ($service -and (Test-Path -LiteralPath $Layout.TranscriptsRecord -PathType Leaf)) {
        $granted = ([string](Get-Content -LiteralPath $Layout.TranscriptsRecord -TotalCount 1)).Trim()
        if ($granted -and (Test-Path -LiteralPath $granted -PathType Container)) {
            Remove-ReadOrWarn -Path $granted -Account $Layout.Account -Sid $Layout.Owner -Done "terroir: the service $($Layout.Service) may no longer read the transcripts in $granted" | Out-Null
        }
    }

    if ($service) {
        Stop-TerroirService -Name $Layout.Service
        Invoke-Native sc.exe @('delete', $Layout.Service) | Out-Null
        Write-Host "terroir: the service $($Layout.Service) is stopped and unregistered"
    }

    if ([System.Diagnostics.EventLog]::SourceExists($Layout.Service)) {
        [System.Diagnostics.EventLog]::DeleteEventSource($Layout.Service)
    }

    $entries = @((Get-MachinePath) -split ';' | Where-Object { $_ })
    if ($entries -contains $Layout.BinaryDir) {
        Set-MachinePath -Entries @($entries | Where-Object { $_ -ne $Layout.BinaryDir })
    }
}

#### uninstall
# Usage:
#   .\terroir-uninstall.ps1 [-RemoveData]
# Stops and unregisters the service, removes the binary, the configuration and the socket folder,
# and takes the binary folder off the machine PATH. The data root stays unless -RemoveData is given.
function Uninstall-Terroir {
    [CmdletBinding()]
    param(
        [switch]$RemoveData
    )
    Assert-Elevated
    $layout = Get-TerroirLayout
    # Before anything is removed: every folder to delete is the administrators' and holds no link a
    # recursive delete could follow out of it (Windows PowerShell 5.1 can).
    $toDelete = @($layout.BinaryDir, $layout.ConfigDir, $layout.RunDir)
    if ($RemoveData) {
        $toDelete += $layout.Root
    }

    foreach ($folder in $toDelete) {
        Assert-SafeTree -Path $folder
    }

    Unregister-Install -Layout $layout
    foreach ($folder in $layout.BinaryDir, $layout.ConfigDir, $layout.RunDir) {
        Remove-Tree -Path $folder
    }

    Write-Host 'terroir: binary and configuration removed'
    # icacls refuses to name an account that is gone, by its SID too, so there is no command to give.
    Write-Host "terroir: Project folders granted to the service keep an entry for its deleted account ($serviceOwner), which gives access to nobody else; the revoke script removes it, before an uninstall only, and the Security tab of the folder's properties at any time"
    if ($RemoveData) {
        Remove-Tree -Path $layout.Root

        Write-Host 'terroir: data root removed'
    }
    else {
        Write-Host "terroir: data kept in $($layout.Data); delete it yourself when you no longer need it (run the uninstall script with -RemoveData, after a backup)"
    }
}

#### migrate-steps
# The names before the rename, for migrate alone: the layout, account and variables of apdlc.
$legacyOwner = 'S-1-5-80-1276413062-2153669919-1856632775-1957594952-2958188325'
$legacyVariables = 'APDLC_*'

function Get-LegacyLayout {
    New-Object PSObject -Property @{
        Service   = 'apdlc'
        Account   = 'NT SERVICE\apdlc'
        Owner     = $legacyOwner
        BinaryDir = Join-Path $env:ProgramFiles 'apdlc'
        Binary    = Join-Path $env:ProgramFiles 'apdlc\apdlc.exe'
        Root      = Join-Path $env:ProgramData 'apdlc'
        ConfigDir = Join-Path $env:ProgramData 'apdlc\config'
        Config    = Join-Path $env:ProgramData 'apdlc\config\service.json'
        TranscriptsRecord = Join-Path $env:ProgramData 'apdlc\config\transcripts.path'
        Data      = Join-Path $env:ProgramData 'apdlc\data'
        RunDir    = Join-Path $env:ProgramData 'apdlc\run'
        Socket    = Join-Path $env:ProgramData 'apdlc\run\apdlc.sock'
    }
}

# How far a migration went, one line in a file of the configuration folder, which only
# administrators can write (its owner and access are checked before it is believed):
#   preparing     terroir is being put in place and never ran; the data of apdlc is the live one
#   started       terroir has all of it and may have run: its data root is never copied over again
#   rolling-back  terroir may have run and is being taken away; apdlc is the live one again
#   healthy       terroir passed the health check: only the removal of apdlc is left
#   done          nothing is left to do
$markerName = 'migrated-from-apdlc'
$migrationStages = 'preparing', 'started', 'rolling-back', 'healthy', 'done'

# True when anything is at a path, a link to nowhere included (Test-Path follows links).
function Test-Present {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        [void][IO.File]::GetAttributes($Path)
        return $true
    }
    catch [IO.FileNotFoundException] {
        return $false
    }
    catch [IO.DirectoryNotFoundException] {
        return $false
    }
}

function Test-Registered {
    param([Parameter(Mandatory = $true)]$Layout)
    [bool](Get-Service -Name $Layout.Service -ErrorAction SilentlyContinue)
}

function Get-Field {
    param($Object, [Parameter(Mandatory = $true)][string]$Name)
    # Nothing answered: strict mode would stop here, in the undo too.
    if ($null -eq $Object) {
        return
    }

    $property = $Object.PSObject.Properties[$Name]
    if ($property) {
        $property.Value
    }
}

# Refuses a file or folder that is a link, that belongs to anyone but the trusted owners, or that
# anyone but them (and -Writer, the service's account where it writes) may change. An entry that
# only its contents inherit does not count here: each of them is checked, or its folder closed.
function Assert-Closed {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string[]]$Writer = @()
    )
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) {
        throw "terroir: $Path is a reparse point (junction or link); remove it, and find out who created it, before running this script; nothing was changed"
    }

    $allowed = $trustedOwners + $Writer
    $owner = Get-OwnerSid -Path $Path
    if ($allowed -notcontains $owner) {
        throw "terroir: $Path is owned by $owner, not by Administrators; remove it, and find out who created it, before running this script; nothing was changed"
    }

    # Write, append, attributes, delete (a child too), change access or owner, generic write or all.
    $change = 0x500D0156
    foreach ($rule in (Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and -not ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) `
                -and $allowed -notcontains $rule.IdentityReference.Value -and ([int]$rule.FileSystemRights -band $change)) {
            throw "terroir: $($rule.IdentityReference.Value), not an administrator, may change $Path; find out who opened it before running this script; nothing was changed"
        }
    }
}

# The folders of an install and who may change them, as install leaves them.
function Assert-ClosedLayout {
    param([Parameter(Mandatory = $true)]$Layout)
    foreach ($path in $Layout.BinaryDir, $Layout.Root) {
        if (Test-Present -Path $path) {
            Assert-Closed -Path $path
            Assert-SafeTree -Path $path -AlsoOwner $Layout.Owner
        }
    }

    foreach ($path in $Layout.Binary, $Layout.ConfigDir, $Layout.Config) {
        if (Test-Present -Path $path) {
            Assert-Closed -Path $path
        }
    }

    foreach ($path in $Layout.Data, $Layout.RunDir) {
        if (Test-Present -Path $path) {
            Assert-Closed -Path $path -Writer $Layout.Owner
        }
    }
}

# The service is the one the install script registers. -AnyAccount: a run that stopped between the
# registration and the account left it without its account yet.
function Assert-ServiceCommand {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [switch]$AnyAccount
    )
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($Layout.Service)'"
    if ($service.PathName -ne ('"{0}" serve --service' -f $Layout.Binary) -or (-not $AnyAccount -and $service.StartName -ne $Layout.Account)) {
        throw "terroir: the service $($Layout.Service) is not the one the install script registers (it runs $($service.PathName) as $($service.StartName)); nothing was changed"
    }
}

# The stage the marker holds; nothing when there is no marker, and 'unknown' when it cannot be read or
# others than administrators could have written it. The undo decides on it, so it is not a guess.
function Read-Stage {
    param([Parameter(Mandatory = $true)]$Layout)
    $marker = Join-Path $Layout.ConfigDir $markerName
    for ($try = 1; $true; $try++) {
        try {
            if (-not (Test-Present -Path $marker)) {
                return
            }

            foreach ($path in $Layout.Root, $Layout.ConfigDir, $marker) {
                Assert-Closed -Path $path
            }

            $stage = [IO.File]::ReadAllText($marker).Trim()
            if ($migrationStages -contains $stage) {
                return $stage
            }

            return 'unknown'
        }
        catch {
            # Another program may hold the file for a moment.
            if ($try -ge 3) {
                Write-Warning "$($_.Exception.Message)"
                return 'unknown'
            }

            Start-Sleep -Milliseconds 500
        }
    }
}

# What is on the terroir side: 'none', or the stage a run of this script left. Anything it did not
# leave is refused by name. Who made a folder is checked first, so a folder a session prepared is
# refused whatever it holds, a marker included.
function Get-MigrationStage {
    param([Parameter(Mandatory = $true)]$Layout)
    $found = @()
    if (Test-Registered -Layout $Layout) {
        $found += "the service $($Layout.Service)"
    }

    foreach ($path in $Layout.BinaryDir, $Layout.Root) {
        if (Test-Present -Path $path) {
            $found += $path
        }
    }

    if ($found.Count -eq 0) {
        return 'none'
    }

    Assert-ClosedLayout -Layout $Layout
    $marker = Join-Path $Layout.ConfigDir $markerName
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) {
        throw "terroir: $($found -join ' and ') exist already and no run of this script left them (no $marker); remove them, and find out who created them, before running it; nothing was changed"
    }

    Assert-Closed -Path $marker
    $stage = Read-Stage -Layout $Layout
    if ($migrationStages -notcontains $stage) {
        throw "terroir: $marker holds no stage this script knows; nothing was changed"
    }

    if (Test-Registered -Layout $Layout) {
        Assert-ServiceCommand -Layout $Layout -AnyAccount:($stage -eq 'preparing' -or $stage -eq 'rolling-back')
    }

    $stage
}

# Replaced by a rename, so a run that stops here leaves the stage before or the one after.
function Set-MigrationStage {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Stage
    )
    $marker = Join-Path $Layout.ConfigDir $markerName
    $next = "$marker.new"
    [IO.File]::WriteAllText($next, "$Stage`n", (New-Object Text.UTF8Encoding($false)))
    Write-ToDisk -Path $next
    # Closed before it is in place, so the marker is one the next read trusts at any moment.
    Protect-File -Path $next
    if (Test-Path -LiteralPath $marker) {
        [IO.File]::Replace($next, $marker, [NullString]::Value)
    }
    else {
        [IO.File]::Move($next, $marker)
    }

    Protect-File -Path $marker
}

# Waits until a file is on the disk, not only in memory: a power cut must not leave a stage that
# says the data is there without the data.
function Write-ToDisk {
    param([Parameter(Mandatory = $true)][string]$Path)
    $stream = [IO.File]::Open($Path, 'Open', 'ReadWrite', 'ReadWrite')
    try {
        $stream.Flush($true)
    }
    finally {
        $stream.Dispose()
    }
}

# The access list of a file or folder, that list alone (Get-Acl and Set-Acl also carry the owner and
# more, and Set-Acl then fails: seen in PowerShell 7 and 5.1). The two versions reach it differently.
function Get-Access {
    param([Parameter(Mandatory = $true)][string]$Path)
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSObject.Methods['GetAccessControl']) {
        return $item.GetAccessControl('Access')
    }

    [IO.FileSystemAclExtensions]::GetAccessControl($item, 'Access')
}

function Set-Access {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$Access
    )
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSObject.Methods['SetAccessControl']) {
        $item.SetAccessControl($Access)
    }
    else {
        [IO.FileSystemAclExtensions]::SetAccessControl($item, $Access)
    }
}

# Removes the own entries of an account on a folder, by its SID. Not with icacls, which fails for a
# SID that maps to no account: a service that is deleted, on a run that finishes another. The list is
# edited in its raw form, which leaves the others as they are: the methods for rules refuse a list
# whose entries are not in the usual order, as some tools leave them.
function Remove-Entry {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Sid
    )
    $raw = New-Object Security.AccessControl.RawSecurityDescriptor((Get-Access -Path $Path).GetSecurityDescriptorBinaryForm(), 0)
    if ($null -eq $raw.DiscretionaryAcl) {
        return
    }

    for ($i = $raw.DiscretionaryAcl.Count - 1; $i -ge 0; $i--) {
        $entry = $raw.DiscretionaryAcl[$i]
        if ($entry -is [Security.AccessControl.KnownAce] -and -not $entry.IsInherited -and $entry.SecurityIdentifier.Value -eq $Sid) {
            $raw.DiscretionaryAcl.RemoveAce($i)
        }
    }

    $bytes = New-Object byte[] $raw.BinaryLength
    $raw.GetBinaryForm($bytes, 0)
    $access = New-Object Security.AccessControl.DirectorySecurity
    $access.SetSecurityDescriptorBinaryForm($bytes, 'Access')
    Set-Access -Path $Path -Access $access
}

# Takes the entry of a side off a folder that is not ours (a Project, the transcripts). Whatever its
# access list is like, it must not stop the migration or the undo: icacls is tried next, which works
# while the service exists, then the user is told what to type.
function Remove-ForeignEntry {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Path
    )
    try {
        if (-not (Test-Path -LiteralPath $Path -PathType Container) -or -not (Test-Entry -Path $Path -Sid $Layout.Owner)) {
            return
        }

        Write-Host "terroir: removing the entry of $($Layout.Service) on $Path and everything under it"
        try {
            Remove-Entry -Path $Path -Sid $Layout.Owner
        }
        catch {
            Remove-Read -Path $Path -Account "*$($Layout.Owner)"
        }
    }
    catch {
        Write-OneLineWarning "terroir: the entry of $($Layout.Service) on $Path could not be removed ($($_.Exception.Message)); going on. It gives access to nobody else. Remove it yourself, in an elevated Windows PowerShell: $(Get-RemoveCommand -Path $Path -Sid $Layout.Owner)"
    }
}

# Gives terroir read on a folder that is not ours; true when it did. One that refuses must not stop
# the migration: the calls there are judged without it until the user repairs it.
function Grant-ReadOrWarn {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        Write-Host "terroir: giving the service read on $Path and everything under it (a large tree takes minutes)"
        Grant-Read -Path $Path
        $true
    }
    catch {
        $quoted = ConvertTo-Quoted $Path
        $command = if ($quoted) { "icacls $quoted /grant $(ConvertTo-Quoted "${serviceAccount}:(OI)(CI)RX")" } else { $noCommand }
        Write-OneLineWarning "terroir: the service could not be given read on $Path ($($_.Exception.Message)); going on without. Once the migration is done, type, in an elevated PowerShell: $command"
        $false
    }
}

# Closes a folder and all it holds to everyone but the administrators and SYSTEM, whoever had an
# entry, accounts that are gone included; then reads every access list back. Can be repeated.
function Close-Tree {
    param([Parameter(Mandatory = $true)][string]$Path)
    Invoke-Native icacls.exe @($Path, '/setowner', $admins, '/t', '/c', '/l', '/q') | Out-Null
    $keep = @($admins.TrimStart('*'), $system.TrimStart('*'))
    # One write replaces the whole list, so the folder is never open in between.
    $access = New-Object Security.AccessControl.DirectorySecurity
    $access.SetAccessRuleProtection($true, $false)
    foreach ($sid in $keep) {
        $access.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($sid)), 'FullControl', 'ContainerInherit, ObjectInherit', 'None', 'Allow')))
    }

    Set-Access -Path $Path -Access $access
    # Entries of their own on what it holds.
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        Invoke-Native icacls.exe @($item.FullName, '/reset', '/t', '/c', '/l', '/q') | Out-Null
    }

    foreach ($item in @(Get-Item -LiteralPath $Path -Force) + @(Get-ChildItem -LiteralPath $Path -Recurse -Force)) {
        foreach ($rule in (Get-Access -Path $item.FullName).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
            if ($keep -notcontains $rule.IdentityReference.Value) {
                throw "terroir: $($rule.IdentityReference.Value) still has access to $($item.FullName)"
            }
        }
    }
}

# The variables of the old name that are still set, by name and place, never by value.
function Get-LegacyVariables {
    param(
        [Parameter(Mandatory = $true)]$Old,
        [string[]]$UserSids = @(),
        [string[]]$Projects = @()
    )
    foreach ($scope in 'Process', 'User', 'Machine') {
        foreach ($name in [Environment]::GetEnvironmentVariables($scope).Keys) {
            if ($name -like $legacyVariables) {
                "$name ($($scope.ToLowerInvariant()))"
            }
        }
    }

    # The people who use the service, when they are signed in, and the files that may set one for them.
    foreach ($sid in $UserSids) {
        $key = "Registry::HKEY_USERS\$sid\Environment"
        if (Test-Path -LiteralPath $key) {
            foreach ($name in (Get-Item -LiteralPath $key).GetValueNames()) {
                if ($name -like $legacyVariables) {
                    "$name (user $(Get-AccountName -Sid $sid))"
                }
            }
        }

        $key = "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
        if (Test-Path -LiteralPath $key) {
            $folder = [string](Get-Item -LiteralPath $key).GetValue('ProfileImagePath', '')
            if ($folder) {
                Get-LegacyNamesInSettings -Folder $folder
                Get-LegacyNamesInFiles -Folder $folder -Files @('.bashrc', '.bash_profile', '.profile',
                    'Documents\PowerShell\profile.ps1', 'Documents\PowerShell\Microsoft.PowerShell_profile.ps1',
                    'Documents\WindowsPowerShell\profile.ps1', 'Documents\WindowsPowerShell\Microsoft.PowerShell_profile.ps1')
            }
        }
    }

    foreach ($root in $Projects) {
        Get-LegacyNamesInSettings -Folder $root
    }

    # The service's own, which Windows keeps beside its registration.
    $key = "Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\$($Old.Service)"
    if (Test-Path -LiteralPath $key) {
        foreach ($line in @((Get-Item -LiteralPath $key).GetValue('Environment', @()))) {
            if ($line -like $legacyVariables) {
                "$(($line -split '=', 2)[0]) (service $($Old.Service))"
            }
        }
    }
}

# The old variables that Claude Code's settings in a folder set: those of env alone, as a permission rule
# may hold the text of one.
function Get-LegacyNamesInSettings {
    param([Parameter(Mandatory = $true)][string]$Folder)
    foreach ($file in 'settings.json', 'settings.local.json') {
        $path = Join-Path (Join-Path $Folder '.claude') $file
        try {
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                $variables = Get-Field ([IO.File]::ReadAllText($path) | ConvertFrom-Json) 'env'
                if ($variables) {
                    foreach ($property in $variables.PSObject.Properties) {
                        if ($property.Name -like $legacyVariables) {
                            "$($property.Name) (env in $path)"
                        }
                    }
                }
            }
        }
        catch {
            Write-Host "terroir: $path could not be read; look in its env yourself for variables named $legacyVariables"
        }
    }
}

# An account as people know it, else its SID.
function Get-AccountName {
    param([Parameter(Mandatory = $true)][string]$Sid)
    try {
        (New-Object Security.Principal.SecurityIdentifier($Sid)).Translate([Security.Principal.NTAccount]).Value
    }
    catch {
        $Sid
    }
}

# The old variables a profile file gives a value (NAME=, $env:NAME =). A file that
# cannot be read is passed over: the message before the stop asks each user to look.
function Get-LegacyNamesInFiles {
    param(
        [Parameter(Mandatory = $true)][string]$Folder,
        [Parameter(Mandatory = $true)][string[]]$Files
    )
    $pattern = '(?i)(?<![\w$\{])(' + $legacyVariables.TrimEnd('*') + '\w+)["'']?\s*[:=]'
    foreach ($file in $Files) {
        $path = Join-Path $Folder $file
        try {
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                foreach ($line in [IO.File]::ReadAllLines($path)) {
                    if ($line -notmatch '^\s*(#|//)') {
                        foreach ($match in [regex]::Matches($line, $pattern)) {
                            "$($match.Groups[1].Value) ($path)"
                        }
                    }
                }
            }
        }
        catch {
            Write-Host "terroir: $path could not be read; look in it yourself for variables named $legacyVariables"
        }
    }
}

function Assert-NoLegacyVariables {
    param(
        [Parameter(Mandatory = $true)]$Old,
        [string[]]$UserSids = @(),
        [string[]]$Projects = @()
    )
    $names = @(Get-LegacyVariables -Old $Old -UserSids $UserSids -Projects $Projects | Sort-Object -Unique)
    if ($names.Count -gt 0) {
        throw "terroir: variables from before the rename are still set, and terroir refuses to run with one: $($names -join ', '). Remove each, or give it its TERROIR_ name (what the service itself reads belongs in service.json), open a new elevated PowerShell and run this again. A user named here signs out and in again too: their open programs keep what was set. Nothing was changed"
    }
}

# Who may connect to the socket: the accounts the run folder names besides the service and the
# administrators, as install wrote them.
function Get-SocketClients {
    param([Parameter(Mandatory = $true)]$Layout)
    if (Test-Path -LiteralPath $Layout.RunDir -PathType Container) {
        (Get-Acl -LiteralPath $Layout.RunDir).GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.AccessControlType -eq 'Allow' } |
            ForEach-Object { $_.IdentityReference.Value } |
            Where-Object { ($trustedOwners + $Layout.Owner) -notcontains $_ } |
            Sort-Object -Unique
    }
}

# What the SIDs of this machine's own accounts begin with; nothing when it cannot be told.
function Get-MachineSid {
    try {
        $sid = [string](Get-CimInstance -ClassName Win32_UserAccount -Filter 'LocalAccount=True' | Select-Object -First 1).SID
        $sid.Substring(0, $sid.LastIndexOf('-'))
    }
    catch {
        ''
    }
}

# Those of them that Windows can still name: icacls refuses an entry for another, after the stop. An
# account of this machine without a name is deleted, and left out. One of a domain may only be out of
# reach, and its user would lose the socket: refused, before the stop.
function Get-KnownClients {
    param([Parameter(Mandatory = $true)]$Layout)
    foreach ($sid in @(Get-SocketClients -Layout $Layout)) {
        if ((Get-AccountName -Sid $sid) -ne $sid) {
            $sid
            continue
        }

        $machine = Get-MachineSid
        if (($sid -like 'S-1-5-21-*' -or $sid -like 'S-1-12-*') -and -not ($machine -and $sid.StartsWith("$machine-", [StringComparison]::Ordinal))) {
            throw "terroir: the account $sid may connect to $($Layout.Service), and Windows cannot name it now: its domain does not answer, or the account was deleted there; nothing was changed. Run this again when the domain answers (network, VPN). If the account is deleted, take it out first, in an elevated Windows PowerShell: $(Get-RemoveCommand -Path $Layout.RunDir -Sid $sid)"
        }

        Write-Warning "terroir: the account $sid could connect to $($Layout.Service), but it is deleted; it is not carried over"
    }
}

# True when a folder carries its own entry for an account (its access does not come from elsewhere).
function Test-Entry {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Sid
    )
    @((Get-Acl -LiteralPath $Path).GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.IdentityReference.Value -eq $Sid }).Count -gt 0
}

# service.json of apdlc as terroir takes it, written to -To by the new program itself, which refuses
# a setting it does not know by name. The default socket is dropped; a custom one is kept.
function Convert-Settings {
    param(
        [Parameter(Mandatory = $true)][string]$Program,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)][string]$To
    )
    Invoke-Native $Program @('service', 'config', '--from', $Old.Config, '--default-socket', $Old.Socket, '--file', $To) | Out-Null
    Protect-File -Path $To
    [IO.File]::ReadAllText($To) | ConvertFrom-Json
}

function Assert-FreeSpace {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)][string]$Data
    )
    $size = [long](Get-ChildItem -LiteralPath $Data -Recurse -Force | Where-Object { -not $_.PSIsContainer } | Measure-Object -Property Length -Sum | ForEach-Object { $_.Sum })
    # A margin for the binary, the file system's own needs and what the service writes meanwhile.
    foreach ($place in @($New.Root, ($size + 256MB)), @($New.BinaryDir, 256MB)) {
        $free = (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($place[0]))).AvailableFreeSpace
        if ($free -lt $place[1]) {
            throw "terroir: not enough free space for $($place[0]) ($([long]($free / 1MB)) MB free, $([long]($place[1] / 1MB)) MB needed); nothing was changed"
        }
    }
}

# The old install, registered, running, and with its folders as install leaves them.
function Assert-LegacyInstall {
    param([Parameter(Mandatory = $true)]$Old)
    if (-not (Test-Registered -Layout $Old)) {
        throw "terroir: no service $($Old.Service) is installed, so there is nothing to migrate (use the install script); nothing was changed"
    }

    Assert-ServiceCommand -Layout $Old
    foreach ($path in $Old.Binary, $Old.Config, $Old.Data, $Old.RunDir) {
        if (-not (Test-Present -Path $path)) {
            throw "terroir: the $($Old.Service) install is not complete: no $path; nothing was changed"
        }
    }

    try {
        Assert-ClosedLayout -Layout $Old
    }
    catch [Management.Automation.ItemNotFoundException], [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
        throw "terroir: a file of the running service went away while it was being checked ($($_.Exception.Message)); run this again; nothing was changed"
    }

    if ((Get-Service -Name $Old.Service).Status -ne 'Running') {
        throw "terroir: the service $($Old.Service) is not running; start it (Start-Service $($Old.Service)), check that it works, then run this again; nothing was changed"
    }
}

# Every check, and what the change needs to know. Only -Staging is written.
function Get-MigrationPlan {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)][string]$Staging,
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums
    )
    Assert-LegacyInstall -Old $Old

    # The binary and its sums in a folder only administrators can write: from here on nobody can
    # change what was checked. It runs here once, so one that cannot run stops the script now.
    $program = Join-Path $Staging (Split-Path -Leaf $Binary)
    $stagedSums = Join-Path $Staging 'SHA256SUMS'
    foreach ($copy in @($Binary, $program), @($Sums, $stagedSums)) {
        Copy-Item -LiteralPath $copy[0] -Destination $copy[1] -Force
        Protect-File -Path $copy[1]
    }

    Confirm-Sha256 -File $program -Sums $stagedSums
    $expected = Get-BinaryVersion -Path $program

    $settingsFile = Join-Path $Staging 'service.json'
    $settings = Convert-Settings -Program $program -Old $Old -To $settingsFile
    $clients = @(Get-KnownClients -Layout $Old)
    Assert-NoLegacyVariables -Old $Old -UserSids $clients -Projects @($settings.projects)
    $socket = $New.Socket
    $oldSocket = $Old.Socket
    if ($settings.socket) {
        $socket = $oldSocket = [string]$settings.socket
        foreach ($folder in $Old.Root, $Old.BinaryDir) {
            if ([IO.Path]::GetFullPath($socket).StartsWith($folder + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw "terroir: the custom socket $socket is inside $folder, which goes away with $($Old.Service); change it in $($Old.Config) first; nothing was changed"
            }
        }

        Write-Host "terroir: the custom socket $socket is kept: its folder must let $serviceAccount create a file, and TERROIR_SOCKET must name it for the hooks"
    }

    $before = Wait-Answer -Socket $oldSocket -Tries 5
    if ((Get-Field $before 'product') -ne $Old.Service) {
        throw "terroir: what answers on $oldSocket is not $($Old.Service); nothing was changed"
    }

    Assert-FreeSpace -New $New -Data $Old.Data
    $transcripts = ''
    if (Test-Path -LiteralPath $Old.TranscriptsRecord -PathType Leaf) {
        $transcripts = ([string](Get-Content -LiteralPath $Old.TranscriptsRecord -TotalCount 1 -Encoding UTF8)).Trim()
    }

    New-Object PSObject -Property @{
        Binary      = $program
        Sums        = $stagedSums
        Expected    = $expected
        Settings    = $settingsFile
        Projects    = @($settings.projects)
        Socket      = $socket
        Before      = $before
        Transcripts = $transcripts
        Clients     = $clients
    }
}

# The terroir folder of ProgramData, where every user may create one: built under a random name,
# closed, checked empty, given its marker, and only then renamed into place, which fails when
# something is there. So it never exists without its marker, nor open.
function New-MarkedRoot {
    param([Parameter(Mandatory = $true)]$Layout)
    $staged = "$($Layout.Root).new-$([Guid]::NewGuid().ToString('N'))"
    $grants = @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(RX)")
    New-Item -ItemType Directory -Path $staged | Out-Null
    try {
        Lock-Folder -Path $staged -Grants $grants
        if (@(Get-ChildItem -LiteralPath $staged -Force).Count -gt 0) {
            throw "terroir: somebody wrote in $staged while it was being made; find out who"
        }

        $inside = New-Object PSObject -Property @{ ConfigDir = Join-Path $staged (Split-Path -Leaf $Layout.ConfigDir) }
        New-Item -ItemType Directory -Path $inside.ConfigDir | Out-Null
        Protect-File -Path $inside.ConfigDir
        Set-MigrationStage -Layout $inside -Stage 'preparing'
        [IO.Directory]::Move($staged, $Layout.Root)
    }
    catch {
        Remove-Tree -Path $staged
        throw
    }
}

# Every folder and file under a path, relative, a file with its size and SHA-256.
function Get-TreeList {
    param([Parameter(Mandatory = $true)][string]$Path)
    $base = (Get-Item -LiteralPath $Path -Force).FullName.TrimEnd('\')
    @(foreach ($item in Get-ChildItem -LiteralPath $base -Recurse -Force) {
            $relative = $item.FullName.Substring($base.Length + 1)
            if ($item.PSIsContainer) {
                "folder $relative"
            }
            else {
                "file $relative $($item.Length) $((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash)"
            }
        }) | Sort-Object
}

# Copies the whole data root (audit, control state and its kill markers, claims, secret store) into
# a new folder, and compares the two. The copies take the access their folder passes down.
function Copy-DataRoot {
    param(
        [Parameter(Mandatory = $true)][string]$From,
        [Parameter(Mandatory = $true)][string]$To,
        [string[]]$AlsoOwner = @()
    )
    Assert-SafeTree -Path $From -AlsoOwner $AlsoOwner
    New-Item -ItemType Directory -Path $To | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $From -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $To -Recurse -Force
    }

    Invoke-Native icacls.exe @($To, '/setowner', $admins, '/t', '/c', '/l', '/q') | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $To -Recurse -Force | Where-Object { -not $_.PSIsContainer }) {
        Write-ToDisk -Path $file.FullName
    }

    $source = @(Get-TreeList -Path $From)
    $copy = @(Get-TreeList -Path $To)
    if (($source -join "`n") -cne ($copy -join "`n")) {
        throw "terroir: the copy of $From in $To is not the same as the original ($($source.Count) items, $($copy.Count) copied)"
    }

    Write-Host "terroir: copied $($source.Count) files and folders from $From to $To, checked by size and SHA-256"
}

# On a run that goes on after the copy: the audit files of apdlc are all in the data of terroir, each
# as it was or longer (the service only adds lines). After a power cut a copy may be damaged without
# a word; the kill switch and the claims may have changed since, and are not compared.
function Assert-AuditCarried {
    param(
        [Parameter(Mandatory = $true)][string]$From,
        [Parameter(Mandatory = $true)][string]$To
    )
    $audit = Join-Path $From 'audit'
    if (-not (Test-Path -LiteralPath $audit -PathType Container)) {
        return
    }

    $base = (Get-Item -LiteralPath $From -Force).FullName.TrimEnd('\')
    foreach ($file in Get-ChildItem -LiteralPath $audit -Recurse -Force | Where-Object { -not $_.PSIsContainer }) {
        $relative = $file.FullName.Substring($base.Length + 1)
        $copy = Join-Path $To $relative
        if (-not (Test-Path -LiteralPath $copy -PathType Leaf) -or (Get-StartHash -Path $copy -Length $file.Length) -ne (Get-StartHash -Path $file.FullName -Length $file.Length)) {
            throw "terroir: $relative is not in $To as $From has it; the copy was damaged (a power cut?)"
        }
    }
}

# The SHA-256 of the first bytes of a file, which a service may be writing to.
function Get-StartHash {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][long]$Length
    )
    $stream = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite, Delete')
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $buffer = New-Object byte[] 1048576
        while ($Length -gt 0) {
            $read = $stream.Read($buffer, 0, [int][Math]::Min($Length, $buffer.Length))
            if ($read -eq 0) {
                return 'shorter'
            }

            [void]$sha.TransformBlock($buffer, 0, $read, $null, 0)
            $Length -= $read
        }

        [void]$sha.TransformFinalBlock($buffer, 0, 0)
        [BitConverter]::ToString($sha.Hash)
    }
    finally {
        $sha.Dispose()
        $stream.Dispose()
    }
}

# Stops apdlc and puts terroir in place with a copy of its data, without starting it. Each folder is
# made closed, never opened then closed: the data is copied in only once the folders above are final.
function Install-FromLegacy {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)]$Plan
    )
    # Said now: a closed window or a power cut leaves no time to say it later.
    Write-Host "terroir: this script cannot see every place a user sets variables. Before going on with their work, each user removes the ones named $legacyVariables from their own profile and from the env of their Claude Code settings: terroir and its hooks refuse to run with one"
    Write-Host "terroir: if this script is stopped from here on (Ctrl+C, a closed window, a power cut), run it again: it goes on or goes back. To only bring $($Old.Service) back before that: Start-Service $($Old.Service)"
    Write-Host "terroir: stopping $($Old.Service); every hook call is blocked until a service answers again"
    Stop-TerroirService -Name $Old.Service

    New-MarkedRoot -Layout $New
    Lock-Folder -Path $New.BinaryDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(OI)(CI)RX")
    Install-Binary -Layout $New -Binary $Plan.Binary -Sums $Plan.Sums
    # Started by hand until its data is complete: a restart of the machine half way must bring back
    # apdlc alone.
    Register-TerroirService -Layout $New -StartupType Manual
    Lock-Folder -Path $New.Root -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(RX)", "${serviceAccount}:(RX)")
    Set-ProgramAccess -Layout $New

    Copy-DataRoot -From $Old.Data -To $New.Data -AlsoOwner $Old.Owner
    Set-DataAndRunAccess -Layout $New -UserSids @($Plan.Clients | ForEach-Object { '*' + $_ })
    if ($Plan.Clients.Count -eq 0) {
        Write-Host "terroir: the socket accepts administrators only, as the one of $($Old.Service) did (no user was named at its install)"
    }

    Copy-Item -LiteralPath $Plan.Settings -Destination $New.Config
    Protect-File -Path $New.Config

    if ($Plan.Transcripts -and (Test-Path -LiteralPath $Plan.Transcripts -PathType Container)) {
        # First alone: a folder that refuses is passed over, a record that cannot be written is not.
        if (Grant-ReadOrWarn -Path $Plan.Transcripts) {
            Grant-Transcripts -Layout $New -Transcripts $Plan.Transcripts
        }
    }

    foreach ($root in $Plan.Projects) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) {
            Write-Host "terroir: $root does not exist; it stays registered, without access"
        }
        elseif (Test-Entry -Path $root -Sid $Old.Owner) {
            [void](Grant-ReadOrWarn -Path $root)
        }
    }

    Add-BinaryToPath -Layout $New
    if ((Get-Service -Name $Old.Service).Status -ne 'Stopped') {
        throw "terroir: something started $($Old.Service) while its data was being copied"
    }

    # From the next stage on, a restart of the machine must bring back terroir alone.
    Invoke-Native sc.exe @('config', $Old.Service, 'start=', 'demand') | Out-Null
    foreach ($file in $New.Binary, $New.Config) {
        Write-ToDisk -Path $file
    }

    Set-MigrationStage -Layout $New -Stage 'started'
}

# The health check that decides. The exit code of doctor would be the wrong test: it also reports
# the old service (still there), the old plugin and warnings. terroir passes when its service runs,
# and the answer on its own socket comes from terroir, of the version installed, as a service; when
# the kill switch, the revocations and the secrets it reports are the ones apdlc reported; and when
# its door opens to an administrator, which proves that the service reads its nonce folder.
function Confirm-Migrated {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Socket,
        [Parameter(Mandatory = $true)][string]$Expected,
        $Before
    )
    $answer = Wait-Answer -Socket $Socket
    $want = @{ product = 'terroir'; version = $Expected; install = 'service' }
    if ($Before) {
        foreach ($name in 'mode', 'kill', 'revoked', 'secrets') {
            if ($null -ne (Get-Field $Before $name)) {
                $want[$name] = Get-Field $Before $name
            }
        }
    }

    foreach ($name in $want.Keys) {
        $got = Get-Field $answer $name
        if ([string]$got -cne [string]$want[$name]) {
            throw "terroir: /health on $Socket reports $name '$got', expected '$($want[$name])'"
        }
    }

    if ((Get-Service -Name terroir).Status -ne 'Running') {
        throw 'terroir: the service terroir is not running'
    }

    # The door goes to the default socket only.
    if ($Socket -eq $Layout.Socket) {
        Invoke-Native $Layout.Binary @('door', 'control.read') | Out-Null
    }

    Write-Host "terroir: the service terroir runs $Expected on $Socket (kill switch: $(Get-Field $answer 'kill'))"
}

function Start-Migrated {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$Socket,
        [Parameter(Mandatory = $true)][string]$Expected,
        [string[]]$Projects = @(),
        $Before
    )
    Invoke-Native sc.exe @('config', 'terroir', 'start=', 'auto') | Out-Null
    Start-Service -Name terroir
    Confirm-Migrated -Layout $Layout -Socket $Socket -Expected $Expected -Before $Before

    # The Projects apdlc read without an entry of its own: the service says whether it does too.
    $granted = $false
    foreach ($root in $Projects) {
        if ($Socket -eq $Layout.Socket -and (Test-Path -LiteralPath $root -PathType Container) -and -not (Test-ServiceReads -Layout $Layout -Root $root)) {
            $granted = (Grant-ReadOrWarn -Path $root) -or $granted
        }
    }

    if ($granted) {
        Restart-Service -Name terroir -Force
        Confirm-Migrated -Layout $Layout -Socket $Socket -Expected $Expected -Before $Before
    }
}

# A name beside a data root for the one that is set aside: <product>.<what>-<UTC stamp>.
function Get-AsidePath {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$What
    )
    while ($true) {
        $path = '{0}.{1}-{2}' -f $Layout.Root, $What, [DateTime]::UtcNow.ToString('yyyyMMdd\THHmmss\Z', [Globalization.CultureInfo]::InvariantCulture)
        if (-not (Test-Present -Path $path)) {
            return $path
        }

        Start-Sleep -Seconds 1
    }
}

# Sets a data root aside under another name, never deleting it. The account it was opened to goes
# away with its service, so the administrators own it first, and only they and SYSTEM read it.
function Move-DataAside {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [Parameter(Mandatory = $true)][string]$To
    )
    Assert-SafeTree -Path $Layout.Data -AlsoOwner $Layout.Owner
    Close-Tree -Path $Layout.Data
    [IO.Directory]::Move($Layout.Data, $To)
}

# Takes one side away: its entries on the Projects and the transcripts, its service and account, its
# folders. Its data root is renamed to -DataTo, or deleted without one (a copy that never ran). What
# is gone already is passed over. The root, which holds the marker, goes last and at once.
function Remove-Side {
    param(
        [Parameter(Mandatory = $true)]$Layout,
        [string[]]$Projects = @(),
        [string]$DataTo
    )
    $granted = @($Projects)
    if (Test-Path -LiteralPath $Layout.TranscriptsRecord -PathType Leaf) {
        $granted += @(Get-Content -LiteralPath $Layout.TranscriptsRecord -TotalCount 1 -Encoding UTF8)
    }

    foreach ($root in $granted | Where-Object { $_ }) {
        Remove-ForeignEntry -Layout $Layout -Path $root
    }

    Unregister-Install -Layout $Layout
    # Windows drops a deleted service once the last handle on it is closed.
    for ($try = 0; $try -lt 15 -and (Test-Registered -Layout $Layout); $try++) {
        Start-Sleep -Seconds 1
    }

    if (Test-Registered -Layout $Layout) {
        throw "terroir: Windows still lists the service $($Layout.Service); close the Services window and any program that shows it"
    }

    if (Test-Present -Path $Layout.Data) {
        if ($DataTo) {
            Move-DataAside -Layout $Layout -To $DataTo
        }
        else {
            Remove-Tree -Path $Layout.Data -AlsoOwner $Layout.Owner
        }
    }

    Remove-Tree -Path $Layout.BinaryDir -AlsoOwner $Layout.Owner
    if (Test-Present -Path $Layout.Root) {
        Assert-SafeTree -Path $Layout.Root -AlsoOwner $Layout.Owner
        $gone = "$($Layout.Root).removed-$([Guid]::NewGuid().ToString('N'))"
        [IO.Directory]::Move($Layout.Root, $gone)
        Remove-Tree -Path $gone -AlsoOwner $Layout.Owner
    }
}

# Runs one step of the undo; gives back what went wrong, or nothing.
function Get-StepProblem {
    param(
        [Parameter(Mandatory = $true)][string]$What,
        [Parameter(Mandatory = $true)][scriptblock]$Step
    )
    try {
        & $Step | Out-Null
    }
    catch {
        "${What}: $($_.Exception.Message)"
    }
}

# Back to apdlc: terroir stopped, apdlc started and answering, then terroir taken away. Each step is
# tried whatever the one before did, and what went wrong is said at the end. The data of terroir is
# deleted only when the marker says that it never ran; in every other case, an unreadable marker
# included, it is set aside. Does nothing once terroir passed its check.
function Undo-Migration {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old
    )
    $stage = Read-Stage -Layout $New
    if ($stage -eq 'healthy' -or $stage -eq 'done') {
        return
    }

    Write-Warning "terroir: going back to $($Old.Service)"
    $problems = @()
    if ($stage -eq 'started') {
        $problems += @(Get-StepProblem 'the marker' { Set-MigrationStage -Layout $New -Stage 'rolling-back' })
    }

    if (Test-Registered -Layout $New) {
        $problems += @(Get-StepProblem 'the start type of terroir' { Invoke-Native sc.exe @('config', $New.Service, 'start=', 'demand') })
        $problems += @(Get-StepProblem 'the stop of terroir' { Stop-TerroirService })
    }

    # The machine is guarded again before anything else is done.
    $problems += @(Get-StepProblem "the start type of $($Old.Service), which will not start with Windows (sc.exe config $($Old.Service) start= auto)" { Invoke-Native sc.exe @('config', $Old.Service, 'start=', 'auto') })
    $problems += @(Get-StepProblem "the start of $($Old.Service)" { Start-Service -Name $Old.Service })
    $answer = $null
    try {
        $answer = Wait-Answer -Socket (Get-SocketOf -Layout $Old)
    }
    catch {
        $problems += "$($_.Exception.Message)"
    }

    foreach ($problem in $problems) {
        Write-Warning "terroir: while going back: $problem"
    }

    if ((Get-Field $answer 'product') -ne $Old.Service) {
        $terroir = Get-Service -Name $New.Service -ErrorAction SilentlyContinue
        $what = if ($terroir -and $terroir.Status -ne 'Stopped') { "$($Old.Service) DOES NOT RUN, and terroir, which did not pass its check, is not stopped" } else { 'NO SERVICE IS RUNNING. Every hook call is blocked until one runs' }
        $message = "terroir: $what. Start $($Old.Service) by hand, elevated: Start-Service $($Old.Service). Its binary, configuration and data are untouched; its log is in the Application log, source $($Old.Service). Then run this script again"
        # As a warning too: PowerShell shows no error of a script that Ctrl+C stopped.
        Write-Warning $message
        throw $message
    }

    Write-Warning "terroir: $($Old.Service) runs again, version $(Get-Field $answer 'version'), with its own data"
    try {
        $aside = ''
        if ($stage -ne 'preparing' -and (Test-Present -Path $New.Data)) {
            $aside = Get-AsidePath -Layout $New -What 'rolled-back'
            $control = Join-Path $New.Data 'control.json'
            $original = Join-Path $Old.Data 'control.json'
            $problem = Get-StepProblem 'control.json' {
                if ((Test-Path -LiteralPath $control) -and (-not (Test-Path -LiteralPath $original) -or (Get-FileHash -LiteralPath $control).Hash -ne (Get-FileHash -LiteralPath $original).Hash)) {
                    throw 'changed'
                }
            }
            if ($problem) {
                Write-Warning "terroir: THE KILL SWITCH OR A REVOCATION MAY HAVE CHANGED while terroir ran, and $($Old.Service) does not know it: check it now with $($Old.Service) status, elevated ($problem)"
            }
        }

        $projects = @()
        $problem = Get-StepProblem 'its service.json could not be read, so its entries on the Projects stay' {
            if (Test-Path -LiteralPath $New.Config) {
                $found = @(([IO.File]::ReadAllText($New.Config) | ConvertFrom-Json).projects)
                Set-Variable -Name projects -Value $found -Scope 2
            }
        }
        if ($problem) {
            Write-Warning "terroir: $problem"
        }

        Remove-Side -Layout $New -Projects $projects -DataTo $aside
        if ($aside) {
            Write-Warning "terroir: what terroir recorded while it ran is kept in $aside"
        }
    }
    catch {
        Write-Warning "terroir: not all of terroir could be removed ($($_.Exception.Message)); running this script again finishes that"
    }
}

# Which service guards the machine now, for a run that did not get to its end.
function Show-State {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [switch]$Changed
    )
    $running = @()
    $words = foreach ($layout in $Old, $New) {
        try {
            $service = Get-Service -Name $layout.Service -ErrorAction SilentlyContinue
            if (-not $service) {
                "$($layout.Service) is not installed"
            }
            else {
                "$($layout.Service) is $($service.Status)"
                if ($service.Status -eq 'Running') {
                    $running += $layout.Service
                }
            }
        }
        catch {
            "$($layout.Service) could not be asked"
        }
    }

    Write-Warning "terroir: state of the machine: $($words -join ', '), stage of the migration: $(@(Read-Stage -Layout $New) + 'none' | Select-Object -First 1)"
    if (-not $Changed) {
        Write-Warning 'terroir: nothing was changed; remove the cause, then run this script again'
    }

    if ($running.Count -eq 0 -and -not $Changed -and -not (Test-Registered -Layout $Old)) {
        # No apdlc to start, and this run stopped nothing.
        return
    }

    if ($running.Count -eq 0) {
        Write-Warning "terroir: NO SERVICE IS RUNNING, every hook call is blocked. Run this script again, or start $($Old.Service) by hand: Start-Service $($Old.Service)"
    }
    elseif ($Changed) {
        Write-Warning 'terroir: the migration is not finished; run this script again, with the same parameters, to go on'
    }
}

# After Ctrl+C, PowerShell ends a script with exit code 0. A PowerShell started for this script gets
# another one; in a window somebody works in it would close the window, and what it says.
function Set-InterruptedExit {
    $arguments = @([Environment]::GetCommandLineArgs() | Select-Object -Skip 1)
    $global:LASTEXITCODE = 130
    if (Test-StartedForScript -Arguments $arguments) {
        $Host.SetShouldExit(130)
    }
}

function Test-StartedForScript {
    param([string[]]$Arguments = @())
    if ($Arguments | Where-Object { $_ -match '^[-/]noe' }) {
        return $false
    }

    [bool]($Arguments | Where-Object { $_ -match '^[-/](f|fi|fil|file|c|com\w*|e|ec|en\w*)$' -or $_ -match '\.ps1$' })
}

# What a run that was stopped may have left beside the folders. Named, never deleted here.
function Show-Leftovers {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old
    )
    $found = @(foreach ($pattern in "$($New.Root).new-*", "$($New.Root).removed-*", "$($Old.Root).removed-*", "$($New.BinaryDir).migrate-*") {
            Get-ChildItem -LiteralPath (Split-Path -Parent $pattern) -Filter (Split-Path -Leaf $pattern) -Force | ForEach-Object { $_.FullName }
        })
    if ($found.Count -gt 0) {
        Write-Host "terroir: left by a run that was stopped, and safe to delete: $($found -join ', ')"
    }
}

# The socket of an install, its custom one if it has one. Read without its program, which may not
# be able to run any more: comments and all, only the one setting.
function Get-SocketOf {
    param([Parameter(Mandatory = $true)]$Layout)
    if (Test-Path -LiteralPath $Layout.Config -PathType Leaf) {
        $text = [IO.File]::ReadAllText($Layout.Config)
        if ($text -match '(?m)^(?:(?!//).)*"socket"\s*:\s*("(?:[^"\\]|\\.)+")') {
            return [string]($Matches[1] | ConvertFrom-Json)
        }
    }

    $Layout.Socket
}

# The last part: apdlc goes, and its data root stays beside, renamed.
function Complete-Migration {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)][string]$Staging
    )
    $projects = @()
    if (Test-Path -LiteralPath $Old.Config -PathType Leaf) {
        $projects = @((Convert-Settings -Program $New.Binary -Old $Old -To (Join-Path $Staging 'old-service.json')).projects)
    }

    $aside = Get-AsidePath -Layout $Old -What 'migrated'
    $kept = Test-Present -Path $Old.Data
    Remove-Side -Layout $Old -Projects $projects -DataTo $aside
    Set-MigrationStage -Layout $New -Stage 'done'
    Write-Host "terroir: $($Old.Service) is removed: service, account, binary, configuration, and its entries on the Projects and the transcripts"
    if ($kept) {
        Write-Host "terroir: its data root is kept in $aside, for administrators only; delete it yourself when you no longer need it"
    }
    else {
        $before = @(Get-ChildItem -LiteralPath (Split-Path -Parent $Old.Root) -Filter "$(Split-Path -Leaf $Old.Root).migrated-*" -Force | ForEach-Object { $_.FullName })
        Write-Host "terroir: its data root was renamed by an earlier run: $($before -join ', ')"
    }

    Write-Host 'terroir: next, in Claude Code: until the plugin is replaced, the hooks of apdlc-core find no service and block every call'
    Write-Host 'terroir:   in each Project: claude plugin uninstall apdlc-core --scope project'
    Write-Host 'terroir:   once: claude plugin marketplace remove apdlc, then update your clone of the repository and, in it, claude plugin marketplace add ./'
    Write-Host 'terroir:   in each Project: claude plugin install terroir-core@terroir --scope project'
    Write-Host 'terroir:   between uninstall and install no hook guards a Project: open no session there before claude plugin list shows terroir-core enabled'
    Write-Host 'terroir:   terroir doctor names a plugin apdlc-core installed at another scope (user, local)'
    Write-Host 'terroir: a folder opened with the read script (scratchpads, notes) is recorded nowhere: run the read script of terroir on it again'
}

# Runs the migration and, however it ends, an error or Ctrl+C (which goes through no catch), leaves the
# machine guarded: goes back while $Run.Guarded says so, then says which service runs. Everything the
# user must know is written before it is thrown, as PowerShell shows no error of a stopped script.
function Invoke-Guarded {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)]$Run,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )
    $finished = $false
    $failure = $null
    try {
        & $Action
        $finished = $true
    }
    catch {
        $failure = $_
        Write-Warning "$($failure.Exception.Message)"
    }
    finally {
        $interrupted = -not $finished -and -not $failure
        if ($Run.Guarded) {
            try {
                Undo-Migration -New $New -Old $Old
            }
            catch {
                $failure = $_
            }
        }

        # A program that holds a file there is no reason to call a finished migration a failure.
        try {
            Remove-Tree -Path $Run.Staging
        }
        catch {
            Write-Warning "terroir: $($Run.Staging) could not be deleted ($($_.Exception.Message)); delete it yourself"
        }

        if (-not $finished) {
            Show-State -New $New -Old $Old -Changed:([bool]$Run['Changed'])
            if ($interrupted) {
                Set-InterruptedExit
            }
        }
    }

    if ($failure) {
        throw "terroir: the migration did not finish; the state of the machine is above. $($failure.Exception.Message)"
    }
}

# The migration itself. $Run is the caller's: Guarded while apdlc may be stopped and terroir not proven.
function Invoke-Migration {
    param(
        [Parameter(Mandatory = $true)]$New,
        [Parameter(Mandatory = $true)]$Old,
        [Parameter(Mandatory = $true)]$Run,
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums
    )
    $Binary = Assert-File -Path $Binary -What 'the binary'
    $Sums = Assert-File -Path $Sums -What 'the SHA256SUMS file'
    Confirm-Sha256 -File $Binary -Sums $Sums
    $stage = Get-MigrationStage -Layout $New
    Show-Leftovers -New $New -Old $Old
    if ($stage -eq 'preparing' -or $stage -eq 'rolling-back') {
        # First of all: nothing may be running now, and every hook call is then blocked.
        Write-Host "terroir: an earlier run stopped half way ($stage); going back to $($Old.Service) before starting again"
        $Run.Changed = $Run.Guarded = $true
        Undo-Migration -New $New -Old $Old
        $Run.Guarded = $false
        $stage = Get-MigrationStage -Layout $New
        if ($stage -ne 'none') {
            throw "terroir: $($Old.Service) runs, but what the earlier run left could not be removed (above); remove the cause and run this again"
        }
    }

    Assert-NoLegacyVariables -Old $Old
    if ($stage -eq 'done') {
        if (Test-Registered -Layout $Old) {
            throw "terroir: this machine was migrated already, and a service $($Old.Service) is registered again: remove it with its own uninstall script; nothing was changed"
        }

        Confirm-Migrated -Layout $New -Socket (Get-SocketOf -Layout $New) -Expected (Get-BinaryVersion -Path $New.Binary)
        Write-Host 'terroir: this machine was migrated already; nothing was changed'
        return
    }

    Lock-Folder -Path $Run.Staging -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F")
    if ($stage -eq 'none') {
        $plan = Get-MigrationPlan -New $New -Old $Old -Staging $Run.Staging -Binary $Binary -Sums $Sums
        $Run.Changed = $Run.Guarded = $true
        Install-FromLegacy -New $New -Old $Old -Plan $plan
        Start-Migrated -Layout $New -Socket $plan.Socket -Expected $plan.Expected -Projects $plan.Projects -Before $plan.Before
        Set-MigrationStage -Layout $New -Stage 'healthy'
        $Run.Guarded = $false
    }
    elseif ($stage -eq 'started') {
        if (-not (Test-Registered -Layout $Old)) {
            throw "terroir: an earlier run stopped half way and $($Old.Service) is gone since; start terroir (Start-Service terroir) and check it with terroir doctor; nothing was changed"
        }

        # Neither copy may be thrown away for the other without somebody choosing.
        if ((Get-Service -Name $Old.Service).Status -ne 'Stopped') {
            throw "terroir: an earlier run had handed over to terroir, and $($Old.Service) was started since, so both hold data of their own. To go on with terroir: Stop-Service $($Old.Service), then run this again. Nothing was changed"
        }

        Write-Host 'terroir: an earlier run stopped after the copy; going on with the data terroir has'
        # Before anything is read: a file that a power cut damaged is a reason to go back.
        $Run.Changed = $Run.Guarded = $true
        $settings = [IO.File]::ReadAllText($New.Config) | ConvertFrom-Json
        $expected = Get-BinaryVersion -Path $New.Binary
        Assert-AuditCarried -From $Old.Data -To $New.Data
        Start-Migrated -Layout $New -Socket (Get-SocketOf -Layout $New) -Expected $expected -Projects @($settings.projects)
        Set-MigrationStage -Layout $New -Stage 'healthy'
        $Run.Guarded = $false
    }
    else {
        # healthy: apdlc is taken away only while terroir answers, now as on the first run.
        Confirm-Migrated -Layout $New -Socket (Get-SocketOf -Layout $New) -Expected (Get-BinaryVersion -Path $New.Binary)
    }

    $Run.Changed = $true
    Complete-Migration -New $New -Old $Old -Staging $Run.Staging
}

#### migrate
# Usage:
#   .\terroir-migrate.ps1 -Binary <terroir-<version>-win-<arch>.exe> -Sums <SHA256SUMS>
# Moves an installed apdlc service (the name before terroir) and its data to terroir. It checks
# everything first and changes nothing when it refuses. Then it stops apdlc, installs terroir with a
# checked copy of the data root and the same settings, Projects and users, starts it, and removes
# apdlc only once terroir answers. The data root of apdlc is kept, renamed
# apdlc.migrated-<UTC stamp>. On a failure before that, apdlc is started again and terroir removed.
# Run it again after an interruption: it goes on from where it stopped. After a failure or Ctrl+C it
# says which service runs. Ctrl+C gives exit code 130 to whoever started a PowerShell for this script.
function Move-ApdlcToTerroir {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Binary,
        [Parameter(Mandatory = $true)][string]$Sums
    )
    Assert-Elevated
    $new = Get-TerroirLayout
    $old = Get-LegacyLayout
    $run = @{ Guarded = $false; Staging = Join-Path $env:ProgramFiles "terroir.migrate-$([Guid]::NewGuid().ToString('N'))" }
    Invoke-Guarded -New $new -Old $old -Run $run -Action { Invoke-Migration -New $new -Old $old -Run $run -Binary $Binary -Sums $Sums }
    & $new.Binary doctor
}
