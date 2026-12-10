using System;
using System.Text;

namespace KFTCTaxCAP.Protocol.Reader
{
    /// <summary>
    /// `[0D]` 리더기 설정 요청 Data 조립(SPEC §3.36, PDF p.84 — 설정 데이터 길이 9(2) '0' 왼쪽 패딩 + 설정 데이터 V(99)).
    /// STX/길이/ETX/LRC는 DLL(`Reader_SendCommand`)이 붙인다 — 이 클래스는 Data만 만든다(KeyDownloadRequestBuilder와 같은 관례).
    /// 예: <c>CKMOD</c> → <c>"05CKMOD"</c>(7바이트, docs/reader_dll/API명세서.md §17·펌웨어업데이트_앱세션전달.md §5).
    ///
    /// <para><b><c>XMMOD</c>는 만들지 않는다</b> — DLL `Reader_FirmwareUpdateXmodem`이 보낸다. 앱이 `Reader_SendCommand`로 보내면 리더기만
    /// 업데이트 모드로 들어가고 'C'/ACK가 일반 전문 처리로 들어가 LRC_ERROR·FRAME_STALL이 된다(펌웨어업데이트_앱세션전달.md §1-1).
    /// 그래서 이 조립기는 <c>XMMOD</c> 입력을 예외로 거절한다(호출자 실수 — 응답 파서의 "예외 없음" 관례는 여기 해당하지 않는다).</para>
    /// </summary>
    internal static class ReaderSettingRequestBuilder
    {
        /// <summary>리더기 고유번호 및 업데이트 방식 확인.</summary>
        internal const string CheckMode = "CKMOD";

        /// <summary>업데이트 모드 — 앱이 보내지 않는다(DLL 전용). 거절 판정용 상수.</summary>
        internal const string XmodemModeReserved = "XMMOD";

        internal const int LengthFieldLength = 2;
        internal const int MaxSettingDataLength = 99;

        /// <summary><c>"05CKMOD"</c>.</summary>
        internal static byte[] BuildCheckMode() => Build(CheckMode);

        internal static byte[] Build(string settingData)
        {
            if (settingData is null)
                throw new ArgumentNullException(nameof(settingData));
            if (settingData.Length == 0 || settingData.Length > MaxSettingDataLength)
                throw new ArgumentException($"설정 데이터 길이 {settingData.Length} — 1~{MaxSettingDataLength}자여야 합니다.", nameof(settingData));
            if (string.Equals(settingData, XmodemModeReserved, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("XMMOD는 앱이 보내지 않는다 — Reader_FirmwareUpdateXmodem(DLL)이 보낸다.", nameof(settingData));
            foreach (char c in settingData)
            {
                if (c < 0x20 || c > 0x7E)
                    throw new ArgumentException("설정 데이터는 출력 가능한 ASCII여야 합니다.", nameof(settingData));
            }

            string text = settingData.Length.ToString("D2") + settingData;
            return Encoding.ASCII.GetBytes(text);
        }
    }
}
