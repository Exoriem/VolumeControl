# Buduje dist\VolumeControl.exe (jeden plik, wymaga .NET 10 Desktop Runtime)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'dist\VolumeControl.exe'
if (Test-Path $exe) { & $exe --quit | Out-Null; Start-Sleep -Milliseconds 1500 }
dotnet publish "$PSScriptRoot\src\VolumeControl.csproj" -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -o "$PSScriptRoot\dist" --nologo -v q
if ($LASTEXITCODE) { exit 1 }
Write-Host "Gotowe: $exe"
