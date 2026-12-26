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
# what its folder passes down (this also undoes the temp file's access that a write by rename,
# as service.json's, leaves behind).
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
# walk never enters a reparse point. A missing folder passes. -AnyOwner skips the owner checks.
function Assert-SafeTree {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$AnyOwner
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
        Assert-TrustedOwner -Path $Path -Under $Path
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
                Assert-TrustedOwner -Path $item.FullName -Under $Path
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
        [Parameter(Mandatory = $true)][string]$Under
    )
    $owner = Get-OwnerSid -Path $Path
    if (($trustedOwners + $serviceOwner) -notcontains $owner) {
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
    param([Parameter(Mandatory = $true)][string]$Path)
    if (Test-Path -LiteralPath $Path) {
        Assert-SafeTree -Path $Path
        Remove-Item -LiteralPath $Path -Recurse -Force
    }
}

function Get-BinaryVersion {
    param([Parameter(Mandatory = $true)][string]$Path)
    ((Invoke-Native $Path @('version')) -join '').Trim() -replace '^terroir\s+', ''
}

# Waits for the service to answer /health on its socket; returns the version it reports.
function Wait-Health {
    param([Parameter(Mandatory = $true)][string]$Socket)
    $ErrorActionPreference = 'Continue'
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    for ($try = 0; $try -lt 30; $try++) {
        $answer = & $curl -sSf --max-time 3 --unix-socket $Socket http://terroir/health 2>$null
        if ($LASTEXITCODE -eq 0 -and $answer) {
            return [string](($answer -join "`n") | ConvertFrom-Json).version
        }

        Start-Sleep -Seconds 1
    }

    throw "terroir: no answer from /health on $Socket within 30 seconds"
}

function Stop-TerroirService {
    $process = (Get-CimInstance -ClassName Win32_Service -Filter "Name='terroir'").ProcessId
    Stop-Service -Name terroir -Force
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
    param([Parameter(Mandatory = $true)][string]$Path)
    Invoke-Native icacls.exe @($Path, '/q', '/remove:g', $serviceAccount) | Out-Null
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

    Confirm-Sha256 -File $Binary -Sums $Sums

    # The binary: copied next to its place, checked again there (the source could change after the
    # check), given to the administrators, then put in place.
    New-Item -ItemType Directory -Force -Path $layout.BinaryDir | Out-Null
    $staging = Join-Path $layout.BinaryDir 'terroir.new.exe'
    Copy-Item -LiteralPath $Binary -Destination $staging -Force
    Confirm-Sha256 -File $staging -Sums $Sums -Name (Split-Path -Leaf $Binary)
    Move-Item -LiteralPath $staging -Destination $layout.Binary -Force

    # Registered first: the account NT SERVICE\terroir exists only once the service does, and the
    # folder entries below name it.
    $command = '"{0}" serve --service' -f $layout.Binary
    New-Service -Name terroir -BinaryPathName $command -DisplayName 'terroir' -Description 'terroir policy service for Claude Code' -StartupType Automatic | Out-Null
    Invoke-Native sc.exe @('sidtype', 'terroir', 'unrestricted') | Out-Null
    Invoke-Native sc.exe @('config', 'terroir', 'obj=', $serviceAccount) | Out-Null
    # Restart on failure, an error exit included.
    Invoke-Native sc.exe @('failure', 'terroir', 'reset=', '86400', 'actions=', 'restart/5000/restart/5000/restart/60000') | Out-Null
    Invoke-Native sc.exe @('failureflag', 'terroir', '1') | Out-Null
    # The service writes its log to the Application log under this source.
    if (-not [System.Diagnostics.EventLog]::SourceExists('terroir')) {
        [System.Diagnostics.EventLog]::CreateEventSource('terroir', 'Application')
    }

    # Access (design, section 1): binary and configuration written by administrators only, read by
    # the service and users; the data root for the service and administrators only; the socket
    # folder written by the service, and its socket (which inherits the folder's entries, and whose
    # entries decide who connects) opened by the named user, who cannot create a file there.
    Set-FolderAcl -Path $layout.BinaryDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(OI)(CI)RX", "${serviceAccount}:(OI)(CI)RX")
    Set-FolderAcl -Path $layout.Root -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(RX)", "${serviceAccount}:(RX)")
    Set-FolderAcl -Path $layout.ConfigDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${users}:(OI)(CI)RX", "${serviceAccount}:(OI)(CI)RX")
    # The door's folder: not readable by users, though the configuration folder above is.
    Set-NonceFolder -Layout $layout

    # Claude Code's transcripts (for usage import, a later step): read only, and nothing else of the
    # user's profile. The granted folder is recorded for uninstall.
    if (-not $Transcripts) {
        Write-Host "terroir: no profile folder found for $User; transcripts not granted (usage import comes in a later version)"
    }
    elseif (-not (Test-Path -LiteralPath $Transcripts -PathType Container)) {
        Write-Host "terroir: $Transcripts does not exist; transcripts not granted (usage import comes in a later version)"
    }
    else {
        $Transcripts = (Resolve-Path -LiteralPath $Transcripts).ProviderPath
        Grant-Read -Path $Transcripts
        [IO.File]::WriteAllText($layout.TranscriptsRecord, $Transcripts + "`n", (New-Object Text.UTF8Encoding($false)))
        Protect-File -Path $layout.TranscriptsRecord
        Write-Host "terroir: the service may read the transcripts in $Transcripts (read only)"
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

    Set-FolderAcl -Path $layout.Data -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${serviceAccount}:(OI)(CI)M")
    Set-FolderAcl -Path $layout.RunDir -Grants @("${admins}:(OI)(CI)F", "${system}:(OI)(CI)F", "${serviceAccount}:(OI)(CI)M") -Add @("${userSid}:(OI)(IO)(R,W)")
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

    $entries = @((Get-MachinePath) -split ';' | Where-Object { $_ })
    if ($entries -notcontains $layout.BinaryDir) {
        Set-MachinePath -Entries ($entries + $layout.BinaryDir)
        Write-Host "terroir: added $($layout.BinaryDir) to the machine PATH (new terminals see it after you sign in again)"
    }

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
    if (Test-Path -LiteralPath $root -PathType Container) {
        Remove-Read -Path $root
        Write-Host "terroir: the service may no longer read $root"
    }

    Restart-IfRunning -Layout $layout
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

    $service = Get-Service -Name terroir -ErrorAction SilentlyContinue
    # The transcripts folder the install granted (recorded there), while the service exists: its
    # account name resolves only until the service is deleted.
    if ($service -and (Test-Path -LiteralPath $layout.TranscriptsRecord -PathType Leaf)) {
        $granted = ([string](Get-Content -LiteralPath $layout.TranscriptsRecord -TotalCount 1)).Trim()
        if ($granted -and (Test-Path -LiteralPath $granted -PathType Container)) {
            Remove-Read -Path $granted
            Write-Host "terroir: the service may no longer read the transcripts in $granted"
        }
    }

    if ($service) {
        Stop-TerroirService
        Invoke-Native sc.exe @('delete', 'terroir') | Out-Null
        Write-Host 'terroir: the service is stopped and unregistered'
    }

    if ([System.Diagnostics.EventLog]::SourceExists('terroir')) {
        [System.Diagnostics.EventLog]::DeleteEventSource('terroir')
    }

    $entries = @((Get-MachinePath) -split ';' | Where-Object { $_ })
    if ($entries -contains $layout.BinaryDir) {
        Set-MachinePath -Entries @($entries | Where-Object { $_ -ne $layout.BinaryDir })
    }

    foreach ($folder in $layout.BinaryDir, $layout.ConfigDir, $layout.RunDir) {
        Remove-Tree -Path $folder
    }

    Write-Host 'terroir: binary and configuration removed'
    Write-Host 'terroir: Project folders granted to the service keep an entry for NT SERVICE\terroir; remove one with: icacls <Project root> /remove:g "NT SERVICE\terroir"'
    if ($RemoveData) {
        Remove-Tree -Path $layout.Root

        Write-Host 'terroir: data root removed'
    }
    else {
        Write-Host "terroir: data kept in $($layout.Data); delete it yourself when you no longer need it (run the uninstall script with -RemoveData, after a backup)"
    }
}
