param(
    [string]$Configuration = "Release",
    [string]$OutputDir = "publish",
    [switch]$RunTests
)

$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$solutionPath = Join-Path $repoRoot "KerkenezMusic.sln"
$projectPath = Join-Path $repoRoot "src\KerkenezMusic\KerkenezMusic.csproj"
$resolvedOut = if ([System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir
} else {
    Join-Path $repoRoot $OutputDir
}
$targetExe = Join-Path $resolvedOut "KerkenezMusic.exe"

# Fail fast if a running instance from the target folder would lock the output exe
$running = Get-Process -Name "KerkenezMusic*" -ErrorAction SilentlyContinue |
    Where-Object {
        try {
            $_.MainModule.FileName -and
            [string]::Equals($_.MainModule.FileName, $targetExe, [System.StringComparison]::OrdinalIgnoreCase)
        } catch {
            $false
        }
    }

if ($running) {
    $pids = ($running | ForEach-Object { $_.Id }) -join ", "
    throw "KerkenezMusic.exe is currently running from '$targetExe' (PIDs: $pids). Close the app and tray daemon before rebuilding."
}

if ($RunTests) {
    Write-Host "Running tests ($Configuration)..." -ForegroundColor Cyan
    & dotnet test $solutionPath -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

Write-Host "Publishing framework-dependent single-file exe (.NET 10 global runtime) to '$resolvedOut'..." -ForegroundColor Cyan
& dotnet publish $projectPath `
    -c $Configuration `
    -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $resolvedOut

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

# Remove stale .pdb files left over from prior builds so the output folder stays clean
Get-ChildItem -Path $resolvedOut -Filter "*.pdb" -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

$exeInfo = Get-Item -LiteralPath $targetExe
$sizeMb = [Math]::Round($exeInfo.Length / 1MB, 2)
Write-Host ("Built single-file executable: {0} ({1} MB / {2:N0} bytes)" -f $exeInfo.FullName, $sizeMb, $exeInfo.Length) -ForegroundColor Green
