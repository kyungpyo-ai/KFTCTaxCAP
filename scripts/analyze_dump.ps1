# KFTCTaxCAP 덤프 분석기 (Phase 59, docs/operations/PRD.md §7.6.1).
#
# 앱이 죽어 Windows 오류 보고(WER)가 남긴 전체 덤프(C:\KFTC_PosAgent\KFTCTaxLog\Dump\KFTCTaxCAP.exe.<pid>.dmp)를
# 명령줄 디버거(cdb, x86)로 열어 "어느 스레드가, 어떤 예외로, 어느 소스 줄에서 죽었는지"를 보고서 하나로 남긴다.
#
# 사용: powershell -ExecutionPolicy Bypass -File scripts\analyze_dump.ps1 -DumpPath <덤프 경로> [-SymbolsPath <폴더>] [-OutFile <보고서>] [-Quick]
#   -SymbolsPath  생략하면 덤프 안 KFTCTaxCAP.exe 버전(x.y.z)으로 delivery\symbols\<버전>*\, installer\dev_out\symbols\<버전>\을
#                 찾는다. 못 찾으면 delivery\symbols\ 아래 전부를 넣는다 — 디버거는 PDB 식별자(GUID+age)가 맞는 것만 쓰므로
#                 여러 폴더를 넣어도 잘못된 줄이 나오지 않는다.
#   -OutFile      생략하면 덤프 옆 <덤프 이름>.analysis.txt.
#   -Quick        !analyze -v(오래 걸림)와 모든 스레드 네이티브 스택을 뺀다.
#
# 필요: WinDbg(winget install Microsoft.WinDbg — x86\cdb.exe가 함께 들어온다) 또는 Windows SDK Debugging Tools.
# Microsoft 기호 서버(인터넷)에서 Windows·.NET 기호를 받아 %LOCALAPPDATA%\KFTCTaxCAP_SymCache에 캐시한다(첫 실행이 느리다).
# .NET Framework(net48) 앱이라 관리 스택은 SOS(.loadby sos clr)로 읽는다. 덤프는 읽기만 한다.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$DumpPath,
    [string]$SymbolsPath,
    [string]$OutFile,
    [switch]$Quick
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Find-Cdb {
    $pkg = Get-AppxPackage -Name Microsoft.WinDbg -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -First 1
    if ($pkg) {
        $p = Join-Path $pkg.InstallLocation 'x86\cdb.exe'
        if (Test-Path $p) { return $p }
    }
    foreach ($root in "${env:ProgramFiles(x86)}\Windows Kits\10\Debuggers\x86", "$env:ProgramFiles\Windows Kits\10\Debuggers\x86") {
        $p = Join-Path $root 'cdb.exe'
        if (Test-Path $p) { return $p }
    }
    throw 'x86 cdb.exe를 찾지 못했습니다 — winget install Microsoft.WinDbg 로 설치하세요.'
}

function Invoke-Cdb([string]$cdb, [string]$dump, [string]$sym, [string[]]$commands) {
    # 명령은 한 줄에 하나씩 스크립트 파일(-cf)로 준다 — -c 한 줄에 ;로 이으면 ~*e·~*kn 같은 스레드 명령이 줄 끝까지를
    # 자기 인자로 삼아 뒤 명령이 사라진다. ASCII로만 쓴다(.echo 문구 포함 — 한글은 깨진다). 마지막에 q로 끝낸다.
    $cf = Join-Path $env:TEMP ("kftc_cdb_{0}.txt" -f [Guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllLines($cf, [string[]]($commands + 'q'), (New-Object Text.ASCIIEncoding))
    try { return (& $cdb -z $dump -y $sym -lines -cf $cf 2>&1 | ForEach-Object { "$_" }) }
    finally { Remove-Item $cf -ErrorAction SilentlyContinue }
}

if (-not (Test-Path $DumpPath)) { throw "덤프 파일이 없습니다: $DumpPath" }
$DumpPath = (Resolve-Path $DumpPath).Path
if (-not $OutFile) { $OutFile = "$DumpPath.analysis.txt" }
$cdb = Find-Cdb
$cache = Join-Path $env:LOCALAPPDATA 'KFTCTaxCAP_SymCache'
$msSrv = "srv*$cache*https://msdl.microsoft.com/download/symbols"

# 1) 덤프 안 앱 버전 읽기(기호 없이 빠르게)
$verOut = Invoke-Cdb $cdb $DumpPath "srv*" @('lmvm KFTCTaxCAP')
$verLine = $verOut | Where-Object { $_ -match '^\s+Product version:\s+(\d+\.\d+\.\d+)' } | Select-Object -First 1
$appVer = if ($verLine -and $verLine -match '(\d+\.\d+\.\d+)') { $Matches[1] } else { $null }
$infoVer = ($verOut | Where-Object { $_ -match '^\s+ProductVersion:\s+(\S+)' } | Select-Object -First 1)
if ($infoVer -match 'ProductVersion:\s+(\S+)') { $infoVer = $Matches[1] } else { $infoVer = $appVer }

# 2) 기호 폴더 고르기
$symDirs = @()
if ($SymbolsPath) {
    $symDirs += (Resolve-Path $SymbolsPath).Path
} else {
    $roots = @((Join-Path $repo 'delivery\symbols'), (Join-Path $repo 'installer\dev_out\symbols'))
    if ($appVer) {
        foreach ($r in $roots) {
            if (Test-Path $r) {
                Get-ChildItem $r -Directory | Where-Object { $_.Name -eq $appVer -or $_.Name -like "${appVer}_*" } | ForEach-Object {
                    $symDirs += $_.FullName
                    Get-ChildItem $_.FullName -Directory -Recurse | ForEach-Object { $symDirs += $_.FullName }
                }
            }
        }
    }
    if ($symDirs.Count -eq 0) {
        Write-Warning "버전 $appVer 의 보관 폴더를 못 찾아 delivery\symbols\ 아래 전부를 기호 경로에 넣습니다."
        $r = Join-Path $repo 'delivery\symbols'
        if (Test-Path $r) { Get-ChildItem $r -Directory -Recurse | ForEach-Object { $symDirs += $_.FullName } }
    }
}
$sym = (($symDirs + $msSrv) -join ';')

# 3) 분석
$cmds = @(
    '.echo ===== [1] last event =====', '.lastevent',
    '.echo ===== [2] exception context + native stack =====', '.ecxr', 'kn 40',
    '.echo ===== [3] modules =====', 'lmvm KFTCTaxCAP', 'lmvm ReaderSerial', 'lmvm KFTC_GIRO',
    '.echo ===== [4] managed threads + exception (SOS) =====', '.loadby sos clr', '!threads', '!pe -nested',
    '.echo ===== [5] faulting thread managed stack =====', '!clrstack',
    '.echo ===== [6] all threads managed stacks =====', '~*e !clrstack'
)
if (-not $Quick) {
    $cmds += '.echo ===== [7] all threads native stacks =====', '~*kn 25'
    $cmds += '.echo ===== [8] !analyze -v =====', '!analyze -v'
}
Write-Host "분석 중… (cdb: $cdb)"
$sw = [Diagnostics.Stopwatch]::StartNew()
$out = Invoke-Cdb $cdb $DumpPath $sym $cmds

$head = @(
    "KFTCTaxCAP 덤프 분석 보고서 (scripts\analyze_dump.ps1)",
    "덤프      : $DumpPath ($([math]::Round((Get-Item $DumpPath).Length/1MB,1)) MB, $((Get-Item $DumpPath).LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')))",
    "앱 버전   : $infoVer",
    "기호 폴더 : $(if ($symDirs.Count) { $symDirs -join ' | ' } else { '(없음 — 우리 코드 줄 번호는 안 나온다)' })",
    "분석 시각 : $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ($([math]::Round($sw.Elapsed.TotalSeconds,1))초)",
    ''
)

# 요약: 원인, 우리 코드 프레임, DLL 프레임
$summary = @('===== 요약 =====')
$summary += ($out | Where-Object { $_ -match '^Last event:' } | Select-Object -First 1)
$summary += ($out | Where-Object { $_ -match '^Exception type:|^Message:' } | Select-Object -First 2)
# 죽은 스레드 네이티브 스택 맨 위 6줄(우리 코드가 없을 때도 어디서 죽었는지 보이게 — DLL·OS 모듈+오프셋).
$i2 = [Array]::FindIndex([string[]]$out, [Predicate[string]]{ param($s) $s -match '===== \[2\]' })
$top = if ($i2 -ge 0) { $out[$i2..($out.Count-1)] | Where-Object { $_ -match '^[0-9a-f]{2} [0-9a-f]{8} ' } | Select-Object -First 6 } else { @() }
$summary += '죽은 스레드 스택 맨 위:'; $summary += ($top | ForEach-Object { '  ' + ($_ -replace '\*\*\* WARNING.*$','').Trim() })
# 죽은 스레드 네이티브 스택(kn — 관리 프레임도 KFTCTaxCAP!형식으로 나온다)의 우리 프레임. 맨 위 프레임은 줄 번호가 빠질 수 있다.
$ours = $out | Where-Object { $_ -match '^[0-9a-f]{2} [0-9a-f]{8} [0-9a-f]{8}\s+KFTCTaxCAP!' } | Select-Object -Unique -First 15
if ($ours) { $summary += '우리 코드 프레임(죽은 스레드, 위가 죽은 곳):'; $summary += ($ours | ForEach-Object { '  ' + ($_ -replace '\*\*\* WARNING.*$','').Trim() }) }
else { $summary += '우리 코드 프레임: 없음 — 죽은 스레드에 우리 코드가 없거나 기호 짝이 없음' }
$dll = $out | Where-Object { $_ -match '\b(ReaderSerial|KFTC_GIRO)(\.dll)?!|\b(ReaderSerial|KFTC_GIRO)\+0x' } | Select-Object -Unique -First 10
if ($dll) { $summary += '외부 DLL 프레임:'; $summary += ($dll | ForEach-Object { '  ' + $_.Trim() }) }
$sn = $out | Where-Object { $_ -match '^(SYMBOL_NAME|FAILURE_BUCKET_ID):' } | Select-Object -First 2
if ($sn) { $summary += '자동 분석(!analyze) 판단:'; $summary += ($sn | ForEach-Object { '  ' + $_.Trim() }) }
$summary += ''

$report = $head + $summary + '===== 원문(cdb) =====' + $out
try { [IO.File]::WriteAllLines($OutFile, [string[]]$report, (New-Object Text.UTF8Encoding($true))) }
catch [UnauthorizedAccessException] {
    # 덤프 폴더(설치 프로그램이 관리자 권한으로 만듦)에 쓸 수 없으면 임시 폴더에 남긴다.
    $OutFile = Join-Path $env:TEMP ((Split-Path -Leaf $DumpPath) + '.analysis.txt')
    [IO.File]::WriteAllLines($OutFile, [string[]]$report, (New-Object Text.UTF8Encoding($true)))
}
$summary | ForEach-Object { Write-Host $_ }
Write-Host "보고서: $OutFile"
exit 0
