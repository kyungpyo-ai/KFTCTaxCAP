using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>가짜 서비스 동작 시나리오(docs/reader_update/development_plan.md 계약 C5).</summary>
    internal enum FakeReaderFirmwareScenario
    {
        /// <summary>정상 — 새 버전 3개, 업데이트 성공.</summary>
        Normal,

        /// <summary>정상 — 새 버전 5개 + 이전 버전 1개(전체 내역 보기·하향 입력 확인용), 업데이트 성공.</summary>
        NormalManyVersions,

        /// <summary>이미 최신(현재 = 최신, 이전 버전만 있음).</summary>
        UpToDate,

        /// <summary>`CKMOD` 설정 결과에 'X' 없음.</summary>
        NotSupported,

        /// <summary>`CKMOD` 응답 없음.</summary>
        ReaderNoResponse,

        /// <summary>서버 ①② 거절.</summary>
        ServerError,

        /// <summary>정상 조회, 업데이트 중 내려받기 실패.</summary>
        DownloadFailed,

        /// <summary>정상 조회, 업데이트 중 리더기 전송 실패.</summary>
        TransferFailed,

        /// <summary>정상 조회, 전송 뒤 버전 불일치.</summary>
        VersionMismatch,

        /// <summary>정상 조회, 전송 뒤 리더기가 재부팅하느라 처음 몇 번(<see cref="FakeReaderFirmwareUpdateService.SlowRestartFailures"/>) `CKMOD`에 응답하지 않다가 응답 — 업데이트 성공.</summary>
        RestartSlow,

        /// <summary>정상 조회, 전송 뒤 재부팅 대기 시간 안에 리더기가 응답하지 않음(<see cref="ReaderFirmwareUpdateOutcomeKind.RestartNoResponse"/>). 그 뒤의 `CKMOD`(창의 다시 시도)는 응답한다 — 늦게 켜진 리더기.</summary>
        RestartNoResponse,

        /// <summary>서버 ①②가 끝나지 않음(취소될 때까지) — 불러오는 중 화면용. `CKMOD`는 정상(창을 열기 전에 끝나야 하므로, 2026-12-09).</summary>
        LoadingForever,

        /// <summary>서버 ①② 연결 실패(시간 초과·연결 불가 — 계약 C29). 실제 서비스가 RTMS <c>Timeout</c>/<c>NetworkError</c>에서 돌려주는 결과와 같은 모양.</summary>
        ServerNetworkError,
    }

    /// <summary>
    /// 가짜 리더기 펌웨어 업데이트 서비스(계약 C5). DLL·리더기·서버를 부르지 않는다. Phase 57 전까지 운영 경로의 업데이트 버튼(개발용 빌드)도
    /// 이것(<see cref="FakeReaderFirmwareScenario.Normal"/>)으로 동작한다 — 배포본은 버튼이 "준비 중" 안내만 띄운다.
    ///
    /// <para>버전은 F/W 4자리(PRD §9 #13 확정): 현재 <c>1100</c>, 최신 <c>1200</c>. 진행 보고 순서는 실제와 같다 — Checking → Downloading(바이트 증가)
    /// → Transferring(바이트 증가) → Verifying. Transferring 진입 뒤에는 취소 토큰을 무시한다(계약 C3). 성공하면 이 인스턴스의 현재 F/W 버전이
    /// 목표로 바뀌어 다음 <see cref="CheckReaderAsync"/>가 새 버전을 돌려준다(성공 뒤 업데이트 창 재조회 확인용).</para>
    /// </summary>
    internal sealed class FakeReaderFirmwareUpdateService : IReaderFirmwareUpdateService
    {
        internal const string DefaultCurrentVersion = "1100";
        internal const string DefaultLatestVersion = "1200";

        /// <summary>가짜 펌웨어 크기 — 리더기 전송 표시 예 <c>412 / 664 KB</c>(PRD §5.4)와 같은 크기.</summary>
        internal const long FakeFirmwareBytes = 664L * 1024;

        private const int ProgressSlices = 10;

        /// <summary><see cref="FakeReaderFirmwareScenario.RestartSlow"/>에서 전송 뒤 응답하지 않는 `CKMOD` 횟수.</summary>
        internal const int SlowRestartFailures = 3;

        private readonly FakeReaderFirmwareScenario _scenario;
        private readonly TimeSpan _queryDelay;
        private readonly TimeSpan _stageDelay;
        private readonly TimeSpan _restartInterval;
        private readonly TimeSpan _restartTimeout;
        private string _currentFirmware;

        /// <summary>재부팅 중 — 이 값이 0보다 크면 `CKMOD`가 응답하지 않고 1 줄어든다. <see cref="int.MaxValue"/>면 업데이트의 대기 동안 계속 응답하지 않는다.</summary>
        private int _restartFailuresLeft;

        /// <param name="readerNumber">리더기 번호(1 또는 2).</param>
        /// <param name="scenario">동작.</param>
        /// <param name="queryDelay">`CKMOD`·①② 각각의 지연.</param>
        /// <param name="stageDelay">업데이트 단계 하나의 지연(내려받기·전송은 이 시간에 걸쳐 바이트를 나눠 보고).</param>
        /// <param name="restartInterval">재부팅 대기 반복 간격(생략하면 실제 값 <see cref="ReaderRestartWait.DefaultInterval"/>).</param>
        /// <param name="restartTimeout">재부팅 대기 최대 시간(생략하면 실제 값 <see cref="ReaderRestartWait.DefaultTimeout"/>).</param>
        internal FakeReaderFirmwareUpdateService(int readerNumber, FakeReaderFirmwareScenario scenario = FakeReaderFirmwareScenario.Normal,
            TimeSpan? queryDelay = null, TimeSpan? stageDelay = null, TimeSpan? restartInterval = null, TimeSpan? restartTimeout = null)
        {
            _restartInterval = restartInterval ?? ReaderRestartWait.DefaultInterval;
            _restartTimeout = restartTimeout ?? ReaderRestartWait.DefaultTimeout;
            ReaderNumber = readerNumber;
            _scenario = scenario;
            _queryDelay = queryDelay ?? TimeSpan.FromMilliseconds(600);
            _stageDelay = stageDelay ?? TimeSpan.FromMilliseconds(1500);
            _currentFirmware = scenario == FakeReaderFirmwareScenario.UpToDate ? DefaultLatestVersion : DefaultCurrentVersion;
        }

        public int ReaderNumber { get; }

        internal FakeReaderFirmwareScenario Scenario => _scenario;

        public async Task<ReaderFirmwareInfoResult> CheckReaderAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(_queryDelay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
            }

            if (_restartFailuresLeft > 0)
            {
                if (_restartFailuresLeft != int.MaxValue)
                    _restartFailuresLeft--;
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, "가짜 — 재부팅 중 CKMOD 응답 없음"), null);
            }

            if (_scenario == FakeReaderFirmwareScenario.ReaderNoResponse)
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, "가짜 — CKMOD 응답 없음"), null);

            // 고유번호 = 모델코드 3 + YYMM 4 + 일련 4(2026-12-09 사용자 확인 — 예 "R10" + "2501" + "0001").
            string serial = "R102501" + (ReaderNumber == 2 ? "0002" : "0001");
            var info = new ReaderFirmwareInfo(
                modelName: "KFTC-IC1000",
                serialNumber: serial,
                firmwareVersion: _currentFirmware,
                supportsXmodem: _scenario != FakeReaderFirmwareScenario.NotSupported);
            return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Success(), info);
        }

        public async Task<ReaderFirmwareVersionsResult> GetVersionsAsync(CancellationToken ct)
        {
            try
            {
                if (_scenario == FakeReaderFirmwareScenario.LoadingForever)
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                await Task.Delay(_queryDelay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
            }

            if (_scenario == FakeReaderFirmwareScenario.ServerError)
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError("320", "펌웨어 버전 정보 없음"), null);
            if (_scenario == FakeReaderFirmwareScenario.ServerNetworkError)
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.NetworkFailure(ReaderFirmwareUpdateOutcomeKind.ServerError, "가짜 — ① Timeout"), null);

            return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.Success(), BuildVersions(_scenario));
        }

        /// <summary>
        /// 실서버 리더기 1008 <c>progDetail</c> 원문(2026-12-11 실기 C14 수집, 계약 C27) — 머리 기호 <c>□</c>, 하위 항목 3칸 들여쓰기 <c>   -</c>·<c>   (</c>,
        /// 줄 끝 공백이 섞여 있다. <see cref="FakeReaderFirmwareScenario.Normal"/>의 최신 버전 상세로 써서 갤러리·하네스가 "원문 그대로" 표시를 확인한다.
        /// </summary>
        internal const string RealServerDetailSample =
            "□ 특정 해외카드 리딩 오류 수정 \n   - 9F02 AmountAuthN 거래금액 설정 오류 수정\n   - ATR 버퍼사이즈 늘림\n□ IC거래완료 처리중 카드삽입 여부 확인 로직 수정\n   (삽입 여부 부분 구간 추가)\n□ ACN암호화 기능 추가";

        /// <summary>시나리오별 서버 내역(최신순). 갤러리도 같은 데이터를 쓴다.</summary>
        internal static ReaderFirmwareVersions BuildVersions(FakeReaderFirmwareScenario scenario)
        {
            string[] versions = scenario switch
            {
                FakeReaderFirmwareScenario.NormalManyVersions => new[] { "1200", "1190", "1180", "1170", "1150", "1050" },
                FakeReaderFirmwareScenario.UpToDate => new[] { "1200", "1150", "1100" },
                _ => new[] { "1200", "1180", "1150" },
            };
            int[] detailLines = { 3, 2, 1, 2, 3, 1 };
            var entries = versions.Select((v, i) => scenario == FakeReaderFirmwareScenario.Normal && i == 0
                ? new ReaderFirmwareVersionEntry(v, "리더기 펌웨어 " + v + " 개요 테스트(실서버 1008 상세 원문)", RealServerDetailSample)
                : new ReaderFirmwareVersionEntry(
                    v,
                    $"리더기 펌웨어 {v} 개요 테스트",
                    string.Join("\r\n", Enumerable.Range(1, detailLines[i % detailLines.Length]).Select(n => $"- 리더기 펌웨어 {v} 변경 사항 테스트{n}"))));
            return new ReaderFirmwareVersions(versions[0], entries);
        }

        public async Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress>? progress, CancellationToken ct)
        {
            try
            {
                // 1 확인
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Checking));
                await Task.Delay(Slice(2), ct).ConfigureAwait(false);

                // 2 내려받기(바이트 증가)
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, 0, FakeFirmwareBytes));
                for (int i = 1; i <= ProgressSlices; i++)
                {
                    await Task.Delay(Slice(ProgressSlices), ct).ConfigureAwait(false);
                    if (_scenario == FakeReaderFirmwareScenario.DownloadFailed && i == ProgressSlices / 2)
                        return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.DownloadFailed, "가짜 — 내려받기 중단"));
                    progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, FakeFirmwareBytes * i / ProgressSlices, FakeFirmwareBytes));
                }
            }
            catch (OperationCanceledException)
            {
                return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled, "확인·내려받기 단계에서 취소"));
            }

            // 3 리더기 전송 — 여기부터 취소 무시(계약 C3). 지연에도 토큰을 넘기지 않는다.
            progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 0, FakeFirmwareBytes));
            for (int i = 1; i <= ProgressSlices; i++)
            {
                await Task.Delay(Slice(ProgressSlices)).ConfigureAwait(false);
                if (_scenario == FakeReaderFirmwareScenario.TransferFailed && i == 6)
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed, "가짜 — 패킷 재시도 초과"));
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, FakeFirmwareBytes * i / ProgressSlices, FakeFirmwareBytes));
            }

            // 전송 완료 — 리더기가 새 F/W로 재부팅한다(버전 불일치 시나리오는 옛 버전으로 남는다).
            if (_scenario != FakeReaderFirmwareScenario.VersionMismatch)
                _currentFirmware = targetVersion;
            _restartFailuresLeft = _scenario switch
            {
                FakeReaderFirmwareScenario.RestartSlow => SlowRestartFailures,
                FakeReaderFirmwareScenario.RestartNoResponse => int.MaxValue,
                _ => 0,
            };

            // 4 버전 확인 — 재부팅 대기(반복 `CKMOD`). 취소 무시(전송 뒤).
            progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Verifying));
            ReaderFirmwareInfoResult check = await WaitForReaderAsync(CancellationToken.None).ConfigureAwait(false);
            if (_restartFailuresLeft == int.MaxValue)
                _restartFailuresLeft = 0; // 대기가 끝난 뒤에는 응답한다(늦게 켜진 리더기 — 창의 다시 시도 확인용)

            if (!check.Outcome.IsSuccess || check.Info is null)
                return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.RestartNoResponse,
                    $"가짜 — 재부팅 대기 {_restartTimeout.TotalSeconds:0}초 초과 ({check.Outcome})"));

            if (!string.Equals(check.Info.FirmwareVersion, targetVersion, StringComparison.Ordinal))
                return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.VersionMismatch, $"가짜 — 리더기 버전 {check.Info.FirmwareVersion}, 목표 {targetVersion}"));

            return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Success(), check.Info.FirmwareVersion);
        }

        public Task<ReaderFirmwareInfoResult> WaitForReaderAsync(CancellationToken ct) =>
            ReaderRestartWait.PollAsync(CheckReaderAsync, _restartInterval, _restartTimeout, ct);

        private TimeSpan Slice(int parts) => TimeSpan.FromTicks(Math.Max(1, _stageDelay.Ticks / parts));
    }
}
