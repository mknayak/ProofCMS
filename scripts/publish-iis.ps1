[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string] $OutputDirectory,

    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = 'win-x64',

    [ValidateNotNullOrEmpty()]
    [ValidateSet('mcp', 'worker', 'studio')]
    [string[]] $App = @('mcp', 'worker', 'studio'),

    # Update an existing deployment in place. Builds into a temp folder, then mirrors it over
    # selected app folders, keeping appsettings.Production.json, web.config, logs\ and .env*.
    # Stop the selected apps first so files are not locked.
    [switch] $Update
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$deployRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$outputRoot = if ($Update) { Join-Path ([System.IO.Path]::GetTempPath()) "proofcms-publish-$([guid]::NewGuid().ToString('N'))" } else { $deployRoot }
$mcpOutput = Join-Path $outputRoot 'mcp'
$workerOutput = Join-Path $outputRoot 'worker'
$studioOutput = Join-Path $outputRoot 'studio'

$commands = @()
if ($App -contains 'mcp' -or $App -contains 'worker') { $commands += 'dotnet' }
if ($App -contains 'studio') { $commands += @('node', 'npm.cmd') }
foreach ($command in $commands) {
    if (-not (Get-Command $command -ErrorAction SilentlyContinue)) {
        throw "Required command not found: $command"
    }
}

if ($App -contains 'studio') {
    $nodeArch = & node -p 'process.arch'
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the Node.js architecture.' }
    if ("win-$nodeArch" -ne $Runtime) {
        throw "Node.js architecture ($nodeArch) must match the target runtime ($Runtime) for Studio's native dependencies."
    }
}

$selectedApps = @('mcp', 'worker', 'studio') | Where-Object { $App -contains $_ }
foreach ($name in $selectedApps) {
    $path = Join-Path $outputRoot $name
    if (Test-Path -LiteralPath $path) {
        throw "Output path already exists: $path. Choose a new output directory, or pass -Update to update an existing deployment in place."
    }
}
if ($Update -and -not (Test-Path -LiteralPath $deployRoot -PathType Container)) {
    throw "Deployment directory not found: $deployRoot. Omit -Update for a first-time publish."
}

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null

foreach ($projectInfo in @(
    @{ Key = 'mcp'; Name = 'ProofCMS.MCP'; Output = $mcpOutput },
    @{ Key = 'worker'; Name = 'ProofCMS.Worker'; Output = $workerOutput }
)) {
    if ($App -notcontains $projectInfo.Key) { continue }
    $project = Join-Path $repoRoot "src\$($projectInfo.Name)\$($projectInfo.Name).csproj"
    Write-Host "Publishing $($projectInfo.Name)..."
    & dotnet publish $project -c Release -r $Runtime --self-contained false -o $projectInfo.Output
    if ($LASTEXITCODE -ne 0) { throw "Publishing $($projectInfo.Name) failed with exit code $LASTEXITCODE." }
}

if ($App -contains 'studio') {
    $studioSource = Join-Path $repoRoot 'studio'
    New-Item -ItemType Directory -Path $studioOutput | Out-Null
    foreach ($item in @('package.json', 'package-lock.json', '.npmrc', 'server', 'web')) {
        Copy-Item -LiteralPath (Join-Path $studioSource $item) -Destination $studioOutput -Recurse
    }

    Push-Location $studioOutput
    try {
        Write-Host 'Installing and building Studio...'
        & npm.cmd ci
        if ($LASTEXITCODE -ne 0) { throw "Studio dependency installation failed with exit code $LASTEXITCODE." }
        & npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw "Studio build failed with exit code $LASTEXITCODE." }
        & npm.cmd prune --omit=dev
        if ($LASTEXITCODE -ne 0) { throw "Studio dependency pruning failed with exit code $LASTEXITCODE." }

        Remove-Item -LiteralPath (Join-Path $studioOutput 'server'), (Join-Path $studioOutput 'web') -Recurse -Force
    }
    finally {
        Pop-Location
    }
}

if ($Update) {
    try {
        foreach ($name in $selectedApps) {
            $source = Join-Path $outputRoot $name
            $target = Join-Path $deployRoot $name
            Write-Host "Updating $target..."
            & robocopy $source $target /MIR /NJH /NJS /NP /NFL /NDL /XF appsettings.Production.json web.config '.env*' /XD logs
            if ($LASTEXITCODE -ge 8) { throw "Copying $name to $target failed (robocopy exit code $LASTEXITCODE)." }
        }
        $global:LASTEXITCODE = 0
    }
    finally {
        Remove-Item -LiteralPath $outputRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Updated deployment in $deployRoot. appsettings.Production.json, web.config, logs and .env files were kept."
    Write-Host 'Restart the selected apps.'
    return
}

Write-Host "Published application files to $outputRoot"
Write-Host 'IIS, the Studio process, the Worker process, and production configuration must be set up separately.'
Write-Host 'Keep server settings in appsettings.Production.json (mcp and worker folders); it is not part of the publish output, so republishing will not overwrite it.'
