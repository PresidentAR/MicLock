param(
    [string]$Version = "2.0.2"
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$BuildDir = Join-Path $Root "build"
$DistDir = Join-Path $Root "dist"
$ApoDll = Join-Path $BuildDir "MicLockApo.dll"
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

# 1. Build native x64 C++ MicLockApo.dll (prefer MSVC cl.exe when available, else MinGW g++)
$apoSrc = Join-Path $Root "apo\MicLockApo.cpp"
$apoDef = Join-Path $Root "apo\MicLockApo.def"
$apoTestSrc = Join-Path $Root "apo\test_apo.cpp"
$apoTestExe = Join-Path $BuildDir "test_apo.exe"

$cl = Get-Command cl -ErrorAction SilentlyContinue
$gpp = Get-Command g++ -ErrorAction SilentlyContinue

Write-Host "Building native MicLockApo.dll..."
if ($cl) {
    $objPath = Join-Path $BuildDir "MicLockApo.obj"
    & $cl.Source /nologo /LD /O2 /std:c++17 /MT /EHsc /D_CRT_SECURE_NO_WARNINGS "/Fo:$objPath" "/Fe:$ApoDll" $apoSrc /link "/DEF:$apoDef" ole32.lib advapi32.lib uuid.lib
    if ($LASTEXITCODE -ne 0) { throw "MicLockApo.dll (MSVC) compilation failed ($LASTEXITCODE)" }

    $testObj = Join-Path $BuildDir "test_apo.obj"
    & $cl.Source /nologo /O2 /std:c++17 /MT /EHsc /D_CRT_SECURE_NO_WARNINGS "/Fo:$testObj" "/Fe:$apoTestExe" $apoTestSrc ole32.lib uuid.lib
    if ($LASTEXITCODE -ne 0) { throw "test_apo.exe (MSVC) compilation failed ($LASTEXITCODE)" }
} elseif ($gpp) {
    & $gpp.Source -shared -O3 -std=c++17 -m64 -fno-exceptions -fno-rtti -s -static -static-libgcc -static-libstdc++ "-Wl,--kill-at" $apoSrc $apoDef -o $ApoDll -lole32 -ladvapi32 -luuid
    if ($LASTEXITCODE -ne 0) { throw "MicLockApo.dll (MinGW) compilation failed ($LASTEXITCODE)" }

    & $gpp.Source -O2 -std=c++17 -m64 $apoTestSrc -o $apoTestExe -lole32 -luuid
    if ($LASTEXITCODE -ne 0) { throw "test_apo.exe (MinGW) compilation failed ($LASTEXITCODE)" }
} else {
    throw "No C++ compiler found (need MSVC cl.exe or MinGW g++) to build MicLockApo.dll"
}

Write-Host "Running native APO DSP & COM unit tests..."
Push-Location $Root
try {
    & $apoTestExe
    if ($LASTEXITCODE -ne 0) { throw "test_apo.exe failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}

# 2. Build C# MicLock.exe with embedded MicLockApo.dll
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$appSources = Get-ChildItem (Join-Path $Root "src") -Filter "*.cs" | Sort-Object Name | ForEach-Object { $_.FullName }

$appArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/out:$OutExe",
    "/resource:$ApoDll,MicLockApo.dll",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Runtime.Serialization.dll",
    "/reference:System.ServiceProcess.dll"
)
if (Test-Path $IconPath) { $appArgs += "/win32icon:$IconPath" }
$appArgs += $appSources

Write-Host "Building MicLock.exe..."
& $csc @appArgs
if ($LASTEXITCODE -ne 0) { throw "MicLock compilation failed ($LASTEXITCODE)" }

# 3. Build native Windows Installer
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

# 4. Package portable archive & SHA-256 checksums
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
