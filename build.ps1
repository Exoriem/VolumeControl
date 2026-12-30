# Buduje dist\VolumeControl.exe (jeden plik, z wbudowanym środowiskiem .NET 10)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'dist\VolumeControl.exe'
if (Test-Path $exe) { & $exe --quit | Out-Null; Start-Sleep -Milliseconds 1500 }
# Run from a Visual Studio x64 developer shell with the Windows SDK.
Push-Location "$PSScriptRoot/native"
try {
    cl.exe /nologo /std:c++17 /O2 /MT /LD Speaker.cpp /link /OUT:Speaker.dll user32.lib runtimeobject.lib uuid.lib
    if ($LASTEXITCODE) { exit 1 }
} finally { Pop-Location }
dotnet publish "$PSScriptRoot\src\VolumeControl.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$PSScriptRoot\dist" --nologo -v q
if ($LASTEXITCODE) { exit 1 }
Write-Host "Gotowe: $exe"
