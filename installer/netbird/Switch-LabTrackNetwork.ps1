<#
.SYNOPSIS
    Switches this LabTrack computer between the school LAN and the NetBird network, and back.

.DESCRIPTION
    Run it as Administrator on each LabTrack computer. It finds which LabTrack roles are installed here
    (Server, Master PC, PC Agent) and changes only what that role needs:

      PC Agent   agent.config.json: the Server and Master PC addresses.
      Master PC  appsettings.Production.json: the Server address; then restarts the LabTrackMaster service.
      Server     Nothing in its settings (it already listens on every network). Like the Master PC, it gets a
                 firewall rule that lets in NetBird computers (100.64.0.0/10) on its LabTrack port only.

    The first switch to NetBird keeps a copy of each file as "<file>.lan-backup". "-Mode LAN" puts those
    copies back and removes the NetBird firewall rules, so this computer is exactly as Setup left it.
    Certificates are not touched: the PC Agent and Master PC already trust the Server's certificate at
    any address.

.EXAMPLE
    .\Switch-LabTrackNetwork.ps1 -Mode NetBird -Server 100.92.10.4 -Master 100.92.10.5
    Use NetBird. The addresses are the Server's and Master PC's NetBird IPs (from the NetBird console).

.EXAMPLE
    .\Switch-LabTrackNetwork.ps1 -Mode LAN
    Go back to the school LAN settings.

.EXAMPLE
    .\Switch-LabTrackNetwork.ps1 -Mode Status
    Show the addresses in use now, without changing anything.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('NetBird', 'LAN', 'Status')][string]$Mode,
    [string]$Server,
    [string]$Master
)

$ErrorActionPreference = 'Stop'
$NetBirdRange = '100.64.0.0/10'
$RulePrefix = 'LabTrack NetBird'
$BackupSuffix = '.lan-backup'
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# The folder Setup installed a role in (remembered in the registry), or $null when the role is not installed here.
function Get-RoleFolder([string]$Role) {
    $folder = $null
    $key = Get-ItemProperty -Path 'HKLM:\SOFTWARE\LabTrack' -ErrorAction SilentlyContinue
    if ($key) { $folder = $key."$($Role)Folder" }
    if (-not $folder) { $folder = Join-Path $env:ProgramFiles "LabTrack\$Role" }
    if (Test-Path -LiteralPath $folder) { return $folder }
    return $null
}

# The PC Agent reads agent.config.json next to the program that starts at sign-in; Setup keeps a second copy
# in the role folder. Both are changed so they always agree.
function Get-AgentConfigFiles {
    $files = @()
    $root = Get-RoleFolder 'Agent'
    if ($root) {
        $path = Join-Path $root 'agent.config.json'
        if (Test-Path -LiteralPath $path) { $files += $path }
    }
    $run = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'LabTrack Agent'
    if ($run) {
        $path = Join-Path (Split-Path $run.Trim('"')) 'agent.config.json'
        if ((Test-Path -LiteralPath $path) -and ($files -notcontains $path)) { $files += $path }
    }
    return $files
}

function Get-MasterConfigFile {
    $root = Get-RoleFolder 'Master'
    if (-not $root) { return $null }
    $path = Join-Path $root 'appsettings.Production.json'
    if (Test-Path -LiteralPath $path) { return $path }
    return $null
}

function Get-ListenPort([string]$Role) {
    $root = Get-RoleFolder $Role
    if (-not $root) { return $null }
    $path = Join-Path $root 'appsettings.Production.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $url = (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json).Kestrel.Endpoints.Https.Url
    if (-not $url) { return $null }
    return ([Uri]($url -replace '0\.0\.0\.0|\*|\+', 'localhost')).Port
}

# The same address with another computer name or IP; the scheme, port and path stay.
function Set-UrlHost([string]$Url, [string]$NewHost) {
    $builder = New-Object System.UriBuilder $Url
    $builder.Host = $NewHost
    $result = $builder.Uri.AbsoluteUri
    if (-not $Url.EndsWith('/')) { $result = $result.TrimEnd('/') }
    return $result
}

# Replaces one "Name": "value" in the file's text, leaving the rest of the file exactly as it was.
function Set-JsonText([string]$Text, [string]$Name, [string]$Old, [string]$New) {
    $pattern = '("' + [regex]::Escape($Name) + '"\s*:\s*")' + [regex]::Escape($Old) + '"'
    $found = [regex]::Matches($Text, $pattern)
    if ($found.Count -ne 1) { throw "Expected one `"$Name`": `"$Old`" in the file, found $($found.Count)." }
    return $Text.Replace($found[0].Value, $found[0].Groups[1].Value + $New + '"')
}

function Save-LanBackup([string]$Path) {
    if (-not (Test-Path -LiteralPath ($Path + $BackupSuffix))) {
        Copy-Item -LiteralPath $Path -Destination ($Path + $BackupSuffix)
        Write-Host "  Saved the LAN settings as $(Split-Path $Path -Leaf)$BackupSuffix"
    }
}

function Restore-LanBackup([string]$Path) {
    $backup = $Path + $BackupSuffix
    if (Test-Path -LiteralPath $backup) {
        Copy-Item -LiteralPath $backup -Destination $Path -Force
        Remove-Item -LiteralPath $backup
        Write-Host "  Restored the LAN settings in $Path"
        return $true
    }
    Write-Host "  $Path already has its LAN settings (no NetBird change to undo)."
    return $false
}

function Test-Port([string]$HostName, [int]$Port) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $wait = $client.BeginConnect($HostName, $Port, $null, $null)
        if ($wait.AsyncWaitHandle.WaitOne(5000) -and $client.Connected) { return $true }
        return $false
    }
    catch { return $false }
    finally { $client.Close() }
}

function Add-NetBirdRule([string]$Role, [int]$Port) {
    $name = "$RulePrefix $Role ($Port)"
    Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName $name -Direction Inbound -Protocol TCP -LocalPort $Port `
        -RemoteAddress $NetBirdRange -Action Allow -Profile Any | Out-Null
    Write-Host "  Firewall: NetBird computers may reach the $Role on port $Port."
}

function Show-Status {
    foreach ($file in (Get-AgentConfigFiles)) {
        $config = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        $state = if (Test-Path -LiteralPath ($file + $BackupSuffix)) { 'NetBird' } else { 'LAN' }
        Write-Host "PC Agent ($state): Server $($config.ApiBaseUrl)  Master PC $($config.MasterPcUrl)"
        Write-Host "  file: $file"
    }
    $masterFile = Get-MasterConfigFile
    if ($masterFile) {
        $state = if (Test-Path -LiteralPath ($masterFile + $BackupSuffix)) { 'NetBird' } else { 'LAN' }
        Write-Host "Master PC ($state): Server $((Get-Content -LiteralPath $masterFile -Raw | ConvertFrom-Json).Sync.ServerUrl)"
    }
    if (Get-RoleFolder 'Server') { Write-Host "Server: installed here, listening on port $(Get-ListenPort 'Server')." }
    $rules = @(Get-NetFirewallRule -DisplayName "$RulePrefix*" -ErrorAction SilentlyContinue)
    Write-Host "NetBird firewall rules: $(if ($rules.Count) { ($rules | ForEach-Object DisplayName) -join ', ' } else { 'none' })"
    if (Get-Command netbird -ErrorAction SilentlyContinue) { Write-Host ''; netbird status }
    else { Write-Host 'NetBird: not installed on this computer.' }
}

# ---------------------------------------------------------------------------------------------------------

# LabTrack's folders and settings can only be read by Administrators, so every mode needs it.
if (-not (Test-Admin)) { throw 'Run PowerShell as Administrator: right-click PowerShell and choose "Run as administrator".' }
if ($Mode -eq 'Status') { Show-Status; return }

$agentFiles = @(Get-AgentConfigFiles)
$masterFile = Get-MasterConfigFile
$isServer = [bool](Get-RoleFolder 'Server')
if (-not $agentFiles.Count -and -not $masterFile -and -not $isServer) { throw 'No LabTrack Server, Master PC or PC Agent is installed on this computer.' }

if ($Mode -eq 'NetBird') {
    if ($agentFiles.Count -and (-not $Server -or -not $Master)) { throw 'This is a student PC: give both -Server and -Master (their NetBird IP addresses).' }
    if ($masterFile -and -not $Server) { throw 'This is a Master PC: give -Server (the Server''s NetBird IP address).' }

    foreach ($file in $agentFiles) {
        Write-Host "PC Agent: $file"
        Save-LanBackup $file
        $text = [IO.File]::ReadAllText($file)
        $config = $text | ConvertFrom-Json
        $text = Set-JsonText $text 'ApiBaseUrl' $config.ApiBaseUrl (Set-UrlHost $config.ApiBaseUrl $Server)
        if ($config.MasterPcUrl) { $text = Set-JsonText $text 'MasterPcUrl' $config.MasterPcUrl (Set-UrlHost $config.MasterPcUrl $Master) }
        [IO.File]::WriteAllText($file, $text, $Utf8NoBom)
        $config = $text | ConvertFrom-Json
        Write-Host "  Server    -> $($config.ApiBaseUrl)"
        Write-Host "  Master PC -> $($config.MasterPcUrl)"
    }

    if ($masterFile) {
        Write-Host "Master PC: $masterFile"
        Save-LanBackup $masterFile
        $text = [IO.File]::ReadAllText($masterFile)
        $old = ($text | ConvertFrom-Json).Sync.ServerUrl
        $new = Set-UrlHost $old $Server
        [IO.File]::WriteAllText($masterFile, (Set-JsonText $text 'ServerUrl' $old $new), $Utf8NoBom)
        Write-Host "  Server -> $new"
        Restart-Service -Name LabTrackMaster
        Write-Host '  Restarted the LabTrackMaster service.'
        $port = Get-ListenPort 'Master'
        if ($port) { Add-NetBirdRule 'Master PC' $port }
    }

    if ($isServer) {
        Write-Host 'Server:'
        $port = Get-ListenPort 'Server'
        if ($port) { Add-NetBirdRule 'Server' $port }
        else { Write-Warning 'Could not read the Server port; add a firewall rule for it by hand.' }
    }

    if ($agentFiles.Count) {
        $config = Get-Content -LiteralPath $agentFiles[0] -Raw | ConvertFrom-Json
        foreach ($pair in @(@('Server', $config.ApiBaseUrl), @('Master PC', $config.MasterPcUrl))) {
            if (-not $pair[1]) { continue }
            $uri = [Uri]$pair[1]
            $ok = Test-Port $uri.Host $uri.Port
            Write-Host ("Check: {0} at {1}:{2} {3}" -f $pair[0], $uri.Host, $uri.Port, $(if ($ok) { 'answers.' } else { 'does NOT answer yet (is NetBird connected on both PCs?).' }))
        }
    }
}
else {
    foreach ($file in $agentFiles) { Write-Host 'PC Agent:'; [void](Restore-LanBackup $file) }
    if ($masterFile) {
        Write-Host 'Master PC:'
        if (Restore-LanBackup $masterFile) {
            Restart-Service -Name LabTrackMaster
            Write-Host '  Restarted the LabTrackMaster service.'
        }
    }
    $rules = @(Get-NetFirewallRule -DisplayName "$RulePrefix*" -ErrorAction SilentlyContinue)
    if ($rules.Count) { $rules | Remove-NetFirewallRule; Write-Host "Removed $($rules.Count) NetBird firewall rule(s)." }
}

if ($agentFiles.Count) {
    Write-Host ''
    Write-Host 'PC Agent: sign out of Windows and sign back in (or restart this PC) so the PC Agent uses the new addresses.'
}
Write-Host "Done. This computer now uses: $Mode."
