using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.ReaderUpdate;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// <c>--reader-update-ui-test self</c>(개발 전용, docs/reader_update/development_plan.md P55-1~P55-3 확인). 창 없이 운영 코드 그대로 검증한다 —
/// ① 가짜 서비스(<see cref="FakeReaderFirmwareUpdateService"/>) 시나리오별 결과와 진행 보고 순서, 취소 토큰(1·2단계 → Cancelled, 3단계 → 무시, 계약 C3),
/// ② 리더기 업데이트 창 ViewModel의 상태·입력 검증(서버 내역 문자열 일치, F/W 기준)·업데이트 흐름(확인창 → 진행 카드 → 결과 알림 → 재조회)·취소 게이팅·
/// 진행 중 닫기 차단·결과 문구 매핑(계약 C4), ③ 리더기 설정 화면 업데이트 버튼 흐름(창을 열기 전 `CKMOD` → 미지원·응답 없음은 알림창, 지원이면 정보를 넘겨
/// 창 요청 — 2026-12-09). 결과는 로그에 <c>[reader-update-ui-test self]</c> 줄로 남기고 마지막 줄에 종합을 쓴다.
/// 이 하네스는 백그라운드 스레드(문맥 없음)에서 돈다 — 진행 카드 ViewModel은 문맥이 없으면 그 자리에서 갱신한다.
/// </summary>
internal static class ReaderUpdateUiTestScenarios
{
    private const string Prefix = "[reader-update-ui-test self]";
    private static int _passed;
    private static int _failed;

    internal static bool RunSelf()
    {
        _passed = 0;
        _failed = 0;
        FileLogger.Info($"{Prefix} 시작 — 가짜 서비스, 창 없음");
        var results = new List<(string name, bool ok)>();
        void Run(string name, Action body)
        {
            int before = _failed;
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Check(name, "예외 없이 끝남", false, $"예외 {ex.GetType().Name}: {ex.Message}");
            }
            bool ok = _failed == before;
            results.Add((name, ok));
            FileLogger.Info($"{Prefix} [{name}] {(ok ? "통과" : "실패")}");
        }

        Run("R1 가짜 조회 결과", FakeQueries);
        Run("R2 가짜 진행 순서", FakeProgressOrder);
        Run("R3 가짜 실패 시나리오", FakeFailures);
        Run("R4 가짜 취소(1·2단계 → 취소, 3단계 → 무시)", FakeCancellation);
        Run("R5 창 상태", WindowStates);
        Run("R6 입력 검증", InputValidation);
        Run("R7 업데이트 흐름(성공 → 재조회)", UpdateSuccessFlow);
        Run("R7b 하향 성공 알림(정보 줄 주황 보조 문구)", DowngradeSuccessAlert);
        Run("R7c 내역 상세 원문 그대로(계약 C27)", DetailLinesVerbatim);
        Run("R8 확인창 아니요·하향 문구", ConfirmQuestions);
        Run("R9 진행 카드 취소(내려받기)", CancelDuringDownload);
        Run("R10 진행 카드 취소 불가(전송)", CancelIgnoredDuringTransfer);
        Run("R11 실패 알림 문구", FailureAlerts);
        Run("R12 진행 카드 ViewModel", ProgressViewModel);
        Run("R13 업데이트 버튼 흐름(창 열기 전 리더기 확인)", SetupButtonFlow);
        Run("R14 성공 뒤 재조회 실패(리더기 재확인)", RefreshAfterSuccessFailure);
        Run("R15 재부팅 대기(반복 CKMOD)", RestartWaitPolling);
        Run("R16 재부팅 대기 시간 초과 → 창 안 오류·다시 시도", RestartNoResponseFlow);
        Run("R17 서버 연결 실패 문구(계약 C29)", NetworkFailureTexts);

        bool all = _failed == 0;
        FileLogger.Info($"{Prefix} [Phase55] 완료 — " + string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}")) +
                        $" | 검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(all ? "통과" : "실패")}");
        return all;
    }

    private static void Check(string scenario, string what, bool ok, string actual)
    {
        if (ok)
        {
            _passed++;
            FileLogger.Info($"{Prefix}   OK  {scenario} — {what} ({actual})");
        }
        else
        {
            _failed++;
            FileLogger.Warn($"{Prefix}   NG  {scenario} — {what} / 실제: {actual}");
        }
    }

    private static FakeReaderFirmwareUpdateService Fake(FakeReaderFirmwareScenario s, int reader = 1) =>
        new(reader, s, queryDelay: TimeSpan.Zero, stageDelay: TimeSpan.FromMilliseconds(200), restartInterval: RestartInterval, restartTimeout: RestartTimeout);

    /// <summary>재부팅 대기를 빨리 돌리는 값(실제 2초·60초 대신 — 반복 규칙만 본다).</summary>
    private static readonly TimeSpan RestartInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromMilliseconds(200);

    // ===================== ① 가짜 서비스 =====================

    private static void FakeQueries()
    {
        const string n = "R1";
        ReaderFirmwareInfoResult info = Fake(FakeReaderFirmwareScenario.Normal, 2).CheckReaderAsync(CancellationToken.None).Result;
        Check(n, "정상 CKMOD — 성공·F/W 1100·XMODEM 지원", info.Outcome.IsSuccess && info.Info?.FirmwareVersion == "1100" && info.Info.SupportsXmodem,
            $"{info.Outcome} F/W={info.Info?.FirmwareVersion} X={info.Info?.SupportsXmodem}");
        Check(n, "고유번호 = 모델코드3+YYMM4+일련4, 모델코드 = 앞 3자리", info.Info?.SerialNumber == "R1025010002" && info.Info.ModelCode == "R10",
            $"{info.Info?.SerialNumber} / {info.Info?.ModelCode}");

        ReaderFirmwareInfoResult ns = Fake(FakeReaderFirmwareScenario.NotSupported).CheckReaderAsync(CancellationToken.None).Result;
        Check(n, "미지원 — 성공 + SupportsXmodem=false", ns.Outcome.IsSuccess && ns.Info?.SupportsXmodem == false, $"{ns.Outcome} X={ns.Info?.SupportsXmodem}");

        ReaderFirmwareInfoResult nr = Fake(FakeReaderFirmwareScenario.ReaderNoResponse).CheckReaderAsync(CancellationToken.None).Result;
        Check(n, "리더기 응답 없음", nr.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && nr.Info is null, nr.Outcome.ToString());

        ReaderFirmwareVersionsResult se = Fake(FakeReaderFirmwareScenario.ServerError).GetVersionsAsync(CancellationToken.None).Result;
        Check(n, "서버 오류 320", se.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && se.Outcome.ResponseCode == "320", se.Outcome.ToString());

        ReaderFirmwareVersionsResult ok = Fake(FakeReaderFirmwareScenario.NormalManyVersions).GetVersionsAsync(CancellationToken.None).Result;
        Check(n, "내역 최신순·최신 1200", ok.Versions?.LatestVersion == "1200" && string.Join(",", ok.Versions.Entries.Select(e => e.Version)) == "1200,1190,1180,1170,1150,1050",
            string.Join(",", ok.Versions?.Entries.Select(e => e.Version) ?? Array.Empty<string>()));

        var foreverFake = Fake(FakeReaderFirmwareScenario.LoadingForever);
        ReaderFirmwareInfoResult foreverCheck = foreverFake.CheckReaderAsync(CancellationToken.None).Result;
        using var cts = new CancellationTokenSource(150);
        ReaderFirmwareVersionsResult forever = foreverFake.GetVersionsAsync(cts.Token).Result;
        Check(n, "영원히 불러오는 중 — CKMOD는 정상, ①②는 취소하면 Cancelled", foreverCheck.Outcome.IsSuccess && forever.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled,
            $"CKMOD={foreverCheck.Outcome} ①②={forever.Outcome}");
    }

    private sealed class Recorder : IProgress<ReaderFirmwareUpdateProgress>
    {
        private readonly Action<ReaderFirmwareUpdateProgress>? _onReport;
        internal Recorder(Action<ReaderFirmwareUpdateProgress>? onReport = null) => _onReport = onReport;
        internal List<ReaderFirmwareUpdateProgress> Items { get; } = new();
        public void Report(ReaderFirmwareUpdateProgress value)
        {
            lock (Items)
                Items.Add(value);
            _onReport?.Invoke(value);
        }

        internal string Stages => string.Join(">", Items.Select(i => i.Stage).Distinct());
    }

    private static void FakeProgressOrder()
    {
        const string n = "R2";
        var fake = Fake(FakeReaderFirmwareScenario.Normal);
        var rec = new Recorder();
        ReaderFirmwareUpdateResult r = fake.UpdateAsync("1200", rec, CancellationToken.None).Result;
        FileLogger.Info($"{Prefix}   진행 보고 {rec.Items.Count}건: {string.Join(" | ", rec.Items)}");
        Check(n, "성공 + 새 F/W 1200", r.Outcome.IsSuccess && r.NewFirmwareVersion == "1200", $"{r.Outcome} {r.NewFirmwareVersion}");
        Check(n, "단계 순서 Checking>Downloading>Transferring>Verifying", rec.Stages == "Checking>Downloading>Transferring>Verifying", rec.Stages);
        bool monotone = rec.Items.Zip(rec.Items.Skip(1), (a, b) => a.Stage < b.Stage || (a.Stage == b.Stage && (a.DoneBytes ?? 0) <= (b.DoneBytes ?? 0))).All(x => x);
        Check(n, "단계·바이트 단조 증가", monotone, monotone ? "단조" : "역행 있음");
        var dl = rec.Items.Where(i => i.Stage == ReaderFirmwareUpdateStage.Downloading).ToArray();
        var tx = rec.Items.Where(i => i.Stage == ReaderFirmwareUpdateStage.Transferring).ToArray();
        Check(n, "내려받기·전송 바이트 0 → 전체", dl.First().DoneBytes == 0 && dl.Last().DoneBytes == dl.Last().TotalBytes
                                              && tx.First().DoneBytes == 0 && tx.Last().DoneBytes == tx.Last().TotalBytes,
            $"DL {dl.First().DoneBytes}→{dl.Last().DoneBytes}/{dl.Last().TotalBytes}, TX {tx.First().DoneBytes}→{tx.Last().DoneBytes}/{tx.Last().TotalBytes}");
        ReaderFirmwareInfoResult after = fake.CheckReaderAsync(CancellationToken.None).Result;
        Check(n, "성공 뒤 CKMOD는 새 F/W", after.Info?.FirmwareVersion == "1200", after.Info?.FirmwareVersion ?? "-");
    }

    private static void FakeFailures()
    {
        const string n = "R3";
        foreach ((FakeReaderFirmwareScenario s, ReaderFirmwareUpdateOutcomeKind k, string lastStage) in new[]
                 {
                     (FakeReaderFirmwareScenario.DownloadFailed, ReaderFirmwareUpdateOutcomeKind.DownloadFailed, "Downloading"),
                     (FakeReaderFirmwareScenario.TransferFailed, ReaderFirmwareUpdateOutcomeKind.TransferFailed, "Transferring"),
                     (FakeReaderFirmwareScenario.VersionMismatch, ReaderFirmwareUpdateOutcomeKind.VersionMismatch, "Verifying"),
                 })
        {
            var rec = new Recorder();
            ReaderFirmwareUpdateResult r = Fake(s).UpdateAsync("1200", rec, CancellationToken.None).Result;
            string last = rec.Items.Last().Stage.ToString();
            Check(n, $"{s} → {k}, 마지막 단계 {lastStage}", r.Outcome.Kind == k && last == lastStage, $"{r.Outcome} / {rec.Stages}");
        }
    }

    private static void FakeCancellation()
    {
        const string n = "R4";
        // 1단계(확인)에서 취소
        {
            using var cts = new CancellationTokenSource();
            var rec = new Recorder(p => { if (p.Stage == ReaderFirmwareUpdateStage.Checking) cts.Cancel(); });
            ReaderFirmwareUpdateResult r = Fake(FakeReaderFirmwareScenario.Normal).UpdateAsync("1200", rec, cts.Token).Result;
            Check(n, "확인 단계 취소 → Cancelled, 전송 보고 없음", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled && rec.Items.All(i => i.IsCancellable),
                $"{r.Outcome} / {rec.Stages}");
        }
        // 2단계(내려받기 중)에서 취소
        {
            using var cts = new CancellationTokenSource();
            var rec = new Recorder(p => { if (p.Stage == ReaderFirmwareUpdateStage.Downloading && p.DoneBytes > 0) cts.Cancel(); });
            ReaderFirmwareUpdateResult r = Fake(FakeReaderFirmwareScenario.Normal).UpdateAsync("1200", rec, cts.Token).Result;
            Check(n, "내려받기 중 취소 → Cancelled, 전송 보고 없음", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled && rec.Items.All(i => i.IsCancellable),
                $"{r.Outcome} / {rec.Stages}");
        }
        // 3단계(전송)에서 취소 — 무시
        {
            using var cts = new CancellationTokenSource();
            var rec = new Recorder(p => { if (p.Stage == ReaderFirmwareUpdateStage.Transferring) cts.Cancel(); });
            ReaderFirmwareUpdateResult r = Fake(FakeReaderFirmwareScenario.Normal).UpdateAsync("1200", rec, cts.Token).Result;
            Check(n, "전송 중 취소 → 무시하고 끝까지(Success, Verifying까지)", r.Outcome.IsSuccess && rec.Stages == "Checking>Downloading>Transferring>Verifying",
                $"{r.Outcome} / {rec.Stages} / 토큰 취소됨={cts.IsCancellationRequested}");
        }
    }

    // ===================== ② 창 ViewModel =====================

    /// <summary>호출 수를 세고, 진행 보고를 가로채 끼어들 수 있는 서비스 감싸개.</summary>
    private sealed class ServiceProbe : IReaderFirmwareUpdateService
    {
        private readonly IReaderFirmwareUpdateService _inner;
        internal ServiceProbe(IReaderFirmwareUpdateService inner) => _inner = inner;
        internal int CheckCalls;
        internal int VersionCalls;

        /// <summary>이 번째 호출부터 `CKMOD`가 응답 없음(0이면 끔) — 성공 뒤 재조회 실패 확인용.</summary>
        internal int FailCheckFromCall;

        /// <summary>`CKMOD`가 불릴 때 한 번 실행(호출 순간의 버튼 모양 기록용).</summary>
        internal Action? OnCheck;
        internal Action<ReaderFirmwareUpdateProgress>? OnProgress;
        internal bool TokenCancelled;
        public int ReaderNumber => _inner.ReaderNumber;

        public Task<ReaderFirmwareInfoResult> CheckReaderAsync(CancellationToken ct)
        {
            int call = Interlocked.Increment(ref CheckCalls);
            OnCheck?.Invoke();
            if (FailCheckFromCall > 0 && call >= FailCheckFromCall)
                return Task.FromResult(new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, "하네스 — 응답 없음"), null));
            return _inner.CheckReaderAsync(ct);
        }

        public Task<ReaderFirmwareInfoResult> WaitForReaderAsync(CancellationToken ct) =>
            ReaderRestartWait.PollAsync(CheckReaderAsync, RestartInterval, RestartTimeout, ct);

        public Task<ReaderFirmwareVersionsResult> GetVersionsAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref VersionCalls);
            return _inner.GetVersionsAsync(ct);
        }

        public async Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress>? progress, CancellationToken ct)
        {
            var wrapped = new Recorder(p =>
            {
                progress?.Report(p);
                OnProgress?.Invoke(p);
            });
            ReaderFirmwareUpdateResult r = await _inner.UpdateAsync(targetVersion, wrapped, ct).ConfigureAwait(false);
            TokenCancelled = ct.IsCancellationRequested;
            return r;
        }
    }

    private sealed class Probe
    {
        internal Probe(FakeReaderFirmwareScenario scenario)
        {
            Service = new ServiceProbe(Fake(scenario));
            // 운영처럼 창을 열기 전에 `CKMOD`를 끝내고 그 정보를 넘긴다(리더기 설정 화면이 하는 일 — R13에서 따로 검증).
            ReaderFirmwareInfo info = Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult().Info
                                      ?? throw new InvalidOperationException("가짜 CKMOD 정보 없음");
            // 키오스크 고유번호는 고정 값(계약 C21 — 이 PC 가맹점 설정 레지스트리에 따라 결과가 달라지지 않게).
            Vm = new ReaderUpdateWindowViewModel(Service, "COM 03", info, () => "123456789012");
            Vm.AlertRequested += (_, m) => { Alerts.Add(m); Events.Add("Alert:" + m.Kind); };
            Vm.QuestionRequested += (_, e) => { Questions.Add(e.Text); Events.Add("Question"); e.Accepted = AnswerYes; };
            Vm.ProgressWindowRequested += (_, _) =>
            {
                Events.Add("ProgressOpen");
                CloseAllowedWhileProgress = Vm.IsCloseAllowed;
                CloseCommandEnabledWhileProgress = Vm.CloseCommand.CanExecute(null);
                ProgressVm = Vm.Progress;
                CancelEnabledAtStart = ProgressVm?.CanCancel;
            };
            Vm.ProgressWindowCloseRequested += (_, _) => Events.Add("ProgressClose");
        }

        internal ServiceProbe Service { get; }
        internal ReaderUpdateWindowViewModel Vm { get; }
        internal List<AlertMessage> Alerts { get; } = new();
        internal List<string> Questions { get; } = new();
        internal List<string> Events { get; } = new();
        internal bool AnswerYes { get; set; } = true;
        internal bool? CloseAllowedWhileProgress { get; private set; }
        internal bool? CloseCommandEnabledWhileProgress { get; private set; }
        internal bool? CancelEnabledAtStart { get; private set; }
        internal ReaderUpdateProgressViewModel? ProgressVm { get; private set; }

        internal Probe Load()
        {
            Vm.LoadAsync().GetAwaiter().GetResult();
            return this;
        }

        internal void Update() => Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
    }

    private static void WindowStates()
    {
        const string n = "R5";
        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        Check(n, "정상 — Available, 입력 기본값 = 최신 1200, 새 버전 3개, 숨김 0",
            p.Vm.State == ReaderUpdateWindowState.Available && p.Vm.InputText == "1200" && p.Vm.NewVersionCount == 3 && p.Vm.HiddenEntryCount == 0
            && p.Vm.LatestEntry?.Version == "1200" && p.Vm.OlderEntries.Count == 2,
            $"{p.Vm.State} 입력={p.Vm.InputText} 새={p.Vm.NewVersionCount} 숨김={p.Vm.HiddenEntryCount}");
        Check(n, "칩 현재 = F/W 1100, 리더기 정보 = 넘겨받은 값(모델명·고유번호)", p.Vm.CurrentVersionText == "1100" && p.Vm.ModelNameText == "KFTC-IC1000"
                                                                     && p.Vm.SerialNumberText == "R1025010001",
            $"칩={p.Vm.CurrentVersionText} 모델={p.Vm.ModelNameText} 고유번호={p.Vm.SerialNumberText}");
        Check(n, "창 열기·불러오기에서 CKMOD 다시 안 부름(창 전 1회만), ①② 1회", p.Service.CheckCalls == 1 && p.Service.VersionCalls == 1,
            $"CKMOD={p.Service.CheckCalls} ①②={p.Service.VersionCalls}");
        Check(n, "제목·부제", p.Vm.WindowTitle == "리더기 1 펌웨어 업데이트" && p.Vm.Subtitle == "포트 COM 03", $"{p.Vm.WindowTitle} / {p.Vm.Subtitle}");

        Probe many = new Probe(FakeReaderFirmwareScenario.NormalManyVersions).Load();
        Check(n, "새 버전 5개 + 이전 1개 — 보이는 3, 숨김 3, 링크 총 6개", many.Vm.NewVersionCount == 5 && many.Vm.Entries.Count == 3 && many.Vm.HiddenEntryCount == 3
                                                                && many.Vm.FullHistoryLinkText == "전체 내역 보기 (총 6개) ›" && many.Vm.OpenFullHistoryCommand.CanExecute(null),
            $"새={many.Vm.NewVersionCount} 보임={many.Vm.Entries.Count} 숨김={many.Vm.HiddenEntryCount} 링크={many.Vm.FullHistoryLinkText}");

        Probe up = new Probe(FakeReaderFirmwareScenario.UpToDate).Load();
        Check(n, "최신 — UpToDate, 입력 빈 값·안내 없음, 버튼 꺼짐, 최신 블록 + 내역 링크", up.Vm.State == ReaderUpdateWindowState.UpToDate && up.Vm.InputText == ""
                                                                   && up.Vm.InputMessage == "" && !up.Vm.CanUpdate && up.Vm.ShowsUpToDateBlock && up.Vm.ShowsUpToDateHistoryLink,
            $"{up.Vm.State} 입력=\"{up.Vm.InputText}\" 안내=\"{up.Vm.InputMessage}\" CanUpdate={up.Vm.CanUpdate}");

        Probe se = new Probe(FakeReaderFirmwareScenario.ServerError).Load();
        Check(n, "서버 오류 — LoadFailed, 코드 320 + 메시지, 업데이트 버튼 숨김·다시 시도", se.Vm.State == ReaderUpdateWindowState.LoadFailed && se.Vm.ErrorCode == "320"
                                                          && se.Vm.ErrorCodeLabel == ReaderUpdateMessages.ServerCodeLabel && se.Vm.ErrorMessage == "펌웨어 버전 정보 없음"
                                                          && se.Vm.ShowsErrorBlock && !se.Vm.ShowsUpdateButton && se.Vm.RetryCommand.CanExecute(null),
            $"{se.Vm.State} 코드={se.Vm.ErrorCode} 메시지={se.Vm.ErrorMessage}");
        se.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(n, "다시 시도 — ①②만 다시 호출(CKMOD 안 부름)", se.Service.CheckCalls == 1 && se.Service.VersionCalls == 2, $"CKMOD={se.Service.CheckCalls} ①②={se.Service.VersionCalls}");
    }

    private static void InputValidation()
    {
        const string n = "R6";
        Probe p = new Probe(FakeReaderFirmwareScenario.NormalManyVersions).Load();
        var cases = new (string input, ReaderUpdateInputStatus status, UpdateInputMessageKind kind, string message, bool canUpdate)[]
        {
            ("", ReaderUpdateInputStatus.Empty, UpdateInputMessageKind.Error, ReaderUpdateMessages.InputEmpty, false),
            ("9999", ReaderUpdateInputStatus.AboveLatest, UpdateInputMessageKind.Error, "최신 버전(1200)보다 높은 버전은 입력할 수 없습니다.", false),
            ("1.2.0", ReaderUpdateInputStatus.InvalidFormat, UpdateInputMessageKind.Error, ReaderUpdateMessages.InputInvalidFormat, false),
            ("12a4", ReaderUpdateInputStatus.InvalidFormat, UpdateInputMessageKind.Error, ReaderUpdateMessages.InputInvalidFormat, false),
            ("100", ReaderUpdateInputStatus.InvalidFormat, UpdateInputMessageKind.Error, ReaderUpdateMessages.InputInvalidFormat, false),
            ("1100", ReaderUpdateInputStatus.SameAsCurrent, UpdateInputMessageKind.Error, ReaderUpdateMessages.InputSameAsCurrent, false),
            ("0900", ReaderUpdateInputStatus.Downgrade, UpdateInputMessageKind.Warning, "현재(1100)보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.", true), // 서버 내역에 없는 하향도 허용(C25 — 서버가 ③에서 판정)
            ("1050", ReaderUpdateInputStatus.Downgrade, UpdateInputMessageKind.Warning, "현재(1100)보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.", true),
            ("1200", ReaderUpdateInputStatus.Latest, UpdateInputMessageKind.Info, "최신 버전(1200)으로 업데이트합니다.", true),
            ("1180", ReaderUpdateInputStatus.Upgrade, UpdateInputMessageKind.Info, "1180으로 업데이트합니다. 최신 버전은 1200입니다.", true),
            ("1170", ReaderUpdateInputStatus.Upgrade, UpdateInputMessageKind.Info, "1170으로 업데이트합니다. 최신 버전은 1200입니다.", true),
            (" 1190 ", ReaderUpdateInputStatus.Upgrade, UpdateInputMessageKind.Info, "1190으로 업데이트합니다. 최신 버전은 1200입니다.", true),
        };
        foreach ((string input, ReaderUpdateInputStatus status, UpdateInputMessageKind kind, string message, bool canUpdate) in cases)
        {
            p.Vm.InputText = input;
            Check(n, $"\"{input}\" → {status}", p.Vm.InputStatus == status && p.Vm.InputMessageKind == kind && p.Vm.InputMessage == message
                                                && p.Vm.CanUpdate == canUpdate && p.Vm.UpdateCommand.CanExecute(null) == canUpdate,
                $"{p.Vm.InputStatus}/{p.Vm.InputMessageKind} \"{p.Vm.InputMessage}\" 버튼={p.Vm.CanUpdate}");
        }

        p.Vm.InputText = "1180";
        Check(n, "입력과 같은 이전 줄만 선택·펼침", p.Vm.OlderEntries.Single(e => e.Version == "1190").IsExpanded == false
                                       && p.Vm.Entries.Single(e => e.Version == "1180").IsExpanded && !p.Vm.LatestEntry!.IsSelected,
            string.Join(",", p.Vm.Entries.Select(e => $"{e.Version}:{e.IsSelected}")));
        // 펼침과 선택 분리(2026-12-09 사용자 결정, 앱 업데이트 창과 같은 규칙)
        ReaderUpdateEntryViewModel r1190 = p.Vm.OlderEntries[0], r1180 = p.Vm.OlderEntries[1];
        string Exp() => $"입력={p.Vm.InputText} 1190(선택 {r1190.IsSelected}·펼침 {r1190.IsExpanded}) 1180(선택 {r1180.IsSelected}·펼침 {r1180.IsExpanded})";
        p.Vm.SelectEntryCommand.Execute(r1180);
        Check(n, "토글① 선택된 1180 다시 누름 → 상세만 접힘, 선택·입력칸 유지", p.Vm.InputText == "1180" && r1180.IsSelected && !r1180.IsExpanded && !r1190.IsExpanded, Exp());
        p.Vm.SelectEntryCommand.Execute(r1180);
        Check(n, "토글② 접힌 1180 다시 누름 → 다시 펼침", p.Vm.InputText == "1180" && r1180.IsSelected && r1180.IsExpanded, Exp());
        p.Vm.SelectEntryCommand.Execute(r1190);
        Check(n, "토글③ 1190 누름 → 선택 이동·펼침, 1180 접힘(펼침 최대 한 줄)", p.Vm.InputText == "1190" && r1190.IsSelected && r1190.IsExpanded
                                                                   && !r1180.IsSelected && !r1180.IsExpanded && p.Vm.Entries.Count(e => e.IsExpanded) == 1, Exp());
        p.Vm.SelectEntryCommand.Execute(r1190);
        p.Vm.SelectEntryCommand.Execute(r1180);
        Check(n, "토글④ 1190 접은 뒤 1180 누름 → 1180 선택·펼침, 1190 선택 해제", r1180.IsSelected && r1180.IsExpanded && !r1190.IsSelected && !r1190.IsExpanded, Exp());
        p.Vm.SelectEntryCommand.Execute(r1180);
        p.Vm.InputText = "118";
        p.Vm.InputText = "1180";
        Check(n, "토글⑤ 접은 뒤 입력칸을 고쳐 다시 1180 → 선택·펼침", r1180.IsSelected && r1180.IsExpanded, Exp());
        p.Vm.SelectEntryCommand.Execute(p.Vm.LatestEntry!);
        p.Vm.SelectEntryCommand.Execute(p.Vm.LatestEntry!);
        Check(n, "토글⑥ 최신 카드 다시 누름 → 최신 선택 유지(접기 대상 아님)", p.Vm.InputText == "1200" && p.Vm.LatestEntry!.IsSelected && !r1190.IsExpanded && !r1180.IsExpanded, Exp());

        p.Vm.ResetToLatestCommand.Execute(null);
        Check(n, "최신 버전으로 → 1200", p.Vm.InputText == "1200" && p.Vm.LatestEntry!.IsSelected, p.Vm.InputText);
        p.Vm.SelectEntryCommand.Execute(p.Vm.OlderEntries[1]);
        Check(n, "이전 줄 누름 → 입력칸 채움", p.Vm.InputText == p.Vm.OlderEntries[1].Version, p.Vm.InputText);

        // 전체 내역 창 — 확정하면 입력칸 채움(이전 버전 1050 고르기)
        p.Vm.FullHistoryRequested += (_, h) =>
        {
            h.SelectCommand.Execute(h.Entries.Single(e => e.Version == "1050"));
            h.ConfirmCommand.Execute(null);
        };
        p.Vm.OpenFullHistoryCommand.Execute(null);
        Check(n, "전체 내역 창 확정 1050 → 입력 1050·하향 경고", p.Vm.InputText == "1050" && p.Vm.InputStatus == ReaderUpdateInputStatus.Downgrade, $"{p.Vm.InputText} {p.Vm.InputStatus}");

        Probe up = new Probe(FakeReaderFirmwareScenario.UpToDate).Load();
        up.Vm.InputText = "1200";
        Check(n, "최신 상태에서 현재(1200) 입력 → 같은 버전 막음", up.Vm.InputStatus == ReaderUpdateInputStatus.SameAsCurrent && !up.Vm.CanUpdate
                                                    && up.Vm.InputMessage == ReaderUpdateMessages.InputSameAsCurrent, $"{up.Vm.InputStatus} \"{up.Vm.InputMessage}\"");
        up.Vm.InputText = "1150";
        Check(n, "최신 상태에서 1150 → 하향 허용", up.Vm.InputStatus == ReaderUpdateInputStatus.Downgrade && up.Vm.CanUpdate, $"{up.Vm.InputStatus}");
        up.Vm.InputText = "";
        Check(n, "최신 상태 빈 값 → 안내 없음·버튼 꺼짐", up.Vm.InputStatus == ReaderUpdateInputStatus.Empty && up.Vm.InputMessageKind == UpdateInputMessageKind.None && !up.Vm.CanUpdate,
            $"{up.Vm.InputStatus}/{up.Vm.InputMessageKind}");
    }

    private static void UpdateSuccessFlow()
    {
        const string n = "R7";
        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        p.Update();
        Check(n, "이벤트 순서 확인창 → 진행 카드 열기 → 닫기 → 성공 알림", string.Join(">", p.Events) == "Question>ProgressOpen>ProgressClose>Alert:Success",
            string.Join(">", p.Events));
        Check(n, "진행 중 닫기 차단(IsCloseAllowed=false, 닫기 명령 꺼짐)", p.CloseAllowedWhileProgress == false && p.CloseCommandEnabledWhileProgress == false,
            $"{p.CloseAllowedWhileProgress}/{p.CloseCommandEnabledWhileProgress}");
        Check(n, "시작 때 취소 버튼 켜짐, 끝난 뒤 진행 카드 취소 불가", p.CancelEnabledAtStart == true && p.ProgressVm?.CanCancel == false,
            $"시작={p.CancelEnabledAtStart} 끝={p.ProgressVm?.CanCancel}");
        Check(n, "진행 카드 마지막 단계 = 버전 확인", p.ProgressVm?.Steps.Take(3).All(s => s.IsDone) == true && p.ProgressVm.Steps[3].IsCurrent,
            string.Join(",", p.ProgressVm?.Steps.Select(s => s.State.ToString()) ?? Array.Empty<string>()));
        // 계약 C26 — 제목 + 정보 줄(모델 / 이전 버전 / 현재 버전), 상향은 보조 문구 없음, "리더기 N" 없음.
        Check(n, "성공 알림 — 제목·정보 줄(상향 1100 → 1200)",
            p.Alerts.Single().Text == "리더기 펌웨어 업데이트 완료"
            && InfoRowsText(p.Alerts.Single()) == "모델=KFTC-IC1000|이전 버전=1100|현재 버전=1200",
            $"\"{p.Alerts.Single().Text}\" [{InfoRowsText(p.Alerts.Single())}]");
        Check(n, "성공 뒤 재조회 — CKMOD + ①②, 칩 현재 1200, 최신 상태, 닫기 허용", p.Service.CheckCalls == 2 && p.Service.VersionCalls == 2 && p.Vm.CurrentVersionText == "1200"
                                                                 && p.Vm.State == ReaderUpdateWindowState.UpToDate && p.Vm.IsCloseAllowed,
            $"CKMOD={p.Service.CheckCalls} ①②={p.Service.VersionCalls} 현재={p.Vm.CurrentVersionText} {p.Vm.State}");
    }

    /// <summary>계약 C26 — 하향 성공 알림: 이전 버전 = 업데이트 전 F/W, 현재 버전 옆 주황(Warning) "(이전 버전으로 되돌림)".</summary>
    private static void DowngradeSuccessAlert()
    {
        const string n = "R7b";
        Probe p = new Probe(FakeReaderFirmwareScenario.UpToDate).Load();
        p.Vm.InputText = "1150";
        p.Update();
        AlertMessage? a = p.Alerts.SingleOrDefault();
        Check(n, "하향 성공 알림 — 제목·정보 줄(1200 → 1150)·주황 보조 문구",
            a is { Kind: AlertKind.Success } && a.Text == "리더기 펌웨어 업데이트 완료"
            && InfoRowsText(a) == "모델=KFTC-IC1000|이전 버전=1200|현재 버전=1150(이전 버전으로 되돌림)/Warning",
            $"{a?.Kind} \"{a?.Text}\" [{(a is null ? "" : InfoRowsText(a))}]");
        Check(n, "하향 성공 뒤 재조회 — 칩 현재 1150", p.Vm.CurrentVersionText == "1150", p.Vm.CurrentVersionText);
    }

    /// <summary>
    /// 계약 C27 — 내역 상세는 서버 원문 그대로: 머리 기호(□·-·•·*)를 떼지 않고, 줄 앞 들여쓰기를 남기고, 탭은 공백 4칸, 줄 끝 공백·공백만 있는 줄은 버린다.
    /// 보안 정리(제어 문자 → 공백, 200자 + …)는 그대로.
    /// </summary>
    private static void DetailLinesVerbatim()
    {
        const string n = "R7c";
        var real = new ReaderUpdateEntryViewModel("1008", "요약", FakeReaderFirmwareUpdateService.RealServerDetailSample, false);
        const string expectedReal = "□ 특정 해외카드 리딩 오류 수정|   - 9F02 AmountAuthN 거래금액 설정 오류 수정|   - ATR 버퍼사이즈 늘림"
                                    + "|□ IC거래완료 처리중 카드삽입 여부 확인 로직 수정|   (삽입 여부 부분 구간 추가)|□ ACN암호화 기능 추가";
        Check(n, "실서버 1008 원문 — □ 유지·3칸 들여쓰기 유지·줄 끝 공백만 버림", string.Join("|", real.DetailLines) == expectedReal,
            string.Join("|", real.DetailLines).Replace(" ", "·"));

        var sym = new ReaderUpdateEntryViewModel("1008", "요약", "- 대시\r\n• 점\r\n* 별\r\n\t탭 들여쓰기\r\n   \r\n\r\n제어\u0001문자", false);
        Check(n, "머리 기호 떼지 않음·탭 → 공백 4칸·빈 줄 버림·제어 문자 → 공백",
            string.Join("|", sym.DetailLines) == "- 대시|• 점|* 별|    탭 들여쓰기|제어 문자" && !sym.DetailLines.Any(l => l.Any(char.IsControl)),
            string.Join("|", sym.DetailLines).Replace(" ", "·"));

        var lng = new ReaderUpdateEntryViewModel("1008", "요약", "   " + new string('가', 250), false);
        string d0 = lng.DetailLines.FirstOrDefault() ?? "";
        Check(n, "긴 줄 200자 + …(들여쓰기 포함)", d0.Length == 201 && d0.StartsWith("   가", StringComparison.Ordinal) && d0.EndsWith("…", StringComparison.Ordinal), $"{d0.Length}자");

        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        Check(n, "가짜 서비스 Normal 최신 카드 상세 = 실서버 원문", p.Vm.LatestEntry is { } e && string.Join("|", e.DetailLines) == expectedReal,
            p.Vm.LatestEntry is null ? "없음" : string.Join("|", p.Vm.LatestEntry.DetailLines));
    }

    /// <summary>정보 줄을 비교용 한 줄로 — "이름=값(보조)/종류"(보조 문구가 없으면 값까지만).</summary>
    private static string InfoRowsText(AlertMessage m) =>
        string.Join("|", m.InfoRows.Select(r => r.HasNote ? $"{r.Name}={r.Value}{r.Note}/{r.NoteKind}" : $"{r.Name}={r.Value}"));

    private static void ConfirmQuestions()
    {
        const string n = "R8";
        Probe p = new Probe(FakeReaderFirmwareScenario.NormalManyVersions).Load();
        p.AnswerYes = false;
        p.Update();
        Check(n, "아니요 → 진행 카드 없음, 상태 그대로", string.Join(">", p.Events) == "Question" && p.Vm.State == ReaderUpdateWindowState.Available,
            string.Join(">", p.Events));
        Check(n, "상향 확인창 문구", p.Questions[0] == "리더기 1 펌웨어를\n1200으로 업데이트합니다.\n업데이트하는 동안 리더기 케이블과\n전원을 분리하지 마세요.",
            p.Questions[0].Replace("\n", "\\n"));
        p.Vm.InputText = "1050";
        p.Update();
        Check(n, "하향 확인창 문구", p.Questions[1] == "리더기 1 펌웨어를\n이전 버전(1050)으로 되돌립니다.\n업데이트하는 동안 리더기 케이블과\n전원을 분리하지 마세요.",
            p.Questions[1].Replace("\n", "\\n"));
    }

    private static void CancelDuringDownload()
    {
        const string n = "R9";
        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        p.Vm.InputText = "1180";
        p.Service.OnProgress = pr =>
        {
            if (pr.Stage == ReaderFirmwareUpdateStage.Downloading && pr.DoneBytes > 0 && p.ProgressVm is { CanCancel: true } vm)
                vm.CancelCommand.Execute(null);
        };
        p.Update();
        Check(n, "취소 → 알림 없음, 진행 카드 닫힘, 업데이트 창 복귀(입력 유지)", string.Join(">", p.Events) == "Question>ProgressOpen>ProgressClose"
                                                              && p.Vm.State == ReaderUpdateWindowState.Available && p.Vm.InputText == "1180" && p.Alerts.Count == 0,
            $"{string.Join(">", p.Events)} {p.Vm.State} 입력={p.Vm.InputText}");
        Check(n, "취소 뒤 버튼 꺼짐·서비스 토큰 취소됨·재조회 안 함", p.ProgressVm?.IsCancelRequested == true && p.ProgressVm.CanCancel == false && p.Service.TokenCancelled
                                                     && p.Service.CheckCalls == 1,
            $"요청={p.ProgressVm?.IsCancelRequested} 토큰={p.Service.TokenCancelled} CKMOD={p.Service.CheckCalls}");
    }

    private static void CancelIgnoredDuringTransfer()
    {
        const string n = "R10";
        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        bool? canCancelInTransfer = null;
        bool? showsCancelInTransfer = null;
        p.Service.OnProgress = pr =>
        {
            if (pr.Stage == ReaderFirmwareUpdateStage.Transferring && canCancelInTransfer is null && p.ProgressVm is { } vm)
            {
                canCancelInTransfer = vm.CanCancel || vm.CancelCommand.CanExecute(null);
                showsCancelInTransfer = vm.ShowsCancel;
                vm.CancelCommand.Execute(null); // 꺼진 명령을 억지로 실행해도 아무 일 없음
            }
        };
        p.Update();
        Check(n, "전송 단계 — 취소 버튼 숨김·꺼짐", canCancelInTransfer == false && showsCancelInTransfer == false, $"가능={canCancelInTransfer} 보임={showsCancelInTransfer}");
        Check(n, "억지 취소 무시 → 성공", p.Alerts.SingleOrDefault()?.Kind == AlertKind.Success && !p.Service.TokenCancelled,
            $"{p.Alerts.SingleOrDefault()?.Kind} 토큰={p.Service.TokenCancelled}");
    }

    private static void FailureAlerts()
    {
        const string n = "R11";
        foreach (FakeReaderFirmwareScenario s in new[] { FakeReaderFirmwareScenario.DownloadFailed, FakeReaderFirmwareScenario.TransferFailed, FakeReaderFirmwareScenario.VersionMismatch })
        {
            Probe p = new Probe(s).Load();
            p.Update();
            AlertMessage? a = p.Alerts.SingleOrDefault();
            Check(n, $"{s} → Error 알림, 입력 유지, 재조회 안 함", a?.Kind == AlertKind.Error && p.Vm.InputText == "1200" && p.Service.CheckCalls == 1 && p.Vm.IsCloseAllowed,
                $"{a?.Kind} \"{a?.Text.Replace("\n", "\\n")}\"");
        }

        foreach (ReaderFirmwareUpdateOutcomeKind k in Enum.GetValues(typeof(ReaderFirmwareUpdateOutcomeKind)))
        {
            ReaderFirmwareUpdateOutcome o = k switch
            {
                ReaderFirmwareUpdateOutcomeKind.ReaderRejected => ReaderFirmwareUpdateOutcome.ReaderRejected("23"),
                ReaderFirmwareUpdateOutcomeKind.ServerError => ReaderFirmwareUpdateOutcome.ServerError("320", "펌웨어 정보 없음"),
                _ => ReaderFirmwareUpdateOutcome.Of(k),
            };
            string? text = ReaderUpdateMessages.ForOutcome(o);
            bool expectNull = k is ReaderFirmwareUpdateOutcomeKind.Success or ReaderFirmwareUpdateOutcomeKind.Cancelled or ReaderFirmwareUpdateOutcomeKind.RestartNoResponse;
            Check(n, $"문구 매핑 {k}", expectNull ? text is null : !string.IsNullOrWhiteSpace(text), text?.Replace("\n", "\\n") ?? "(없음)");
        }
        Check(n, "전송 실패 문구에 복구 안내", ReaderUpdateMessages.ForOutcome(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed))!.Contains("전원을 껐다 켠 뒤"),
            "TransferFailed");
    }

    private static void ProgressViewModel()
    {
        const string n = "R12";
        bool cancelled = false;
        var vm = new ReaderUpdateProgressViewModel(2, "1100", "1200", () => cancelled = true, null);
        Check(n, "처음 — 1단계 확인, 흐르는 막대, 취소 보임·켜짐", vm.Steps[0].IsCurrent && vm.IsIndeterminate && vm.ShowsCancel && vm.CanCancel
                                                 && vm.Caption == ReaderUpdateMessages.CaptionChecking && vm.SubtitlePrefix == "리더기 2 · ",
            $"{vm.Caption} 보임={vm.ShowsCancel} 켜짐={vm.CanCancel}");
        long total = FakeReaderFirmwareUpdateService.FakeFirmwareBytes;
        vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, (total * 42 + 99) / 100, total));
        Check(n, "내려받기 42% · 278 / 664 KB(받은 크기 내림 — 앱 로딩창 규칙)", vm.PercentText == "42%" && vm.SizeText == "278 / 664 KB" && !vm.IsIndeterminate && vm.ShowsCancel,
            $"{vm.PercentText} {vm.SizeText}");
        vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 412L * 1024, total));
        Check(n, "전송 62% · 412 / 664 KB, 취소 숨김", vm.PercentText == "62%" && vm.SizeText == "412 / 664 KB" && !vm.ShowsCancel && !vm.CanCancel
                                            && vm.Caption == ReaderUpdateMessages.CaptionTransferring,
            $"{vm.PercentText} {vm.SizeText} 보임={vm.ShowsCancel}");
        vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, 1, total));
        Check(n, "단계 역행 무시", vm.Steps[2].IsCurrent && vm.PercentText == "62%", $"{vm.PercentText}");
        vm.CancelCommand.Execute(null);
        Check(n, "전송 뒤 취소 명령 → 동작 안 부름", !cancelled, cancelled.ToString());
        vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Verifying));
        Check(n, "버전 확인 — 흐르는 막대, 숫자 없음", vm.Steps[3].IsCurrent && vm.IsIndeterminate && vm.PercentText == "" && vm.Caption == ReaderUpdateMessages.CaptionVerifying,
            vm.Caption);

        var gal = new ReaderUpdateProgressViewModel(1, "1100", "1200", null, null);
        Check(n, "취소 동작 없으면 버튼 없음", !gal.ShowsCancel && !gal.CanCancel, $"{gal.ShowsCancel}");
    }

    // ===================== ③ 리더기 설정 화면 업데이트 버튼 =====================

    /// <summary>
    /// 업데이트 버튼(개발용 빌드) 흐름을 <see cref="ReaderSetupViewModel"/> 그대로 돌린다 — 실제 포트를 건드리지 않게 이 검사 전용 연결 관리자를 만들고(포트를 열지 않음.
    /// 생성자의 설정 읽기·무결성 내역 조회는 읽기만 한다),
    /// 서비스 팩토리만 잠시 바꿨다가 되돌린다. 창은 띄우지 않고 요청 이벤트만 본다.
    /// </summary>
    private static void SetupButtonFlow()
    {
        const string n = "R13";
        Func<int, IReaderFirmwareUpdateService>? saved = ReaderSetupViewModel.ReaderFirmwareUpdateServiceFactory;
        try
        {
            foreach (FakeReaderFirmwareScenario scenario in new[] { FakeReaderFirmwareScenario.NotSupported, FakeReaderFirmwareScenario.ReaderNoResponse, FakeReaderFirmwareScenario.Normal })
            {
                var probe = new ServiceProbe(Fake(scenario));
                ReaderSetupViewModel.ReaderFirmwareUpdateServiceFactory = _ => probe;
                var setup = new ReaderSetupViewModel(new ReaderConnectionManager(new ReaderSettingsService()));
                setup.Reader1PortSelection = "COM 03";
                ReaderActionButtonViewModel button = setup.Reader1UpdateButton;

                var alerts = new List<AlertMessage>();
                ReaderUpdateWindowViewModel? requested = null;
                string? lookAtCheck = null;
                string? lookAtOpen = null;
                int versionCallsAtOpen = -1;
                probe.OnCheck = () => lookAtCheck = $"{button.Content}/로딩={button.IsLoading}/busy={setup.IsBusy}";
                setup.AlertRequested += (_, m) => alerts.Add(m);
                setup.ReaderUpdateWindowRequested += (_, vm) =>
                {
                    requested = vm;
                    lookAtOpen = $"{button.Content}/로딩={button.IsLoading}/busy={setup.IsBusy}";
                    versionCallsAtOpen = probe.VersionCalls;
                };

                // 생성자가 무결성 체크 내역 첫 조회를 fire-and-forget으로 돌려 잠시 IsBusy가 켜진다(읽기 전용) — 끝날 때까지 기다린 뒤 누른다.
                SpinWait.SpinUntil(() => !setup.IsBusy, TimeSpan.FromSeconds(10));
                button.ExecuteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                string after = $"{button.Content}/로딩={button.IsLoading}/busy={setup.IsBusy}";

                Check(n, $"{scenario} — CKMOD 동안 버튼 \"확인중...\" 로딩 모양", lookAtCheck == "확인중.../로딩=True/busy=True" && probe.CheckCalls == 1,
                    $"{lookAtCheck} CKMOD={probe.CheckCalls}");
                Check(n, $"{scenario} — 끝나면 버튼 원래대로", after == "업데이트/로딩=False/busy=False", after);
                switch (scenario)
                {
                    case FakeReaderFirmwareScenario.NotSupported:
                        Check(n, "미지원 → Warning 알림창, 창 요청 없음, 서버 조회 없음",
                            requested is null && alerts.Count == 1 && alerts[0].Kind == AlertKind.Warning && alerts[0].Text == ReaderUpdateMessages.NotSupportedAlert
                            && alerts[0].Text.StartsWith("펌웨어 업데이트를 지원하지 않습니다\n이 리더기는", StringComparison.Ordinal) && probe.VersionCalls == 0,
                            $"창={(requested is null ? "없음" : "있음")} 알림={string.Join("|", alerts.Select(a => a.Kind + ":" + a.Text.Replace("\n", "\\n")))} ①②={probe.VersionCalls}");
                        break;
                    case FakeReaderFirmwareScenario.ReaderNoResponse:
                        Check(n, "응답 없음 → Error 알림창(창의 리더기 오류 문구), 창 요청 없음, 서버 조회 없음",
                            requested is null && alerts.Count == 1 && alerts[0].Kind == AlertKind.Error
                            && alerts[0].Text.StartsWith(ReaderUpdateMessages.ReaderErrorTitle + "\n" + ReaderUpdateMessages.ReaderNoResponseBody + "\n", StringComparison.Ordinal)
                            && probe.VersionCalls == 0,
                            $"창={(requested is null ? "없음" : "있음")} 알림={string.Join("|", alerts.Select(a => a.Kind + ":" + a.Text.Replace("\n", "\\n")))} ①②={probe.VersionCalls}");
                        break;
                    default:
                        Check(n, "지원 → 창 요청 1번, 알림 없음, 확인한 정보가 넘어감(모델명·고유번호·현재 F/W)",
                            requested is not null && alerts.Count == 0 && requested.ModelNameText == "KFTC-IC1000" && requested.SerialNumberText == "R1025010001"
                            && requested.CurrentVersionText == "1100" && requested.Subtitle == "포트 COM 03",
                            $"창={(requested is null ? "없음" : requested.ModelNameText + "/" + requested.SerialNumberText + "/" + requested.CurrentVersionText)} 알림={alerts.Count}");
                        Check(n, "지원 → 창이 뜰 때 버튼은 원래 문구(로딩 끝)·busy 유지, 서버 조회는 창이 함(아직 0회)",
                            lookAtOpen == "업데이트/로딩=False/busy=True" && versionCallsAtOpen == 0,
                            $"{lookAtOpen} ①②={versionCallsAtOpen}");
                        break;
                }
            }
        }
        finally
        {
            ReaderSetupViewModel.ReaderFirmwareUpdateServiceFactory = saved;
        }
    }

    /// <summary>업데이트 성공 뒤 재조회의 `CKMOD`가 실패하면 — 창 안 오류(LoadFailed, 리더기 오류 문구)·다시 시도는 `CKMOD`부터(2026-12-09 결정).</summary>
    private static void RefreshAfterSuccessFailure()
    {
        const string n = "R14";
        Probe p = new Probe(FakeReaderFirmwareScenario.Normal).Load();
        p.Service.FailCheckFromCall = 2;
        p.Update();
        Check(n, "성공 알림 뒤 재확인 실패 → LoadFailed, 리더기 오류 문구, 다시 시도 가능, 닫기 허용, 정보 유지",
            p.Alerts.SingleOrDefault()?.Kind == AlertKind.Success && p.Vm.State == ReaderUpdateWindowState.LoadFailed
            && p.Vm.ErrorTitle == ReaderUpdateMessages.ReaderErrorTitle && p.Vm.ErrorMessage == ReaderUpdateMessages.ReaderNoResponseBody
            && p.Vm.RetryCommand.CanExecute(null) && p.Vm.IsCloseAllowed && p.Vm.ModelNameText == "KFTC-IC1000" && p.Service.VersionCalls == 1,
            $"{p.Vm.State} 제목={p.Vm.ErrorTitle} 메시지={p.Vm.ErrorMessage} ①②={p.Service.VersionCalls}");
        int checksBeforeRetry = p.Service.CheckCalls;
        Check(n, "재확인도 반복 조회 — 첫 시도 뒤 시간 초과까지 여러 번", checksBeforeRetry > 3, $"CKMOD={checksBeforeRetry}");
        p.Service.FailCheckFromCall = 0;
        p.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(n, "다시 시도 → CKMOD부터(한 번에 응답) + ①②, 현재 1200·최신 상태",
            p.Service.CheckCalls == checksBeforeRetry + 1 && p.Service.VersionCalls == 2 && p.Vm.CurrentVersionText == "1200" && p.Vm.State == ReaderUpdateWindowState.UpToDate,
            $"CKMOD={p.Service.CheckCalls} ①②={p.Service.VersionCalls} 현재={p.Vm.CurrentVersionText} {p.Vm.State}");
    }

    /// <summary>전송 뒤 재부팅 대기 — 응답이 올 때까지 반복(2026-12-10 사용자 확정: 2초 간격·최대 60초, 하네스는 짧게).</summary>
    private static void RestartWaitPolling()
    {
        const string n = "R15";
        Check(n, "실제 값 3초 간격·최대 60초", ReaderRestartWait.DefaultInterval == TimeSpan.FromSeconds(3) && ReaderRestartWait.DefaultTimeout == TimeSpan.FromSeconds(60),
            $"{ReaderRestartWait.DefaultInterval.TotalSeconds}초/{ReaderRestartWait.DefaultTimeout.TotalSeconds}초");

        var rec = new Recorder();
        ReaderFirmwareUpdateResult slow = Fake(FakeReaderFirmwareScenario.RestartSlow).UpdateAsync("1200", rec, CancellationToken.None).Result;
        Check(n, $"응답 늦음({FakeReaderFirmwareUpdateService.SlowRestartFailures}번 무응답 뒤 응답) → 성공 1200, 마지막 단계 Verifying",
            slow.Outcome.IsSuccess && slow.NewFirmwareVersion == "1200" && rec.Items.Last().Stage == ReaderFirmwareUpdateStage.Verifying, $"{slow.Outcome} {slow.NewFirmwareVersion}");

        var fake = Fake(FakeReaderFirmwareScenario.RestartNoResponse);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ReaderFirmwareUpdateResult none = fake.UpdateAsync("1200", new Recorder(), CancellationToken.None).Result;
        sw.Stop();
        Check(n, "끝까지 무응답 → RestartNoResponse, 최대 시간 근처에서 멈춤",
            none.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.RestartNoResponse && sw.Elapsed < RestartTimeout + TimeSpan.FromSeconds(1),
            $"{none.Outcome} {sw.ElapsedMilliseconds}ms");
        ReaderFirmwareInfoResult late = fake.CheckReaderAsync(CancellationToken.None).Result;
        Check(n, "대기 뒤에는 응답(늦게 켜진 리더기) — 새 F/W", late.Info?.FirmwareVersion == "1200", late.Info?.FirmwareVersion ?? late.Outcome.ToString());

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ReaderFirmwareInfoResult cancelled = ReaderRestartWait.PollAsync(
            _ => Task.FromResult(new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse), null)),
            RestartInterval, RestartTimeout, cts.Token).Result;
        Check(n, "취소 → Cancelled", cancelled.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled, cancelled.Outcome.ToString());
    }

    /// <summary>시간 초과 — 알림창 없이 창 안 오류 블록, 다시 시도는 같은 반복 조회 + ①②(2026-12-10 사용자 확정).</summary>
    private static void RestartNoResponseFlow()
    {
        const string n = "R16";
        Probe p = new Probe(FakeReaderFirmwareScenario.RestartNoResponse).Load();
        p.Update();
        Check(n, "알림창 없음, 진행 카드 열림·닫힘", p.Alerts.Count == 0 && string.Join(">", p.Events) == "Question>ProgressOpen>ProgressClose", string.Join(">", p.Events));
        Check(n, "LoadFailed — 제목 '업데이트는 완료됐지만 리더기 응답이 없습니다', 다시 시도·닫기 가능",
            p.Vm.State == ReaderUpdateWindowState.LoadFailed && p.Vm.ErrorTitle == ReaderUpdateMessages.RestartNoResponseTitle
            && p.Vm.ErrorMessage == ReaderUpdateMessages.RestartNoResponseBody && p.Vm.ErrorHint == ReaderUpdateMessages.ReaderErrorHint
            && p.Vm.RetryCommand.CanExecute(null) && p.Vm.IsCloseAllowed,
            $"{p.Vm.State} 제목={p.Vm.ErrorTitle}");

        // 다시 시도가 또 실패해도 같은 문구
        p.Service.FailCheckFromCall = 1;
        p.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(n, "다시 시도도 실패 → 같은 문구 유지", p.Vm.State == ReaderUpdateWindowState.LoadFailed && p.Vm.ErrorTitle == ReaderUpdateMessages.RestartNoResponseTitle,
            $"{p.Vm.State} 제목={p.Vm.ErrorTitle}");

        p.Service.FailCheckFromCall = 0;
        p.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(n, "다시 시도 성공 → 현재 1200, 최신 상태, ①② 다시 조회",
            p.Vm.State == ReaderUpdateWindowState.UpToDate && p.Vm.CurrentVersionText == "1200" && p.Service.VersionCalls == 2,
            $"{p.Vm.State} 현재={p.Vm.CurrentVersionText} ①②={p.Service.VersionCalls}");
    }

    // ===================== ④ 서버 연결 실패 문구(계약 C29, Phase 58 실기 F1) =====================

    /// <summary>
    /// 실제 서비스(<see cref="ReaderFirmwareUpdateService"/>) × 가짜 리더기 엔드포인트 × 프로세스 안 가짜 RTMS로 RTMS 결과 종류별 화면 문구를 본다 —
    /// 연결 끊김(<c>NetworkError</c>)·시간 초과(<c>Timeout</c>, 응답하지 않는 루프백 포트 + 짧은 제한) → 앱 업데이트 창과 같은 연결 실패 문구,
    /// 서버 거절(<c>Rejected</c>) → 지금처럼 응답 메시지·코드. 창 안 오류 블록(①②)과 업데이트 중 ①③ 실패 알림 둘 다.
    /// </summary>
    private static void NetworkFailureTexts()
    {
        const string n = "R17";
        Check(n, "문구는 앱 업데이트와 같은 문자열", ReaderUpdateMessages.NetworkErrorMessage == UpdateMessages.NetworkErrorMessage
                                            && ReaderUpdateMessages.NetworkErrorBody == UpdateMessages.NetworkErrorTitleLine
                                            && ReaderUpdateMessages.NetworkErrorHint == UpdateMessages.NetworkErrorHintLine
                                            && ReaderUpdateMessages.DownloadNetworkErrorAlert == "펌웨어를 받지 못했습니다\n" + UpdateMessages.NetworkErrorMessage,
            ReaderUpdateMessages.DownloadNetworkErrorAlert.Replace("\n", "\\n"));

        using var server = InProcessRtmsServer.Start();

        // ---- ①② 버전 조회 실패 → 창 안 오류 블록 ----
        server.Token = InProcessRtmsServer.TokenMode.Drop;
        RealProbe drop = RealProbe.Create(server.BaseUrl);
        drop.Vm.LoadAsync().GetAwaiter().GetResult();
        Check(n, "① 연결 끊김(NetworkError) → 오류 블록 제목 그대로·본문 \"서버에 연결하지 못했습니다.\"·안내 네트워크·코드 없음",
            IsNetworkBlock(drop.Vm), BlockText(drop.Vm));
        drop.Dispose();

        using (var silent = SilentListener.Start())
        {
            RealProbe timeout = RealProbe.Create(silent.BaseUrl, shortTimeout: true);
            timeout.Vm.LoadAsync().GetAwaiter().GetResult();
            Check(n, "① 시간 초과(Timeout) → 같은 연결 실패 블록", IsNetworkBlock(timeout.Vm), BlockText(timeout.Vm));

            // 업데이트 중 ① 시간 초과 — 불러오기는 정상 서버, 업데이트 직전에 응답 없는 주소로 바꾼다.
            server.Token = InProcessRtmsServer.TokenMode.Ok;
            RealProbe upTimeout = RealProbe.Create(server.BaseUrl, shortTimeout: true);
            upTimeout.Vm.LoadAsync().GetAwaiter().GetResult();
            upTimeout.BaseUrl = silent.BaseUrl;
            upTimeout.Update();
            AlertMessage? a = upTimeout.Alerts.SingleOrDefault();
            Check(n, "업데이트 중 ① 시간 초과 → Error 알림 \"펌웨어를 받지 못했습니다\" + 연결 실패 문구",
                a is { Kind: AlertKind.Error } && a.Text == ReaderUpdateMessages.DownloadNetworkErrorAlert, $"{upTimeout.State} {a?.Kind} \"{a?.Text.Replace("\n", "\\n")}\"");
            upTimeout.Dispose();
            timeout.Dispose();
        }

        server.Token = InProcessRtmsServer.TokenMode.Reject;
        RealProbe reject = RealProbe.Create(server.BaseUrl);
        reject.Vm.LoadAsync().GetAwaiter().GetResult();
        Check(n, "① 서버 거절(Rejected 900) → 지금처럼 \"서버 응답: 900\" + 응답 메시지, 안내 \"잠시 후 다시 시도해 주세요.\"",
            reject.Vm.State == ReaderUpdateWindowState.LoadFailed && reject.Vm.ErrorTitle == ReaderUpdateMessages.ServerErrorTitle
            && reject.Vm.ErrorCode == "900" && reject.Vm.ErrorCodeLabel == ReaderUpdateMessages.ServerCodeLabel
            && reject.Vm.ErrorHint == ReaderUpdateMessages.ServerErrorHint && reject.Vm.ErrorMessage != ReaderUpdateMessages.NetworkErrorBody,
            BlockText(reject.Vm));
        reject.Dispose();

        // ---- 업데이트 중 ①③ 실패 → 알림 ----
        foreach ((string label, Action<InProcessRtmsServer> arrange, bool network) in new (string, Action<InProcessRtmsServer>, bool)[]
                 {
                     ("① 연결 끊김", s => s.Token = InProcessRtmsServer.TokenMode.Drop, true),
                     ("③ 연결 끊김", s => s.Download = InProcessRtmsServer.DownloadMode.Drop, true),
                     ("③ 서버 거절 320", s => s.Download = InProcessRtmsServer.DownloadMode.Reject320, false),
                 })
        {
            server.Token = InProcessRtmsServer.TokenMode.Ok;
            server.Download = InProcessRtmsServer.DownloadMode.Ok;
            RealProbe p = RealProbe.Create(server.BaseUrl);
            p.Vm.LoadAsync().GetAwaiter().GetResult();
            arrange(server);
            p.Update();
            AlertMessage? a = p.Alerts.SingleOrDefault();
            bool ok = network
                ? a is { Kind: AlertKind.Error } && a.Text == ReaderUpdateMessages.DownloadNetworkErrorAlert
                : a is { Kind: AlertKind.Error } && a.Text.StartsWith("펌웨어를 받지 못했습니다\n", StringComparison.Ordinal)
                  && a.Text.EndsWith("\n(응답코드 320)", StringComparison.Ordinal) && !a.Text.Contains(UpdateMessages.NetworkErrorTitleLine);
            Check(n, network ? $"업데이트 중 {label} → 연결 실패 알림" : $"업데이트 중 {label} → 지금처럼 응답 메시지·코드 알림",
                ok && p.Vm.IsCloseAllowed && p.Vm.InputText == "1008", $"{p.State} {a?.Kind} \"{a?.Text.Replace("\n", "\\n")}\"");
            p.Dispose();
        }
        server.Token = InProcessRtmsServer.TokenMode.Ok;
        server.Download = InProcessRtmsServer.DownloadMode.Ok;

        // 형식 오류(서버가 답했지만 respCode를 못 읽음)는 연결 실패가 아니다 — 플래그 없는 결과는 지금 문구 그대로.
        Check(n, "연결 실패 아님(형식 오류 → 플래그 없음) — ①② 문구·③ 내려받기 실패 문구 그대로",
            ReaderUpdateMessages.ForOutcome(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.DownloadFailed))!.StartsWith("펌웨어 파일을 내려받지 못했습니다\n", StringComparison.Ordinal)
            && ReaderUpdateMessages.ForOutcome(ReaderFirmwareUpdateOutcome.ServerError(null, null))!.Contains(ReaderUpdateMessages.ServerErrorWithoutMessage),
            "Of(DownloadFailed) / ServerError(null)");
    }

    private static bool IsNetworkBlock(ReaderUpdateWindowViewModel vm) =>
        vm.State == ReaderUpdateWindowState.LoadFailed && vm.ShowsErrorBlock && vm.ErrorTitle == ReaderUpdateMessages.ServerErrorTitle
        && vm.ErrorMessage == UpdateMessages.NetworkErrorTitleLine && vm.ErrorHint == UpdateMessages.NetworkErrorHintLine
        && !vm.HasErrorCode && vm.ErrorCodeLabel.Length == 0 && vm.RetryCommand.CanExecute(null);

    private static string BlockText(ReaderUpdateWindowViewModel vm) =>
        $"{vm.State} 제목={vm.ErrorTitle} 라벨={vm.ErrorCodeLabel} 코드={vm.ErrorCode ?? "-"} 본문={vm.ErrorMessage} 안내={vm.ErrorHint}";

    /// <summary>실제 서비스 + 가짜 리더기(SDR 1006) + 지정 RTMS 주소. 업데이트 직전에 <see cref="BaseUrl"/>을 바꿀 수 있다.</summary>
    private sealed class RealProbe : IDisposable
    {
        private ReaderFirmwareServiceSelfTest.ServiceContext _ctx = null!;

        internal string BaseUrl { get; set; } = string.Empty;
        internal ReaderUpdateWindowViewModel Vm { get; private set; } = null!;
        internal List<AlertMessage> Alerts { get; } = new();
        internal string State => Vm.State.ToString();

        internal static RealProbe Create(string baseUrl, bool shortTimeout = false)
        {
            var p = new RealProbe { BaseUrl = baseUrl };
            TimeSpan limit = shortTimeout ? TimeSpan.FromMilliseconds(800) : RtmsClient.DefaultRequestTimeout;
            p._ctx = new ReaderFirmwareServiceSelfTest.ServiceContext(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr, () => ReaderFirmwareServiceSelfTest.KioskId,
                createClient: () => new RtmsClient(p.BaseUrl, limit, shortTimeout ? limit : RtmsClient.DefaultNoProgressTimeout, RtmsClient.DefaultMaxDownloadBytes));
            ReaderFirmwareInfo info = p._ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult().Info
                                      ?? throw new InvalidOperationException("가짜 CKMOD 정보 없음");
            p.Vm = new ReaderUpdateWindowViewModel(p._ctx.Service, "COM 03", info, () => ReaderFirmwareServiceSelfTest.KioskId);
            p.Vm.AlertRequested += (_, m) => p.Alerts.Add(m);
            p.Vm.QuestionRequested += (_, e) => e.Accepted = true;
            return p;
        }

        internal void Update() => Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        public void Dispose() => _ctx.Dispose();
    }

    /// <summary>연결은 받아 주지만(백로그) 아무것도 읽지도 답하지도 않는 루프백 포트 — RTMS 요청 시간 초과 재현.</summary>
    private sealed class SilentListener : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener;

        private SilentListener(System.Net.Sockets.TcpListener listener) => _listener = listener;

        internal static SilentListener Start()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            return new SilentListener(listener);
        }

        internal string BaseUrl => "http://127.0.0.1:" + ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose() => _listener.Stop();
    }
}
