param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$BuildDir = Join-Path $Root "build"
$DistDir = Join-Path $Root "dist"
$OutExe = Join-Path $BuildDir "MicLock.exe"
$SetupExe = Join-Path $DistDir "MicLock-Setup-$Version-win-x64.exe"
$PortableZip = Join-Path $DistDir "MicLock-$Version-win-x64-portable.zip"
$ChecksumsFile = Join-Path $DistDir "SHA256SUMS.txt"
$IconPath = Join-Path $Root "assets\MicLock.ico"

New-Item -ItemType Directory -Path $BuildDir -Force | Out-Null
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

if (-not (Test-Path $IconPath)) {
    $genScript = Join-Path $Root "assets\generate_icon.ps1"
    if (Test-Path $genScript) { & $genScript }
}

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$appSources = @(
    (Join-Path $Root "src\AssemblyInfo.cs"),
    (Join-Path $Root "src\CoreAudio.cs"),
    (Join-Path $Root "src\AppSettings.cs"),
    (Join-Path $Root "src\MainForm.cs"),
    (Join-Path $Root "src\Program.cs")
)

$appArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/out:$OutExe",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Runtime.Serialization.dll"
)
if (Test-Path $IconPath) { $appArgs += "/win32icon:$IconPath" }
$appArgs += $appSources

Write-Host "Building MicLock.exe..."
& $csc @appArgs
if ($LASTEXITCODE -ne 0) { throw "MicLock compilation failed ($LASTEXITCODE)" }

$setupSources = @(
    (Join-Path $Root "installer\SetupAssemblyInfo.cs"),
    (Join-Path $Root "installer\Setup.cs")
)

$setupArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/out:$SetupExe",
    "/resource:$OutExe,MicLock.exe",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll"
)
if (Test-Path $IconPath) { $setupArgs += "/win32icon:$IconPath" }
$setupArgs += $setupSources

Write-Host "Building $SetupExe..."
& $csc @setupArgs
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed ($LASTEXITCODE)" }

Write-Host "Packaging portable archive..."
$stageDir = Join-Path $BuildDir "portable_stage"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
Copy-Item $OutExe (Join-Path $stageDir "MicLock.exe")
if (Test-Path (Join-Path $Root "README.md")) { Copy-Item (Join-Path $Root "README.md") $stageDir }
if (Test-Path (Join-Path $Root "LICENSE")) { Copy-Item (Join-Path $Root "LICENSE") $stageDir }
if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $PortableZip -CompressionLevel Optimal
Remove-Item $stageDir -Recurse -Force

$hashes = foreach ($f in @($SetupExe, $PortableZip)) {
    $h = (Get-FileHash -Path $f -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $(Split-Path -Leaf $f)"
}
Set-Content -Path $ChecksumsFile -Value $hashes -Encoding ASCII

Write-Host "Release artifacts ready in: $DistDir"
Get-ChildItem $DistDir | Select-Object Name, Length | Format-Table -AutoSize
