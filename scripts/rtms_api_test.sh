#!/usr/bin/env bash
# RTMS 프로그램 업데이트 API 4종 수동 테스트(docs/app_update/PRD.md §3, §10 서버팀 확인용).
# 실행(Git Bash): bash scripts/rtms_api_test.sh
# 결과는 실행할 때마다 rtms_test_<시각>/ 폴더에 단계별로 남는다(요청 본문·응답 헤더·응답 본문).

# ======================================================================
#  입력값 — 이 블록만 고쳐서 쓴다
# ======================================================================
HOST="https://tbiz.kftcvan.or.kr"          # 테스트: tbiz / 운영: https://biz.kftcvan.or.kr

# URI (2~4번은 설계서 기준 — 서버에서 경로가 다르면 여기만 고친다)
URI_TOKEN="/token/tmstransfer"
URI_VERSION="/tmstransfer/program/version"
URI_DOWNLOAD="/tmstransfer/program/download"
URI_CONFIRM="/tmstransfer/program/download/confirm"

# 1번 토큰 발급
TERMINAL_PRODUCT_NUMBER="010000160000GIRO"
TERMINAL_ID="010000160000GIRO"

# 2~4번 공통
MODEL_CODE="P92"
PROG_TYPE_CODE="1100"

# 2번 버전 확인: 현재 버전(4자리, 1.0.1 = 0101)
CURRENT_VER="0101"
VERSION_SEND_MODE="query"                   # query = 쿼리 문자열 / body = JSON 본문(GET)

# 3번 다운로드 · 4번 완료: 받을(설치한) 버전
TARGET_VER="0102"

# 4번 완료 보고
POS_UNIQUE_NO="1234567890B"                 # 키오스크 고유번호 앞 11자리
REG_NO="1234567890"
TERM_NO="010000160000GIRO"
POS_UNIQUE_FIELD="pos_uniqure_no"           # 설계서 철자. 서버가 고쳤으면 pos_unique_no

# 실행할 단계(1 = 실행, 0 = 건너뜀). 1번은 2~4번의 토큰을 위해 항상 실행된다.
RUN_VERSION=1
RUN_DOWNLOAD=1
RUN_CONFIRM=1

# 토큰 강제 지정 — 비워 두면 1번 응답의 token을 쓴다. 값을 넣으면 1번 결과와 상관없이 이 값을 2~4번에 넣는다.
#   틀린 토큰: "invalid" 등 아무 문자열 / 만료 토큰: 10분 이상 지난 이전 실행의 1번 token 값
TOKEN_OVERRIDE=""

# 기타
SSL_NO_REVOKE=1                             # 1 = 인증서 폐기 확인 끔(사내망 CRYPT_E_NO_REVOCATION_CHECK 회피)
TIMEOUT_SEC=30                              # 요청당 최대 대기(초). 다운로드가 크면 늘린다
# ======================================================================

set -u

OUT_DIR="rtms_test_$(date +%Y%m%d_%H%M%S)"
mkdir -p "$OUT_DIR"

CURL_OPTS=(-sS --max-time "$TIMEOUT_SEC" -H "Accept: application/json" -H "User-Agent: TMSTRANSFER")
[ "$SSL_NO_REVOKE" = "1" ] && CURL_OPTS+=(--ssl-no-revoke)

# 응답 JSON에서 문자열 필드 하나를 꺼낸다(jq 없이). 없으면 빈 문자열.
json_field() {
    grep -o "\"$1\"[[:space:]]*:[[:space:]]*\"[^\"]*\"" "$2" 2>/dev/null | head -n1 | sed 's/.*:[[:space:]]*"\(.*\)"/\1/'
}

# 한 단계 실행: $1=단계 이름, $2=파일 접두어, 나머지=curl 인자
run_step() {
    local name="$1" prefix="$2"; shift 2
    echo
    echo "=================================================================="
    echo " $name"
    echo "=================================================================="
    local status
    status=$(curl "${CURL_OPTS[@]}" -D "$OUT_DIR/${prefix}_headers.txt" -o "$OUT_DIR/${prefix}_body.bin" -w "%{http_code}" "$@")
    local rc=$?
    if [ $rc -ne 0 ]; then
        echo "(응답 없음 — curl 종료코드 $rc, 오류 원문은 위 curl 메시지)"
        return 1
    fi
    # 해석·판정 없이 서버가 준 그대로 보여 준다.
    local ctype
    ctype=$(grep -i '^content-type:' "$OUT_DIR/${prefix}_headers.txt" | tail -n1 | tr -d '\r')
    echo "--- 응답 헤더 ---"
    tr -d '\r' < "$OUT_DIR/${prefix}_headers.txt"
    if echo "$ctype" | grep -qi 'json\|text'; then
        echo "--- 응답 본문 ---"
        cat "$OUT_DIR/${prefix}_body.bin"; echo
    else
        echo "--- 응답 본문(바이너리·multipart, 앞 1500바이트만 표시) ---"
        head -c 1500 "$OUT_DIR/${prefix}_body.bin" | tr -c '[:print:]\n\r\t' '.'; echo
        echo "(전체: $OUT_DIR/${prefix}_body.bin, 크기 $(wc -c < "$OUT_DIR/${prefix}_body.bin") 바이트)"
    fi
    return 0
}

echo "결과 폴더: $OUT_DIR"

# ---------- 1. 토큰 발급 ----------
run_step "1. POS 토큰 발급  GET $URI_TOKEN" "1_token" \
    -X GET "$HOST$URI_TOKEN?terminal_product_number=$TERMINAL_PRODUCT_NUMBER&terminal_id=$TERMINAL_ID"

# 1번 응답의 token 값을 2~4번 Authorization 헤더에 넣는다(없으면 빈 값으로 그대로 보낸다).
TOKEN=$(json_field token "$OUT_DIR/1_token_body.bin")
echo
if [ -n "$TOKEN_OVERRIDE" ]; then
    echo "1번 응답 token: ${TOKEN:-(없음)}"
    TOKEN="$TOKEN_OVERRIDE"
    echo "2~4번에 쓸 token: $TOKEN  ← TOKEN_OVERRIDE 값"
else
    echo "2~4번에 쓸 token: ${TOKEN:-(1번 응답에 token 없음 — 빈 값으로 보냄)}"
fi
AUTH=(-H "Authorization: Bearer $TOKEN")

# ---------- 2. 버전 확인 ----------
if [ "$RUN_VERSION" = "1" ]; then
    if [ "$VERSION_SEND_MODE" = "body" ]; then
        BODY="{\"model_code\":\"$MODEL_CODE\",\"prog_type_code\":\"$PROG_TYPE_CODE\",\"prog_ver_code\":\"$CURRENT_VER\"}"
        echo "$BODY" > "$OUT_DIR/2_version_request.json"
        run_step "2. 펌웨어 버전 확인  GET $URI_VERSION (JSON 본문)" "2_version" \
            -X GET "$HOST$URI_VERSION" "${AUTH[@]}" -H "Content-Type: application/json" -d "$BODY"
    else
        run_step "2. 펌웨어 버전 확인  GET $URI_VERSION (쿼리 문자열)" "2_version" \
            -X GET "$HOST$URI_VERSION?model_code=$MODEL_CODE&prog_type_code=$PROG_TYPE_CODE&prog_ver_code=$CURRENT_VER" "${AUTH[@]}"
    fi
fi

# ---------- 3. 다운로드 ----------
if [ "$RUN_DOWNLOAD" = "1" ]; then
    BODY="{\"model_code\":\"$MODEL_CODE\",\"prog_type_code\":\"$PROG_TYPE_CODE\",\"prog_ver_code\":\"$TARGET_VER\"}"
    echo "$BODY" > "$OUT_DIR/3_download_request.json"
    run_step "3. 펌웨어 업데이트(다운로드)  POST $URI_DOWNLOAD" "3_download" \
        -X POST "$HOST$URI_DOWNLOAD" "${AUTH[@]}" -H "Content-Type: application/json" -d "$BODY"
fi

# ---------- 4. 완료 보고 ----------
if [ "$RUN_CONFIRM" = "1" ]; then
    BODY="{\"$POS_UNIQUE_FIELD\":\"$POS_UNIQUE_NO\",\"model_code\":\"$MODEL_CODE\",\"prog_type_code\":\"$PROG_TYPE_CODE\",\"prog_ver_code\":\"$TARGET_VER\",\"reg_no\":\"$REG_NO\",\"term_no\":\"$TERM_NO\"}"
    echo "$BODY" > "$OUT_DIR/4_confirm_request.json"
    run_step "4. 펌웨어 업데이트 완료  POST $URI_CONFIRM" "4_confirm" \
        -X POST "$HOST$URI_CONFIRM" "${AUTH[@]}" -H "Content-Type: application/json" -d "$BODY"
fi

echo
echo "끝. 결과 폴더: $(pwd)/$OUT_DIR"
