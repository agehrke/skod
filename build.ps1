<#
.SYNOPSIS
  Tests and publishes the web app into a local folder: a framework-dependent linux-x64 build
  (runs with `dotnet Skod.Web.dll` on a 64-bit Intel/AMD Linux server with the ASP.NET Core 10 runtime).
.EXAMPLE
  ./build.ps1                          # -> dist/skodsborg
  ./build.ps1 -Output D:\out\skod -SkipTests
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist/skodsborg'),
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Resolve against PowerShell's current location; .NET's GetFullPath uses the process directory, which `cd` doesn't change.
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)

if (-not $SkipTests) {
    Write-Host '==> Testing'
    dotnet test $PSScriptRoot --nologo -v q
}

# Only clear the folder if it's empty or a previous publish, never some unrelated directory.
if (Test-Path $Output) {
    if ((Get-ChildItem $Output -Force | Select-Object -First 1) -and -not (Test-Path (Join-Path $Output 'Skod.Web.dll'))) {
        throw "$Output exists and doesn't look like a previous build; refusing to delete it."
    }
    Remove-Item $Output -Recurse -Force
}

Write-Host "==> Publishing to $Output"
dotnet publish (Join-Path $PSScriptRoot 'src/Skod.Web') -c Release --runtime linux-x64 --no-self-contained -p:UseAppHost=false -o $Output --nologo -v q

Write-Host "Done. Deploy with: deploy/deploy.ps1 '$Output'"
