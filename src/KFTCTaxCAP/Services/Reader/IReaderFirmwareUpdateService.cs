using System;
using System.Threading;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 리더기 펌웨어 업데이트 서비스 계약(docs/reader_update/development_plan.md 계약 C1~C4). 인스턴스 하나가 리더기 하나(1 또는 2)를
    /// 맡는다 — 리더기 번호는 생성 시 정한다. 화면(<c>ViewModels/ReaderUpdate</c>)은 이 인터페이스에만 기댄다 — DLL·리더기 전문·RTMS 통신은
    /// 구현체(Phase 56·57)의 일이고, Phase 55에서는 <see cref="FakeReaderFirmwareUpdateService"/>가 대신한다.
    ///
    /// <para>모든 메서드는 실패를 예외가 아니라 <see cref="ReaderFirmwareUpdateOutcome"/>으로 돌려준다. 취소 토큰을 당기면
    /// <see cref="ReaderFirmwareUpdateOutcomeKind.Cancelled"/>로 끝난다 — 단 <see cref="UpdateAsync"/>는 진행 단계가
    /// <see cref="ReaderFirmwareUpdateStage.Transferring"/>에 들어간 뒤의 취소를 무시한다(계약 C3, 리더기 쓰기 중단 = 펌웨어 손상 위험).</para>
    /// </summary>
    internal interface IReaderFirmwareUpdateService
    {
        /// <summary>리더기 번호(1 또는 2).</summary>
        int ReaderNumber { get; }

        /// <summary>`0D "CKMOD"` — 리더기 정보·XMODEM 지원 여부.</summary>
        Task<ReaderFirmwareInfoResult> CheckReaderAsync(CancellationToken ct);

        /// <summary>서버 ①② — 최신 버전과 내역(최신순).</summary>
        Task<ReaderFirmwareVersionsResult> GetVersionsAsync(CancellationToken ct);

        /// <summary>
        /// 리더기 응답 대기 — 업데이트 창의 다시 시도·업데이트 성공 뒤 재조회가 쓴다(<see cref="ReaderRestartWait"/>, 3초 간격·최대 60초, Phase 56 계약 C13).
        /// 실제 서비스는 <c>0x61</c> 첫 버전 응답을 기다린 뒤 `CKMOD`로 정보를 다시 읽고, 가짜 서비스는 `CKMOD`를 반복한다. 시간 안에 응답이 없으면 실패 결과를 돌려준다.
        /// </summary>
        Task<ReaderFirmwareInfoResult> WaitForReaderAsync(CancellationToken ct);

        /// <summary>
        /// 내려받기 → 리더기 전송 → 버전 확인. 버전 확인은 전송 직전 <c>0x61</c>로 저장한 업데이트 전 버전을 기준으로 재부팅 판정(<see cref="ReaderRestartWait"/>, PRD §4-7)을 한 뒤
        /// F/W 버전을 목표와 비교한다 — 재부팅 뒤 무응답이면 <see cref="ReaderFirmwareUpdateOutcomeKind.RestartNoResponse"/>, 옛 버전·규칙 밖 버전만이면
        /// <see cref="ReaderFirmwareUpdateOutcomeKind.VersionMismatch"/>. 성공이면 ④ 첫 시도 결과까지 Verifying에 머문 뒤 돌아온다(④ 실패여도 성공, 계약 C22).
        /// 진행은 <paramref name="progress"/>로 Checking → Downloading(바이트 증가) → Transferring(바이트 증가) → Verifying 순으로 보고한다.
        /// Transferring 진입 뒤에는 <paramref name="ct"/>를 무시한다.
        /// </summary>
        Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress>? progress, CancellationToken ct);
    }
}
