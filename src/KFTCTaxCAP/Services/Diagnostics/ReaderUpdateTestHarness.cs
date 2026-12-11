using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.ReaderUpdate;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.Services.Diagnostics
{
    /// <summary>
    /// 8차 Phase 56 하네스 <c>--reader-update-test self|mock</c>(docs/reader_update/development_plan.md 계약 C19, P56-5).
    /// <list type="bullet">
    /// <item><c>self</c> — P56-2 <see cref="ReaderFirmwareSelfTest"/>(전문·파서·가짜 엔드포인트) + P56-4 <see cref="ReaderFirmwareServiceSelfTest"/>(판정기·실제 서비스 ×
    /// 가짜 엔드포인트 × 프로세스 안 가짜 RTMS) + 이 파일의 화면·종료 막기 묶음(C18 전송 안내, C20 ②, C21 화면 막기, C20 ① 문구).</item>
    /// <item><c>mock</c> — 실제 서비스 × 가짜 엔드포인트 × 실제 가짜 서버(<c>KFTCTaxCAP.RtmsMock</c>, 먼저 띄운다):
    /// <c>src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 --start</c>.</item>
    /// </list>
    /// 결과는 로그 파일에 다른 하네스처럼 <c>완료 — 통과 N건, 실패 0건 … 종합=통과</c>. 리더기·DLL·실서버는 쓰지 않는다.
    /// </summary>
    internal static class ReaderUpdateTestHarness
    {
        private const string SelfPrefix = "[reader-update-test self]";
        private const string MockPrefix = "[reader-update-test mock]";

        private static string _prefix = SelfPrefix;
        private static int _passed;
        private static int _failed;

        // ==================================================================
        // self
        // ==================================================================

        internal static bool RunSelf()
        {
            FileLogger.Info($"{SelfPrefix} 시작 — ① 전문·가짜 엔드포인트(P56-2) ② 판정기·실제 서비스(P56-4) ③ 화면·종료 막기(P56-5)");
            bool firmwareOk = Safe(ReaderFirmwareSelfTest.RunAll, "① reader-firmware");
            bool serviceOk = Safe(() => ReaderFirmwareServiceSelfTest.RunAll($"{SelfPrefix} [서비스]"), "② 서비스");

            _prefix = SelfPrefix + " [화면·종료]";
            _passed = 0;
            _failed = 0;
            var groups = new List<(string name, bool ok)>();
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
                groups.Add((name, _failed == before));
            }

            Run("K 고유번호 없음(C21)", KioskIdCases);
            Run("H 전송 안내(C18)", TransferHintCases);
            Run("X 종료·포트 닫기 막기(C20)", ExitAndPortCases);

            bool screenOk = _failed == 0;
            FileLogger.Info($"{_prefix} 완료 — " + string.Join(", ", groups.Select(g => $"{g.name.Split(' ')[0]}={(g.ok ? "통과" : "실패")}")) +
                            $" | 통과 {_passed}건, 실패 {_failed}건");
            bool all = firmwareOk && serviceOk && screenOk;
            FileLogger.Info($"{SelfPrefix} [전체] 완료 — ① reader-firmware={(firmwareOk ? "통과" : "실패")}, ② 서비스={(serviceOk ? "통과" : "실패")}, " +
                            $"③ 화면·종료={(screenOk ? "통과" : "실패")} | 종합={(all ? "통과" : "실패")}");
            return all;
        }

        /// <summary>C21 — 업데이트 창 ViewModel이 업데이트 명령 시작 때 고유번호를 확인한다(확인창 전). 서비스 쪽 거절은 ② 서비스 P 묶음.</summary>
        private static void KioskIdCases()
        {
            const string n = "K";
            foreach ((string? kiosk, string label) in new[] { ((string?)string.Empty, "빈 값"), (null, "null"), ("12345", "12자리 아님") })
            {
                var probe = new VmProbe(() => kiosk);
                probe.Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                AlertMessage? a = probe.Alerts.SingleOrDefault();
                Check(n, $"고유번호 {label} → Error 알림창(앱 업데이트 NoKioskIdMessage 그대로), 확인창·진행 카드·서비스 업데이트 없음",
                    a is not null && a.Kind == AlertKind.Error && a.Text == UpdateMessages.NoKioskIdMessage && probe.Questions == 0 && probe.ProgressOpened == 0
                    && probe.Service.UpdateCalls == 0 && probe.Vm.State == ReaderUpdateWindowState.Available,
                    $"알림={a?.Kind}:{a?.Text.Replace("\n", "\\n")} 확인창={probe.Questions} 진행={probe.ProgressOpened} 업데이트={probe.Service.UpdateCalls} 상태={probe.Vm.State}");
            }

            var thrower = new VmProbe(() => throw new IOException("하네스 — 레지스트리 읽기 실패"));
            thrower.Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(n, "고유번호 읽기 예외 → 빈 값과 같게 Error 알림창, 확인창 없음",
                thrower.Alerts.SingleOrDefault()?.Text == UpdateMessages.NoKioskIdMessage && thrower.Questions == 0, $"알림 {thrower.Alerts.Count} 확인창 {thrower.Questions}");

            var ok = new VmProbe(() => ReaderFirmwareServiceSelfTest.KioskId) { AnswerYes = false };
            ok.Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(n, "고유번호 있음 → 확인창으로 진행(아니요 → 업데이트 안 함, 알림 없음)",
                ok.Questions == 1 && ok.Alerts.Count == 0 && ok.Service.UpdateCalls == 0, $"확인창 {ok.Questions} 알림 {ok.Alerts.Count}");

            Check(n, "결과 종류 NoKioskId → 같은 문구(ForOutcome 매핑)",
                ReaderUpdateMessages.ForOutcome(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.NoKioskId)) == UpdateMessages.NoKioskIdMessage, "");
        }

        /// <summary>C18 — 진행 카드 아래 안내 둘째 줄은 리더기 전송 단계에서만.</summary>
        private static void TransferHintCases()
        {
            const string n = "H";
            var vm = new ReaderUpdateProgressViewModel(1, "1006", "1008", () => { });
            var seen = new List<string>();
            void Look(string stage) => seen.Add($"{stage}={(vm.ShowsTransferHint ? "보임" : "안보임")}");
            Look("Checking");
            vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, 0, 100));
            Look("Downloading");
            vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 0, 100));
            Look("Transferring");
            vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 50, 100));
            Look("Transferring50");
            vm.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Verifying));
            Look("Verifying");
            string got = string.Join(" ", seen);
            Check(n, "안내 둘째 줄 — 전송 단계에서만 보임",
                got == "Checking=안보임 Downloading=안보임 Transferring=보임 Transferring50=보임 Verifying=안보임", got);
            Check(n, "문구 = \"펌웨어 크기에 따라 약 30초~4분 걸립니다\"(첫 줄 안내는 그대로)",
                vm.TransferHint == "펌웨어 크기에 따라 약 30초~4분 걸립니다" && vm.Footer == "리더기 케이블과 전원을 분리하지 마세요.", $"{vm.TransferHint} / {vm.Footer}");

            bool notified = false;
            var vm2 = new ReaderUpdateProgressViewModel(1, "1006", "1008", () => { });
            vm2.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(ReaderUpdateProgressViewModel.ShowsTransferHint);
            vm2.Apply(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 0, 100));
            Check(n, "단계가 바뀌면 화면에 알림(PropertyChanged ShowsTransferHint)", notified, "");
        }

        /// <summary>
        /// C20 — ② 전송 중 포트 닫기·재연결 안 함(로그만), 전송이 끝나면 정상. ① 트레이 종료 막기는 판정 값(<see cref="ReaderConnectionManager.IsAnyFirmwareUpdateRunning"/>)과
        /// 문구(제목·본문 나눔)를 확인한다 — 알림창 자체는 모달이라 하네스에서 띄우지 않는다(줄 폭은 <c>--alert-dialog-test self</c>).
        /// 전송 중 표시는 반사로 켠다(실제 DLL 전송 없이 — 포트가 닫혀 있어 DLL 호출도 없다).
        /// </summary>
        private static void ExitAndPortCases()
        {
            const string n = "X";
            var manager = new ReaderConnectionManager(new ReaderSettingsService());
            Check(n, "평소 — 전송 중 아님", !manager.IsAnyFirmwareUpdateRunning && manager.FirmwareUpdateRunningLabels.Length == 0, "");

            var capture = new ReaderFirmwareServiceSelfTest.CaptureSink();
            FileLogger.ConfigureSinks(new FileLogSink(), capture);
            try
            {
                SetXmodemRunning(manager.Reader2, true);
                Check(n, "리더기2 전송 중 → 종료 막기 판정 true, 이름 \"리더기2\"", manager.IsAnyFirmwareUpdateRunning && manager.FirmwareUpdateRunningLabels == "리더기2",
                    manager.FirmwareUpdateRunningLabels);

                manager.CloseAll();
                manager.Reopen(manager.Reader2, "리더기2", "COM 07");
                manager.EnsureOpenForSelection(manager.Reader2, "리더기2", "미사용");
                manager.ClosePortForPendingChange(manager.Reader2, "리더기2");
                int closeSkipped = capture.CountContaining(LogLevel.Warn, "[리더기2] 펌웨어 전송 중 — 포트 닫기 안 함");
                int reopenSkipped = capture.CountContaining(LogLevel.Warn, "[리더기2] 펌웨어 전송 중 — 포트 재연결 안 함");
                Check(n, "전송 중 CloseAll·EnsureOpen(미사용)·콤보 변경 → 닫지 않고 로그(3줄), Reopen → 재연결 안 함 로그(1줄), 포트 열기 시도 없음",
                    closeSkipped == 3 && reopenSkipped == 1 && manager.Reader2.PortNumber == 0 && !manager.Reader2.IsConnected,
                    $"닫기 안 함 {closeSkipped}, 재연결 안 함 {reopenSkipped}, 포트 {manager.Reader2.PortNumber}");
                Check(n, "전송 중이 아닌 리더기1은 그대로(닫기 안 함 로그 없음)", capture.CountContaining(LogLevel.Warn, "[리더기1] 펌웨어 전송 중") == 0, "");

                ReaderCallResult direct = manager.Reader2.ClosePort();
                Check(n, "ReaderService.ClosePort 직접 호출도 전송 중이면 닫지 않음(READER_ERR_BUSY, 방어선)",
                    !direct.Success && direct.DllResultName == "READER_ERR_BUSY" && capture.CountContaining(LogLevel.Warn, "포트 닫기 요청 — 닫지 않음") == 1,
                    $"{direct.Success}/{direct.DllResultName}");

                SetXmodemRunning(manager.Reader2, false);
                capture.Clear();
                manager.CloseAll();
                Check(n, "전송이 끝나면 정상 — 판정 false, 닫기 막기 로그 없음",
                    !manager.IsAnyFirmwareUpdateRunning && capture.CountContaining(LogLevel.Warn, "펌웨어 전송 중") == 0, "");
            }
            finally
            {
                SetXmodemRunning(manager.Reader2, false);
                FileLogger.ConfigureSinks(new FileLogSink());
            }

            (string title, string body) = AlertTextSplitter.Split(ReaderUpdateMessages.ExitBlockedDuringTransferMessage);
            Check(n, "트레이 종료 막기 문구 — 제목 \"리더기 펌웨어를 업데이트하는 중입니다\", 본문 \"끝난 뒤 종료해 주세요.\"",
                title == "리더기 펌웨어를 업데이트하는 중입니다" && body == "끝난 뒤 종료해 주세요.", $"{title} / {body}");
        }

        private static void SetXmodemRunning(ReaderService reader, bool running)
        {
            FieldInfo field = typeof(ReaderService).GetField("_xmodemRunning", BindingFlags.Instance | BindingFlags.NonPublic)
                              ?? throw new MissingFieldException(nameof(ReaderService), "_xmodemRunning");
            field.SetValue(reader, running ? 1 : 0);
        }

        /// <summary>업데이트 창 ViewModel + 가짜 서비스(업데이트 호출 수를 센다). 창을 연 직후처럼 ①② 조회를 끝낸 상태(입력칸 = 최신).</summary>
        private sealed class VmProbe
        {
            internal VmProbe(Func<string?> readKioskId)
            {
                Service = new CountingService(new FakeReaderFirmwareUpdateService(1, FakeReaderFirmwareScenario.Normal, queryDelay: TimeSpan.Zero, stageDelay: TimeSpan.FromMilliseconds(30)));
                ReaderFirmwareInfo info = Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult().Info
                                          ?? throw new InvalidOperationException("가짜 CKMOD 정보 없음");
                Vm = new ReaderUpdateWindowViewModel(Service, "COM 03", info, readKioskId);
                Vm.AlertRequested += (_, m) => Alerts.Add(m);
                Vm.QuestionRequested += (_, e) => { Questions++; e.Accepted = AnswerYes; };
                Vm.ProgressWindowRequested += (_, _) => ProgressOpened++;
                Vm.LoadAsync().GetAwaiter().GetResult();
            }

            internal CountingService Service { get; }
            internal ReaderUpdateWindowViewModel Vm { get; }
            internal List<AlertMessage> Alerts { get; } = new();
            internal int Questions { get; private set; }
            internal int ProgressOpened { get; private set; }
            internal bool AnswerYes { get; set; } = true;
        }

        private sealed class CountingService : IReaderFirmwareUpdateService
        {
            private readonly IReaderFirmwareUpdateService _inner;

            internal CountingService(IReaderFirmwareUpdateService inner) => _inner = inner;

            internal int UpdateCalls;

            public int ReaderNumber => _inner.ReaderNumber;

            public Task<ReaderFirmwareInfoResult> CheckReaderAsync(CancellationToken ct) => _inner.CheckReaderAsync(ct);

            public Task<ReaderFirmwareVersionsResult> GetVersionsAsync(CancellationToken ct) => _inner.GetVersionsAsync(ct);

            public Task<ReaderFirmwareInfoResult> WaitForReaderAsync(CancellationToken ct) => _inner.WaitForReaderAsync(ct);

            public Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress>? progress, CancellationToken ct)
            {
                Interlocked.Increment(ref UpdateCalls);
                return _inner.UpdateAsync(targetVersion, progress, ct);
            }
        }

        // ==================================================================
        // mock
        // ==================================================================

        internal static bool RunMock(int port)
        {
            _prefix = MockPrefix;
            _passed = 0;
            _failed = 0;
            string baseUrl = "http://127.0.0.1:" + port;
            FileLogger.Info($"{MockPrefix} 시작 — 실제 서비스 × 가짜 엔드포인트 × 가짜 서버 {baseUrl}");

            if (!Ping(baseUrl))
            {
                Check("준비", "가짜 서버 응답(/__mock/ping)", false,
                    $@"{baseUrl} 응답 없음 — 먼저 src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port {port} --start");
                FileLogger.Info($"{MockPrefix} 완료 — 통과 {_passed}건, 실패 {_failed}건, 종합=실패");
                return false;
            }

            var groups = new List<(string name, bool ok)>();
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
                groups.Add((name, _failed == before));
            }

            try
            {
                Run("N 정상", () => MockNormalCases(baseUrl));
                Run("A 이상 파일·해시·zip 그대로", () => MockBadDownloadCases(baseUrl));
                Run("U 미등록 모델", () => MockUnknownModelCases(baseUrl));
                Run("P ④", () => MockConfirmCases(baseUrl));
            }
            finally
            {
                TryControl(baseUrl, "/__mock/reset");
            }

            FileLogger.Info($"{MockPrefix} 완료 — " + string.Join(", ", groups.Select(g => $"{g.name.Split(' ')[0]}={(g.ok ? "통과" : "실패")}")) +
                            $" | 통과 {_passed}건, 실패 {_failed}건, 종합={(_failed == 0 ? "통과" : "실패")}");
            return _failed == 0;
        }

        private static ReaderFirmwareServiceSelfTest.ServiceContext Context(string baseUrl, FakeReaderFirmwareEndpointScenario scenario) =>
            new(baseUrl, scenario, () => ReaderFirmwareServiceSelfTest.KioskId);

        private static void MockNormalCases(string baseUrl)
        {
            const string n = "N";
            Control(baseUrl, "/__mock/reset");
            using (var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ReaderFirmwareInfoResult check = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareVersionsResult v = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                string entries = string.Join(",", v.Versions?.Entries.Select(e => e.Version) ?? Enumerable.Empty<string>());
                Check(n, "SDR ①② — 최신 1008, 내역 1008(가짜 서버는 실서버 샘플처럼 현재 1006보다 높은 것만 준다)",
                    check.Outcome.IsSuccess && v.Outcome.IsSuccess && v.Versions?.LatestVersion == "1008" && entries == "1008",
                    $"{check.Outcome} / {v.Outcome} 최신 {v.Versions?.LatestVersion} 내역 {entries}");
                var transfer = new List<(long done, long? total)>();
                var rec = new InlineProgress(p =>
                {
                    if (p.Stage == ReaderFirmwareUpdateStage.Transferring)
                        transfer.Add((p.DoneBytes ?? 0, p.TotalBytes));
                });
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", rec, CancellationToken.None).GetAwaiter().GetResult();
                long? total = transfer.LastOrDefault().total;
                Check(n, "SDR 1006 → 1008 — ③ 펌웨어 원본 파일을 그대로 전송 → 재부팅 확인 → 성공",
                    r.Outcome.IsSuccess && r.NewFirmwareVersion == "1008" && total > 0 && transfer.Last().done == total,
                    $"{r.Outcome} 전송 {transfer.LastOrDefault().done}/{total}");
                string served = Control(baseUrl, "/__mock/reader-file?model=SDR&ver=1008");
                string sentHash = Sha256Hex(ctx.Endpoint.LastFirmwareCopy);
                Check(n, "리더기로 보낸 바이트 = 가짜 서버 ③ 파일(SHA-256·길이 일치, 계약 C24)",
                    sentHash.Length == 64 && served.Contains("\"sha256\":\"" + sentHash + "\"") && served.Contains("\"length\":" + ctx.Endpoint.LastFirmwareCopy!.Length),
                    $"보낸 {ctx.Endpoint.LastFirmwareCopy?.Length}바이트 {sentHash} / 서버 {Shorten(served)}");
                bool firstDoneAtReturn = ctx.Service.ConfirmReporter?.FirstAttempt.IsCompleted == true;
                ReaderConfirmOutcome? c = AwaitConfirm(ctx.Service);
                Check(n, "SDR ④ — 업데이트가 ④ 첫 시도를 기다린 뒤 반환, 가짜 서버 000(Confirmed)", firstDoneAtReturn && c == ReaderConfirmOutcome.Confirmed,
                    $"반환 시 첫 시도 완료={firstDoneAtReturn} {c?.ToString() ?? "시간 초과"}");
                string req = Control(baseUrl, "/__mock/requests");
                Check(n, "가짜 서버 요청 기록 — ② SDR·1006, ③ SDR·1008, ④ SDR·1008",
                    req.Contains("model_code=SDR") && req.Contains("prog_ver_code=1006") && req.Contains("prog_ver_code=1008") && req.Contains("download/confirm"),
                    Shorten(req));
            }

            Control(baseUrl, "/__mock/reset");
            using (var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.Dp636x))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareVersionsResult v = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "DP636X ② — model_code=DP6, prog_ver_code=0211(K211 → 0211), 최신 0212",
                    v.Outcome.IsSuccess && v.Versions?.LatestVersion == "0212" && Control(baseUrl, "/__mock/requests") is { } q && q.Contains("model_code=DP6") && q.Contains("prog_ver_code=0211"),
                    v.Outcome.ToString());
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("0212", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "DP636X 0211 → 0212 성공", r.Outcome.IsSuccess && r.NewFirmwareVersion == "0212", r.Outcome.ToString());
                ReaderConfirmOutcome? c = AwaitConfirm(ctx.Service);
                Check(n, "DP636X ④ Confirmed", c == ReaderConfirmOutcome.Confirmed, c?.ToString() ?? "시간 초과");
            }
        }

        private static void MockBadDownloadCases(string baseUrl)
        {
            const string n = "A";
            foreach ((string scenario, string label) in new[]
                     {
                         ("reader-file-empty", "③ 0바이트 파일"),
                         ("reader-file-large", "③ 4MiB 초과 파일"),
                         ("hash-mismatch", "③ 해시 불일치"),
                         ("size-mismatch", "③ 크기 불일치"),
                     })
            {
                Control(baseUrl, "/__mock/reset");
                Control(baseUrl, "/__mock/scenario?name=" + scenario);
                using var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr);
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, $"{label}({scenario}) → VerifyMismatch, 전송 없음, ④ 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.VerifyMismatch && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal))
                    && ctx.Service.ConfirmReporter is null,
                    $"{r.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            // 계약 C24 — zip 바이트가 와도 풀지 않고 그대로 전송.
            Control(baseUrl, "/__mock/reset");
            Control(baseUrl, "/__mock/scenario?name=reader-file-zip");
            using (var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                byte[]? sent = ctx.Endpoint.LastFirmwareCopy;
                string served = Control(baseUrl, "/__mock/reader-file?model=SDR&ver=1008&shape=Zip");
                string sentHash = Sha256Hex(sent);
                Check(n, "zip 바이트(reader-file-zip) → 풀지 않고 그대로 전송(보낸 바이트 = 서버 zip, PK 머리) → 성공",
                    r.Outcome.IsSuccess && sent is { Length: > 2 } && sent[0] == (byte)'P' && sent[1] == (byte)'K'
                    && served.Contains("\"sha256\":\"" + sentHash + "\"") && served.Contains("\"length\":" + sent.Length),
                    $"{r.Outcome} 보낸 {sent?.Length}바이트 {sentHash} / 서버 {Shorten(served)}");
                AwaitConfirm(ctx.Service);
            }
        }

        private static void MockUnknownModelCases(string baseUrl)
        {
            const string n = "U";
            Control(baseUrl, "/__mock/reset");
            using var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.TcpSameVersion);
            ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
            ReaderFirmwareVersionsResult v = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check(n, "미등록 모델(TCP) ② → ServerError 320(서버 메시지 있음)",
                v.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && v.Outcome.ResponseCode == "320" && !string.IsNullOrEmpty(v.Outcome.Message), v.Outcome.ToString());
            ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1002", null, CancellationToken.None).GetAwaiter().GetResult();
            Check(n, "미등록 모델 ③ → ServerError 320, 전송 없음",
                r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && r.Outcome.ResponseCode == "320" && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal)),
                r.Outcome.ToString());
        }

        private static void MockConfirmCases(string baseUrl)
        {
            const string n = "P";
            Control(baseUrl, "/__mock/reset");
            Control(baseUrl, "/__mock/scenario?name=confirm-300");
            using (var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                ReaderConfirmOutcome? c = AwaitConfirm(ctx.Service);
                Check(n, "④ 300 거절 → 업데이트는 성공, ④는 재전송 없이 멈춤(Rejected 1회)",
                    r.Outcome.IsSuccess && c == ReaderConfirmOutcome.Rejected && ctx.Service.ConfirmReporter!.Attempts == 1, $"{r.Outcome} / {c} 시도 {ctx.Service.ConfirmReporter?.Attempts}");
            }

            Control(baseUrl, "/__mock/reset");
            Control(baseUrl, "/__mock/scenario?name=confirm-fail-then-ok&n=1");
            using (var ctx = Context(baseUrl, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                ReaderConfirmOutcome? c = AwaitConfirm(ctx.Service);
                Check(n, "④ 처음 1번 끊김 → 재전송해 Confirmed(2회)", c == ReaderConfirmOutcome.Confirmed && ctx.Service.ConfirmReporter!.Attempts == 2,
                    $"{c} 시도 {ctx.Service.ConfirmReporter?.Attempts}");
            }
        }

        // ------------------------------------------------------------------
        // 도우미
        // ------------------------------------------------------------------

        private sealed class InlineProgress : IProgress<ReaderFirmwareUpdateProgress>
        {
            private readonly Action<ReaderFirmwareUpdateProgress> _onReport;

            internal InlineProgress(Action<ReaderFirmwareUpdateProgress> onReport) => _onReport = onReport;

            public void Report(ReaderFirmwareUpdateProgress value) => _onReport(value);
        }

        private static ReaderConfirmOutcome? AwaitConfirm(ReaderFirmwareUpdateService service)
        {
            Task<ReaderConfirmOutcome>? completion = service.ConfirmReporter?.Completion;
            if (completion is null)
                return null;
            return completion.Wait(TimeSpan.FromSeconds(30)) ? completion.Result : null;
        }

        private static bool Ping(string baseUrl)
        {
            try
            {
                return Control(baseUrl, "/__mock/ping").Trim() == "ok";
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryControl(string baseUrl, string pathAndQuery)
        {
            try
            {
                Control(baseUrl, pathAndQuery);
            }
            catch (Exception ex)
            {
                FileLogger.Warn($"{MockPrefix} 제어 주소 {pathAndQuery} 실패(무시) — {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static string Control(string baseUrl, string pathAndQuery)
        {
            var request = (HttpWebRequest)WebRequest.Create(baseUrl + pathAndQuery);
            request.Method = "GET";
            request.Timeout = 5000;
            request.Proxy = null;
            using var response = (HttpWebResponse)request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream()!, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static string Sha256Hex(byte[]? data)
        {
            if (data is null)
                return string.Empty;
            using var sha = System.Security.Cryptography.SHA256.Create();
            return string.Concat(sha.ComputeHash(data).Select(x => x.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        }

        private static string Shorten(string text) => text.Length <= 300 ? text : text.Substring(0, 300) + "…";

        private static bool Safe(Func<bool> body, string label)
        {
            try
            {
                return body();
            }
            catch (Exception ex)
            {
                FileLogger.Error($"{SelfPrefix} {label} 예외 — {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private static void Check(string group, string name, bool ok, string? detail)
        {
            if (ok)
                _passed++;
            else
                _failed++;
            string line = $"{_prefix} [{group}] {name} — {(ok ? "통과" : "실패")}" + (ok || string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})");
            if (ok)
                FileLogger.Info(line);
            else
                FileLogger.Error(line);
        }
    }
}
