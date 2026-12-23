<#
.SYNOPSIS
    Builds RA-X-0 native D3D12 compute shaders (DXIL), rax_probe.dll, and rax_probe_cli.exe.
    Optionally executes the local hardware probe benchmark.
#>
param(
    [switch]$RunBench
)

$ErrorActionPreference = "Stop"

$ProbeRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$ShadersDir = Join-Path $ProbeRoot "shaders"
$GenDir = Join-Path $ProbeRoot "generated"
$TargetDir = Join-Path $ProbeRoot "target"

New-Item -ItemType Directory -Force -Path $GenDir | Out-Null
New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

# Locate DXC from Windows SDK
$dxc = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "dxc.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $dxc) {
    throw "dxc.exe not found in Windows 10/11 SDK."
}
Write-Host "[RA-X-0] Using DXC: $dxc"

# Compile HLSL shaders to embedded C headers
$shaderSpecs = @(
    @{ File = "rax_probe_stream.hlsl"; Profile = "cs_6_0"; Var = "g_rax_probe_stream_dxil"; Out = "rax_probe_stream_dxil.h" },
    @{ File = "rax_probe_q4_gemv_sm60.hlsl"; Profile = "cs_6_0"; Var = "g_rax_probe_q4_gemv_sm60_dxil"; Out = "rax_probe_q4_gemv_sm60_dxil.h" },
    @{ File = "rax_probe_q4_gemv_sm64.hlsl"; Profile = "cs_6_4"; Var = "g_rax_probe_q4_gemv_sm64_dxil"; Out = "rax_probe_q4_gemv_sm64_dxil.h" },
    @{ File = "rax_probe_q4k_gemv_sm64.hlsl"; Profile = "cs_6_4"; Var = "g_rax_probe_q4k_gemv_sm64_dxil"; Out = "rax_probe_q4k_gemv_sm64_dxil.h" },
    @{ File = "rax_probe_rmsnorm_mul.hlsl"; Profile = "cs_6_0"; Var = "g_rax_probe_rmsnorm_mul_dxil"; Out = "rax_probe_rmsnorm_mul_dxil.h" },
    @{ File = "rax_probe_swiglu.hlsl"; Profile = "cs_6_0"; Var = "g_rax_probe_swiglu_dxil"; Out = "rax_probe_swiglu_dxil.h" }
)

foreach ($s in $shaderSpecs) {
    $srcPath = Join-Path $ShadersDir $s.File
    $hdrPath = Join-Path $GenDir $s.Out
    Write-Host "[RA-X-0] Compiling $($s.File) ($($s.Profile)) -> $($s.Out)"
    & $dxc -T $s.Profile -E main -O3 -Vn $s.Var -Fh $hdrPath $srcPath
    if ($LASTEXITCODE -ne 0) {
        throw "DXC compilation failed for $($s.File)"
    }
}

# Locate Visual Studio vcvarsall.bat
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -property installationPath
$vcvarsall = Join-Path $vsPath "VC\Auxiliary\Build\vcvarsall.bat"
if (-not (Test-Path $vcvarsall)) {
    throw "vcvarsall.bat not found at $vcvarsall"
}

$cppSrc = Join-Path $ProbeRoot "src\rax_probe.cpp"
$dllOut = Join-Path $TargetDir "rax_probe.dll"
$cliOut = Join-Path $TargetDir "rax_probe_cli.exe"
$objDir = Join-Path $TargetDir "obj"
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

Write-Host "[RA-X-0] Building strict UWP AppContainer rax_probe.dll (x64 uwp CRT)..."
$cmdUwp = "`"$vcvarsall`" x64 uwp >nul && " +
          "cl /nologo /std:c++17 /O2 /MD /EHsc /W3 /DWINAPI_FAMILY=WINAPI_FAMILY_APP /LD " +
          "/Fo`"$objDir\dll_uwp.obj`" `"$cppSrc`" /Fe`"$dllOut`" " +
          "/link /APPCONTAINER /NODEFAULTLIB:kernel32.lib /NODEFAULTLIB:ole32.lib WindowsApp.lib d3d12.lib dxgi.lib"
cmd.exe /c $cmdUwp
if ($LASTEXITCODE -ne 0) {
    throw "MSVC UWP DLL compilation failed (exit $LASTEXITCODE)"
}

Write-Host "[RA-X-0] Building desktop benchmark CLI rax_probe_cli.exe (x64)..."
$cmdCli = "`"$vcvarsall`" x64 >nul && " +
          "cl /nologo /std:c++17 /O2 /MT /EHsc /W3 /DRAX_PROBE_CLI " +
          "/Fo`"$objDir\cli.obj`" `"$cppSrc`" /Fe`"$cliOut`" /link d3d12.lib dxgi.lib"
cmd.exe /c $cmdCli
if ($LASTEXITCODE -ne 0) {
    throw "MSVC CLI compilation failed (exit $LASTEXITCODE)"
}

Write-Host "[RA-X-0] Build OK:"
Get-Item $dllOut, $cliOut | Format-Table Name, Length

if ($RunBench) {
    Write-Host "[RA-X-0] Running live local hardware probe..."
    & $cliOut
    if ($LASTEXITCODE -ne 0) {
        throw "rax_probe_cli.exe failed (exit $LASTEXITCODE)"
    }
}
