param(
    [string]$OutputDir = ".\dist\PharmacyDesktop-win-x64",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

Write-Host "Publishing self-contained Arabic Pharmacy Management Desktop App ($Runtime)..." -ForegroundColor Cyan

if (Test-Path $OutputDir) {
    Remove-Item -Recurse -Force $OutputDir
}

dotnet publish ".\src\Pharmacy.Desktop\Pharmacy.Desktop.csproj" `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $OutputDir

Write-Host ""
Write-Host "Publish complete!" -ForegroundColor Green
Write-Host "Output folder: $(Resolve-Path $OutputDir)"
Write-Host "Zero prerequisites needed on client PC (.NET 10, SQLite, and Krypton UI are bundled)."
Write-Host "Optional: Copy cloud.config.json next to Pharmacy.Desktop.exe when Phase 2 cloud is ready."
