# tbiz 확인 스크립트 공통 함수 — 1_준비.ps1·2_수집.ps1이 점 소싱(. )으로 불러 쓴다. 직접 실행하는 파일이 아니다.
# 근거: docs/app_update/PRD.md §8 "다른 PC 실측 자료", docs/app_update/development_plan.md Phase 50 C21.
# PowerShell 5.1 기본 기능만 쓴다(관리자 권한 불필요 — HKCU와 사용자 폴더만 읽고 쓴다).

# ---- 레지스트리 위치(앱 코드와 같은 이름) ----
#   TCP\VAN_MODE·KIOSK_ID, SERIALPORT\AUTO_UPDATE        — Services/Settings/ShopSettingsService.cs
#   UPDATE\PENDING_VER·PENDING_AT·INSTALL_RESULT          — Services/Update/UpdatePendingStore.cs
#   UPDATE\RTMS_BASE_URL                                  — Services/Update/RtmsEndpoint.cs(개발용 빌드만 읽음)
#   UPDATE\RTMS_DUMP                                      — Services/Update/RtmsDump.cs(개발용 빌드만 읽음, "1"이면 켜짐)
$script:KftcSubKey   = 'Software\KFTC_VAN\KFTCTaxCAP'
$script:TcpSubKey    = $KftcSubKey + '\TCP'
$script:SerialSubKey = $KftcSubKey + '\SERIALPORT'
$script:UpdateSubKey = $KftcSubKey + '\UPDATE'

$script:TbizHost = 'tbiz.kftcvan.or.kr'
$script:LogDir   = 'C:\KFTC_PosAgent\KFTCTaxLog'          # Services/Diagnostics/LogPaths.cs LogDirectory
$script:DumpDir  = Join-Path $LogDir 'rtms_dump'           # Services/Update/RtmsDump.cs DefaultDirectory
$script:UpdaterTempDir = Join-Path ([IO.Path]::GetTempPath()) 'KFTCTaxCAP_update'   # UpdaterHandoff.DefaultTempRoot(설치 로그 install_<버전>.log)
$script:LocalUpdateDir = Join-Path $env:LOCALAPPDATA 'KFTCTaxCAP\update'           # UpdatePackageExtractor.DefaultBaseDirectory

# HKCU 값 하나(문자열로). 키나 값이 없으면 $null.
function Get-KftcValue([string]$subKey, [string]$name) {
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey)
    if ($null -eq $k) { return $null }
    try {
        $v = $k.GetValue($name, $null)
        if ($null -eq $v) { return $null }
        return [string]$v
    } finally { $k.Close() }
}

# 설치 폴더 — 설치 스크립트 DefaultDirName={pf32}\KFTCTaxCAP(installer/KFTCTaxCAP_Setup.iss). 64비트 Windows는 Program Files (x86).
function Get-InstallDir {
    $pf32 = ${env:ProgramFiles(x86)}
    if (-not $pf32) { $pf32 = $env:ProgramFiles }   # 32비트 Windows
    return (Join-Path $pf32 'KFTCTaxCAP')
}

# 빌드 종류 — 원본 덤프가 들어간 개발용 빌드 exe에만 값 이름 RTMS_DUMP(UTF-16 문자열)가 있다(배포본은 그 코드 자체가 없음, PRD §8).
#   .NET exe의 UTF-16 문자열은 홀수 바이트 위치에서 시작할 수도 있어 두 정렬을 모두 찾는다(2026-11-09 — 짝수만 찾아 개발용을 잘못 판정한 결함 수정).
#   'Dump'    개발용 + 원본 덤프 있음(Phase 50 이후) — 이 절차에 맞음
#   'NoDump'  원본 덤프 없는 빌드(배포본 또는 Phase 50 이전 개발용 — 둘은 문자열로 확실히 가를 수 없어 나누지 않음)
#   $null     파일 없음·읽기 실패
function Test-Utf16Contains([byte[]]$bytes, [string]$needle) {
    foreach ($offset in 0, 1) {
        if ($bytes.Length -le $offset) { continue }
        $text = [Text.Encoding]::Unicode.GetString($bytes, $offset, $bytes.Length - $offset)
        if ($text.IndexOf($needle, [StringComparison]::Ordinal) -ge 0) { return $true }
    }
    return $false
}

function Get-BuildKind([string]$exePath) {
    if (-not (Test-Path -LiteralPath $exePath)) { return $null }
    try {
        $bytes = [IO.File]::ReadAllBytes($exePath)
        if (Test-Utf16Contains $bytes ('RTMS_' + 'DUMP')) { return 'Dump' }
        return 'NoDump'
    } catch { return $null }
}

function Get-BuildKindText($kind) {
    switch ($kind) {
        'Dump' { return '개발용 빌드(원본 덤프 있음)' }
        'NoDump' { return '원본 덤프 없는 빌드(배포본 또는 이전 개발용)' }
        default { return '확인 불가' }
    }
}

# .NET Framework 4.x Release 값(528040 이상 = 4.8). 없으면 $null.
function Get-NetFxRelease {
    try {
        $k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full')
        if ($null -eq $k) { return $null }
        try { return $k.GetValue('Release', $null) } finally { $k.Close() }
    } catch { return $null }
}

function Get-NetFxName($release) {
    if ($null -eq $release) { return '4.x 없음' }
    $r = [int]$release
    if ($r -ge 533320) { return '4.8.1 이상' }
    if ($r -ge 528040) { return '4.8' }
    if ($r -ge 461808) { return '4.7.2' }
    if ($r -ge 461308) { return '4.7.1' }
    if ($r -ge 460798) { return '4.7' }
    if ($r -ge 394802) { return '4.6.2' }
    return '4.6.1 이하'
}

# ④ term_unique_no — 키오스크 고유번호 숫자 12자리의 앞 10자리 + 12번째 자리(PRD §3.5). 12자리 숫자가 아니면 $null.
function Get-TermUniqueNo([string]$kioskId) {
    if ($null -eq $kioskId) { return $null }
    $t = $kioskId.Trim()
    if ($t -notmatch '^[0-9]{12}$') { return $null }
    return $t.Substring(0, 10) + $t.Substring(11, 1)
}

# tbiz 443 연결 시험 — DNS → TCP(5초) → TLS 1.2 핸드셰이크(10초). 토큰 발급 같은 API 호출은 하지 않는다.
# 결과: Ok(bool), Summary(한 줄), Lines(자세히)
function Test-TbizConnection([string]$hostName = $TbizHost, [int]$port = 443) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("대상: ${hostName}:$port   시각: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
    $ok = $false
    $summary = ''
    $tcp = $null
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $addrs = [Net.Dns]::GetHostAddresses($hostName)
        $lines.Add("DNS: " + (($addrs | ForEach-Object { $_.ToString() }) -join ', ') + "  ($($sw.ElapsedMilliseconds)ms)")
    } catch {
        $msg = $_.Exception.Message
        if ($_.Exception.InnerException) { $msg = $_.Exception.InnerException.Message }
        $lines.Add("DNS: 실패 — $msg")
        return [pscustomobject]@{ Ok = $false; Summary = 'DNS 실패(이름을 찾지 못함)'; Lines = $lines }
    }
    try {
        $tcp = New-Object Net.Sockets.TcpClient
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $ar = $tcp.BeginConnect($hostName, $port, $null, $null)
        if (-not $ar.AsyncWaitHandle.WaitOne(5000)) {
            $lines.Add("TCP: 5초 안에 연결되지 않음(방화벽·접속 허용 IP 확인)")
            return [pscustomobject]@{ Ok = $false; Summary = 'TCP 443 연결 시간 초과(5초)'; Lines = $lines }
        }
        $tcp.EndConnect($ar)
        $lines.Add("TCP: 연결됨($($sw.ElapsedMilliseconds)ms, 상대 $($tcp.Client.RemoteEndPoint))")

        $script:__certInfo = $null
        $callback = [Net.Security.RemoteCertificateValidationCallback] {
            param($sender, $cert, $chain, $errors)
            $script:__certInfo = [pscustomobject]@{ Subject = $cert.Subject; Issuer = $cert.Issuer; NotAfter = $cert.GetExpirationDateString(); Errors = [string]$errors }
            return $true   # 진단용 — 인증서 문제도 끝까지 보고 아래에 그대로 적는다
        }
        $ssl = New-Object Net.Security.SslStream($tcp.GetStream(), $false, $callback)
        $ssl.ReadTimeout = 10000; $ssl.WriteTimeout = 10000
        try {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $ssl.AuthenticateAsClient($hostName, $null, [Security.Authentication.SslProtocols]::Tls12, $false)
            $lines.Add("TLS: $($ssl.SslProtocol) 성공($($sw.ElapsedMilliseconds)ms), 암호 $($ssl.CipherAlgorithm)/$($ssl.HashAlgorithm)/$($ssl.KeyExchangeAlgorithm)")
            if ($script:__certInfo) {
                $lines.Add("인증서: $($script:__certInfo.Subject) / 발급 $($script:__certInfo.Issuer) / 만료 $($script:__certInfo.NotAfter) / 검증 $($script:__certInfo.Errors)")
            }
            $certOk = (-not $script:__certInfo) -or ($script:__certInfo.Errors -eq 'None')
            $ok = $certOk
            $summary = if ($certOk) { 'TLS 1.2 연결 성공' } else { "TLS 1.2 연결됨, 인증서 검증 문제($($script:__certInfo.Errors))" }
        } catch {
            $msg = $_.Exception.Message
            if ($_.Exception.InnerException) { $msg += ' / ' + $_.Exception.InnerException.Message }
            $lines.Add("TLS: 1.2 핸드셰이크 실패 — $msg")
            $summary = 'TCP는 연결, TLS 1.2 핸드셰이크 실패(Win7이면 암호 스위트 확인 — PRD §10 S8)'
        } finally { $ssl.Dispose() }
    } catch {
        $msg = $_.Exception.Message
        if ($_.Exception.InnerException) { $msg += ' / ' + $_.Exception.InnerException.Message }
        $lines.Add("TCP: 실패 — $msg")
        $summary = 'TCP 443 연결 실패'
    } finally {
        if ($tcp) { $tcp.Close() }
    }
    return [pscustomobject]@{ Ok = $ok; Summary = $summary; Lines = $lines }
}

# ---- 콘솔 표(한글은 2칸으로 계산해 줄을 맞춘다) ----
function Get-DisplayWidth([string]$s) {
    $w = 0
    foreach ($ch in $s.ToCharArray()) {
        $c = [int]$ch
        if (($c -ge 0x1100 -and $c -le 0x115F) -or ($c -ge 0x2E80 -and $c -le 0xA4CF) -or ($c -ge 0xAC00 -and $c -le 0xD7A3) -or
            ($c -ge 0xF900 -and $c -le 0xFAFF) -or ($c -ge 0xFF00 -and $c -le 0xFF60) -or ($c -ge 0xFFE0 -and $c -le 0xFFE6)) { $w += 2 } else { $w += 1 }
    }
    return $w
}

function Format-Cell([string]$s, [int]$width) {
    if ($null -eq $s) { $s = '' }
    $pad = $width - (Get-DisplayWidth $s)
    if ($pad -lt 0) { $pad = 0 }
    return $s + (' ' * $pad)
}

# $rows: Item·Value·Note·Level(OK/INFO/WARN/BAD) 객체 목록. BAD = 빨강, WARN = 노랑, OK = 초록.
function Write-StatusTable($rows) {
    $w1 = 4; $w2 = 2
    foreach ($r in $rows) {
        $w1 = [Math]::Max($w1, (Get-DisplayWidth $r.Item))
        $w2 = [Math]::Max($w2, [Math]::Min(46, (Get-DisplayWidth $r.Value)))
    }
    $line = '+' + ('-' * ($w1 + 2)) + '+' + ('-' * ($w2 + 2)) + '+' + ('-' * 8) + '+'
    Write-Host $line
    Write-Host ('| ' + (Format-Cell '항목' $w1) + ' | ' + (Format-Cell '값' $w2) + ' | 판정   |')
    Write-Host $line
    foreach ($r in $rows) {
        $color = switch ($r.Level) { 'BAD' { 'Red' } 'WARN' { 'Yellow' } 'OK' { 'Green' } default { 'Gray' } }
        $mark = switch ($r.Level) { 'BAD' { '고칠 것' } 'WARN' { '주의' } 'OK' { '정상' } default { '참고' } }
        $value = [string]$r.Value
        if ((Get-DisplayWidth $value) -gt 46) { $value = $value.Substring(0, [Math]::Min($value.Length, 40)) + '…' }
        Write-Host ('| ' + (Format-Cell $r.Item $w1) + ' | ' + (Format-Cell $value $w2) + ' | ') -NoNewline
        Write-Host (Format-Cell $mark 6) -ForegroundColor $color -NoNewline
        Write-Host ' |'
    }
    Write-Host $line
}

function New-Row([string]$item, [string]$value, [string]$level, [string]$note) {
    return [pscustomobject]@{ Item = $item; Value = $value; Level = $level; Note = $note }
}

# 앱 설정·업데이트 상태 행 목록(1_준비·2_수집 공통).
function Get-StatusRows {
    $rows = New-Object System.Collections.Generic.List[object]

    $van = Get-KftcValue $TcpSubKey 'VAN_MODE'
    if ($van -eq 'OT' -or $van -eq 'IT') {
        $rows.Add((New-Row 'VAN Mode' "$van → tbiz(https://$TbizHost)" 'OK' ''))
    } elseif ($van -eq 'R') {
        $rows.Add((New-Row 'VAN Mode' 'R → 운영 서버(biz)' 'BAD' '가맹점 설정에서 VAN Mode를 OT 또는 IT로 바꾸고 저장하세요(R이면 운영 서버로 접속합니다).'))
    } else {
        $shown = if ($null -eq $van) { '(값 없음)' } else { "'$van'" }
        $rows.Add((New-Row 'VAN Mode' "$shown → 앱은 운영(R)으로 처리" 'BAD' '앱을 열어 가맹점 설정에서 VAN Mode를 OT 또는 IT로 저장하세요.'))
    }

    $kiosk = Get-KftcValue $TcpSubKey 'KIOSK_ID'
    $tun = Get-TermUniqueNo $kiosk
    if ($tun) {
        $rows.Add((New-Row '키오스크 고유번호' "$($kiosk.Trim()) (④ term_unique_no=$tun)" 'OK' ''))
    } else {
        $shown = if ([string]::IsNullOrEmpty($kiosk)) { '(값 없음)' } else { "'$kiosk' ($($kiosk.Length)자)" }
        $rows.Add((New-Row '키오스크 고유번호' $shown 'BAD' '가맹점 설정에서 키오스크 고유번호를 숫자 12자리(세무서 사업자번호 10 + 일련번호 2)로 저장하세요. 12자리가 아니면 업데이트를 시작하지 않습니다.'))
    }

    $au = Get-KftcValue $SerialSubKey 'AUTO_UPDATE'
    $auText = if ($null -eq $au -or $au -eq '0') { 'ON' } else { 'OFF' }   # 반전 인코딩: "0" = ON, 값 없음 = ON(2026-11-12 기본값 ON), 그 밖 = OFF
    $auRaw = if ($null -eq $au) { '값 없음' } else { "값 `"$au`"" }
    $rows.Add((New-Row '자동 업데이트' "$auText ($auRaw)" 'INFO' ''))

    $installDir = Get-InstallDir
    $exe = Join-Path $installDir 'KFTCTaxCAP.exe'
    if (Test-Path -LiteralPath $exe) {
        $vi = (Get-Item -LiteralPath $exe).VersionInfo
        $kind = Get-BuildKind $exe
        $value = "$($vi.ProductVersion) ($(Get-BuildKindText $kind))"
        if ($kind -eq 'NoDump') {
            $rows.Add((New-Row '설치된 버전' $value 'BAD' '원본 덤프가 없는 빌드입니다. 이번에 받은 개발용 설치 파일(KFTCTaxCAP_Setup_x.y.z_dev.exe)로 다시 설치하세요.'))
        } elseif ($kind -eq 'Dump') {
            $rows.Add((New-Row '설치된 버전' $value 'OK' ''))
        } else {
            $rows.Add((New-Row '설치된 버전' $value 'WARN' 'exe를 읽지 못해 빌드 종류를 확인하지 못했습니다.'))
        }
    } else {
        $rows.Add((New-Row '설치된 버전' "(없음: $exe)" 'BAD' '개발용 설치 파일(KFTCTaxCAP_Setup_x.y.z_dev.exe)로 설치하세요.'))
    }

    $pv = Get-KftcValue $UpdateSubKey 'PENDING_VER'
    $pa = Get-KftcValue $UpdateSubKey 'PENDING_AT'
    $ir = Get-KftcValue $UpdateSubKey 'INSTALL_RESULT'
    if ($pv) {
        $rows.Add((New-Row '완료 보고 대기' "PENDING_VER=$pv, PENDING_AT=$pa" 'WARN' '④ 완료 보고가 아직 성공하지 않았습니다. 앱이 켜져 있으면 백그라운드로 다시 보냅니다(1분→5분→30분→1시간).'))
    } else {
        $rows.Add((New-Row '완료 보고 대기' '(없음)' 'INFO' ''))
    }
    $irText = if ($ir) { $ir } else { '(없음)' }
    $rows.Add((New-Row '설치 결과 기록' $irText 'INFO' ''))

    $dump = Get-KftcValue $UpdateSubKey 'RTMS_DUMP'
    if ($dump -and $dump.Trim() -eq '1') {
        $rows.Add((New-Row '원본 덤프(RTMS_DUMP)' '1 (켜짐)' 'OK' ''))
    } else {
        $shown = if ($null -eq $dump) { '(값 없음)' } else { "'$dump'" }
        $rows.Add((New-Row '원본 덤프(RTMS_DUMP)' "$shown (꺼짐)" 'BAD' '1_준비.bat을 다시 실행하세요.'))
    }

    $base = Get-KftcValue $UpdateSubKey 'RTMS_BASE_URL'
    if ($base) {
        $rows.Add((New-Row '가짜 서버 주소(RTMS_BASE_URL)' $base 'BAD' '이 값이 있으면 tbiz가 아니라 이 주소로 접속합니다. 1_준비.bat이 지웁니다.'))
    } else {
        $rows.Add((New-Row '가짜 서버 주소(RTMS_BASE_URL)' '(없음)' 'OK' ''))
    }

    $rel = Get-NetFxRelease
    $fxLevel = if ($null -ne $rel -and [int]$rel -ge 528040) { 'OK' } else { 'BAD' }
    $rows.Add((New-Row '.NET Framework' "$(Get-NetFxName $rel) (Release $rel)" $fxLevel $(if ($fxLevel -eq 'BAD') { '.NET Framework 4.8을 설치하세요.' } else { '' })))

    $running = @(Get-Process -Name 'KFTCTaxCAP' -ErrorAction SilentlyContinue)
    $runText = if ($running.Count -gt 0) { "실행 중(PID $(($running | ForEach-Object { $_.Id }) -join ','))" } else { '실행 안 됨' }
    $rows.Add((New-Row '앱 실행 상태' $runText 'INFO' ''))

    return ,$rows   # 목록을 펼치지 않고 그대로(호출자가 .Add로 행을 더 붙인다)
}
