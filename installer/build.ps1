<#
  Construye la release completa:
    releases\<versión>\CorsairLinkController-<versión>.zip          la app autocontenida (la que instala el actualizador)
    releases\<versión>\CorsairLinkController-Setup-<versión>.exe    el instalador (app + .NET + WebView2 + ffmpeg opcional)
  Requisitos: SDK de .NET 8 e Inno Setup 6.1+ (winget install JRSoftware.InnoSetup).
#>
param([string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'src\CorsairLink.Controller\CorsairLink.Controller.csproj'
if (-not $Version) { $Version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
$out = Join-Path $root "releases\$Version"
$pub = Join-Path $out 'app'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $pub | Out-Null

Write-Host "Publicando $Version (autocontenida, win-x64)…"
dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $pub --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish falló' }

$zip = Join-Path $out "CorsairLinkController-$Version.zip"
Compress-Archive -Path (Join-Path $pub '*') -DestinationPath $zip -Force

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'No encuentro Inno Setup 6 (winget install JRSoftware.InnoSetup)' }
& $iscc "/DAppVersion=$Version" "/DSourceDir=$pub" "/O$out" (Join-Path $PSScriptRoot 'CorsairLinkController.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC falló' }

Get-ChildItem $out -File | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
