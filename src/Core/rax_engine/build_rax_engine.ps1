<#
.SYNOPSIS
    Builds RA-X-2.2 native GGUF transformer engine:
      - Compiles official GGUF Q4_0 / Q5_0 / Q8_0 / Q4_K / Q6_K x Q8_0 DP4A shaders (cs_6_4) via DXC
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

Write-Host "[RA-X-3.0] Compiling official GGUF DP4A & Full-GPU pipeline shaders (cs_6_4)..."
$shaders = @(
    @{ File = "rax_gguf_q4_0_gemv_sm64.hlsl"; Var = "g_rax_gguf_q4_0_gemv_sm64_dxil"; Out = "rax_gguf_q4_0_gemv_sm64_dxil.h" },
    @{ File = "rax_gguf_q5_0_gemv_sm64.hlsl"; Var = "g_rax_gguf_q5_0_gemv_sm64_dxil"; Out = "rax_gguf_q5_0_gemv_sm64_dxil.h" },
    @{ File = "rax_gguf_q8_0_gemv_sm64.hlsl"; Var = "g_rax_gguf_q8_0_gemv_sm64_dxil"; Out = "rax_gguf_q8_0_gemv_sm64_dxil.h" },
    @{ File = "rax_gguf_q4_k_gemv_sm64.hlsl"; Var = "g_rax_gguf_q4_k_gemv_sm64_dxil"; Out = "rax_gguf_q4_k_gemv_sm64_dxil.h" },
    @{ File = "rax_gguf_q6_k_gemv_sm64.hlsl"; Var = "g_rax_gguf_q6_k_gemv_sm64_dxil"; Out = "rax_gguf_q6_k_gemv_sm64_dxil.h" },
    @{ File = "rax_rmsnorm_q8_sm64.hlsl";     Var = "g_rax_rmsnorm_q8_sm64_dxil";     Out = "rax_rmsnorm_q8_sm64_dxil.h" },
    @{ File = "rax_rope_kv_sm64.hlsl";        Var = "g_rax_rope_kv_sm64_dxil";        Out = "rax_rope_kv_sm64_dxil.h" },
    @{ File = "rax_gqa_attn_sm64.hlsl";       Var = "g_rax_gqa_attn_sm64_dxil";       Out = "rax_gqa_attn_sm64_dxil.h" },
    @{ File = "rax_quant_swiglu_q8_sm64.hlsl";Var = "g_rax_quant_swiglu_q8_sm64_dxil";Out = "rax_quant_swiglu_q8_sm64_dxil.h" },
    @{ File = "rax_residual_add_sm64.hlsl";   Var = "g_rax_residual_add_sm64_dxil";   Out = "rax_residual_add_sm64_dxil.h" },
    @{ File = "rax_argmax_sm64.hlsl";         Var = "g_rax_argmax_sm64_dxil";         Out = "rax_argmax_sm64_dxil.h" }
)
foreach ($s in $shaders) {
    & $dxc -T cs_6_4 -E main -O3 -Vn $s.Var `
        -Fh (Join-Path $GenDir $s.Out) `
        (Join-Path $ShadersDir $s.File)
    if ($LASTEXITCODE -ne 0) { throw "DXC shader compilation failed for $($s.File)." }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -property installationPath
$vcvarsall = Join-Path $vsPath "VC\Auxiliary\Build\vcvarsall.bat"
if (-not (Test-Path $vcvarsall)) { throw "vcvarsall.bat not found." }

$cppSrc = Join-Path $Root "src\rax_engine.cpp"
$dllOut = Join-Path $TargetDir "rax_engine.dll"
$cliOut = Join-Path $TargetDir "rax_engine_cli.exe"

Write-Host "[RA-X-2.2] Building strict UWP AppContainer rax_engine.dll (x64 uwp CRT)..."
$cmdUwp = "`"$vcvarsall`" x64 uwp >nul && " +
          "cl /nologo /std:c++17 /O2 /MD /EHsc /W3 /DWINAPI_FAMILY=WINAPI_FAMILY_APP /LD " +
          "/Fo`"$ObjDir\dll_uwp.obj`" `"$cppSrc`" /Fe`"$dllOut`" " +
          "/link /APPCONTAINER /NODEFAULTLIB:kernel32.lib /NODEFAULTLIB:ole32.lib WindowsApp.lib d3d12.lib dxgi.lib"
cmd.exe /c $cmdUwp
if ($LASTEXITCODE -ne 0) { throw "MSVC UWP DLL compilation failed." }

Write-Host "[RA-X-2.2] Building desktop rax_engine_cli.exe (x64)..."
$cmdCli = "`"$vcvarsall`" x64 >nul && " +
          "cl /nologo /std:c++17 /O2 /MT /EHsc /W3 /DRAX_ENGINE_CLI " +
          "/Fo`"$ObjDir\cli.obj`" `"$cppSrc`" /Fe`"$cliOut`" /link d3d12.lib dxgi.lib"
cmd.exe /c $cmdCli
if ($LASTEXITCODE -ne 0) { throw "MSVC CLI compilation failed." }

Get-Item $dllOut, $cliOut | Format-Table Name, Length

if ($RunSelfTest) {
    Write-Host "[RA-X-2.2] Running end-to-end GGUF v3 hybrid quantization CPU vs D3D12 DP4A parity self-test..."
    & $cliOut --self-test
    if ($LASTEXITCODE -ne 0) { throw "RA-X-2.2 self-test failed (exit $LASTEXITCODE)." }
}
