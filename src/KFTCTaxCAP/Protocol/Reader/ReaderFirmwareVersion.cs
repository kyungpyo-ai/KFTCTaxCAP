namespace KFTCTaxCAP.Protocol.Reader
{
    /// <summary>
    /// 리더기 F/W 버전 추출·변환 — **이 한 곳에서만** 한다(docs/reader_update/development_plan.md 계약 C10, PRD §4-7).
    ///
    /// <para>위치: 리더기 인증 식별 번호(16) = H/W 모델명(12, '#' 왼쪽 패딩) + F/W 버전(4). `0x1D`(CKMOD 응답, SPEC §3.36 PDF p.85)와
    /// `0x71`(상태체크 응답, SPEC §3.2 PDF p.17) 둘 다 같은 16자리 필드를 싣는다 — 끝 4자리가 F/W 버전이다.</para>
    ///
    /// <para>변환(사용자 확정 2026-12-10): 리더기가 주는 값은 4자리이고 첫째 자리만 영문일 수 있다(DP636X <c>K212</c>). 앱은 첫째 자리가
    /// 영문(A~Z, a~z)이면 <c>0</c>으로 바꾼 숫자 4자리(<c>K212</c>→<c>0212</c>)를 리더기 버전으로 쓴다 — 서버 요청·비교·재부팅 판정·화면 모두
    /// 바꾼 값이고, 로그에는 원래 값도 남긴다. 나머지 3자리가 숫자가 아니거나 첫째 자리가 숫자·영문이 아니면 변환 실패.</para>
    /// </summary>
    internal static class ReaderFirmwareVersion
    {
        internal const int ModelNameLength = 12;
        internal const int VersionLength = 4;

        /// <summary>리더기 인증 식별 번호 길이(12 + 4).</summary>
        internal const int AuthIdLength = ModelNameLength + VersionLength;

        /// <summary>
        /// 인증 식별 번호 16자리에서 F/W 버전을 꺼낸다. <paramref name="raw"/> = 리더기가 준 끝 4자리 그대로, <paramref name="app"/> = 앱 값.
        /// 길이가 16이 아니거나 변환에 실패하면 false(둘 다 빈 문자열이 아닐 수 있다 — 실패해도 <paramref name="raw"/>는 로그용으로 채운다).
        /// </summary>
        internal static bool TryFromAuthId(string? authId, out string raw, out string app)
        {
            raw = string.Empty;
            app = string.Empty;
            if (authId is null || authId.Length != AuthIdLength)
                return false;

            raw = authId.Substring(ModelNameLength, VersionLength);
            return TryToAppValue(raw, out app);
        }

        /// <summary>리더기 F/W 4자리 → 앱 값(첫째 자리 영문 → <c>0</c>). 4자리가 아니면·나머지 3자리가 숫자가 아니면 false.</summary>
        internal static bool TryToAppValue(string? raw, out string app)
        {
            app = string.Empty;
            if (raw is null || raw.Length != VersionLength)
                return false;

            char first = raw[0];
            char mapped;
            if (first >= '0' && first <= '9')
                mapped = first;
            else if ((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z'))
                mapped = '0';
            else
                return false;

            for (int i = 1; i < VersionLength; i++)
            {
                if (raw[i] < '0' || raw[i] > '9')
                    return false;
            }

            app = mapped + raw.Substring(1);
            return true;
        }

        /// <summary>인증 식별 번호 앞 12자리에서 '#' 왼쪽 패딩을 뗀 H/W 모델명(16자리가 아니면 빈 문자열).</summary>
        internal static string ModelNameFromAuthId(string? authId)
        {
            if (authId is null || authId.Length != AuthIdLength)
                return string.Empty;

            return authId.Substring(0, ModelNameLength).TrimStart('#');
        }
    }
}
