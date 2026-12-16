# Build wrapped KoreanLauncher.exe for one profile.
# usage: .\build.ps1 -Profile steam|gog
# core\<profile>\KoreanLauncher.exe = 기존(v1.00) 한글 런처. 새 런처는 이것을 리소스로 품고 그대로 실행한다.
param([Parameter(Mandatory = $true)][ValidateSet('steam', 'gog')][string]$Profile)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$core = Join-Path $here "core\$Profile\KoreanLauncher.exe"
if (-not (Test-Path -LiteralPath $core)) { throw "core launcher missing: $core" }
$j = Get-Content -LiteralPath (Join-Path $here 'field15w_patch.json') -Raw -Encoding utf8 | ConvertFrom-Json
$src = [IO.File]::ReadAllText((Join-Path $here 'KoreanLauncherWrap.cs'), [Text.Encoding]::UTF8)
$rel = ($j.cave.relocs | ForEach-Object {
    $t = if ($null -ne $_.target_rva) { $_.target_rva } else { -1 }
    "{ $($_.offset), $($_.next_offset), $t }" }) -join ', '
$p = $j.patches[0]
$src = $src.Replace('/*IMAGE_SIZE*/0', [string]$j.image_size).Replace('/*SITE_RVA*/0', [string]$p.rva)
$src = $src.Replace('/*EXPECTED*/', $p.expected).Replace('/*CODE_HEX*/', $j.cave.code_hex)
$src = $src.Replace('/*RELOCS*/null', "new int[,] { $rel }")
$src = $src.Replace('/*ANCHOR_RVA*/null', 'new int[] { ' + (($j.anchors | ForEach-Object { $_.rva }) -join ', ') + ' }')
$src = $src.Replace('/*ANCHOR_BYTES*/null', 'new byte[][] { ' + (($j.anchors | ForEach-Object { 'Hex("' + $_.expected + '")' }) -join ', ') + ' }')
if ($src -match '/\*[A-Z_]+\*/') { throw 'placeholder left' }
$out = Join-Path $here "out\$Profile"
New-Item -ItemType Directory -Force $out | Out-Null
$gen = Join-Path $out 'KoreanLauncherWrap.gen.cs'
[IO.File]::WriteAllText($gen, $src, (New-Object Text.UTF8Encoding $false))
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$out\KoreanLauncher.exe" "/resource:$core,KoreanLauncher.Core" $gen
if ($LASTEXITCODE -ne 0) { throw "csc failed $LASTEXITCODE" }
Get-Item "$out\KoreanLauncher.exe" | Select-Object FullName, Length
(Get-FileHash "$out\KoreanLauncher.exe").Hash
