# Publish-Update.ps1
# Automates building and packaging the application with Velopack.

$ErrorActionPreference = "Stop"

Clear-Host
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "🚀 AlBayan Training System - Auto Update Publisher" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Ask for version number
$version = Read-Host "Enter the new version number (e.g. 1.0.1)"
if ([string]::IsNullOrWhiteSpace($version)) {
    Write-Host "❌ Error: Version number cannot be empty." -ForegroundColor Red
    Exit
}

$projectPath = Join-Path $PSScriptRoot ".."
$publishDir = Join-Path $PSScriptRoot "temp_publish"
$updatesDir = Join-Path $PSScriptRoot "updates"

# Ensure updates folder exists
if (-not (Test-Path $updatesDir)) {
    New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null
}

# 2. Check and install vpk tool if not installed
Write-Host "`n🔍 Checking for Velopack CLI (vpk)..." -ForegroundColor Yellow
$vpkCheck = Get-Command vpk -ErrorAction SilentlyContinue
if (-not $vpkCheck) {
    Write-Host "📦 Installing Velopack CLI tool globally..." -ForegroundColor Yellow
    dotnet tool install -g vpk
} else {
    Write-Host "✅ Velopack CLI is already installed." -ForegroundColor Green
}

# 3. Clean temporary publish directory
if (Test-Path $publishDir) {
    Write-Host "`n🧹 Cleaning old publish directory..." -ForegroundColor Yellow
    Remove-Item -Path $publishDir -Recurse -Force | Out-Null
}

# 4. Build and Publish the application
Write-Host "`n🔨 Building and publishing the application (Version $version)..." -ForegroundColor Yellow
dotnet publish "$projectPath\CenterManagmentSystem.csproj" -c Release -r win-x64 --self-contained true -o $publishDir /p:PublishSingleFile=true /p:AssemblyVersion=$version /p:FileVersion=$version

if ($LASTEXITCODE -ne 0) {
    Write-Host "❌ Error: dotnet publish failed." -ForegroundColor Red
    Exit
}
Write-Host "✅ Application built and published successfully." -ForegroundColor Green

# 5. Package the application using Velopack CLI (vpk)
Write-Host "`n📦 Packaging the application with Velopack..." -ForegroundColor Yellow
vpk pack --packId "AlBayanTrainingSystem" --packVersion $version --packDir $publishDir --mainExe "AlBayanTrainingSystem.exe" --releaseDir $updatesDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "❌ Error: Packaging failed." -ForegroundColor Red
    Exit
}

# 6. Cleanup temp publish directory
Write-Host "`n🧹 Cleaning up temporary files..." -ForegroundColor Yellow
if (Test-Path $publishDir) {
    Remove-Item -Path $publishDir -Recurse -Force | Out-Null
}

Write-Host "`n==========================================================" -ForegroundColor Green
Write-Host "🎉 Success! Update version $version is ready." -ForegroundColor Green
Write-Host "📂 Release packages saved to: $updatesDir" -ForegroundColor Yellow
Write-Host "💡 Start the update server (Run-Server.bat) to share it over Tailscale." -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Green
