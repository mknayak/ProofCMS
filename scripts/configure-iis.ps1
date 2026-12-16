[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string] $OutputDirectory,

    [ValidateRange(1, 65535)]
    [int] $McpPort = 5080,

    [ValidateRange(1, 65535)]
    [int] $StudioPort = 5091,

    [ValidateRange(1, 65535)]
    [int] $StudioBackendPort = 5090,

    [string] $BindingAddress = '127.0.0.1'
)

$ErrorActionPreference = 'Stop'
$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$mcpPath = Join-Path $outputRoot 'mcp'
$studioPath = Join-Path $outputRoot 'studio'
$proxyPath = Join-Path $outputRoot 'studio-iis-proxy'
$mcpName = 'ProofCMS-MCP'
$studioName = 'ProofCMS-Studio'

if (($McpPort -eq $StudioPort) -or ($McpPort -eq $StudioBackendPort) -or ($StudioPort -eq $StudioBackendPort)) {
    throw 'MCP, Studio IIS, and Studio backend ports must be different.'
}

$ip = $null
if ($BindingAddress -ne '*' -and
    (-not [System.Net.IPAddress]::TryParse($BindingAddress, [ref] $ip) -or
     $ip.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork)) {
    throw 'BindingAddress must be an IPv4 address or *.'
}

foreach ($file in @(
    (Join-Path $mcpPath 'web.config'),
    (Join-Path $mcpPath 'ProofCMS.MCP.dll'),
    (Join-Path $studioPath 'dist\server\index.js'),
    (Join-Path $studioPath 'dist\web\index.html')
)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Published file not found: $file. Run publish-iis.ps1 first."
    }
}
if (Test-Path -LiteralPath $proxyPath) {
    throw "Proxy directory already exists: $proxyPath. Existing files are not overwritten."
}

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated Windows PowerShell session.'
}

Import-Module WebAdministration -ErrorAction Stop
foreach ($module in @('AspNetCoreModuleV2', 'RewriteModule')) {
    if (-not (Get-WebGlobalModule -Name $module)) {
        throw "IIS module $module is missing. Install the .NET 10 Hosting Bundle and IIS URL Rewrite."
    }
}
$proxyEnabled = Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter 'system.webServer/proxy' -Name 'enabled'
if ($null -eq $proxyEnabled -or -not $proxyEnabled.Value) {
    throw 'IIS ARR proxy is unavailable or disabled. Install Application Request Routing and enable its server-wide proxy setting before running this script.'
}
$rewriteRedirectHosts = Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter 'system.webServer/proxy' -Name 'reverseRewriteHostInResponseHeaders'
if ($null -eq $rewriteRedirectHosts -or $rewriteRedirectHosts.Value) {
    throw "ARR's server-wide reverseRewriteHostInResponseHeaders setting must be false to preserve OAuth redirects. Review the impact on other proxy sites and configure it before running this script."
}

$sites = @(Get-Website)
$pools = @(Get-ChildItem IIS:\AppPools)
foreach ($name in @($mcpName, $studioName)) {
    if (($sites | Where-Object { $_.Name -eq $name }) -or ($pools | Where-Object { $_.Name -eq $name })) {
        throw "IIS site or application pool already exists: $name. Existing configuration is not modified."
    }
}
foreach ($binding in @(Get-WebBinding)) {
    if ($binding.bindingInformation -match ':(\d+):[^:]*$' -and
        ([int] $Matches[1] -eq $McpPort -or [int] $Matches[1] -eq $StudioPort)) {
        throw "An IIS binding already uses port $($Matches[1]): $($binding.bindingInformation). Choose another port."
    }
}

if ($PSCmdlet.ShouldProcess($outputRoot, "Create IIS sites $mcpName and $studioName")) {
    $proxyConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <system.webServer>
    <rewrite>
      <rules>
        <rule name="Proxy to ProofCMS Studio" stopProcessing="true">
          <match url="(.*)" />
          <action type="Rewrite" url="http://127.0.0.1:$StudioBackendPort/{R:1}" />
        </rule>
      </rules>
    </rewrite>
  </system.webServer>
</configuration>
"@
    New-Item -ItemType Directory -Path $proxyPath | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $proxyPath 'web.config'), $proxyConfig, (New-Object System.Text.UTF8Encoding($false)))

    foreach ($name in @($mcpName, $studioName)) {
        New-WebAppPool -Name $name | Out-Null
        Set-ItemProperty -Path "IIS:\AppPools\$name" -Name managedRuntimeVersion -Value ''
    }

    New-Website -Name $mcpName -PhysicalPath $mcpPath -ApplicationPool $mcpName -IPAddress $BindingAddress -Port $McpPort | Out-Null
    New-Website -Name $studioName -PhysicalPath $proxyPath -ApplicationPool $studioName -IPAddress $BindingAddress -Port $StudioPort | Out-Null

    Write-Host "Created $mcpName on ${BindingAddress}:$McpPort and $studioName on ${BindingAddress}:$StudioPort."
    Write-Host "Start Studio separately with PORT=$StudioBackendPort; configure the Worker separately."
    Write-Warning 'These are HTTP bindings. Do not expose them to untrusted networks; configure and validate HTTPS before production.'
    Write-Warning 'Studio uses server-sent events. Check ARR/proxy buffering and streaming timeouts; server-wide ARR settings were not changed.'
}
