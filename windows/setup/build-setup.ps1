# Builds the Windows setup file: Dock Wave with .NET included, packed by Inno Setup.
#   powershell -File setup\build-setup.ps1
# The version comes from src\DockWave\DockWave.csproj (<Version>). Output: setup\out\Dock-Wave-<version>-windows-setup.exe,
# with its SHA-256 printed (the same fingerprint GitHub shows for the release file). An older build of the same version
# is moved to setup\out\older\, never overwritten. The unpacked app (setup\stage) is deleted at the end, also when it fails.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
[xml]$proj = Get-Content "$root\src\DockWave\DockWave.csproj"
$ver = @($proj.Project.PropertyGroup.Version | Where-Object { $_ })[0]
if (-not $ver) { throw 'No <Version> in DockWave.csproj' }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed (winget install JRSoftware.InnoSetup)' }

Write-Host "1/3 publish $ver (self-contained, win-x64)"
$stage = Join-Path $PSScriptRoot 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$temp = $env:TEMP; $tmp = Join-Path $PSScriptRoot 'stage-temp'
try {
# the build tools' own temporary files go here, not in %TEMP%
New-Item -ItemType Directory -Force $tmp | Out-Null
$env:TEMP = $env:TMP = $tmp
dotnet publish "$root\src\DockWave\DockWave.csproj" -c Release -r win-x64 --self-contained true -o $stage -nologo -v q -nodeReuse:false -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'publish failed' }

$out = Join-Path $PSScriptRoot "out\Dock-Wave-$ver-windows-setup.exe"
if (Test-Path $out) {
    $older = Join-Path $PSScriptRoot 'out\older'
    New-Item -ItemType Directory -Force $older | Out-Null
    Move-Item $out (Join-Path $older ("Dock-Wave-$ver-windows-setup " + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.exe'))
}

Write-Host '2/3 pack the setup file'
& $iscc /Q "/DAppVersion=$ver" (Join-Path $PSScriptRoot 'DockWave.iss')
if ($LASTEXITCODE) { throw 'Inno Setup failed' }
} finally {
    $env:TEMP = $env:TMP = $temp
    foreach ($d in $stage, $tmp) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
}

Write-Host '3/3 done'
$f = Get-Item $out
"{0}`n{1:N1} MB`nsha256 {2}" -f $f.FullName, ($f.Length / 1MB), (Get-FileHash $out -Algorithm SHA256).Hash.ToLower()
