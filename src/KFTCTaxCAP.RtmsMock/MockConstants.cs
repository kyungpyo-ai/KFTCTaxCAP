namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 가짜 서버가 흉내 내는 RTMS 계약 값. 전부 docs/app_update/PRD.md §3과 서버 샘플
    /// (docs/app_update/api/tms api 통신 샘플 (1).txt)에서 직접 옮겼다 — 본 앱 코드에서 가져오지 않는다(독립성 원칙).
    /// </summary>
    internal static class MockConstants
    {
        public const int DefaultPort = 18080;

        // ---- 경로·메서드: PRD §3.2~§3.5 제목 ----
        public const string PathToken = "/token/tmstransfer";                          // ① GET
        public const string PathVersion = "/tmstransfer/program/version";              // ② GET (쿼리 문자열)
        public const string PathDownload = "/tmstransfer/program/download";            // ③ POST (JSON 본문)
        public const string PathConfirm = "/tmstransfer/program/download/confirm";     // ④ POST (JSON 본문)

        // 시나리오 대상 API 이름(제어 주소 api= 값과 요청 기록 "api" 칸에 쓴다).
        public const string ApiToken = "token";
        public const string ApiVersion = "version";
        public const string ApiDownload = "download";
        public const string ApiConfirm = "confirm";

        // ---- ① 요청 쿼리 이름(PRD §3.2 — 스네이크 표기) · 단말 값 ----
        public const string QTerminalProductNumber = "terminal_product_number";
        public const string QTerminalId = "terminal_id";
        /// <summary>PRD §3.2 "두 값 모두 010000160000GIRO". 다른 값이면 900(우리 원 단말기 아님)으로 응답한다.</summary>
        public const string OurTerminalValue = "010000160000GIRO";

        // ---- ②③④ 요청 필드 이름(PRD §3.3~§3.5) ----
        public const string FModelCode = "model_code";
        public const string FProgTypeCode = "prog_type_code";
        public const string FProgVerCode = "prog_ver_code";
        public const string FPosUniqueNo = "term_unique_no";   // 서버 철자(설계서의 `pos_uniqure_no`는 틀림, PRD §3.5)
        public const string FRegNo = "reg_no";
        public const string FTermNo = "term_no";

        // ---- 응답 공통 ----
        public const string RespOk = "000";
        public const string MsgOk = "정상 완료";                        // UTF-8 13바이트
        public const string Resp900 = "900";
        public const string Msg900 = "우리 원 단말기 아님";            // PRD §3.2 응답코드 설명
        public const string Resp320 = "320";
        public const string Msg320 = "프로그램 버전 정보 없음";        // 샘플 (1) — UTF-8 33바이트

        /// <summary>
        /// 토큰 오류 respCode — **가상값**. 실서버의 토큰 오류·만료 응답코드는 아직 확인되지 않았다(PRD §3.1.1:
        /// 값은 확인하지 않고 000이 아니면 종료). 가짜 서버는 HTTP 401 + JSON으로 이 값을 돌려준다.
        /// </summary>
        public const string RespTokenError = "401";
        public const string MsgTokenError = "유효하지 않은 토큰입니다.";

        /// <summary>파라미터 오류 등 서버 공통 오류(PRD §3.1 실측 — HTTP 200 + text/plain, respCode 없음).</summary>
        public const string TextInternalError = "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다.";

        /// <summary>② progTypeName — 서버 샘플 (1) 값.</summary>
        public const string ProgTypeName = "국세 베리어프리";

        public const string ContentTypeJson = "application/json;charset=UTF-8";
        public const string ContentTypeText = "text/plain;charset=UTF-8";
        public const string ContentTypeZip = "application/zip";

        /// <summary>① 토큰 유효시간(PRD §3.2 "유효 10분").</summary>
        public const int TokenLifetimeMinutes = 10;
    }
}
