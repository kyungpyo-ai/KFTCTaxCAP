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
param(
    [string]$Version = "",
    [switch]$Dev,
    [switch]$UpdatePackage,
    [switch]$DisableUpdate
)

$ErrorActionPreference = "Stop"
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
foreach ($f in "KFTCTaxCAP.exe", "KFTCTaxCAP.exe.config", "ReaderSerial.dll", "KFTC_GIRO.dll", "MASTKEY2.key", "e_sqlite3.dll", "KFTCTaxCAP.Updater.exe",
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
