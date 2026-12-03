param([Parameter(Mandatory=$true)][string]$JournalPath)
$ErrorActionPreference='Stop'
$GameRoot='F:\Steam\steamapps\common\FINAL FANTASY VII Steam Edition'
$BackupParent=[IO.Path]::GetFullPath((Join-Path $GameRoot 'KoreanPatch2026Independent\IndependentRewardBackup'))
$JournalPath=[IO.Path]::GetFullPath($JournalPath)
if (-not $JournalPath.StartsWith($BackupParent+'\',[StringComparison]::OrdinalIgnoreCase)) { throw '복원 기록 경로 오류' }
$Journal=Get-Content -LiteralPath $JournalPath -Raw | ConvertFrom-Json
if ($Journal.format -ne 1 -or $Journal.game_root -ne $GameRoot) { throw '복원 기록 대상 오류' }
if (Get-Process -Name FFVII,KoreanLauncher,FFVII_LAUNCHER -ErrorAction SilentlyContinue) { throw '게임과 한글 런처를 모두 종료한 뒤 복원하세요.' }
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Restored($File,[string]$Destination) {
    if ($null -eq $File.before_sha256) { return -not (Test-Path -LiteralPath $Destination) }
    return (Test-Path -LiteralPath $Destination) -and (Hash $Destination) -eq $File.before_sha256
}
foreach ($File in $Journal.files) {
    $Destination=[IO.Path]::GetFullPath((Join-Path $GameRoot $File.target))
    if (-not $Destination.StartsWith($GameRoot+'\',[StringComparison]::OrdinalIgnoreCase)) { throw '복원 대상 경로 오류' }
    if (Restored $File $Destination) { continue }
    if (-not (Test-Path -LiteralPath $Destination) -or (Hash $Destination) -ne $File.after_sha256) { throw "적용 이후 파일이 변경되었습니다: $($File.target)" }
    if ($null -ne $File.backup) {
        $Saved=[IO.Path]::GetFullPath($File.backup)
        if (-not $Saved.StartsWith($BackupParent+'\',[StringComparison]::OrdinalIgnoreCase) -or (Hash $Saved) -ne $File.before_sha256) { throw '백업 검증 실패' }
    }
}
foreach ($File in $Journal.files) {
    $Destination=[IO.Path]::GetFullPath((Join-Path $GameRoot $File.target))
    if (Restored $File $Destination) { continue }
    if ($null -ne $File.backup) {
        Copy-Item -LiteralPath $File.backup -Destination $Destination -Force
        if ((Hash $Destination) -ne $File.before_sha256) { throw '복원 검증 실패' }
    } else { Remove-Item -LiteralPath $Destination }
}
Write-Output '추가 기능을 적용하기 전 상태로 복원했습니다. 기존 백업은 보존했습니다.'
