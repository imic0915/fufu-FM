[CmdletBinding()]
param(
    [string]$Version = "1.0.0",
    [string]$OutputRoot = "",
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "dist"
}

$slnPath = Join-Path $repoRoot "AppleMusicDesktop.sln"
$appProj = Join-Path $repoRoot "src\AppleMusicDesktop\AppleMusicDesktop.csproj"
$publishDir = Join-Path $OutputRoot "win-x64\fufu-fm"
$portableZip = Join-Path $OutputRoot "fufu-FM-v$Version-win-x64-portable.zip"
$issPath = Join-Path $repoRoot "installer\fufu-fm-setup.iss"

Write-Host "==> 1/4 Building Release solution ($slnPath)..."
dotnet build $slnPath -c Release -t:Rebuild --no-restore --disable-build-servers -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -ne 0) {
    throw "Release build failed with exit code $LASTEXITCODE."
}

if (-not $SkipTests) {
    Write-Host "==> 2/4 Running full test suite (Release)..."
    dotnet test $slnPath -c Release --no-build --logger "console;verbosity=normal"
    if ($LASTEXITCODE -ne 0) {
        throw "Test suite failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "==> 2/4 Skipping tests (-SkipTests specified)."
}

Write-Host "==> 3/4 Publishing self-contained win-x64 portable bundle to $publishDir ..."
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

$publishArgs = @(
    "publish", $appProj,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "--disable-build-servers",
    "-p:UseSharedCompilation=false",
    "-p:DebugType=None",
    "-p:DebugSymbols=false",
    "-p:Version=$Version",
    "-p:AssemblyVersion=$Version.0",
    "-p:FileVersion=$Version.0",
    "-o", $publishDir
)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Get-ChildItem -Path $publishDir -Filter "*.pdb" -Recurse -File | Remove-Item -Force

$exePath = Join-Path $publishDir "AppleMusicDesktop.exe"
$webIndex = Join-Path $publishDir "Web\index.html"
if (-not (Test-Path $exePath)) {
    throw "Expected published executable missing: $exePath"
}
if (-not (Test-Path $webIndex)) {
    throw "Expected published WebView2 static asset missing: $webIndex"
}

if (Test-Path $portableZip) {
    Remove-Item $portableZip -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $publishDir,
    $portableZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)
Write-Host "    Portable folder : $publishDir"
Write-Host "    Portable archive: $portableZip"

if (-not $SkipInstaller) {
    Write-Host "==> 4/4 Compiling Inno Setup installer..."
    $isccCandidates = @(
        (Join-Path ${env:LocalAppData} "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles} "Inno Setup 6\ISCC.exe")
    )
    $isccPath = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $isccPath) {
        $cmd = Get-Command iscc -ErrorAction SilentlyContinue
        if ($cmd) { $isccPath = $cmd.Source }
    }

    if ($isccPath) {
        & $isccPath "/DAppVersion=$Version" "/DPublishDir=$publishDir" "/DOutputBaseDir=$OutputRoot" $issPath
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
        }
        $setupExe = Join-Path $OutputRoot "fufu-FM-Setup-v$Version-win-x64.exe"
        Write-Host "    Windows Installer: $setupExe"
    }
    else {
        Write-Warning "ISCC.exe (Inno Setup 6) not found. Portable folder & ZIP built; run ISCC manually against $issPath to build installer."
    }
}
