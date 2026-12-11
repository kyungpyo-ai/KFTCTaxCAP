# tbiz 확인 마지막 단계 — 수집(통신 PC용). 실행: 2_수집.bat 더블클릭.
# 바탕화면에 KFTCTaxCAP_tbiz_<yyyyMMdd_HHmmss>.zip 하나를 만든다 — 이 파일만 개발 PC로 가져오면 된다.
# 담는 것(PRD §8 "다른 PC 실측 자료"): 앱 로그(최근 7일)·updater 로그, 원본 덤프(rtms_dump), %TEMP%\KFTCTaxCAP_update 설치 로그,
#   레지스트리 HKCU\Software\KFTC_VAN\KFTCTaxCAP 내보내기, 설치 폴더 목록·버전·SHA-256, OS·.NET·PC 정보, tbiz 443 연결 시험,
#   이 폴더(와 상위 폴더)의 rtms_test_* 결과, 한눈에 보는 요약.txt.
# 하나가 없거나 실패해도 멈추지 않고 요약.txt에 사유를 적는다. 관리자 권한 불필요(읽기만, 결과는 사용자 폴더에).

if ($PSVersionTable.PSVersion.Major -lt 5) {
    Write-Host "PowerShell $($PSVersionTable.PSVersion) — 이 스크립트는 PowerShell 5.1이 필요합니다(Windows 7은 WMF 5.1 설치)." -ForegroundColor Red
    exit 1
}
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_공통.ps1')

$startedAt = Get-Date
$stamp = $startedAt.ToString('yyyyMMdd_HHmmss')
$name = "KFTCTaxCAP_tbiz_$stamp"
$stage = Join-Path ([IO.Path]::GetTempPath()) $name
$desktop = [Environment]::GetFolderPath('Desktop')
if (-not $desktop -or -not (Test-Path -LiteralPath $desktop)) { $desktop = $PSScriptRoot }
$zipPath = Join-Path $desktop "$name.zip"
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

New-Item -ItemType Directory -Path $stage -Force | Out-Null

Write-Host ''
Write-Host '==================================================================' -ForegroundColor Cyan
Write-Host ' KFTCTaxCAP tbiz 확인 — 결과 수집' -ForegroundColor Cyan
Write-Host '==================================================================' -ForegroundColor Cyan

# 항목별 결과(요약.txt 앞부분 표)
$results = New-Object System.Collections.Generic.List[object]
function Invoke-Collect([string]$title, [scriptblock]$body) {
    Write-Host "- $title ... " -NoNewline
    try {
        $detail = & $body
        $text = if ($null -eq $detail) { '' } else { ($detail | ForEach-Object { [string]$_ }) -join ' / ' }
        $results.Add([pscustomobject]@{ Title = $title; Ok = $true; Detail = $text })
        Write-Host "완료 $text" -ForegroundColor Green
    } catch {
        $msg = $_.Exception.Message
        $results.Add([pscustomobject]@{ Title = $title; Ok = $false; Detail = $msg })
        Write-Host "실패 — $msg" -ForegroundColor Yellow
    }
}

# 앱이 쓰는 중인 로그도 읽을 수 있게 공유 모드로 복사한다(앱 로그 기록기는 FileShare.Read로 연다).
function Copy-Shared([string]$src, [string]$dst) {
    $dir = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $in = New-Object IO.FileStream($src, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {
        $out = New-Object IO.FileStream($dst, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $in.CopyTo($out) } finally { $out.Close() }
    } finally { $in.Close() }
    (Get-Item -LiteralPath $dst).LastWriteTime = (Get-Item -LiteralPath $src).LastWriteTime
}

# 사본 파일 안의 JWT 모양 토큰(eyJ…)을 앞 10자 + … 로 가린다(앱 로그 가리기와 같은 모양). 바꿨으면 $true. 원본은 건드리지 않는다.
function Protect-TokensInFile([string]$path) {
    $text = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)
    # 11자 이상만(이미 가린 "앞 10자 + …"는 그대로 둔다).
    $new = [regex]::Replace($text, 'eyJ[A-Za-z0-9_\-]{8}[A-Za-z0-9_\-\.]*', { param($m) $m.Value.Substring(0, 10) + '…' })
    if ($new -ceq $text) { return $false }
    [IO.File]::WriteAllText($path, $new, (New-Object System.Text.UTF8Encoding($false)))
    return $true
}

function Format-Size([long]$bytes) {
    if ($bytes -ge 1MB) { return ('{0:N1}MB' -f ($bytes / 1MB)) }
    if ($bytes -ge 1KB) { return ('{0:N1}KB' -f ($bytes / 1KB)) }
    return "${bytes}B"
}

# 폴더를 하위까지 복사(조건에 맞는 파일만). 복사한 개수·크기·실패를 돌려준다.
function Copy-Tree([string]$srcRoot, [string]$dstRoot, [scriptblock]$filter) {
    $copied = 0; $size = 0L; $failed = New-Object System.Collections.Generic.List[string]; $skipped = 0
    foreach ($f in Get-ChildItem -LiteralPath $srcRoot -Recurse -File -Force) {
        if ($filter -and -not (& $filter $f)) { $skipped++; continue }
        $rel = $f.FullName.Substring($srcRoot.TrimEnd('\').Length).TrimStart('\')
        try { Copy-Shared $f.FullName (Join-Path $dstRoot $rel); $copied++; $size += $f.Length }
        catch { $failed.Add("$rel — $($_.Exception.Message)") }
    }
    return [pscustomobject]@{ Copied = $copied; Size = $size; Skipped = $skipped; Failed = $failed }
}

$statusRows = $null
$conn = $null
$dumpIndex = New-Object System.Collections.Generic.List[string]
$updateLines = New-Object System.Collections.Generic.List[string]
$rtmsTestIndex = New-Object System.Collections.Generic.List[string]
$notes = New-Object System.Collections.Generic.List[string]

# ---- 1. 시스템 정보 ----
Invoke-Collect '시스템 정보(system.txt)' {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("실행 시각: $($startedAt.ToString('yyyy-MM-dd HH:mm:ss')) (표준 시간대 $([TimeZoneInfo]::Local.Id))")
    $lines.Add("PC 이름: $env:COMPUTERNAME")
    $lines.Add("사용자: $env:USERDOMAIN\$env:USERNAME")
    try {
        $os = Get-WmiObject Win32_OperatingSystem
        $lines.Add("OS: $($os.Caption) $($os.OSArchitecture) / 버전 $($os.Version) / 빌드 $($os.BuildNumber) / 서비스 팩 $($os.ServicePackMajorVersion)")
    } catch { $lines.Add("OS: (WMI 실패 — $($_.Exception.Message)) $([Environment]::OSVersion.VersionString)") }
    $rel = Get-NetFxRelease
    $lines.Add(".NET Framework: Release $rel ($(Get-NetFxName $rel))")
    $lines.Add("PowerShell: $($PSVersionTable.PSVersion) / 64비트 OS: $([Environment]::Is64BitOperatingSystem)")
    $lines.Add("스크립트 폴더: $PSScriptRoot")
    [IO.File]::WriteAllLines((Join-Path $stage 'system.txt'), $lines, $utf8Bom)
    $script:systemLines = $lines
    "OS·.NET·PC 이름"
}

# ---- 2. 앱 설정·업데이트 상태 ----
Invoke-Collect '앱 설정·업데이트 상태' {
    $script:statusRows = Get-StatusRows
    "$($statusRows.Count)개 항목"
}

# ---- 3. tbiz 443 연결 시험 ----
Write-Host '  (tbiz 연결 시험은 최대 15초 걸립니다)'
Invoke-Collect 'tbiz 443 연결 시험(tbiz_connection.txt)' {
    $script:conn = Test-TbizConnection
    [IO.File]::WriteAllLines((Join-Path $stage 'tbiz_connection.txt'), ([string[]]$conn.Lines + @('', "결과: $($conn.Summary)")), $utf8Bom)
    $conn.Summary
}

# ---- 3-1. 앱 실행 상태 · 결제 포트 8002 · 작업 스케줄러(추가 시험 2026-11-10) ----
Invoke-Collect '앱 실행·결제 포트 8002·작업 스케줄러(app_state.txt)' {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("시각: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
    $procs = @(Get-WmiObject Win32_Process -Filter "Name='KFTCTaxCAP.exe'" -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { $lines.Add('KFTCTaxCAP.exe: 실행 중 아님') }
    foreach ($p in $procs) {
        $start = try { [Management.ManagementDateTimeConverter]::ToDateTime($p.CreationDate).ToString('yyyy-MM-dd HH:mm:ss') } catch { '?' }
        $lines.Add("KFTCTaxCAP.exe: PID $($p.ProcessId), 시작 $start, 명령줄 $($p.CommandLine)")
    }
    $listen = @(netstat -ano -p TCP | Select-String -Pattern ':8002\s' | ForEach-Object { $_.Line.Trim() })
    if ($listen.Count -eq 0) { $lines.Add('포트 8002: 열린 소켓 없음') } else { $lines.Add('포트 8002:'); foreach ($l in $listen) { $lines.Add("  $l") } }
    $listenOk = @($listen | Where-Object { $_ -match 'LISTENING' }).Count -gt 0
    $lines.Add('')
    $lines.Add('작업 스케줄러(KFTCTaxCAP):')
    $task = @(schtasks /query /tn KFTCTaxCAP /v /fo LIST 2>&1 | ForEach-Object { "  $_" })
    foreach ($t in $task) { $lines.Add($t) }
    [IO.File]::WriteAllLines((Join-Path $stage 'app_state.txt'), $lines, $utf8Bom)
    $pidText = if ($procs.Count -gt 0) { "실행 중(PID $(($procs | ForEach-Object { $_.ProcessId }) -join ','))" } else { '실행 중 아님' }
    "$pidText, 8002 $(if ($listenOk) { 'LISTENING' } else { '열림 없음' })"
}

# ---- 4. 앱 로그(최근 7일) · updater 로그 ----
Invoke-Collect "앱 로그 최근 7일·updater 로그(logs\)" {
    if (-not (Test-Path -LiteralPath $LogDir)) { throw "로그 폴더 없음: $LogDir" }
    $since = (Get-Date).Date.AddDays(-6)
    $app = @(Get-ChildItem -LiteralPath $LogDir -File | Where-Object { $_.Name -match '^KFTCTaxCAP\d{6}\.log$' -and $_.LastWriteTime -ge $since })
    # 설치 화면 로그: Updater\KFTCUpdater<yyMMdd>.log(2026-12-07~ 하위 폴더) + 예전 빌드가 로그 폴더 바로 아래 남긴 KFTCUpdater<yyMMdd>.log·updater_<yyyyMMdd>.log
    $updDir = Join-Path $LogDir 'Updater'
    $upd = @(Get-ChildItem -LiteralPath $LogDir -File | Where-Object { $_.Name -match '^KFTCUpdater\d{6}\.log$' -or $_.Name -like 'updater_*.log' })
    if (Test-Path -LiteralPath $updDir) { $upd += @(Get-ChildItem -LiteralPath $updDir -File | Where-Object { $_.Name -match '^KFTCUpdater\d{6}\.log$' }) }
    $failed = 0; $maskedLogs = 0
    foreach ($f in ($app + $upd)) {
        try {
            $dst = Join-Path $stage ('logs\' + $f.Name)
            Copy-Shared $f.FullName $dst
            # 앱은 토큰을 가려서 쓰지만(PRD §8), 가리기 보강 전(2026-11-02 이전) 줄이 남아 있을 수 있어 사본에서 한 번 더 가린다.
            if (Protect-TokensInFile $dst) { $maskedLogs++ }
        } catch { $failed++; $notes.Add("로그 복사 실패: $($f.Name) — $($_.Exception.Message)") }
    }
    # 업데이트 분류(UPDATE) 줄만 따로 모은다 — 요약.txt 끝에 최근 줄을 싣는다.
    foreach ($f in ($app | Sort-Object Name)) {
        try {
            $p = Join-Path $stage ('logs\' + $f.Name)
            foreach ($line in [IO.File]::ReadAllLines($p, [Text.Encoding]::UTF8)) {
                if ($line -match '\] \[UPDATE\s*\] ') { $updateLines.Add($line) }
            }
        } catch { }
    }
    [IO.File]::WriteAllLines((Join-Path $stage 'logs\_UPDATE_lines.txt'), $updateLines, $utf8Bom)
    "앱 로그 $($app.Count)개, updater 로그 $($upd.Count)개, UPDATE 줄 $($updateLines.Count)개$(if ($maskedLogs) { ", 토큰 가린 파일 ${maskedLogs}개" })$(if ($failed) { ", 복사 실패 ${failed}개" })"
}

# ---- 5. 원본 덤프 ----
Invoke-Collect '원본 덤프(rtms_dump\)' {
    if (-not (Test-Path -LiteralPath $DumpDir)) { throw "덤프 폴더 없음: $DumpDir — 원본 덤프가 꺼져 있었거나(1_준비 실행 전), 배포본이거나, 앱이 아직 ①~④를 보내지 않았습니다" }
    $r = Copy-Tree $DumpDir (Join-Path $stage 'rtms_dump') $null
    foreach ($x in $r.Failed) { $notes.Add("덤프 복사 실패: $x") }
    # 파일마다 요청 줄·HTTP 상태·판별 결과를 한 줄로(요약.txt용)
    foreach ($f in Get-ChildItem -LiteralPath (Join-Path $stage 'rtms_dump') -Recurse -File -Filter '*.txt' -ErrorAction SilentlyContinue | Sort-Object FullName) {
        try {
            $t = [IO.File]::ReadAllLines($f.FullName, [Text.Encoding]::UTF8)
            $req = ''; $status = ''; $kind = ''; $code = ''; $detail = ''; $sec = ''
            foreach ($l in $t) {
                if ($l.StartsWith('## ')) { $sec = $l; continue }
                if ($sec -eq '## 요청' -and -not $req -and $l) { $req = $l }
                elseif ($sec -eq '## 응답' -and -not $status -and $l) { $status = $l }
                elseif ($sec -eq '## 판별 결과') {
                    if ($l -match '^종류:\s*(.*)$') { $kind = $Matches[1] }
                    elseif ($l -match '^respCode:\s*(.*)$') { $code = $Matches[1] }
                    elseif ($l -match '^상세:\s*(.*)$') { $detail = $Matches[1] }
                }
            }
            if ($req.Length -gt 110) { $req = $req.Substring(0, 110) + '…' }
            if ($detail.Length -gt 80) { $detail = $detail.Substring(0, 80) + '…' }
            $dumpIndex.Add("$($f.Directory.Name)\$($f.Name) | $req | $status | $kind respCode=$code$(if ($detail -and $detail -ne '-') { " 상세=$detail" })")
        } catch { $dumpIndex.Add("$($f.Name) | (읽기 실패 — $($_.Exception.Message))") }
    }
    "$($r.Copied)개($(Format-Size $r.Size))$(if ($r.Failed.Count) { ", 실패 $($r.Failed.Count)개" })"
}

# ---- 6. 설치 로그(%TEMP%\KFTCTaxCAP_update, exe 제외) ----
Invoke-Collect '설치 로그(temp_update\, exe 제외)' {
    if (-not (Test-Path -LiteralPath $UpdaterTempDir)) { throw "폴더 없음: $UpdaterTempDir — 업데이트 설치를 아직 하지 않았거나 이미 정리됨(정상일 수 있음)" }
    $r = Copy-Tree $UpdaterTempDir (Join-Path $stage 'temp_update') { param($f) $f.Extension -ne '.exe' -and $f.Extension -ne '.dll' -and $f.Length -le 20MB }
    foreach ($x in $r.Failed) { $notes.Add("설치 로그 복사 실패: $x") }
    "$($r.Copied)개($(Format-Size $r.Size)), 제외(exe·dll·20MB 초과) $($r.Skipped)개"
}

# ---- 7. 레지스트리 내보내기 ----
Invoke-Collect '레지스트리 내보내기(registry_KFTCTaxCAP.reg)' {
    $regFile = Join-Path $stage 'registry_KFTCTaxCAP.reg'
    $out = & reg.exe export "HKCU\$KftcSubKey" $regFile /y 2>&1
    if ($LASTEXITCODE -ne 0) { throw "reg export 실패(종료 코드 $LASTEXITCODE): $out" }
    "$(Format-Size (Get-Item -LiteralPath $regFile).Length)(메모장으로 열림)"
}

# ---- 8. 설치 폴더 목록·버전·SHA-256 ----
Invoke-Collect '설치 폴더 목록·버전·SHA-256(install_files.txt)' {
    $dir = Get-InstallDir
    if (-not (Test-Path -LiteralPath $dir)) { throw "설치 폴더 없음: $dir" }
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("설치 폴더: $dir")
    $lines.Add("상대 경로`t크기`t수정 시각`t파일 버전`t제품 버전`tSHA-256(exe·dll)")
    $n = 0
    foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Sort-Object FullName) {
        $rel = $f.FullName.Substring($dir.Length).TrimStart('\')
        $fv = ''; $pv = ''; $hash = ''
        if ($f.Extension -eq '.exe' -or $f.Extension -eq '.dll') {
            try { $fv = $f.VersionInfo.FileVersion; $pv = $f.VersionInfo.ProductVersion } catch { }
            try { $hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() } catch { $hash = "(실패 — $($_.Exception.Message))" }
        }
        $lines.Add("$rel`t$($f.Length)`t$($f.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))`t$fv`t$pv`t$hash")
        $n++
    }
    $exe = Join-Path $dir 'KFTCTaxCAP.exe'
    $lines.Add('')
    $lines.Add("KFTCTaxCAP.exe 빌드 종류: $(Get-BuildKindText (Get-BuildKind $exe))")
    # 업데이트 압축 해제 폴더(설치 파일이 있어 목록만)
    $lines.Add('')
    $lines.Add("업데이트 압축 해제 폴더(목록만): $LocalUpdateDir")
    if (Test-Path -LiteralPath $LocalUpdateDir) {
        foreach ($f in Get-ChildItem -LiteralPath $LocalUpdateDir -Recurse -File -Force) {
            $lines.Add("  $($f.FullName.Substring($LocalUpdateDir.Length).TrimStart('\'))`t$($f.Length)`t$($f.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))")
        }
    } else { $lines.Add('  (없음 — 완료 보고 뒤 정리됐거나 업데이트를 하지 않음)') }
    [IO.File]::WriteAllLines((Join-Path $stage 'install_files.txt'), $lines, $utf8Bom)
    "파일 ${n}개"
}

# ---- 9. rtms_test_* (이 폴더와 상위 폴더) ----
Invoke-Collect 'rtms_api_test 결과(rtms_test\)' {
    $sources = @($PSScriptRoot, (Split-Path -Parent $PSScriptRoot)) | Where-Object { $_ } | Select-Object -Unique
    $dirs = @()
    foreach ($s in $sources) { $dirs += @(Get-ChildItem -LiteralPath $s -Directory -Filter 'rtms_test_*' -ErrorAction SilentlyContinue) }
    if ($dirs.Count -eq 0) { throw "rtms_test_* 폴더 없음($($sources -join ', ')) — 절차서 2단계를 하지 않았으면 정상" }
    $total = 0; $masked = 0
    foreach ($d in $dirs) {
        $dst = Join-Path $stage ('rtms_test\' + $d.Name)
        $r = Copy-Tree $d.FullName $dst $null
        $total += $r.Copied
        foreach ($x in $r.Failed) { $notes.Add("rtms_test 복사 실패: $($d.Name)\$x") }
        # 이 결과 폴더에는 curl 재현용으로 토큰 원문이 들어 있다 → 사본에서만 앞 10자 + … 로 가린다(③ 파일 본문은 바이너리라 건드리지 않음).
        foreach ($f in Get-ChildItem -LiteralPath $dst -File -ErrorAction SilentlyContinue) {
            if ($f.Name -like '3_download_body.bin') { continue }
            try { if (Protect-TokensInFile $f.FullName) { $masked++ } } catch { }
        }
        # 요약용: 단계별 HTTP 상태와 respCode
        $steps = @()
        foreach ($h in Get-ChildItem -LiteralPath $dst -File -Filter '*_headers.txt' -ErrorAction SilentlyContinue | Sort-Object Name) {
            $prefix = $h.Name -replace '_headers\.txt$', ''
            $first = ([IO.File]::ReadAllLines($h.FullName, [Text.Encoding]::UTF8) | Select-Object -First 1)
            $ct = ([IO.File]::ReadAllLines($h.FullName, [Text.Encoding]::UTF8) | Where-Object { $_ -like 'Content-Type:*' } | Select-Object -First 1)
            $body = Join-Path $dst "${prefix}_body.bin"
            $code = ''
            if (Test-Path -LiteralPath $body) {
                $bt = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($body))
                $m = [regex]::Match($bt, '"respCode"\s*:\s*"?([0-9A-Za-z]{3})')
                if ($m.Success) { $code = $m.Groups[1].Value }
                else { $m = [regex]::Match($bt, 'name="respCode"[\s\S]{0,200}?\r?\n\r?\n([0-9]{3})'); if ($m.Success) { $code = $m.Groups[1].Value } }
            }
            $steps += "$prefix=$first$(if ($ct) { " ($ct)" }) respCode=$(if ($code) { $code } else { '-' })"
        }
        foreach ($e in Get-ChildItem -LiteralPath $dst -File -Filter '*_error.txt' -ErrorAction SilentlyContinue) { $steps += ($e.Name -replace '_error\.txt$', '') + '=응답 없음(오류 파일 참고)' }
        $args0 = Join-Path $dst '0_args.txt'
        $argText = if (Test-Path -LiteralPath $args0) { ' 인자: ' + (([IO.File]::ReadAllLines($args0, [Text.Encoding]::UTF8)) -join ' ') } else { ' 인자: 없음(기본값)' }
        $rtmsTestIndex.Add("$($d.Name)$argText")
        foreach ($s in $steps) { $rtmsTestIndex.Add("    $s") }
    }
    "폴더 $($dirs.Count)개, 파일 ${total}개, 토큰 가린 파일 ${masked}개"
}

# ---- 10. 요약.txt ----
$summary = New-Object System.Collections.Generic.List[string]
$summary.Add('KFTCTaxCAP tbiz 확인 결과 요약')
$summary.Add('==============================')
$summary.Add("실행 시각: $($startedAt.ToString('yyyy-MM-dd HH:mm:ss'))   PC: $env:COMPUTERNAME   사용자: $env:USERNAME")
if ($script:systemLines) { foreach ($l in $script:systemLines | Select-Object -Skip 3 -First 3) { $summary.Add($l) } }
$summary.Add('')
$summary.Add('[수집 항목]')
foreach ($r in $results) { $summary.Add("  $(if ($r.Ok) { '[완료]' } else { '[없음/실패]' }) $($r.Title) — $($r.Detail)") }
if ($notes.Count -gt 0) { $summary.Add(''); $summary.Add('[개별 실패]'); foreach ($n in $notes) { $summary.Add("  $n") } }
$summary.Add('')
$summary.Add('[앱 설정·업데이트 상태]')
if ($statusRows) {
    foreach ($r in $statusRows) {
        $mark = switch ($r.Level) { 'BAD' { '고칠 것' } 'WARN' { '주의' } 'OK' { '정상' } default { '참고' } }
        $summary.Add("  $(Format-Cell $r.Item 30) $(Format-Cell $mark 8) $($r.Value)$(if ($r.Note -and $r.Level -ne 'OK') { "  ← $($r.Note)" })")
    }
}
$summary.Add('')
$summary.Add('[tbiz 443 연결 시험]')
if ($conn) { foreach ($l in $conn.Lines) { $summary.Add("  $l") }; $summary.Add("  결과: $($conn.Summary)") } else { $summary.Add('  (시험하지 못함)') }
$summary.Add('')
$summary.Add("[원본 덤프 — 파일 $($dumpIndex.Count)개: 날짜\시각_API번호(1=① 토큰 2=② 버전 3=③ 다운로드 4=④ 완료) | 요청 | HTTP 상태 | 판별]")
if ($dumpIndex.Count -eq 0) { $summary.Add('  (없음)') } else { foreach ($l in $dumpIndex) { $summary.Add("  $l") } }
$summary.Add('')
$summary.Add('[rtms_api_test 결과]')
if ($rtmsTestIndex.Count -eq 0) { $summary.Add('  (없음)') } else { foreach ($l in $rtmsTestIndex) { $summary.Add("  $l") } }
$summary.Add('')
$summary.Add("[앱 로그 UPDATE 줄 — 최근 60줄(전체 $($updateLines.Count)줄은 logs\_UPDATE_lines.txt)]")
if ($updateLines.Count -eq 0) { $summary.Add('  (없음)') } else { foreach ($l in ($updateLines | Select-Object -Last 60)) { $summary.Add("  $l") } }
$summary.Add('')
$summary.Add('[zip 구성] 요약.txt, system.txt, tbiz_connection.txt, install_files.txt, registry_KFTCTaxCAP.reg, logs\, rtms_dump\, temp_update\, rtms_test\ (없는 항목은 위 [수집 항목]에 사유)')
$summary.Add('토큰: 앱 로그·원본 덤프는 앱이 가려서 쓰고, logs·rtms_test 사본은 이 스크립트가 한 번 더 가렸다(앞 10자 + …, ③ 다운로드 본문 바이너리는 제외).')
try { [IO.File]::WriteAllLines((Join-Path $stage '요약.txt'), $summary, $utf8Bom) } catch { Write-Host "요약.txt 쓰기 실패: $($_.Exception.Message)" -ForegroundColor Red }

# ---- 11. zip ----
$finalPath = $null
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression
    # 항목 이름 구분자는 '/'(zip 표준). PowerShell 5.1의 ZipFile.CreateFromDirectory는 역슬래시를 써서 일부 압축 프로그램이 폴더를 못 알아본다.
    $zs = New-Object IO.FileStream($zipPath, [IO.FileMode]::CreateNew)
    try {
        $za = New-Object IO.Compression.ZipArchive($zs, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($f in Get-ChildItem -LiteralPath $stage -Recurse -File -Force) {
                $entryName = $f.FullName.Substring($stage.TrimEnd([char]92).Length).TrimStart([char]92).Replace([string][char]92, '/')
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, $f.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $za.Dispose() }
    } finally { $zs.Dispose() }
    $finalPath = $zipPath
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
} catch {
    Write-Host "zip을 만들지 못했습니다: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "대신 이 폴더를 통째로 압축해 전달하세요: $stage" -ForegroundColor Red
    $finalPath = $stage
}

$okCount = @($results | Where-Object { $_.Ok }).Count
Write-Host ''
Write-Host "수집 항목 $($results.Count)개 중 ${okCount}개 완료(없거나 실패한 항목은 요약.txt에 사유)." -ForegroundColor Gray
Write-Host ''
Write-Host '##################################################################' -ForegroundColor Green
Write-Host '#' -ForegroundColor Green
Write-Host '#   이 파일을 전달하세요:' -ForegroundColor Green
Write-Host "#   $finalPath" -ForegroundColor White
Write-Host '#' -ForegroundColor Green
Write-Host '##################################################################' -ForegroundColor Green
Write-Host ''
