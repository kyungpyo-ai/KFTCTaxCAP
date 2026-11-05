# RTMS 프로그램 업데이트 API 4종 수동 테스트(docs/app_update/PRD.md §3, §10 서버팀 확인용).
# Git Bash 없는 PC용 — rtms_api_test.sh와 같은 동작. Windows PowerShell 5.1 기본 기능만 쓴다(curl 불필요).
# 실행: rtms_api_test.bat 더블클릭
#   또는 powershell -ExecutionPolicy Bypass -File rtms_api_test.ps1
# 결과는 실행할 때마다 이 스크립트 옆 rtms_test_<시각>\ 폴더에 단계별로 남는다(요청 본문·응답 헤더·응답 본문).

# ======================================================================
#  입력값 — 이 블록만 고쳐서 쓴다
# ======================================================================
$HOST_URL = "https://tbiz.kftcvan.or.kr"    # 테스트: tbiz / 운영: https://biz.kftcvan.or.kr

# URI (2~4번은 설계서 기준 — 서버에서 경로가 다르면 여기만 고친다)
$URI_TOKEN    = "/token/tmstransfer"
$URI_VERSION  = "/tmstransfer/program/version"
$URI_DOWNLOAD = "/tmstransfer/program/download"
$URI_CONFIRM  = "/tmstransfer/program/download/confirm"

# 1번 토큰 발급
$TERMINAL_PRODUCT_NUMBER = "010000160000GIRO"
$TERMINAL_ID             = "010000160000GIRO"

# 2~4번 공통
$MODEL_CODE     = "P92"
$PROG_TYPE_CODE = "1100"

# 2번 버전 확인: 현재 버전(4자리, 1.0.1 = 0101)
$CURRENT_VER       = "0101"
$VERSION_SEND_MODE = "query"                # query = 쿼리 문자열 / body = JSON 본문(GET)

# 3번 다운로드 · 4번 완료: 받을(설치한) 버전
$TARGET_VER = "0102"

# 3·4번 파라미터 전달 방식: query = 쿼리 문자열(서버팀 안내, 본문 없음) / body = JSON 본문(설계서)
$SEND_MODE_34 = "query"

# 3번 다운로드 요청의 Accept 헤더 — 응답이 multipart/form-data라서 application/json이 아닌 값을 보낸다.
#   "multipart/form-data" / "*/*" / "application/json"(이전 동작) 중 골라 비교해 본다.
$ACCEPT_DOWNLOAD = "multipart/form-data"

# 4번 완료 보고
$POS_UNIQUE_NO    = "12345123451"           # 키오스크 고유번호(12자리) 앞 10자리 + 12번째 자리
$REG_NO           = "1048145690"
$TERM_NO          = "KO97111399"
$REG_NO_FIELD     = "reg_no"                # 사업자번호 필드명(설계서 그대로)
$POS_UNIQUE_FIELD = "term_unique_no"         # 서버 필드명(설계서의 pos_uniqure_no는 틀림 — 서버팀 확인 2026-11-04)

# 실행할 단계($true = 실행, $false = 건너뜀). 1번은 2~4번의 토큰을 위해 항상 실행된다.
$RUN_VERSION  = $true
$RUN_DOWNLOAD = $true
$RUN_CONFIRM  = $true

# 토큰 강제 지정 — 비워 두면 1번 응답의 token을 쓴다. 값을 넣으면 1번 결과와 상관없이 이 값을 2~4번에 넣는다.
#   틀린 토큰: "invalid" 등 아무 문자열 / 만료 토큰: 10분 이상 지난 이전 실행의 1번 token 값
$TOKEN_OVERRIDE = ""

# 기타
$TIMEOUT_SEC = 30                           # 요청당 최대 대기(초). 다운로드가 크면 늘린다
# ======================================================================

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$baseDir = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$OUT_DIR = Join-Path $baseDir ("rtms_test_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
New-Item -ItemType Directory -Path $OUT_DIR -Force | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)

# 응답 JSON에서 문자열 필드 하나를 꺼낸다. 없으면 빈 문자열.
function Get-JsonField([string]$text, [string]$name) {
    $m = [regex]::Match($text, '"' + $name + '"\s*:\s*"([^"]*)"')
    if ($m.Success) { return $m.Groups[1].Value } else { return "" }
}

# 한 단계 실행. 응답 본문 문자열을 돌려준다(연결 실패면 $null).
function Invoke-Step([string]$name, [string]$prefix, [string]$method, [string]$url, [string]$token, [string]$body, [string]$accept = "application/json") {
    Write-Host ""
    Write-Host "=================================================================="
    Write-Host " $name"
    Write-Host "=================================================================="
    Write-Host "$method $url"
    if ($body) {
        [IO.File]::WriteAllText((Join-Path $OUT_DIR "${prefix}_request.json"), $body, $utf8)
        Write-Host "요청 본문: $body"
    }

    # 같은 요청을 cmd에서 curl로 재현할 수 있게 명령어를 그대로 보여 준다(토큰 포함, 결과 폴더에도 저장).
    $curl = "curl -i -X $method `"$url`" -H `"Accept: $accept`" -H `"User-Agent: TMSTRANSFER`""
    if ($token) { $curl += " -H `"Authorization: Bearer $token`"" }
    if ($body) { $curl += " -H `"Content-Type: application/json`" -d `"" + $body.Replace('"', '\"') + "`"" }
    Write-Host "--- 동일 요청 curl (cmd 용) ---"
    Write-Host $curl
    [IO.File]::WriteAllText((Join-Path $OUT_DIR "${prefix}_curl.txt"), $curl, $utf8)

    $req = [Net.HttpWebRequest]::Create($url)
    $req.Method = $method
    $req.Accept = $accept
    $req.UserAgent = "TMSTRANSFER"
    $req.Timeout = $TIMEOUT_SEC * 1000
    $req.ReadWriteTimeout = $TIMEOUT_SEC * 1000
    $req.KeepAlive = $false    # 서버가 끊은 이전 연결을 재사용하다 ReceiveFailure가 나는 것을 막는다
    if ($token) { $req.Headers.Add("Authorization", "Bearer $token") }

    $resp = $null
    try {
        if ($body) {
            # GET에 본문을 싣는 것은 HttpWebRequest가 막으므로 body 모드 GET은 서버 확인용으로만 시도한다.
            $bytes = $utf8.GetBytes($body)
            $req.ContentType = "application/json"
            $req.ContentLength = $bytes.Length
            $s = $req.GetRequestStream(); $s.Write($bytes, 0, $bytes.Length); $s.Close()
        }
        $resp = $req.GetResponse()
    }
    catch [Net.WebException] {
        if ($_.Exception.Response) {
            $resp = $_.Exception.Response      # 4xx/5xx — 응답은 받았다
        }
        else {
            Write-Host "(응답 없음 — $($_.Exception.Status): $($_.Exception.Message))"
            [IO.File]::WriteAllText((Join-Path $OUT_DIR "${prefix}_error.txt"), $_.Exception.ToString(), $utf8)
            return $null
        }
    }
    catch {
        Write-Host "(요청 실패 — $($_.Exception.Message))"
        [IO.File]::WriteAllText((Join-Path $OUT_DIR "${prefix}_error.txt"), $_.Exception.ToString(), $utf8)
        return $null
    }

    # 응답 헤더 · 본문 저장
    $hdr = "HTTP $([int]$resp.StatusCode) $($resp.StatusDescription)`r`n"
    foreach ($k in $resp.Headers.AllKeys) { $hdr += "${k}: $($resp.Headers[$k])`r`n" }
    [IO.File]::WriteAllText((Join-Path $OUT_DIR "${prefix}_headers.txt"), $hdr, $utf8)

    $ms = New-Object IO.MemoryStream
    $rs = $resp.GetResponseStream(); $rs.CopyTo($ms); $rs.Close(); $resp.Close()
    $raw = $ms.ToArray()
    [IO.File]::WriteAllBytes((Join-Path $OUT_DIR "${prefix}_body.bin"), $raw)

    # 해석·판정 없이 서버가 준 그대로 보여 준다.
    $text = $utf8.GetString($raw)
    Write-Host "--- 응답 헤더 ---"
    Write-Host $hdr.TrimEnd()
    if ($resp.ContentType -match "json|text") {
        Write-Host "--- 응답 본문 ---"
        Write-Host $text
    }
    else {
        Write-Host "--- 응답 본문(바이너리·multipart, 앞 1500자만 표시) ---"
        $preview = if ($text.Length -gt 1500) { $text.Substring(0, 1500) } else { $text }
        Write-Host ($preview -replace '[^ -~가-힣\r\n\t]', '.')
        Write-Host "(전체: ${prefix}_body.bin, 크기 $($raw.Length) 바이트)"
    }
    return $text
}

Write-Host "결과 폴더: $OUT_DIR"

# ---------- 1. 토큰 발급 ----------
$text = Invoke-Step "1. POS 토큰 발급" "1_token" "GET" `
    "$HOST_URL$URI_TOKEN`?terminal_product_number=$TERMINAL_PRODUCT_NUMBER&terminal_id=$TERMINAL_ID" "" ""

# 1번 응답의 token 값을 2~4번 Authorization 헤더에 넣는다(없으면 빈 값으로 그대로 보낸다).
$TOKEN = if ($text) { Get-JsonField $text "token" } else { "" }
Write-Host ""
if ($TOKEN_OVERRIDE) {
    Write-Host "1번 응답 token: $(if ($TOKEN) { $TOKEN } else { '(없음)' })"
    $TOKEN = $TOKEN_OVERRIDE
    Write-Host "2~4번에 쓸 token: $TOKEN  ← TOKEN_OVERRIDE 값"
}
else {
    Write-Host "2~4번에 쓸 token: $(if ($TOKEN) { $TOKEN } else { '(1번 응답에 token 없음 — 빈 값으로 보냄)' })"
}

# ---------- 2. 버전 확인 ----------
if ($RUN_VERSION) {
    if ($VERSION_SEND_MODE -eq "body") {
        $body = "{`"model_code`":`"$MODEL_CODE`",`"prog_type_code`":`"$PROG_TYPE_CODE`",`"prog_ver_code`":`"$CURRENT_VER`"}"
        Invoke-Step "2. 펌웨어 버전 확인 (JSON 본문)" "2_version" "GET" "$HOST_URL$URI_VERSION" $TOKEN $body | Out-Null
    }
    else {
        Invoke-Step "2. 펌웨어 버전 확인 (쿼리 문자열)" "2_version" "GET" `
            "$HOST_URL$URI_VERSION`?model_code=$MODEL_CODE&prog_type_code=$PROG_TYPE_CODE&prog_ver_code=$CURRENT_VER" $TOKEN "" | Out-Null
    }
}

# ---------- 3. 다운로드 ----------
if ($RUN_DOWNLOAD) {
    if ($SEND_MODE_34 -eq "query") {
        $qs = "model_code=$MODEL_CODE&prog_type_code=$PROG_TYPE_CODE&prog_ver_code=$TARGET_VER"
        Invoke-Step "3. 펌웨어 업데이트(다운로드) (쿼리 문자열)" "3_download" "POST" "$HOST_URL$URI_DOWNLOAD`?$qs" $TOKEN "" $ACCEPT_DOWNLOAD | Out-Null
    }
    else {
        $body = "{`"model_code`":`"$MODEL_CODE`",`"prog_type_code`":`"$PROG_TYPE_CODE`",`"prog_ver_code`":`"$TARGET_VER`"}"
        Invoke-Step "3. 펌웨어 업데이트(다운로드) (JSON 본문)" "3_download" "POST" "$HOST_URL$URI_DOWNLOAD" $TOKEN $body $ACCEPT_DOWNLOAD | Out-Null
    }
}

# ---------- 4. 완료 보고 ----------
if ($RUN_CONFIRM) {
    if ($SEND_MODE_34 -eq "query") {
        $qs = "${POS_UNIQUE_FIELD}=$POS_UNIQUE_NO&model_code=$MODEL_CODE&prog_type_code=$PROG_TYPE_CODE&prog_ver_code=$TARGET_VER&${REG_NO_FIELD}=$REG_NO&term_no=$TERM_NO"
        Invoke-Step "4. 펌웨어 업데이트 완료 (쿼리 문자열)" "4_confirm" "POST" "$HOST_URL$URI_CONFIRM`?$qs" $TOKEN "" | Out-Null
    }
    else {
        $body = "{`"$POS_UNIQUE_FIELD`":`"$POS_UNIQUE_NO`",`"model_code`":`"$MODEL_CODE`",`"prog_type_code`":`"$PROG_TYPE_CODE`",`"prog_ver_code`":`"$TARGET_VER`",`"$REG_NO_FIELD`":`"$REG_NO`",`"term_no`":`"$TERM_NO`"}"
        Invoke-Step "4. 펌웨어 업데이트 완료 (JSON 본문)" "4_confirm" "POST" "$HOST_URL$URI_CONFIRM" $TOKEN $body | Out-Null
    }
}

Write-Host ""
Write-Host "끝. 결과 폴더: $OUT_DIR"
