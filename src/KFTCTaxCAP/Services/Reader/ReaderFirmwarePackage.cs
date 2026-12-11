using System;
using System.Linq;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary><see cref="ReaderFirmwarePackage.TakeFirmware"/> 결과.</summary>
    internal sealed class ReaderFirmwareFileResult
    {
        private ReaderFirmwareFileResult(byte[]? firmware, string? failure)
        {
            Firmware = firmware;
            Failure = failure;
        }

        internal bool IsSuccess => Firmware is not null;

        /// <summary>리더기에 보낼 펌웨어 바이트(받은 파일 그대로, 정확한 길이의 새 배열). 호출자가 다 쓴 뒤 <see cref="Array.Clear(Array, int, int)"/>한다.</summary>
        internal byte[]? Firmware { get; }

        /// <summary>실패 사유(로그용 한국어 한 줄). 성공이면 null.</summary>
        internal string? Failure { get; }

        internal static ReaderFirmwareFileResult Ok(byte[] firmware) => new(firmware, null);

        internal static ReaderFirmwareFileResult Fail(string failure) => new(null, failure);
    }

    /// <summary>
    /// ③ 내려받은 리더기 펌웨어 파일을 리더기에 보낼 바이트로 넘긴다(docs/reader_update/PRD.md §4.1 ③, development_plan.md 계약 C24 — 사용자 확정 2026-12-10).
    /// ③ 파일은 <b>펌웨어 원본 그대로</b>(<c>.bin</c>·<c>.tar</c> 등)이다 — 압축을 풀거나 가공하지 않고(zip이 와도 그대로), 확장자도 검사하지 않는다.
    /// 여기서 하는 일은 크기 범위(1바이트~<see cref="MaxFirmwareBytes"/>, DLL <c>Reader_FirmwareUpdateXmodem</c> 인수 범위 — PRD §3.6) 검사와,
    /// 응답 버퍼의 한 구간을 정확한 길이 배열로 복사하는 것뿐이다(DLL은 배열 전체 길이를 펌웨어 크기로 쓴다). 디스크에 쓰지 않는다.
    /// 크기·해시 검증(<c>DownloadVerifier</c>)은 호출자가 먼저 한다. 범위를 벗어나면 서비스가 <see cref="ReaderFirmwareUpdateOutcomeKind.VerifyMismatch"/>로 돌려준다.
    /// </summary>
    internal static class ReaderFirmwarePackage
    {
        /// <summary>펌웨어 크기 상한 4MiB(DLL 상한 — 초과는 <c>INVALID_ARGUMENT</c>, PRD §3.6).</summary>
        internal const int MaxFirmwareBytes = 4 * 1024 * 1024;

        /// <param name="file">③ 응답의 파일 구간(응답 버퍼 안). 호출자가 이 버퍼를 나중에 지운다.</param>
        /// <param name="maxFirmwareBytes">상한(기본 4MiB).</param>
        internal static ReaderFirmwareFileResult TakeFirmware(ArraySegment<byte> file, int maxFirmwareBytes = MaxFirmwareBytes)
        {
            if (file.Array is null || file.Count <= 0)
                return ReaderFirmwareFileResult.Fail("내려받은 펌웨어 파일이 0바이트");
            if (file.Count > maxFirmwareBytes)
                return ReaderFirmwareFileResult.Fail($"내려받은 펌웨어 파일이 {file.Count}바이트 — 상한 {maxFirmwareBytes}바이트 초과");

            var firmware = new byte[file.Count];
            Buffer.BlockCopy(file.Array, file.Offset, firmware, 0, file.Count);
            return ReaderFirmwareFileResult.Ok(firmware);
        }

        /// <summary>로그용 파일 이름 — 제어 문자를 빼고 100자로 자른다(서버 유래 문자열). 없으면 "-".</summary>
        internal static string SafeName(string? name)
        {
            if (string.IsNullOrEmpty(name))
                return "-";
            string cleaned = new string(name!.Where(c => !char.IsControl(c)).ToArray());
            return cleaned.Length <= 100 ? cleaned : cleaned.Substring(0, 100) + "…";
        }
    }
}
