<#
.SYNOPSIS
  Installs a build from build.ps1 on the VPS, along with the systemd unit and Caddy site,
  keeping the previous version for rollback.
.EXAMPLE
  deploy/deploy.ps1 dist/skodsborg
#>
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$Remote = 'you@your-vps.example.com'
$AppDir = '/opt/apps/skodsborg'   # also hard-coded in skod.service (WorkingDirectory, ExecStart)
$Stage  = '/tmp/skodsborg-deploy'

# Resolve against PowerShell's current location; .NET's GetFullPath uses the process directory, which `cd` doesn't change.
$Path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
if (-not (Test-Path (Join-Path $Path 'Skod.Web.dll'))) {
    throw "$Path doesn't contain a build (no Skod.Web.dll). Run ./build.ps1 first."
}

$local = Join-Path ([IO.Path]::GetTempPath()) "skodsborg-deploy-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $local | Out-Null
try {
    Write-Host "==> Packing $Path"
    tar -C $Path -czf (Join-Path $local 'app.tgz') .
    # Upload text files with LF endings regardless of how they were checked out.
    $files = 'install.sh', 'skod.service', 'skodsborg.caddy', 'stats.sql'
    foreach ($f in $files) {
        $text = (Get-Content -Raw (Join-Path $PSScriptRoot $f)) -replace "`r`n", "`n"
        [IO.File]::WriteAllText((Join-Path $local $f), $text)
    }

    Write-Host "==> Uploading to $Remote"
    ssh $Remote "rm -rf $Stage && mkdir -m 700 $Stage"
    $upload = @('app.tgz') + $files | ForEach-Object { Join-Path $local $_ }
    scp -q @upload "${Remote}:$Stage/"

    Write-Host '==> Installing'
    ssh -t $Remote "bash $Stage/install.sh $AppDir"
}
finally {
    Remove-Item $local -Recurse -Force
}
