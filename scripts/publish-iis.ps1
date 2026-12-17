[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string] $OutputDirectory,

    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$mcpOutput = Join-Path $outputRoot 'mcp'
$workerOutput = Join-Path $outputRoot 'worker'
$studioOutput = Join-Path $outputRoot 'studio'

foreach ($command in @('dotnet', 'node', 'npm.cmd')) {
    if (-not (Get-Command $command -ErrorAction SilentlyContinue)) {
        throw "Required command not found: $command"
    }
}

$nodeArch = & node -p 'process.arch'
if ($LASTEXITCODE -ne 0) { throw 'Could not determine the Node.js architecture.' }
if ("win-$nodeArch" -ne $Runtime) {
    throw "Node.js architecture ($nodeArch) must match the target runtime ($Runtime) for Studio's native dependencies."
}

foreach ($path in @($mcpOutput, $workerOutput, $studioOutput)) {
    if (Test-Path -LiteralPath $path) {
        throw "Output path already exists: $path. Choose a new output directory; existing deployments are not overwritten."
    }
}

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null

foreach ($app in @(
    @{ Name = 'ProofCMS.MCP'; Output = $mcpOutput },
    @{ Name = 'ProofCMS.Worker'; Output = $workerOutput }
)) {
    $project = Join-Path $repoRoot "src\$($app.Name)\$($app.Name).csproj"
    Write-Host "Publishing $($app.Name)..."
    & dotnet publish $project -c Release -r $Runtime --self-contained false -o $app.Output
    if ($LASTEXITCODE -ne 0) { throw "Publishing $($app.Name) failed with exit code $LASTEXITCODE." }
}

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

Write-Host "Published application files to $outputRoot"
Write-Host 'IIS, the Studio process, the Worker process, and production configuration must be set up separately.'
