# Build GadLink di Windows (butuh .NET 8 SDK)
# Hasil: dist\win-x64\GadLink.exe (kecil, butuh .NET 8 Desktop Runtime di mesin tujuan)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

dotnet run --project tests/GadLink.Tests
if ($LASTEXITCODE -ne 0) { throw "Tes core gagal" }

dotnet publish src/GadLink.App -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o dist/win-x64
Write-Host "Selesai: dist\win-x64\GadLink.exe"
