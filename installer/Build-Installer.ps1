[CmdletBinding()]
param(
    [string]$PackageSource,
    # The PC Agent lives in its own repository, checked out next to this one by default.
    [string]$AgentProject,
    # NetBird's official Windows installer (netbird_installer_<version>_windows_amd64.msi from
    # https://pkgs.netbird.io/windows/msi/x64). By default the newest .msi in installer/netbird is used;
    # without one, Setup is built without the NetBird option.
    [string]$NetBirdMsi,
    # Microsoft's offline SQL Server Express package (SQLEXPR_x64_ENU.exe), for a Server PC that has no SQL yet.
    # It is copied next to LabTrackSetup.exe in dist, where Setup finds it by itself; once there, later builds keep it.
    [string]$SqlExpress
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
# Staged beside the repository (obj/ is ignored by git): about 1 GB, kept off the system drive's Temp folder,
# where low disk space and temp-file cleanup interrupted builds.
$stage = Join-Path $repo ('obj/LabTrackSetup-' + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'payload'
$server = Join-Path $payload 'Server'
$master = Join-Path $payload 'Master'
$agent = Join-Path $payload 'Agent'
if (-not $AgentProject) { $AgentProject = Join-Path (Split-Path -Parent $repo) 'LabTrackPCAgent/LabTrackAgent.csproj' }
if (-not (Test-Path -LiteralPath $AgentProject)) {
    throw "The PC Agent project was not found at $AgentProject. Check out LabTrackPCAgent next to this repository, or pass -AgentProject."
}
$artifacts = Join-Path $stage 'artifacts'
$setup = Join-Path $stage 'setup'
$output = Join-Path $repo 'dist'
$frontend = Join-Path $repo 'labtrack_frontend'
$vite = Join-Path $frontend 'node_modules/vite/bin/vite.js'
if (-not (Test-Path -LiteralPath $vite)) {
    throw 'Frontend dependencies are missing. Run npm ci in labtrack_frontend, then build the installer again.'
}

function Publish-Project([string]$project, [string]$destination, [string[]]$extra = @()) {
    if (-not [System.IO.Path]::IsPathRooted($project)) { $project = Join-Path $repo $project }
    $arguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'true', '--artifacts-path', $artifacts, '-o', $destination)
    if ($PackageSource) { $arguments += @('--source', $PackageSource, '-p:NuGetAudit=false') }
    & dotnet @arguments @extra
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}

try {
New-Item -ItemType Directory -Force -Path $server, $master, $agent, $output | Out-Null
Publish-Project 'LabTrack.API/LabTrack.API.csproj' $server
Publish-Project 'LabSyncService/LabSyncService.csproj' $master
Publish-Project $AgentProject $agent
# Setup writes each student PC's own agent.config.json; debug symbols are not needed on the PCs.
Get-ChildItem -LiteralPath $agent -File | Where-Object { $_.Name -eq 'agent.config.json' -or $_.Extension -eq '.pdb' } | Remove-Item

# Vite must see an explicitly empty value so the hosted dashboard uses its own HTTPS origin.
$build = [System.Diagnostics.ProcessStartInfo]::new()
$build.FileName = (Get-Command node).Source
$build.WorkingDirectory = $frontend
$build.Arguments = ('"{0}" build --outDir "{1}"' -f $vite, (Join-Path $server 'wwwroot'))
$build.UseShellExecute = $false
$build.EnvironmentVariables['VITE_API_URL'] = ''
$viteProcess = [System.Diagnostics.Process]::Start($build)
try {
    $viteProcess.WaitForExit()
    if ($viteProcess.ExitCode -ne 0) { throw 'Building the dashboard failed.' }
} finally { $viteProcess.Dispose() }

# The wizard creates production configuration separately for each machine.
foreach ($roleDirectory in @($server, $master)) {
    Get-ChildItem -LiteralPath $roleDirectory -File -Filter 'appsettings*.json' | Remove-Item
}

if (-not $NetBirdMsi) {
    $NetBirdMsi = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'netbird') -Filter '*.msi' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
$netBirdArgument = @()
if ($NetBirdMsi) {
    if (-not (Test-Path -LiteralPath $NetBirdMsi)) { throw "The NetBird installer was not found at $NetBirdMsi." }
    $signature = Get-AuthenticodeSignature -LiteralPath $NetBirdMsi
    if ($signature.Status -ne 'Valid') { throw "The NetBird installer $NetBirdMsi is not validly signed ($($signature.Status)). Download it again from https://pkgs.netbird.io/windows/msi/x64." }
    Write-Host "Bundling NetBird: $(Split-Path $NetBirdMsi -Leaf), signed by $($signature.SignerCertificate.Subject)"
    $netBirdArgument = @("-p:SetupNetBird=$((Resolve-Path -LiteralPath $NetBirdMsi).Path)")
} else {
    Write-Warning 'No NetBird installer found in installer/netbird: Setup is built without the NetBird option.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = Join-Path $stage 'payload.zip'
[System.IO.Compression.ZipFile]::CreateFromDirectory($payload, $archive)
Publish-Project 'installer/LabTrackSetup.csproj' $setup (@(
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', "-p:SetupPayload=$archive"
) + $netBirdArgument)
$installer = Join-Path $output 'LabTrackSetup.exe'
try {
    Copy-Item -LiteralPath (Join-Path $setup 'LabTrackSetup.exe') -Destination $installer -Force
} catch [System.IO.IOException] {
    # Setup is open from dist, so Windows will not let the file be replaced.
    $installer = Join-Path $output 'LabTrackSetup-new.exe'
    Copy-Item -LiteralPath (Join-Path $setup 'LabTrackSetup.exe') -Destination $installer -Force
    Write-Warning "LabTrackSetup.exe is in use. The new build was saved as $installer."
}
# SQL Server Express travels next to Setup rather than inside it: about 750 MB, and only the Server needs it.
if ($SqlExpress) {
    if (-not (Test-Path -LiteralPath $SqlExpress)) { throw "SQL Server Express was not found at $SqlExpress." }
    $sqlSignature = Get-AuthenticodeSignature -LiteralPath $SqlExpress
    if ($sqlSignature.Status -ne 'Valid' -or $sqlSignature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
        throw "$SqlExpress is not validly signed by Microsoft ($($sqlSignature.Status))."
    }
    $sqlTarget = Join-Path $output (Split-Path $SqlExpress -Leaf)
    if (-not (Test-Path -LiteralPath $sqlTarget) -or (Get-Item -LiteralPath $sqlTarget).Length -ne (Get-Item -LiteralPath $SqlExpress).Length) {
        Copy-Item -LiteralPath $SqlExpress -Destination $sqlTarget -Force
    }
    Write-Host "SQL Server Express is next to Setup: $sqlTarget"
} elseif ($sqlInDist = Get-ChildItem -LiteralPath $output -Filter 'SQLEXPR*.exe' -File -ErrorAction SilentlyContinue | Select-Object -First 1) {
    Write-Host "SQL Server Express stays next to Setup: $($sqlInDist.FullName)"
} else {
    Write-Warning 'No SQL Server Express next to Setup. A Server PC without SQL then needs it chosen by hand; pass -SqlExpress <path to SQLEXPR_x64_ENU.exe>.'
}
# The step-by-step guide travels with the installer.
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SETUP-GUIDE.md') -Destination (Join-Path $output 'README.md') -Force
Get-FileHash -LiteralPath $installer -Algorithm SHA256
} finally {
    # Each build stages about 1 GB of published files; they are not needed once the installer is copied.
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
