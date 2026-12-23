<#
.SYNOPSIS
    Builds RA-X-2 native GGUF transformer engine:
      - Compiles official GGUF Q4_0 x Q8_0 DP4A shader (cs_6_4) via DXC
      - Compiles strict UWP AppContainer `rax_engine.dll` (x64 Store CRT)
      - Compiles desktop `rax_engine_cli.exe` and optionally runs `--self-test`
#>
param(
    [switch]$RunSelfTest
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$ShadersDir = Join-Path $Root "shaders"
$GenDir = Join-Path $Root "generated"
$TargetDir = Join-Path $Root "target"
$ObjDir = Join-Path $TargetDir "obj"

New-Item -ItemType Directory -Force -Path $GenDir, $TargetDir, $ObjDir | Out-Null

$dxc = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "dxc.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $dxc) { throw "dxc.exe not found." }

Write-Host "[RA-X-2] Compiling rax_gguf_q4_0_gemv_sm64.hlsl (cs_6_4)..."
& $dxc -T cs_6_4 -E main -O3 -Vn g_rax_gguf_q4_0_gemv_sm64_dxil `
    -Fh (Join-Path $GenDir "rax_gguf_q4_0_gemv_sm64_dxil.h") `
    (Join-Path $ShadersDir "rax_gguf_q4_0_gemv_sm64.hlsl")
if ($LASTEXITCODE -ne 0) { throw "DXC shader compilation failed." }

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -property installationPath
$vcvarsall = Join-Path $vsPath "VC\Auxiliary\Build\vcvarsall.bat"
if (-not (Test-Path $vcvarsall)) { throw "vcvarsall.bat not found." }

$cppSrc = Join-Path $Root "src\rax_engine.cpp"
$dllOut = Join-Path $TargetDir "rax_engine.dll"
$cliOut = Join-Path $TargetDir "rax_engine_cli.exe"

Write-Host "[RA-X-2] Building strict UWP AppContainer rax_engine.dll (x64 uwp CRT)..."
$cmdUwp = "`"$vcvarsall`" x64 uwp >nul && " +
          "cl /nologo /std:c++17 /O2 /MD /EHsc /W3 /DWINAPI_FAMILY=WINAPI_FAMILY_APP /LD " +
          "/Fo`"$ObjDir\dll_uwp.obj`" `"$cppSrc`" /Fe`"$dllOut`" " +
          "/link /APPCONTAINER /NODEFAULTLIB:kernel32.lib /NODEFAULTLIB:ole32.lib WindowsApp.lib d3d12.lib dxgi.lib"
cmd.exe /c $cmdUwp
if ($LASTEXITCODE -ne 0) { throw "MSVC UWP DLL compilation failed." }

Write-Host "[RA-X-2] Building desktop rax_engine_cli.exe (x64)..."
$cmdCli = "`"$vcvarsall`" x64 >nul && " +
          "cl /nologo /std:c++17 /O2 /MT /EHsc /W3 /DRAX_ENGINE_CLI " +
          "/Fo`"$ObjDir\cli.obj`" `"$cppSrc`" /Fe`"$cliOut`" /link d3d12.lib dxgi.lib"
cmd.exe /c $cmdCli
if ($LASTEXITCODE -ne 0) { throw "MSVC CLI compilation failed." }

Get-Item $dllOut, $cliOut | Format-Table Name, Length

if ($RunSelfTest) {
    Write-Host "[RA-X-2] Running end-to-end GGUF v3 Q4_0 CPU vs D3D12 GPU parity self-test..."
    & $cliOut --self-test
    if ($LASTEXITCODE -ne 0) { throw "RA-X-2 self-test failed (exit $LASTEXITCODE)." }
}
