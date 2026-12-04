# KFTCTaxCAP 설치 파일(Inno Setup) 생성기.
#
# 1) 작업 트리를 Release로 installer\build\에 따로 빌드한다(작업 중 수정분도 들어간다 — 배포본은 커밋한 뒤 만든다).
#    bin\Release를 쓰지 않는 것은 개발 중 실행해 둔 앱(관리자 권한)이 그 폴더 파일을 잡고 있어 정리가 막히기 때문이다.
# 2) VC++ 2015-2022 런타임(x86)을 installer\redist\에 준비한다. 없으면 Microsoft 공식 주소에서 받고,
#    Microsoft 서명을 확인한다(ReaderSerial.dll이 MSVCP140/VCRUNTIME140에 의존 — 깨끗한 PC에서 리더기 DLL 로드 실패 방지).
# 3) ISCC로 컴파일한다. 결과: delivery\KFTCTaxCAP_Setup_<Version>.exe
#
# 사용: powershell -ExecutionPolicy Bypass -File scripts\make_installer.ps1
#   버전은 src\KFTCTaxCAP\KFTCTaxCAP.csproj의 <Version>이 정본이다(화면 표기와 같은 값, PRD_WPF.md §3.2).
#   -Version은 그 값과 다를 때 멈추게 하는 확인용이다(설치 파일 이름과 화면 버전이 어긋나는 것 방지).
#
# 7차 Phase 47(docs/app_update/development_plan.md P47-5) 옵션 — 인자 없는 실행 결과는 그대로다.
#   -Dev            개발용 설치 파일. 배포 플래그(KftcDistribution) 없이 빌드해 진단 인자·RTMS_BASE_URL(가짜 서버 주소)을
#                   읽는 빌드가 되고, -Version으로 csproj와 다른 버전을 만들 수 있다(-p:Version=). 결과는
#                   installer\dev_out\KFTCTaxCAP_Setup_<x.y.z>_dev.exe — delivery\를 더럽히지 않는다.
#                   예) -Dev -Version 1.0.1 → 업데이트 전 버전, -Dev -Version 1.0.2 -UpdatePackage → 업데이트 대상
#   -UpdatePackage  만든 설치 파일 하나를 루트에 담은 업데이트 zip KFTCTaxCAP_Update_<4자리>.zip(RTMS 서버 등록용,
#                   PRD §4.1·실행계획서 계약 C4)을 설치 파일과 같은 폴더에 만들고 크기·SHA-256(소문자)을 출력한다.
#                   zip 안 이름은 항상 KFTCTaxCAP_Setup_<x.y.z>.exe(-Dev여도 _dev를 붙이지 않음).
#   -DisableUpdate  업데이트 기능을 끈 빌드(-p:KftcUpdateDisabled=true, 2026-11-04 외부 업체 1.0.1 제공용) — 홈 "최신 버전 업데이트"
#                   버튼은 "준비 중" 안내만, 기동 시 자동 업데이트 확인 안 함. 결과 설치 파일 이름은 같다.
#
# Phase 59(docs/operations/PRD.md §7.5) — 덤프를 소스 줄까지 읽기 위한 PDB 보관:
#   - 빌드 전: vendor\ReaderSerial\ReaderSerial.pdb(·vendor\KftcGiro\KFTC_GIRO.pdb)가 있으면 DLL에 박힌 PDB 식별자(GUID+age)와
#     맞는지 확인해 다르면 멈춘다. 없으면 경고만.
#   - 컴파일 뒤: 정식은 delivery\symbols\<버전>\, -Dev는 installer\dev_out\symbols\<버전>\에 PDB·같은 빌드의 exe·DLL·BUILD.txt를
#     담는다. 정식에서 같은 버전 폴더가 이미 있으면 컴파일 전에 멈춘다(배포한 버전의 PDB를 덮어쓰지 않는다). -Dev는 덮어쓴다.
param(
    [string]$Version = "",
    [switch]$Dev,
    [switch]$UpdatePackage,
    [switch]$DisableUpdate
)

$ErrorActionPreference = "Stop"

# ── PDB 식별자 읽기 (Phase 59, PRD §7.5) ─────────────────────────────────────────────
# 덤프의 모듈은 바이너리에 박힌 PDB 식별자(GUID + age)로 PDB와 짝을 맞춘다. 외부 도구(dumpbin 등)에 기대지 않고 직접 읽는다.

# PE 파일(exe·dll)의 CodeView(RSDS) 디버그 항목 — PDB 식별자와 빌드 때 PDB 경로. 항목이 없으면 $null.
# 관리 exe(portable PDB)도 RSDS 항목을 가지므로 우리 exe 2개는 이것으로 읽는다.
function Get-PeCodeViewId([string]$Path) {
    $b = [IO.File]::ReadAllBytes($Path)
    if ($b.Length -lt 0x40 -or [BitConverter]::ToUInt16($b, 0) -ne 0x5A4D) { throw "PE 파일이 아닙니다: $Path" }
    $pe = [BitConverter]::ToInt32($b, 0x3C)
    if ([BitConverter]::ToUInt32($b, $pe) -ne 0x00004550) { throw "PE 서명이 없습니다: $Path" }
    $nSec = [BitConverter]::ToUInt16($b, $pe + 6)
    $optSize = [BitConverter]::ToUInt16($b, $pe + 20)
    $opt = $pe + 24
    # 데이터 디렉터리 시작: PE32 +96, PE32+ +112. 디버그 디렉터리는 6번(각 8바이트).
    $dd = if ([BitConverter]::ToUInt16($b, $opt) -eq 0x20B) { $opt + 112 } else { $opt + 96 }
    $dbgRva = [BitConverter]::ToUInt32($b, $dd + 48)
    $dbgSize = [BitConverter]::ToUInt32($b, $dd + 52)
    if ($dbgRva -eq 0 -or $dbgSize -eq 0) { return $null }
    # RVA → 파일 위치(섹션 표)
    $secTable = $opt + $optSize
    $dbgOff = -1
    for ($i = 0; $i -lt $nSec; $i++) {
        $s = $secTable + $i * 40
        $va = [BitConverter]::ToUInt32($b, $s + 12)
        $vsz = [Math]::Max([BitConverter]::ToUInt32($b, $s + 8), [BitConverter]::ToUInt32($b, $s + 16))
        if ($dbgRva -ge $va -and $dbgRva -lt $va + $vsz) { $dbgOff = $dbgRva - $va + [BitConverter]::ToUInt32($b, $s + 20); break }
    }
    if ($dbgOff -lt 0) { throw "디버그 디렉터리 위치를 찾지 못했습니다: $Path" }
    # IMAGE_DEBUG_DIRECTORY(28바이트): Type @12, SizeOfData @16, PointerToRawData @24. CodeView = 2.
    for ($e = 0; $e -lt [int][Math]::Floor($dbgSize / 28); $e++) {
        $ent = $dbgOff + $e * 28
        if ([BitConverter]::ToUInt32($b, $ent + 12) -ne 2) { continue }
        $raw = [BitConverter]::ToUInt32($b, $ent + 24)
        $len = [BitConverter]::ToUInt32($b, $ent + 16)
        if ($len -lt 24 -or [Text.Encoding]::ASCII.GetString($b, $raw, 4) -ne 'RSDS') { continue }
        # RSDS: 'RSDS', GUID(16), Age(u32), PDB 경로(UTF-8, NUL 끝)
        $guid = New-Object Guid (,[byte[]]$b[($raw + 4)..($raw + 19)])
        $age = [BitConverter]::ToUInt32($b, $raw + 20)
        $pathEnd = $raw + 24
        while ($pathEnd -lt $raw + $len -and $b[$pathEnd] -ne 0) { $pathEnd++ }
        $pdbPath = [Text.Encoding]::UTF8.GetString($b, $raw + 24, $pathEnd - $raw - 24)
        return [pscustomobject]@{ Guid = $guid; Age = $age; PdbPath = $pdbPath }
    }
    return $null
}

# MSF 7.0 형식(네이티브 C/C++) PDB의 식별자 — PDB 정보 스트림(#1)의 GUID·age.
#   슈퍼블록(파일 앞 56바이트): 매직 32바이트, BlockSize @32, FreeBlockMapBlock @36, NumBlocks @40, NumDirectoryBytes @44,
#     Unknown @48, BlockMapAddr @52
#   BlockMapAddr 블록 = 스트림 디렉터리가 들어 있는 블록 번호(u32) 배열
#   디렉터리 = NumStreams, StreamSizes[NumStreams], 스트림 순서대로 각 스트림의 블록 번호 배열(크기 0xFFFFFFFF는 블록 0개)
#   스트림 #1 앞 28바이트 = Version(u32, 20000404), Signature(u32), Age(u32), GUID(16)
# 스트림 #1의 Age는 DLL RSDS의 Age와 같은 값으로 짝을 맞춘다(2026-12-04 실측: DLL 저장소 ReaderSerial.dll/pdb 34=34,
# ReaderSerialTestUI.exe/pdb 5=5 — DBI 스트림의 age가 아니다).
function Get-MsfPdbId([string]$Path) {
    $b = [IO.File]::ReadAllBytes($Path)
    $magic = [byte[]](0x4D,0x69,0x63,0x72,0x6F,0x73,0x6F,0x66,0x74,0x20,0x43,0x2F,0x43,0x2B,0x2B,0x20,
                      0x4D,0x53,0x46,0x20,0x37,0x2E,0x30,0x30,0x0D,0x0A,0x1A,0x44,0x53,0x00,0x00,0x00)   # "Microsoft C/C++ MSF 7.00\r\n\x1aDS\0\0\0"
    if ($b.Length -lt 56) { throw "PDB가 너무 작습니다: $Path" }
    for ($i = 0; $i -lt 32; $i++) { if ($b[$i] -ne $magic[$i]) { throw "MSF 7.0 형식 PDB가 아닙니다(portable PDB 등): $Path" } }
    $blockSize = [BitConverter]::ToUInt32($b, 32)
    $numBlocks = [BitConverter]::ToUInt32($b, 40)
    $dirBytes = [BitConverter]::ToUInt32($b, 44)
    $blockMapAddr = [BitConverter]::ToUInt32($b, 52)
    if (@(512, 1024, 2048, 4096) -notcontains $blockSize) { throw "PDB 블록 크기가 이상합니다($blockSize): $Path" }
    if ([long]$numBlocks * $blockSize -gt $b.Length) { throw "PDB 파일이 잘렸습니다: $Path" }
    # 블록 번호 목록대로 이어 붙여 앞 $size 바이트를 만든다.
    $readBlocks = {
        param([uint32[]]$blocks, [long]$size)
        $buf = New-Object byte[] $size
        $pos = 0
        foreach ($blk in $blocks) {
            $n = [Math]::Min([long]$blockSize, $size - $pos)
            if ($n -le 0) { break }
            if ($blk -ge $numBlocks) { throw "PDB 블록 번호가 범위를 벗어났습니다($blk): $Path" }
            [Array]::Copy($b, [long]$blk * $blockSize, $buf, $pos, $n)
            $pos += $n
        }
        , $buf
    }
    $dirBlockCount = [int][Math]::Ceiling($dirBytes / $blockSize)
    $dirBlocks = New-Object uint32[] $dirBlockCount
    for ($i = 0; $i -lt $dirBlockCount; $i++) { $dirBlocks[$i] = [BitConverter]::ToUInt32($b, [long]$blockMapAddr * $blockSize + 4 * $i) }
    $dir = & $readBlocks $dirBlocks $dirBytes
    $numStreams = [BitConverter]::ToUInt32($dir, 0)
    if ($numStreams -lt 2) { throw "PDB 스트림이 부족합니다($numStreams): $Path" }
    $sizes = New-Object uint32[] $numStreams
    for ($i = 0; $i -lt $numStreams; $i++) { $sizes[$i] = [BitConverter]::ToUInt32($dir, 4 + 4 * $i) }
    # 스트림 #0의 블록 번호들을 건너뛰면 스트림 #1의 블록 번호 목록
    $p = 4 + 4 * $numStreams
    if ($sizes[0] -ne [uint32]::MaxValue) { $p += 4 * [int][Math]::Ceiling($sizes[0] / $blockSize) }
    $size1 = $sizes[1]
    if ($size1 -eq [uint32]::MaxValue -or $size1 -lt 28) { throw "PDB 정보 스트림(#1)이 없습니다: $Path" }
    $cnt1 = [int][Math]::Ceiling($size1 / $blockSize)
    $blocks1 = New-Object uint32[] $cnt1
    for ($i = 0; $i -lt $cnt1; $i++) { $blocks1[$i] = [BitConverter]::ToUInt32($dir, $p + 4 * $i) }
    $s1 = & $readBlocks $blocks1 28
    $guid = New-Object Guid (,[byte[]]$s1[12..27])
    [pscustomobject]@{ Guid = $guid; Age = [BitConverter]::ToUInt32($s1, 8); Version = [BitConverter]::ToUInt32($s1, 0) }
}

function Format-PdbId($id) {
    if ($null -eq $id) { return "식별자 없음(CodeView 항목 없음)" }
    "GUID $($id.Guid) age $($id.Age)"
}

# 네이티브 DLL과 옆에 둔 PDB의 짝 검사(PRD §7.5.3). PDB가 없으면 경고만, 있는데 식별자가 다르면 멈춘다.
function Assert-NativePdbPair([string]$DllPath, [string]$PdbPath) {
    $name = Split-Path -Leaf $PdbPath
    if (-not (Test-Path $PdbPath)) {
        Write-Warning "$name 이 없습니다 — $(Split-Path -Leaf $DllPath) 덤프는 소스 줄 없이 오프셋까지만 보입니다(PRD §7.5.3: 다음 DLL 전달분부터 짝으로 받음)."
        return $false
    }
    $dllId = Get-PeCodeViewId $DllPath
    if ($null -eq $dllId) { throw "$(Split-Path -Leaf $DllPath)에 PDB 식별자(CodeView)가 없어 $name 과 짝을 확인할 수 없습니다" }
    $pdbId = Get-MsfPdbId $PdbPath
    if ($dllId.Guid -ne $pdbId.Guid -or $dllId.Age -ne $pdbId.Age) {
        throw "$name 이 $(Split-Path -Leaf $DllPath)와 짝이 아닙니다 — DLL $(Format-PdbId $dllId), PDB $(Format-PdbId $pdbId). 같은 빌드의 DLL·PDB를 함께 가져오세요(PRD §7.5.3)"
    }
    Write-Host "PDB 짝 확인: $name ($(Format-PdbId $pdbId))"
    return $true
}

# 정식 보관 폴더가 이미 있으면 멈춘다 — 컴파일 전에 불러, 설치 파일만 만들어지고 보관이 실패하는 일을 막는다.
function Assert-SymbolArchiveAbsent([string]$Dir) {
    if (Test-Path $Dir) { throw "PDB 보관 폴더가 이미 있습니다: $Dir — 배포한 버전의 PDB를 덮어쓰지 않습니다. 버전을 올리거나, 그 폴더가 잘못 만든 것이면 직접 확인한 뒤 지우세요(PRD §7.5.1)" }
}

# 정식 빌드에서 이미 배포한 설치 파일이 있는데 그 버전의 보관 폴더가 없으면 멈춘다(CP2 L-1) — Phase 59 이전에 배포한 버전을
# 같은 번호로 다시 만들면, 보관되는 PDB가 현장에 깔린 바이너리와 짝이 맞지 않는데도 그 버전의 PDB처럼 남기 때문이다.
function Assert-NotRedeployedVersion([string]$SetupPath, [string]$SymbolsDir, [string]$Version) {
    if ((Test-Path $SetupPath) -and -not (Test-Path $SymbolsDir)) {
        throw "이미 배포한 $Version 설치 파일이 있습니다 — csproj <Version>을 올리세요 ($SetupPath, 보관 폴더 $SymbolsDir 없음)"
    }
}

# PDB·같은 빌드의 바이너리·BUILD.txt를 보관한다. 형제 임시 폴더에 다 담은 뒤 이름을 바꿔, 중간 실패로 반쪽 폴더가 남지 않게 한다.
#   $Files: 담을 파일 전체 경로. $Lines: BUILD.txt 앞부분(SHA-256 표는 여기서 붙인다). -Overwrite: 같은 폴더가 있으면 지우고 다시(-Dev 전용).
function Save-SymbolArchive([string]$Dir, [string[]]$Files, [string[]]$Lines, [switch]$Overwrite) {
    if (-not $Overwrite) { Assert-SymbolArchiveAbsent $Dir }
    foreach ($f in $Files) { if (-not (Test-Path $f)) { throw "보관할 파일이 없습니다: $f" } }
    $tmp = "$Dir.tmp"
    if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
    New-Item -ItemType Directory -Force $tmp | Out-Null
    $out = New-Object System.Collections.Generic.List[string]
    $out.AddRange([string[]]$Lines)
    $out.Add("")
    $out.Add("[SHA-256]")
    foreach ($f in $Files) {
        Copy-Item -LiteralPath $f -Destination $tmp
        $out.Add(("{0}  {1}" -f (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash.ToLowerInvariant(), (Split-Path -Leaf $f)))
    }
    [IO.File]::WriteAllLines((Join-Path $tmp "BUILD.txt"), $out, (New-Object Text.UTF8Encoding $true))
    if (Test-Path $Dir) {
        if (-not $Overwrite) { throw "PDB 보관 폴더가 이미 있습니다: $Dir" }
        Remove-Item -Recurse -Force $Dir
    }
    Rename-Item -LiteralPath $tmp -NewName (Split-Path -Leaf $Dir)
}

$repo = Split-Path -Parent $PSScriptRoot
$iss = Join-Path $repo "installer\KFTCTaxCAP_Setup.iss"
$redistDir = Join-Path $repo "installer\redist"
$redist = Join-Path $redistDir "vc_redist.x86.exe"
$binDir = Join-Path $repo "installer\build"
$devOutDir = Join-Path $repo "installer\dev_out"
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"

if (-not (Test-Path $iscc)) { throw "Inno Setup 6이 없습니다: $iscc" }

$rev = (git -C $repo rev-parse --short HEAD).Trim()
$dirty = git -C $repo status --porcelain -- src
if ($dirty) { Write-Warning "src에 커밋하지 않은 변경이 있습니다 — 그대로 설치 파일에 들어갑니다." }

$csproj = Join-Path $repo "src\KFTCTaxCAP\KFTCTaxCAP.csproj"
$projVersion = ([xml](Get-Content $csproj -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $projVersion) { throw "KFTCTaxCAP.csproj에 <Version>이 없습니다" }
if ($Dev) {
    # 개발용은 csproj와 다른 버전을 허용한다(업데이트 전·후 버전을 만들기 위함).
    if (-not $Version) { $Version = $projVersion }
} else {
    if ($Version -and $Version -ne $projVersion) { throw "-Version $Version 이 프로젝트 버전 $projVersion 과 다릅니다 — csproj의 <Version>을 고치세요" }
    $Version = $projVersion
}
# RTMS 4자리 버전 코드(PRD §2: 주×100 + 부×10 + 수정, 주 0~99·부·수정 0~9). -Dev·-UpdatePackage일 때만 검사한다.
$versionCode = ""
if ($Dev -or $UpdatePackage) {
    if ($Version -notmatch '^(\d{1,2})\.(\d)\.(\d)$') { throw "버전 $Version 이 주.부.수정(주 0~99, 부·수정 0~9) 형식이 아닙니다 — PRD §2" }
    $versionCode = "{0:D4}" -f ([int]$Matches[1] * 100 + [int]$Matches[2] * 10 + [int]$Matches[3])
}
# 기동 로그의 [버전] 줄에 커밋 번호가 남는다(InformationalVersion = 1.0.0+커밋). 미커밋 변경이 있으면 -dirty.
$sourceRev = $rev + $(if ($dirty) { "-dirty" } else { "" })

# 0) PDB 보관 준비(Phase 59, PRD §7.5). 정식 보관 폴더가 이미 있으면 빌드·컴파일 전에 멈춘다(덮어쓰기 금지).
$symbolsDir = if ($Dev) { Join-Path $devOutDir "symbols\$Version" } else { Join-Path $repo "delivery\symbols\$Version" }
if (-not $Dev) {
    Assert-NotRedeployedVersion (Join-Path $repo "delivery\KFTCTaxCAP_Setup_$Version.exe") $symbolsDir $Version
    Assert-SymbolArchiveAbsent $symbolsDir
    if ($dirty) { Write-Warning "미커밋 변경이 있는 정식 빌드입니다 — 보관 PDB가 커밋된 소스와 어긋날 수 있습니다(BUILD.txt에 표시)." }
}
# 네이티브 DLL과 PDB 짝 검사(PRD §7.5.3·§7.5.4). ReaderSerial.pdb는 없으면 경고, KFTC_GIRO.pdb는 받았을 때만 검사한다.
$readerDll = Join-Path $repo "vendor\ReaderSerial\ReaderSerial.dll"
$readerPdb = Join-Path $repo "vendor\ReaderSerial\ReaderSerial.pdb"
$giroDll = Join-Path $repo "vendor\KftcGiro\KFTC_GIRO.dll"
$giroPdb = Join-Path $repo "vendor\KftcGiro\KFTC_GIRO.pdb"
$hasReaderPdb = Assert-NativePdbPair $readerDll $readerPdb
$hasGiroPdb = (Test-Path $giroPdb) -and (Assert-NativePdbPair $giroDll $giroPdb)
$buildTime = Get-Date

# 1) Release 빌드. 이전 빌드에서 남은 파일이 섞이지 않게 출력 폴더를 비운다.
if (Test-Path $binDir) { Remove-Item -Recurse -Force $binDir }
$updateFlag = if ($DisableUpdate) { "-p:KftcUpdateDisabled=true" } else { "-p:KftcUpdateDisabled=false" }
if ($DisableUpdate) { Write-Host "업데이트 기능을 끈 빌드(-DisableUpdate)" }
if ($Dev) {
    # 배포 플래그 없이(KFTC_DISTRIBUTION 미정의) — 진단 인자·RTMS_BASE_URL을 읽는 개발 빌드
    dotnet build (Join-Path $repo "src\KFTCTaxCAP\KFTCTaxCAP.csproj") -c Release -nologo -v q "-p:OutputPath=$binDir\" "-p:Version=$Version" "-p:SourceRevisionId=$sourceRev" $updateFlag
} else {
    dotnet build (Join-Path $repo "src\KFTCTaxCAP\KFTCTaxCAP.csproj") -c Release -nologo -v q "-p:OutputPath=$binDir\" -p:KftcDistribution=true "-p:SourceRevisionId=$sourceRev" $updateFlag
}
if ($LASTEXITCODE -ne 0) { throw "Release 빌드 실패" }
# KFTCTaxCAP.Updater.exe: 업데이트 로딩창(7차 Phase 47) — 앱 프로젝트가 빌드 출력에 같이 복사한다.
# Assets\Fonts\*.ttf: 앱 글꼴(2026-11-18 exe 내장 → 파일 배포, src/KFTCTaxCAP/Themes/AppFonts.cs) — 없으면 맑은 고딕으로 떨어진다.
# KFTCTaxCAP.pdb·KFTCTaxCAP.Updater.pdb: PDB 보관용(Phase 59 — 설치 파일에는 들어가지 않는다, .iss [Files] Excludes).
foreach ($f in "KFTCTaxCAP.exe", "KFTCTaxCAP.exe.config", "ReaderSerial.dll", "KFTC_GIRO.dll", "MASTKEY2.key", "e_sqlite3.dll", "KFTCTaxCAP.Updater.exe",
               "KFTCTaxCAP.pdb", "KFTCTaxCAP.Updater.pdb",
               "Assets\Fonts\Pretendard-Regular.ttf", "Assets\Fonts\Pretendard-Medium.ttf", "Assets\Fonts\Pretendard-Bold.ttf") {
    if (-not (Test-Path (Join-Path $binDir $f))) { throw "빌드 출력에 $f 가 없습니다" }
}

# 2) VC++ 런타임
if (-not (Test-Path $redist)) {
    New-Item -ItemType Directory -Force $redistDir | Out-Null
    Write-Host "VC++ 런타임(x86) 다운로드..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest "https://aka.ms/vs/17/release/vc_redist.x86.exe" -OutFile $redist -UseBasicParsing
}
$sig = Get-AuthenticodeSignature $redist
if ($sig.Status -ne "Valid" -or $sig.SignerCertificate.Subject -notmatch "O=Microsoft Corporation") {
    Remove-Item -Force $redist
    throw "vc_redist.x86.exe 서명이 Microsoft 서명이 아닙니다(삭제함): $($sig.Status)"
}
Write-Host ("VC++ 런타임: " + (Get-Item $redist).VersionInfo.ProductVersion)

# 3) 컴파일
if ($Dev) {
    New-Item -ItemType Directory -Force $devOutDir | Out-Null
    $outDir = $devOutDir
    $outName = "KFTCTaxCAP_Setup_${Version}_dev"
    & $iscc /Q "/DAppVersion=$Version" "/O$outDir" "/F$outName" $iss
} else {
    $outDir = Join-Path $repo "delivery"
    $outName = "KFTCTaxCAP_Setup_$Version"
    & $iscc /Q "/DAppVersion=$Version" $iss
}
if ($LASTEXITCODE -ne 0) { throw "ISCC 컴파일 실패" }

$out = Join-Path $outDir "$outName.exe"
Write-Host "완료: $out (커밋 $rev$(if ($dirty) { ' + 미커밋 변경' })$(if ($Dev) { ', 개발용(배포 플래그 없음)' }))"

# 3-1) PDB 보관(Phase 59, PRD §7.5.1). 덤프 모듈의 PDB 식별자와 맞춰 볼 수 있게 BUILD.txt에 식별자·SHA-256을 남긴다.
$symFiles = @("KFTCTaxCAP.pdb", "KFTCTaxCAP.Updater.pdb", "KFTCTaxCAP.exe", "KFTCTaxCAP.Updater.exe", "ReaderSerial.dll", "KFTC_GIRO.dll") |
    ForEach-Object { Join-Path $binDir $_ }
if ($hasReaderPdb) { $symFiles += $readerPdb }
if ($hasGiroPdb) { $symFiles += $giroPdb }
$fullRev = (git -C $repo rev-parse HEAD).Trim()
$symLines = @(
    "KFTCTaxCAP 디버그 기호 보관 (Phase 59, docs/operations/PRD.md §7.5)",
    "버전: $Version",
    "종류: $(if ($Dev) { '개발용(-Dev, 배포 플래그 없음)' } else { '정식' })$(if ($DisableUpdate) { ', 업데이트 기능 끔(-DisableUpdate)' })",
    "커밋: $fullRev",
    "미커밋 변경(src): $(if ($dirty) { '있음 — 보관 PDB가 커밋된 소스와 어긋날 수 있음' } else { '없음' })",
    "빌드 시각: $($buildTime.ToString('yyyy-MM-dd HH:mm:ss zzz'))",
    "설치 파일: $outName.exe",
    "",
    "[PDB 식별자] 덤프 모듈 목록의 값과 같아야 그 PDB로 소스 줄이 보인다",
    "KFTCTaxCAP.exe          $(Format-PdbId (Get-PeCodeViewId (Join-Path $binDir 'KFTCTaxCAP.exe'))) → KFTCTaxCAP.pdb",
    "KFTCTaxCAP.Updater.exe  $(Format-PdbId (Get-PeCodeViewId (Join-Path $binDir 'KFTCTaxCAP.Updater.exe'))) → KFTCTaxCAP.Updater.pdb",
    "ReaderSerial.dll        $(Format-PdbId (Get-PeCodeViewId (Join-Path $binDir 'ReaderSerial.dll'))) → $(if ($hasReaderPdb) { 'ReaderSerial.pdb(짝 확인됨)' } else { '짝 PDB 없음' })",
    "KFTC_GIRO.dll           $(Format-PdbId (Get-PeCodeViewId (Join-Path $binDir 'KFTC_GIRO.dll'))) → $(if ($hasGiroPdb) { 'KFTC_GIRO.pdb(짝 확인됨)' } else { '짝 PDB 없음(PRD §7.5.4)' })"
)
Save-SymbolArchive $symbolsDir $symFiles $symLines -Overwrite:$Dev
Write-Host "PDB 보관: $symbolsDir ($($symFiles.Count + 1)개)"

# 4) 업데이트 zip(계약 C4) — 루트에 설치 파일 정확히 1개
if ($UpdatePackage) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $outDir "KFTCTaxCAP_Update_$versionCode.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    $archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $out, "KFTCTaxCAP_Setup_$Version.exe", [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    } finally {
        $archive.Dispose()
    }
    $size = (Get-Item $zip).Length
    $sha256 = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
    Write-Host "업데이트 zip: $zip"
    Write-Host "  버전 코드: $versionCode"
    Write-Host "  크기: $size 바이트"
    Write-Host "  SHA-256: $sha256"
}
