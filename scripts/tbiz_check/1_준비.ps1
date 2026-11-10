# tbiz 확인 1단계 — 준비(통신 PC용). 실행: 1_준비.bat 더블클릭.
# 하는 일: ① 원본 덤프 켜기(HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\RTMS_DUMP = "1")
#          ② 가짜 서버 주소(UPDATE\RTMS_BASE_URL)가 남아 있으면 값을 보여 주고 지우기
#          ③ 현재 설정·업데이트 상태·tbiz 443 연결을 표로 보여 주고, 고칠 것은 빨간 글자로 안내
# 근거: docs/app_update/PRD.md §8 "다른 PC 실측 자료", development_plan.md Phase 50 C21. 관리자 권한 불필요(HKCU만 바꿈).

if ($PSVersionTable.PSVersion.Major -lt 5) {
    Write-Host "PowerShell $($PSVersionTable.PSVersion) — 이 스크립트는 PowerShell 5.1이 필요합니다(Windows 7은 WMF 5.1 설치)." -ForegroundColor Red
    exit 1
}
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_공통.ps1')

Write-Host ''
Write-Host '==================================================================' -ForegroundColor Cyan
Write-Host ' KFTCTaxCAP tbiz 확인 — 1단계 준비' -ForegroundColor Cyan
Write-Host '==================================================================' -ForegroundColor Cyan
Write-Host "PC: $env:COMPUTERNAME   사용자: $env:USERNAME   시각: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
Write-Host ''

$problems = New-Object System.Collections.Generic.List[string]

# ---- ① 원본 덤프 켜기 ----
try {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($UpdateSubKey)
    try {
        $before = $key.GetValue('RTMS_DUMP', $null)
        $key.SetValue('RTMS_DUMP', '1', [Microsoft.Win32.RegistryValueKind]::String)
    } finally { $key.Close() }
    $beforeText = if ($null -eq $before) { '없음' } else { "`"$before`"" }
    Write-Host "[1] 원본 덤프 켜기: HKCU\$UpdateSubKey\RTMS_DUMP = `"1`" (이전 값: $beforeText)" -ForegroundColor Green
    Write-Host "    → 앱이 ①~④를 보낼 때마다 $DumpDir\<날짜>\ 에 요청·응답 원문이 남습니다(토큰은 가려짐)."
} catch {
    Write-Host "[1] 원본 덤프를 켜지 못했습니다: $($_.Exception.Message)" -ForegroundColor Red
    $problems.Add('원본 덤프 켜기 실패 — 이 창의 오류 문구를 캡처해 전달하세요.')
}

# ---- ② 가짜 서버 주소 지우기 ----
$baseRemoved = $false
try {
    $base = Get-KftcValue $UpdateSubKey 'RTMS_BASE_URL'
    if ($base) {
        Write-Host "[2] 가짜 서버 주소가 남아 있었습니다: RTMS_BASE_URL = $base" -ForegroundColor Yellow
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($UpdateSubKey, $true)
        try { $key.DeleteValue('RTMS_BASE_URL', $false) } finally { $key.Close() }
        $baseRemoved = $true
        Write-Host '    → 지웠습니다. 이제 앱은 VAN Mode에 따라 tbiz(또는 운영)로 접속합니다.' -ForegroundColor Green
    } else {
        Write-Host '[2] 가짜 서버 주소(RTMS_BASE_URL): 없음 — 그대로 둡니다.' -ForegroundColor Green
    }
} catch {
    Write-Host "[2] RTMS_BASE_URL을 확인·삭제하지 못했습니다: $($_.Exception.Message)" -ForegroundColor Red
    $problems.Add('RTMS_BASE_URL 삭제 실패 — 레지스트리 편집기에서 HKCU\' + $UpdateSubKey + '\RTMS_BASE_URL을 지우세요.')
}

# ---- ③ 현재 상태 표 ----
Write-Host ''
Write-Host '[3] 현재 상태'
$rows = Get-StatusRows
Write-Host '    tbiz 443 연결을 시험하는 중입니다(최대 15초)...'
$conn = Test-TbizConnection
$rows.Add((New-Row "tbiz 443 연결" $conn.Summary $(if ($conn.Ok) { 'OK' } else { 'BAD' }) `
    $(if ($conn.Ok) { '' } else { "이 PC에서 ${TbizHost}:443에 연결되지 않습니다. 네트워크·방화벽·접속 허용 IP를 확인하세요(자세한 내용은 아래)." })))
Write-StatusTable $rows

Write-Host ''
Write-Host '    tbiz 연결 시험 자세히:' -ForegroundColor DarkGray
foreach ($l in $conn.Lines) { Write-Host "      $l" -ForegroundColor DarkGray }

foreach ($r in $rows) {
    if ($r.Level -eq 'BAD' -and $r.Note) { $problems.Add("$($r.Item): $($r.Note)") }
}
$running = @(Get-Process -Name 'KFTCTaxCAP' -ErrorAction SilentlyContinue).Count -gt 0
$notes = New-Object System.Collections.Generic.List[string]
if ($baseRemoved -and $running) { $notes.Add('앱이 실행 중입니다. 가짜 서버 주소를 지웠으므로 앱을 트레이에서 종료한 뒤 다시 실행하세요.') }
foreach ($r in $rows) { if ($r.Level -eq 'WARN' -and $r.Note) { $notes.Add("$($r.Item): $($r.Note)") } }

Write-Host ''
if ($problems.Count -gt 0) {
    Write-Host '------------------------------------------------------------------' -ForegroundColor Red
    Write-Host " 고칠 것 $($problems.Count)개 — 고친 뒤 1_준비.bat을 다시 실행하세요" -ForegroundColor Red
    Write-Host '------------------------------------------------------------------' -ForegroundColor Red
    $i = 1
    foreach ($p in $problems) { Write-Host " $i. $p" -ForegroundColor Red; $i++ }
} else {
    Write-Host '------------------------------------------------------------------' -ForegroundColor Green
    Write-Host ' 준비 완료 — 절차서 2단계(스크립트 확인)로 넘어가세요.' -ForegroundColor Green
    Write-Host '------------------------------------------------------------------' -ForegroundColor Green
}
foreach ($n in $notes) { Write-Host " 주의: $n" -ForegroundColor Yellow }
Write-Host ''
