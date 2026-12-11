using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.Services.Diagnostics
{
    /// <summary>
    /// Phase 56 P56-4 단위 확인(docs/reader_update/development_plan.md 계약 C13~C15) — 재부팅 판정기(<see cref="ReaderRestartWait"/>/<see cref="ReaderRestartJudge"/>)와
    /// 실제 서비스(<see cref="ReaderFirmwareUpdateService"/>)를 가짜 엔드포인트(<see cref="FakeReaderFirmwareEndpoint"/>) + 프로세스 안 가짜 RTMS(<see cref="InProcessRtmsServer"/>)로
    /// 검사한다. 재부팅 확인은 가상 시계(<see cref="VirtualClock"/>)라 60초를 실제로 기다리지 않는다. 결과는 로그 파일에 <c>완료 — 통과 N건, 실패 0건</c>.
    /// 진입 인자는 <c>--reader-update-test self</c>(<see cref="ReaderUpdateTestHarness"/>, P56-5).
    /// </summary>
    internal static class ReaderFirmwareServiceSelfTest
    {
        internal const string DefaultPrefix = "[reader-fw-service self]";
        internal const string KioskId = "123456789012";       // → term_unique_no 12345678902
        private const string TermUniqueNo = "12345678902";

        private static string _prefix = DefaultPrefix;
        private static int _passed;
        private static int _failed;

        internal static bool RunAll() => RunAll(DefaultPrefix);

        internal static bool RunAll(string prefix)
        {
            _prefix = prefix;
            _passed = 0;
            _failed = 0;
            FileLogger.Info($"{_prefix} 시작 — 재부팅 판정기(가상 시계) + 실제 서비스(가짜 엔드포인트 + 프로세스 안 가짜 RTMS)");

            var capture = new CaptureSink();
            FileLogger.ConfigureSinks(new FileLogSink(), capture);
            var groups = new List<(string name, bool ok)>();
            try
            {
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

                Run("J 판정기", JudgeCases);
                Run("Z 펌웨어 파일", FileCases);
                using var server = InProcessRtmsServer.Start();
                Run("S 서비스 정상", () => ServiceNormalCases(server, capture));
                Run("F 서비스 실패", () => ServiceFailureCases(server, capture));
                Run("C 취소", () => CancelCases(server));
                Run("P 완료 보고", () => ConfirmCases(server));
                Run("V 버전 판정", () => VersionRuleCases(server, capture));
                Run("M 모델코드·다시 시도", () => MiscCases(server));
            }
            finally
            {
                FileLogger.ConfigureSinks(new FileLogSink());
            }

            FileLogger.Info($"{_prefix} 완료 — " + string.Join(", ", groups.Select(g => $"{g.name.Split(' ')[0]}={(g.ok ? "통과" : "실패")}")) +
                            $" | 통과 {_passed}건, 실패 {_failed}건, 종합={(_failed == 0 ? "통과" : "실패")}");
            return _failed == 0;
        }

        // ------------------------------------------------------------------
        // J — 판정기(계약 C13, PRD §4-7)
        // ------------------------------------------------------------------

        private static void JudgeCases()
        {
            const string n = "J";
            ReaderRestartWaitResult r;

            r = Wait("0211", "V0211 V0211 T T T V0212");
            Check(n, "DP636X형 — 옛 버전 2회 → TIMEOUT 3회 → 새 버전 = 완료 0212", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "0212" && r.Attempts == 6, r.ToString());

            r = Wait("1002", "T T T V1002");
            Check(n, "TCP형 같은 버전 재기록 — TIMEOUT 뒤 같은 버전 응답 = 완료 1002", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "1002", r.ToString());

            r = Wait("1006", "C C V1008");
            Check(n, "통신 오류 뒤 응답 = 완료(통신 오류도 TIMEOUT과 같게)", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "1008" && r.NoResponseCount == 2, r.ToString());

            r = Wait("1006", "C V1006");
            Check(n, "통신 오류 뒤 같은 버전 응답도 완료(목표 비교는 서비스)", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "1006", r.ToString());

            r = Wait("1006", "T");
            Check(n, "끝까지 무응답 → RestartNoResponse, 60초 근처(가상)에서 멈춤",
                r.Kind == ReaderRestartWaitKind.RestartNoResponse && r.Elapsed >= TimeSpan.FromSeconds(57) && r.Elapsed <= TimeSpan.FromSeconds(63), r.ToString());

            r = Wait("1006", "V1006");
            Check(n, "끝까지 옛 버전만(TIMEOUT 없음) → VersionMismatch(재부팅 안 함)", r.Kind == ReaderRestartWaitKind.VersionMismatch && r.NoResponseCount == 0, r.ToString());

            r = Wait("1006", "V1006 V1006 T");
            Check(n, "옛 버전 뒤 무응답이 끝까지 → RestartNoResponse(마지막이 무응답)", r.Kind == ReaderRestartWaitKind.RestartNoResponse, r.ToString());

            r = Wait("1006", "T V1006");
            Check(n, "첫 응답이 TIMEOUT, 다음 같은 버전 → 완료", r.Kind == ReaderRestartWaitKind.Completed && r.Attempts == 2, r.ToString());

            r = Wait("1006", "V1008");
            Check(n, "첫 응답부터 다른 버전 → 바로 완료", r.Kind == ReaderRestartWaitKind.Completed && r.Attempts == 1 && r.FirmwareVersion == "1008", r.ToString());

            r = Wait(null, "T T V1008");
            Check(n, "다시 시도 모드(업데이트 전 버전 모름) — 첫 버전 응답 = 완료", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "1008" && r.Attempts == 3, r.ToString());

            r = Wait(null, "V1006");
            Check(n, "다시 시도 모드 — 바로 응답하면 1회로 완료", r.Kind == ReaderRestartWaitKind.Completed && r.Attempts == 1, r.ToString());

            r = Wait(null, "T");
            Check(n, "다시 시도 모드 — 끝까지 무응답 → RestartNoResponse", r.Kind == ReaderRestartWaitKind.RestartNoResponse, r.ToString());

            r = Wait("1006", "F1008");
            Check(n, "응답코드 실패라도 버전이 있으면 버전 응답(다른 버전 → 완료)", r.Kind == ReaderRestartWaitKind.Completed && r.FirmwareVersion == "1008", r.ToString());

            r = Wait("1006", "U V1006");
            Check(n, "버전 없는 응답코드 실패는 판정 보류 — 뒤의 옛 버전을 완료로 보지 않음 → VersionMismatch",
                r.Kind == ReaderRestartWaitKind.VersionMismatch && r.UndecidedCount == 1 && r.NoResponseCount == 0, r.ToString());

            r = Wait("1006", "U");
            Check(n, "버전 없는 응답코드 실패만(판정 보류가 끝까지) → VersionMismatch(리더기는 응답 중 — 무응답 아님, 계약 C23)", r.Kind == ReaderRestartWaitKind.VersionMismatch, r.ToString());

            r = Wait("1006", "T T U");
            Check(n, "재부팅 무응답 뒤 판정 보류만 이어짐 → VersionMismatch(마지막이 응답)", r.Kind == ReaderRestartWaitKind.VersionMismatch && r.NoResponseCount == 2, r.ToString());

            r = Wait("1006", "X V1006");
            Check(n, "읽기 예외는 통신 오류로 셈 → 뒤 응답으로 완료", r.Kind == ReaderRestartWaitKind.Completed && r.NoResponseCount == 1, r.ToString());

            // 엄격히 순차 + 간격 3초(응답·TIMEOUT 뒤)
            var clock = new VirtualClock();
            var reader = new ScriptedReader("V1006 T T V1008", clock);
            r = ReaderRestartWait.WaitAsync(reader.ReadAsync, "1006", CancellationToken.None, clock: clock).GetAwaiter().GetResult();
            bool gaps = reader.Gaps.All(g => g == ReaderRestartWait.DefaultInterval);
            Check(n, "엄격히 순차(동시 0x61 최대 1개)·앞 결과 뒤 3초 쉬고 다음",
                r.Kind == ReaderRestartWaitKind.Completed && reader.MaxConcurrent == 1 && gaps && reader.Gaps.Count == 3,
                $"동시 {reader.MaxConcurrent}, 간격 {string.Join(",", reader.Gaps.Select(g => g.TotalSeconds))}");

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                r = ReaderRestartWait.WaitAsync(new ScriptedReader("T", new VirtualClock()).ReadAsync, "1006", cts.Token, clock: new VirtualClock()).GetAwaiter().GetResult();
                Check(n, "취소 → Cancelled", r.Kind == ReaderRestartWaitKind.Cancelled, r.ToString());
            }

            Check(n, "값 한 곳 — 간격 3초·제한 60초", ReaderRestartWait.DefaultInterval == TimeSpan.FromSeconds(3) && ReaderRestartWait.DefaultTimeout == TimeSpan.FromSeconds(60),
                $"{ReaderRestartWait.DefaultInterval.TotalSeconds}/{ReaderRestartWait.DefaultTimeout.TotalSeconds}");
        }

        private static ReaderRestartWaitResult Wait(string? before, string script)
        {
            var clock = new VirtualClock();
            var reader = new ScriptedReader(script, clock);
            return ReaderRestartWait.WaitAsync(reader.ReadAsync, before, CancellationToken.None, clock: clock).GetAwaiter().GetResult();
        }

        // ------------------------------------------------------------------
        // Z — ③ 펌웨어 파일(원본 그대로, 계약 C24)
        // ------------------------------------------------------------------

        private static void FileCases()
        {
            const string n = "Z";
            byte[] fw = InProcessRtmsServer.FirmwareBytes("SDR", "1008");
            ReaderFirmwareFileResult ok = ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(fw));
            Check(n, "펌웨어 파일 → 성공, 받은 바이트 그대로(새 배열)", ok.IsSuccess && ok.Firmware!.SequenceEqual(fw) && !ReferenceEquals(ok.Firmware, fw), ok.Failure);
            Check(n, "0바이트 → 실패", !ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(Array.Empty<byte>())).IsSuccess, "");
            ReaderFirmwareFileResult big = ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(new byte[ReaderFirmwarePackage.MaxFirmwareBytes + 1]));
            Check(n, "4MiB 초과 → 실패", !big.IsSuccess, big.Failure);
            ReaderFirmwareFileResult max = ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(new byte[ReaderFirmwarePackage.MaxFirmwareBytes]));
            Check(n, "정확히 4MiB → 성공", max.IsSuccess && max.Firmware!.Length == ReaderFirmwarePackage.MaxFirmwareBytes, max.Failure);
            byte[] zip = InProcessRtmsServer.BuildZip(("a.bin", fw));
            ReaderFirmwareFileResult zipped = ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(zip));
            Check(n, "zip 바이트도 풀지 않고 그대로", zipped.IsSuccess && zipped.Firmware!.SequenceEqual(zip), zipped.Failure);
            // 버퍼 중간 구간(응답 버퍼 구간 그대로 넘기는 경우)
            var padded = new byte[fw.Length + 20];
            Buffer.BlockCopy(fw, 0, padded, 10, fw.Length);
            ReaderFirmwareFileResult seg = ReaderFirmwarePackage.TakeFirmware(new ArraySegment<byte>(padded, 10, fw.Length));
            Check(n, "응답 버퍼 구간(오프셋)에서 정확한 길이로 복사", seg.IsSuccess && seg.Firmware!.Length == fw.Length && seg.Firmware.SequenceEqual(fw), seg.Failure);
            Check(n, "로그용 파일 이름 — 제어 문자 제거·없으면 '-'", ReaderFirmwarePackage.SafeName("a\r\nb.tar") == "ab.tar" && ReaderFirmwarePackage.SafeName(null) == "-",
                ReaderFirmwarePackage.SafeName("a\r\nb.tar"));
        }

        // ------------------------------------------------------------------
        // S — 서비스 정상 경로
        // ------------------------------------------------------------------

        private static void ServiceNormalCases(InProcessRtmsServer server, CaptureSink capture)
        {
            const string n = "S";
            Reset(server);
            capture.Clear();

            // SDR 정상
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ReaderFirmwareInfoResult check = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "SDR CKMOD — 성공, 고유번호 SDR…, F/W 1006, XMODEM",
                    check.Outcome.IsSuccess && check.Info?.ModelCode == "SDR" && check.Info.FirmwareVersion == "1006" && check.Info.SupportsXmodem, check.Outcome.ToString());

                ReaderFirmwareVersionsResult versions = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "SDR ①② — 최신 1008, 내역 최신순 1008,1006",
                    versions.Outcome.IsSuccess && versions.Versions?.LatestVersion == "1008" && string.Join(",", versions.Versions.Entries.Select(e => e.Version)) == "1008,1006",
                    versions.Outcome.ToString());
                Check(n, "SDR ② 요청 — model_code=SDR&prog_type_code=1100&prog_ver_code=1006",
                    server.RequestLines.Any(l => l == "GET /tmstransfer/program/version?model_code=SDR&prog_type_code=1100&prog_ver_code=1006 HTTP/1.1"),
                    string.Join(" | ", server.RequestLines));

                server.ClearRequests();
                var rec = new ProgressRecorder();
                ReaderFirmwareUpdateResult update = ctx.Service.UpdateAsync("1008", rec, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "SDR 업데이트 — 성공, 새 F/W 1008", update.Outcome.IsSuccess && update.NewFirmwareVersion == "1008", update.Outcome.ToString());
                Check(n, "진행 단계 순서 Checking → Downloading → Transferring → Verifying", rec.StageOrder() == "Checking>Downloading>Transferring>Verifying", rec.StageOrder());
                int fwSize = InProcessRtmsServer.FirmwareBytes("SDR", "1008").Length;
                Check(n, "전송 진행 바이트 0 → 전체(펌웨어 파일 크기)",
                    rec.Transfer.FirstOrDefault().done == 0 && rec.Transfer.LastOrDefault().done == fwSize && rec.Transfer.LastOrDefault().total == fwSize,
                    $"{string.Join(",", rec.Transfer.Select(t => t.done))} / {fwSize}");
                Check(n, "내려받기 진행 바이트 증가", rec.Download.Count >= 2 && rec.Download.Last().done > 0, string.Join(",", rec.Download.Select(t => t.done)));
                Check(n, "③ 요청 — model_code=SDR&prog_ver_code=1008",
                    server.RequestLines.Any(l => l == "POST /tmstransfer/program/download?model_code=SDR&prog_type_code=1100&prog_ver_code=1008 HTTP/1.1"),
                    string.Join(" | ", server.RequestLines));
                string calls = string.Join(" ; ", ctx.Endpoint.Calls);
                Check(n, "전송 직전 0x61(업데이트 전 버전) → 전송 → 재부팅 확인(TIMEOUT 2회 → 새 버전)",
                    Index(ctx.Endpoint.Calls, "0x61→Version 1006") >= 0 && Index(ctx.Endpoint.Calls, "0x61→Version 1006") < Index(ctx.Endpoint.Calls, "Transfer→0")
                    && ctx.Endpoint.Calls.SkipWhile(c => !c.StartsWith("Transfer", StringComparison.Ordinal)).Skip(1).Count() == 3,
                    calls);
                Check(n, "펌웨어 바이트 Array.Clear(전송에 넘긴 배열이 끝나면 모두 0)", ctx.Endpoint.LastFirmware is byte[] f && f.Length == fwSize && f.All(b => b == 0),
                    ctx.Endpoint.LastFirmware is null ? "없음" : $"{ctx.Endpoint.LastFirmware.Count(b => b != 0)}바이트 남음");
                Check(n, "리더기로 보낸 바이트 = 서버 ③ 파일 그대로(계약 C24)",
                    ctx.Endpoint.LastFirmwareCopy is byte[] sent && server.LastServedFile is byte[] served && sent.SequenceEqual(served), "");
                Check(n, "③ 로그에 파일 이름(.bin)만, 'zip' 표현 없음",
                    capture.CountContaining(LogLevel.Info, "펌웨어 파일 'SDR_1008.bin'") == 1 && capture.CountContaining(LogLevel.Info, "zip") == 0, "");

                ReaderConfirmOutcome? confirm = AwaitConfirm(ctx.Service);
                Check(n, "④ 백그라운드 완료 보고 — 000(Confirmed)", confirm == ReaderConfirmOutcome.Confirmed, confirm?.ToString() ?? "시간 초과");
                Check(n, "④ 요청 — term_unique_no·reg_no·term_no 앱과 같음, model_code=SDR, prog_ver_code=1008",
                    server.RequestLines.Any(l => l ==
                        $"POST /tmstransfer/program/download/confirm?term_unique_no={TermUniqueNo}&model_code=SDR&prog_type_code=1100&prog_ver_code=1008&reg_no={UpdateIdentity.RegNo}&term_no={UpdateIdentity.TermNo} HTTP/1.1"),
                    string.Join(" | ", server.RequestLines.Where(l => l.Contains("confirm"))));
            }

            // DP636X
            server.ClearRequests();
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.Dp636x))
            {
                ReaderFirmwareInfoResult check = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareVersionsResult versions = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "DP636X CKMOD — 모델코드 DP6, 앱 값 0211(원래 값 K211)",
                    check.Info?.ModelCode == "DP6" && check.Info.FirmwareVersion == "0211" && check.Info.FirmwareVersionRaw == "K211", check.Outcome.ToString());
                Check(n, "DP636X ② 요청 — model_code=DP6&prog_ver_code=0211",
                    versions.Outcome.IsSuccess && server.RequestLines.Any(l => l == "GET /tmstransfer/program/version?model_code=DP6&prog_type_code=1100&prog_ver_code=0211 HTTP/1.1"),
                    string.Join(" | ", server.RequestLines));
                ReaderFirmwareUpdateResult update = ctx.Service.UpdateAsync("0212", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "DP636X 업데이트 — 옛 버전 2회 → TIMEOUT 3회 → 0212 성공", update.Outcome.IsSuccess && update.NewFirmwareVersion == "0212", update.Outcome.ToString());
            }

            // -1702 뒤 정상
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.UnconfirmedThenOk))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult update = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "-1702(EOT 미확인) → 재부팅 확인으로 진행 → 성공", update.Outcome.IsSuccess && update.NewFirmwareVersion == "1008", update.Outcome.ToString());
            }

            // TCP 같은 버전 재기록
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.TcpSameVersion))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult update = ctx.Service.UpdateAsync("1002", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "TCP형 같은 버전 재기록(1002 → 1002) → TIMEOUT 뒤 응답으로 완료 → 성공", update.Outcome.IsSuccess && update.NewFirmwareVersion == "1002", update.Outcome.ToString());
            }

            Check(n, "정상 경로에 S15·S16 ALERT 없음", capture.Count(LogLevel.Alert, InternalFaultCodes.ReaderFirmwareTransferFailure) == 0
                && capture.Count(LogLevel.Alert, InternalFaultCodes.ReaderFirmwareRestartNoResponse) == 0, "");
        }

        // ------------------------------------------------------------------
        // F — 실패 경로
        // ------------------------------------------------------------------

        private static void ServiceFailureCases(InProcessRtmsServer server, CaptureSink capture)
        {
            const string n = "F";

            foreach ((InProcessRtmsServer.DownloadMode mode, string label) in new[]
                     {
                         (InProcessRtmsServer.DownloadMode.Empty, "③ 0바이트 파일"),
                         (InProcessRtmsServer.DownloadMode.TooLarge, "③ 4MiB 초과 파일"),
                         (InProcessRtmsServer.DownloadMode.HashMismatch, "③ 해시 불일치"),
                     })
            {
                Reset(server);
                server.Download = mode;
                using var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr);
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, $"{label} → VerifyMismatch, 전송·업데이트 전 0x61 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.VerifyMismatch && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal) || c.StartsWith("0x61", StringComparison.Ordinal)),
                    $"{r.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            Reset(server);
            server.Download = InProcessRtmsServer.DownloadMode.Reject320;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "③ 서버 거절 320 → ServerError(코드 320·메시지)", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && r.Outcome.ResponseCode == "320" && !string.IsNullOrEmpty(r.Outcome.Message), r.Outcome.ToString());
            }

            // 계약 C24 — zip이 와도 풀지 않고 그 바이트 그대로 전송(리더기가 판단).
            Reset(server);
            server.Download = InProcessRtmsServer.DownloadMode.ZipBytes;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "③ zip 바이트 → 풀지 않고 그대로 전송(보낸 바이트 = 서버 파일, PK 머리)",
                    r.Outcome.IsSuccess && ctx.Endpoint.LastFirmwareCopy is byte[] sent && server.LastServedFile is byte[] served && sent.SequenceEqual(served)
                    && sent.Length > 2 && sent[0] == (byte)'P' && sent[1] == (byte)'K',
                    $"{r.Outcome} 보낸 {ctx.Endpoint.LastFirmwareCopy?.Length} 서버 {server.LastServedFile?.Length}");
            }

            Reset(server);
            server.Download = InProcessRtmsServer.DownloadMode.Drop;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "③ 응답 없이 끊김 → DownloadFailed", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.DownloadFailed, r.Outcome.ToString());
            }

            Reset(server);
            server.Token = InProcessRtmsServer.TokenMode.Drop;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareVersionsResult v = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "① 네트워크 오류 → 버전 조회 ServerError(코드 없음)", v.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && v.Outcome.ResponseCode is null, v.Outcome.ToString());
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "① 네트워크 오류 → 업데이트 DownloadFailed, 리더기 명령 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.DownloadFailed && ctx.Endpoint.Calls.Count == 1, $"{r.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            Reset(server);
            server.Token = InProcessRtmsServer.TokenMode.Reject;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareVersionsResult v = ctx.Service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "① 거절 900 → ServerError(코드 900)", v.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ServerError && v.Outcome.ResponseCode == "900", v.Outcome.ToString());
            }

            Reset(server);
            capture.Clear();
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.TransferRejected))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "-1700(outDetail 22) → ReaderRejected 응답코드 22, 알림 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderRejected && r.Outcome.ResponseCode == "22" && capture.AlertCount() == 0, r.Outcome.ToString());
                Check(n, "-1700 → 재부팅 확인 안 함·④ 없음", ctx.Endpoint.Calls.Last().StartsWith("Transfer", StringComparison.Ordinal) && ctx.Service.ConfirmReporter is null,
                    string.Join(" ; ", ctx.Endpoint.Calls));
            }

            capture.Clear();
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.TransferFailed))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "-1701 → TransferFailed", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.TransferFailed, r.Outcome.ToString());
                Check(n, "-1701 → S15 ERROR 1줄 + ALERT 1줄",
                    capture.Count(LogLevel.Error, InternalFaultCodes.ReaderFirmwareTransferFailure) == 1 && capture.Count(LogLevel.Alert, InternalFaultCodes.ReaderFirmwareTransferFailure) == 1 && capture.AlertCount() == 1,
                    $"ERROR {capture.Count(LogLevel.Error, "S15")}, ALERT {capture.Count(LogLevel.Alert, "S15")}, 전체 ALERT {capture.AlertCount()}");
            }

            capture.Clear();
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.RestartNoResponse))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "재부팅 무응답 → RestartNoResponse(가상 60초 — 실제로 기다리지 않음)",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.RestartNoResponse && ctx.Clock.Now >= TimeSpan.FromSeconds(57) && sw.Elapsed < TimeSpan.FromSeconds(20),
                    $"{r.Outcome} 가상 {ctx.Clock.Now.TotalSeconds:0}초, 실제 {sw.Elapsed.TotalSeconds:0.0}초");
                Check(n, "재부팅 무응답 → S16 ERROR 1줄 + ALERT 1줄, ④ 없음",
                    capture.Count(LogLevel.Error, InternalFaultCodes.ReaderFirmwareRestartNoResponse) == 1 && capture.Count(LogLevel.Alert, InternalFaultCodes.ReaderFirmwareRestartNoResponse) == 1
                    && capture.AlertCount() == 1 && ctx.Service.ConfirmReporter is null,
                    $"ERROR {capture.Count(LogLevel.Error, "S16")}, ALERT {capture.Count(LogLevel.Alert, "S16")}");
            }

            capture.Clear();
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NoRestart))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "재부팅 안 함(옛 버전 계속) → VersionMismatch, 알림 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.VersionMismatch && capture.AlertCount() == 0, r.Outcome.ToString());
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.PreVersionReadFails))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "업데이트 전 0x61 실패 → ReaderNoResponse, 전송 안 함, 펌웨어 바이트 없음(전송 전 지움)",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal)),
                    $"{r.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.CkmodRejected))
            {
                ReaderFirmwareInfoResult c = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "CKMOD 2바이트 거절 → ReaderRejected 22", c.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderRejected && c.Outcome.ResponseCode == "22", c.Outcome.ToString());
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.CkmodNoResponse))
            {
                ReaderFirmwareInfoResult c = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "CKMOD 무응답 → ReaderNoResponse", c.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && c.Info is null, c.Outcome.ToString());
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.CkmodNotSupported))
            {
                ReaderFirmwareInfoResult c = ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "CKMOD 미지원 → 성공 + SupportsXmodem false(화면이 Warning)", c.Outcome.IsSuccess && c.Info?.SupportsXmodem == false, c.Outcome.ToString());
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "미지원 리더기 업데이트 → NotSupported(서버 요청 없음)", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.NotSupported, r.Outcome.ToString());
            }
        }

        // ------------------------------------------------------------------
        // C — 취소
        // ------------------------------------------------------------------

        private static void CancelCases(InProcessRtmsServer server)
        {
            const string n = "C";
            Reset(server);

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, cts.Token).GetAwaiter().GetResult();
                Check(n, "1단계(확인) 취소 → Cancelled, 전송 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal)), r.Outcome.ToString());
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                using var cts = new CancellationTokenSource();
                var rec = new ProgressRecorder(p =>
                {
                    if (p.Stage == ReaderFirmwareUpdateStage.Downloading)
                        cts.Cancel();
                });
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", rec, cts.Token).GetAwaiter().GetResult();
                Check(n, "2단계(내려받기) 취소 → Cancelled, 전송 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled && !ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal)),
                    $"{r.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                using var cts = new CancellationTokenSource();
                var rec = new ProgressRecorder(p =>
                {
                    if (p.Stage == ReaderFirmwareUpdateStage.Transferring)
                        cts.Cancel();
                });
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", rec, cts.Token).GetAwaiter().GetResult();
                Check(n, "3단계(전송) 취소는 무시 → 끝까지 진행해 성공", r.Outcome.IsSuccess && r.NewFirmwareVersion == "1008", r.Outcome.ToString());
            }
        }

        // ------------------------------------------------------------------
        // P — ④ 완료 보고
        // ------------------------------------------------------------------

        private static void ConfirmCases(InProcessRtmsServer server)
        {
            const string n = "P";

            const string confirmPath = "/tmstransfer/program/download/confirm";

            // C22 — ④ 응답 없음: 첫 시도 결과까지 기다린 뒤 성공으로 돌아오고, 창을 닫아도 보관소에서 재전송, 보관소 전체 Stop으로 멈춤.
            Reset(server);
            server.Confirm = InProcessRtmsServer.ConfirmMode.Drop;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareConfirmReporter? reporter = ctx.Service.ConfirmReporter;
                Check(n, "④ 응답 없음 — UpdateAsync는 ④ 첫 시도 결과(응답 없음)가 나온 뒤 성공으로 돌아옴",
                    r.Outcome.IsSuccess && reporter is not null && reporter.FirstAttempt.IsCompleted && reporter.FirstAttempt.Result is null && reporter.Attempts >= 1
                    && server.CountRequests(confirmPath) >= 1,
                    $"{r.Outcome} 첫 시도 완료={reporter?.FirstAttempt.IsCompleted} 결과={reporter?.FirstAttempt.Status} ④ {server.CountRequests(confirmPath)}");
                Check(n, "보관소가 그 보고기를 들고 있음(리더기1)", ReferenceEquals(ctx.Holder.Get(1), reporter), "");
                ctx.CloseWindow(); // 창 닫힘
                int atClose = reporter?.Attempts ?? 0;
                bool continued = SpinUntil(() => reporter is not null && reporter.Attempts >= atClose + 2, TimeSpan.FromSeconds(15));
                Check(n, "창 닫힘(서비스 Dispose) 뒤에도 재전송 계속(보관소)", continued && reporter!.Completion is { IsCompleted: false },
                    $"닫을 때 {atClose}회 → {reporter?.Attempts}회");
                ctx.Holder.StopAll("하네스 — 앱 종료 흉내");
                ReaderConfirmOutcome? stopped = reporter?.Completion?.Wait(TimeSpan.FromSeconds(5)) == true ? reporter.Completion.Result : null;
                Check(n, "보관소 전체 Stop(앱 종료) → 재전송 멈춤(Stopped), 보관소 비움", stopped == ReaderConfirmOutcome.Stopped && ctx.Holder.Get(1) is null,
                    stopped?.ToString() ?? "멈추지 않음");
                // 가짜 서버는 요청을 끝까지 읽은 뒤에 집계한다 — 멈추기 직전 이미 보낸 ④가 몇 ms 늦게 잡힐 수 있어(2026-12-11 19회 중 1회 간헐 실패),
                // 집계가 300ms 동안 안 바뀔 때까지 기다린 뒤 기준을 잡고, 재전송 간격(50ms)의 20배 넘게 더 지켜본다.
                int countAfter = WaitCountStable(() => server.CountRequests(confirmPath), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5));
                Thread.Sleep(1000);
                int countLater = server.CountRequests(confirmPath);
                Check(n, "멈춘 뒤 ④ 요청 더 없음", countLater == countAfter, $"멈춘 뒤 안정 {countAfter}회 → 1초 뒤 {countLater}회");
            }

            // C22 — 같은 리더기 재업데이트는 이전 것을 멈추고, 리더기 1·2는 서로 독립.
            Reset(server);
            server.Confirm = InProcessRtmsServer.ConfirmMode.Drop;
            var shared = new ReaderFirmwareConfirmHolder();
            try
            {
                ReaderFirmwareConfirmReporter? first, second, other;
                using (var a = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, 1, shared))
                {
                    a.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                    a.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                    first = a.Service.ConfirmReporter;
                }
                using (var c = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.Dp636x, 2, shared))
                {
                    c.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                    c.Service.UpdateAsync("0212", null, CancellationToken.None).GetAwaiter().GetResult();
                    other = c.Service.ConfirmReporter;
                }
                using (var b2 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, 1, shared))
                {
                    b2.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                    b2.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                    second = b2.Service.ConfirmReporter;
                }
                ReaderConfirmOutcome? firstDone = first?.Completion?.Wait(TimeSpan.FromSeconds(5)) == true ? first.Completion.Result : null;
                Check(n, "같은 리더기(1) 재업데이트 → 이전 ④ 멈춤(Stopped), 보관소에는 새 것만",
                    firstDone == ReaderConfirmOutcome.Stopped && ReferenceEquals(shared.Get(1), second) && second!.Completion is { IsCompleted: false },
                    $"이전 {firstDone?.ToString() ?? "안 멈춤"}");
                Check(n, "리더기2 ④는 리더기1 재업데이트와 무관하게 계속", ReferenceEquals(shared.Get(2), other) && other!.Completion is { IsCompleted: false },
                    $"{other?.Completion?.Status}");
            }
            finally
            {
                shared.StopAll("하네스 정리");
            }

            foreach ((InProcessRtmsServer.ConfirmMode mode, string label) in new[]
                     {
                         (InProcessRtmsServer.ConfirmMode.Reject323, "④ 거절 323"),
                         (InProcessRtmsServer.ConfirmMode.BrokenReject, "④ 깨진 JSON 안의 323(2-1)"),
                     })
            {
                Reset(server);
                server.Confirm = mode;
                using var c2 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr);
                c2.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r2 = c2.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                bool firstDoneAtReturn = c2.Service.ConfirmReporter?.FirstAttempt.IsCompleted == true;
                ReaderConfirmOutcome? o = AwaitConfirm(c2.Service);
                Thread.Sleep(200);
                Check(n, $"{label} → 업데이트는 성공(첫 시도 뒤 반환), ④는 재전송 없이 멈춤(Rejected, 1회)",
                    r2.Outcome.IsSuccess && firstDoneAtReturn && o == ReaderConfirmOutcome.Rejected && c2.Service.ConfirmReporter!.Attempts == 1
                    && server.CountRequests(confirmPath) == 1,
                    $"{r2.Outcome} 반환 시 첫 시도 완료={firstDoneAtReturn} {o} 시도 {c2.Service.ConfirmReporter?.Attempts}");
            }

            // 계약 C21(사용자 확정 2026-12-10) — 고유번호가 없으면 업데이트를 시작하지 않는다(앱 업데이트와 같음).
            foreach ((string? kiosk, string label) in new[] { ((string?)string.Empty, "빈 값"), (null, "null"), ("12345", "12자리 아님") })
            {
                Reset(server);
                using var c3 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, kioskId: kiosk);
                c3.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                int callsBefore = c3.Endpoint.Calls.Count;
                ReaderFirmwareUpdateResult r3 = c3.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, $"키오스크 고유번호 {label} → NoKioskId, 서버 요청 0·리더기 명령 0·④ 없음, 문구 = 앱 업데이트 NoKioskIdMessage",
                    r3.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.NoKioskId && server.RequestLines.Count == 0 && c3.Endpoint.Calls.Count == callsBefore
                    && c3.Service.ConfirmReporter is null
                    && ViewModels.ReaderUpdate.ReaderUpdateMessages.ForOutcome(r3.Outcome) == ViewModels.Update.UpdateMessages.NoKioskIdMessage,
                    $"{r3.Outcome} 요청 {server.RequestLines.Count} 명령 {c3.Endpoint.Calls.Count - callsBefore}");
            }

            // 시작 때는 있었는데 ④ 시도 때 사라진 경우(설정이 바뀜) — ④는 보내지 않고 다음 시도를 기다린다(남겨 둔 처리).
            Reset(server);
            int kioskReads = 0;
            using (var c5 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, loadKioskId: () => Interlocked.Increment(ref kioskReads) == 1 ? KioskId : string.Empty))
            {
                c5.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r5 = c5.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareConfirmReporter? rep = c5.Service.ConfirmReporter;
                bool waiting = SpinUntil(() => rep is not null && rep.Attempts >= 2, TimeSpan.FromSeconds(10));
                Check(n, "업데이트 뒤 ④ 시도 때 고유번호가 사라짐 → 업데이트는 성공, ④는 보내지 않고 다음 시도 대기(서버 ④ 요청 0)",
                    r5.Outcome.IsSuccess && waiting && server.CountRequests("/tmstransfer/program/download/confirm") == 0,
                    $"{r5.Outcome} 시도 {rep?.Attempts} ④ {server.CountRequests("/tmstransfer/program/download/confirm")}");
            }

            Reset(server);
            using (var c4 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                c4.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                c4.CloseWindow();
                ReaderFirmwareUpdateResult r4 = c4.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "서비스 Dispose 뒤 끝난 업데이트도 ④를 보냄(보관소 — 창과 무관, 계약 C22)",
                    r4.Outcome.IsSuccess && c4.Service.ConfirmReporter?.FirstAttempt.Result == ReaderConfirmOutcome.Confirmed, r4.Outcome.ToString());
            }

            // CP2 L-1 — 재부팅 무응답 뒤 "다시 시도"로 목표 버전을 확인하면 ④, 다르면 보내지 않음.
            foreach ((string seen, bool expect) in new[] { ("1008", true), ("1006", false) })
            {
                Reset(server);
                bool responding = false;
                // 0x61: 1번째(전송 직전)는 그대로, 그 뒤는 responding 전까지 TIMEOUT, 그 다음은 seen 버전.
                ReaderVersionReadResult Late(int call, ReaderVersionReadResult r) =>
                    call == 1 ? r : !Volatile.Read(ref responding) ? ReaderVersionReadResult.Timeout("하네스 — 재부팅 뒤 무응답") : ReaderVersionReadResult.Version(seen, seen, "00");
                using var c6 = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, 1, null, Late);
                c6.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r6 = c6.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                int confirmsAfterUpdate = server.CountRequests(confirmPath);
                Volatile.Write(ref responding, true);
                ReaderFirmwareInfoResult w6 = c6.Service.WaitForReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                int confirms = server.CountRequests(confirmPath);
                Check(n, expect
                        ? "재부팅 무응답 → 다시 시도로 목표 1008 확인 → ④ 1회(첫 시도까지 기다림, 000)"
                        : "재부팅 무응답 → 다시 시도로 1006(목표 아님) 확인 → ④ 보내지 않음",
                    r6.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.RestartNoResponse && confirmsAfterUpdate == 0 && w6.Outcome.IsSuccess
                    && (expect ? confirms == 1 && c6.Service.ConfirmReporter?.FirstAttempt.Result == ReaderConfirmOutcome.Confirmed : confirms == 0 && c6.Service.ConfirmReporter is null),
                    $"{r6.Outcome} / 다시 시도 {w6.Outcome} / ④ {confirmsAfterUpdate}→{confirms}");
                if (expect)
                {
                    c6.Service.WaitForReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                    Check(n, "④를 보낸 뒤 다시 시도를 또 해도 ④ 다시 안 보냄", server.CountRequests(confirmPath) == 1, $"{server.CountRequests(confirmPath)}");
                }
            }
        }

        // ------------------------------------------------------------------
        // V — 버전 판정 기준(계약 C23)
        // ------------------------------------------------------------------

        private static void VersionRuleCases(InProcessRtmsServer server, CaptureSink capture)
        {
            const string n = "V";

            // L-3 — 재부팅 확인 중 규칙 밖 버전: 판정 보류(무응답 아님) → 끝까지 그러면 VersionMismatch, S16 없음.
            Reset(server);
            capture.Clear();
            ReaderVersionReadResult Garble(int call, ReaderVersionReadResult r) =>
                call > 1 && r.Kind == ReaderVersionReadKind.Version ? ReaderVersionReadResult.VersionFormatInvalid("00", "1O08") : r;
            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, 1, null, Garble))
            {
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "재부팅 뒤 규칙 밖 버전('1O08')만 → 판정 보류 → VersionMismatch, S16 ERROR·ALERT 없음, ④ 없음",
                    r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.VersionMismatch
                    && capture.Count(LogLevel.Error, InternalFaultCodes.ReaderFirmwareRestartNoResponse) == 0 && capture.AlertCount() == 0 && ctx.Service.ConfirmReporter is null,
                    $"{r.Outcome} S16 ERROR {capture.Count(LogLevel.Error, "S16")} ALERT {capture.AlertCount()}");
                Check(n, "판정 보류 줄에 원래 값이 남음", capture.CountContaining(LogLevel.Info, "원래 값 '1O08'") > 0, "");
            }

            ReaderRestartJudge judge = new("1006");
            judge.Observe(ReaderVersionReadResult.VersionFormatInvalid("00", "ABCD"));
            Check(n, "판정기 — 규칙 밖 버전은 판정 보류로 셈(무응답 0, 보류 1)", judge.UndecidedCount == 1 && judge.NoResponseCount == 0 && !judge.IsCompleted,
                $"보류 {judge.UndecidedCount} 무응답 {judge.NoResponseCount}");

            // L-4 — 전송 직전 0x61: 응답코드가 00이 아니어도 버전이 읽히면 전송.
            foreach ((string label, Func<ReaderVersionReadResult, ReaderVersionReadResult> pre, bool expectTransfer) in new (string, Func<ReaderVersionReadResult, ReaderVersionReadResult>, bool)[]
                     {
                         ("응답코드 08 + 버전 1006", r => ReaderVersionReadResult.Version(r.FirmwareVersion!, r.FirmwareVersionRaw!, "08"), true),
                         ("응답코드 01 + 버전 1006(응답코드 실패)", r => ReaderVersionReadResult.ResponseCodeFailure("01", r.FirmwareVersion, r.FirmwareVersionRaw), true),
                         ("응답코드 01 + 버전 없음", _ => ReaderVersionReadResult.ResponseCodeFailure("01", null, null), false),
                         ("규칙 밖 버전", _ => ReaderVersionReadResult.VersionFormatInvalid("00", "1O06"), false),
                         ("무응답", _ => ReaderVersionReadResult.Timeout("하네스"), false),
                     })
            {
                Reset(server);
                using var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr, 1, null, (call, r) => call == 1 ? pre(r) : r);
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                bool transferred = ctx.Endpoint.Calls.Any(c => c.StartsWith("Transfer", StringComparison.Ordinal));
                Check(n, expectTransfer ? $"전송 직전 0x61 {label} → 전송 → 성공" : $"전송 직전 0x61 {label} → 전송 안 함(ReaderNoResponse)",
                    expectTransfer ? transferred && r.Outcome.IsSuccess : !transferred && r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse,
                    $"{r.Outcome} 전송={transferred}");
            }
        }

        // ------------------------------------------------------------------
        // M — 모델코드 오류·다시 시도
        // ------------------------------------------------------------------

        private static void MiscCases(InProcessRtmsServer server)
        {
            const string n = "M";
            Reset(server);

            var bad = new BadSerialEndpoint();
            using (var service = new ReaderFirmwareUpdateService(1, bad, () => new RtmsClient(server.BaseUrl), () => KioskId))
            {
                ReaderFirmwareInfoResult c = service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "고유번호 앞 3자리가 영숫자 아님('S-R') → 예외 없이 리더기 확인 실패(ReaderNoResponse)",
                    c.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && c.Info is null, c.Outcome.ToString());
                ReaderFirmwareVersionsResult v = service.GetVersionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "그 상태로 버전 조회 → 예외 없이 실패, 서버 요청 없음",
                    !v.Outcome.IsSuccess && server.RequestLines.Count == 0, $"{v.Outcome} 요청 {server.RequestLines.Count}");
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ReaderFirmwareInfoResult w = ctx.Service.WaitForReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "다시 시도(WaitForReaderAsync) — 0x61 첫 응답 = 완료 → CKMOD 정보",
                    w.Outcome.IsSuccess && w.Info?.FirmwareVersion == "1006" && ctx.Endpoint.Calls.Count == 2 && ctx.Endpoint.Calls[0].StartsWith("0x61→Version 1006", StringComparison.Ordinal) && ctx.Endpoint.Calls[1].StartsWith("CKMOD→Info", StringComparison.Ordinal),
                    $"{w.Outcome} / {string.Join(" ; ", ctx.Endpoint.Calls)}");
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.PreVersionReadFails))
            {
                ReaderFirmwareInfoResult w = ctx.Service.WaitForReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "다시 시도 — 끝까지 0x61 무응답 → ReaderNoResponse(알림 없음, CKMOD 안 보냄)",
                    w.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && !ctx.Endpoint.Calls.Any(c => c.StartsWith("CKMOD", StringComparison.Ordinal)),
                    $"{w.Outcome} / 호출 {ctx.Endpoint.Calls.Count}");
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                ReaderFirmwareInfoResult w = ctx.Service.WaitForReaderAsync(cts.Token).GetAwaiter().GetResult();
                Check(n, "다시 시도 취소 → Cancelled", w.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled, w.Outcome.ToString());
            }

            using (var ctx = new ServiceContext(server, FakeReaderFirmwareEndpointScenario.NormalSdr))
            {
                ReaderFirmwareUpdateResult r = ctx.Service.UpdateAsync("1008", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "CKMOD 전 업데이트 → 시작하지 않음(ReaderNoResponse)", r.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse && ctx.Endpoint.Calls.Count == 0, r.Outcome.ToString());
                ctx.Service.CheckReaderAsync(CancellationToken.None).GetAwaiter().GetResult();
                ReaderFirmwareUpdateResult bad2 = ctx.Service.UpdateAsync("1.0.8", null, CancellationToken.None).GetAwaiter().GetResult();
                Check(n, "목표 버전 형식 오류 → 예외 없이 실패", !bad2.Outcome.IsSuccess, bad2.Outcome.ToString());
            }
        }

        // ------------------------------------------------------------------
        // 도우미
        // ------------------------------------------------------------------

        private static void Reset(InProcessRtmsServer server)
        {
            server.Token = InProcessRtmsServer.TokenMode.Ok;
            server.Download = InProcessRtmsServer.DownloadMode.Ok;
            server.Confirm = InProcessRtmsServer.ConfirmMode.Ok;
            server.ClearRequests();
        }

        private static ReaderConfirmOutcome? AwaitConfirm(ReaderFirmwareUpdateService service)
        {
            Task<ReaderConfirmOutcome>? completion = service.ConfirmReporter?.Completion;
            if (completion is null)
                return null;
            return completion.Wait(TimeSpan.FromSeconds(20)) ? completion.Result : null;
        }

        /// <summary>값이 <paramref name="quiet"/> 동안 바뀌지 않을 때까지 기다린 뒤 그 값을 돌려준다(최대 <paramref name="timeout"/> — 넘으면 마지막 값).</summary>
        private static int WaitCountStable(Func<int> read, TimeSpan quiet, TimeSpan timeout)
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            var still = System.Diagnostics.Stopwatch.StartNew();
            int last = read();
            while (total.Elapsed < timeout)
            {
                Thread.Sleep(20);
                int now = read();
                if (now != last)
                {
                    last = now;
                    still.Restart();
                }
                else if (still.Elapsed >= quiet)
                {
                    break;
                }
            }
            return last;
        }

        private static bool SpinUntil(Func<bool> condition, TimeSpan timeout)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (condition())
                    return true;
                Thread.Sleep(20);
            }
            return condition();
        }

        private static int Index(IReadOnlyList<string> calls, string prefix)
        {
            for (int i = 0; i < calls.Count; i++)
            {
                if (calls[i].StartsWith(prefix, StringComparison.Ordinal))
                    return i;
            }
            return -1;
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

        /// <summary>서비스 + 가짜 엔드포인트(가상 시계 공유) 묶음.</summary>
        internal sealed class ServiceContext : IDisposable
        {
            internal ServiceContext(InProcessRtmsServer server, FakeReaderFirmwareEndpointScenario scenario, string? kioskId = KioskId)
                : this(server.BaseUrl, scenario, () => kioskId)
            {
            }

            internal ServiceContext(InProcessRtmsServer server, FakeReaderFirmwareEndpointScenario scenario, Func<string?> loadKioskId)
                : this(server.BaseUrl, scenario, loadKioskId)
            {
            }

            /// <summary>
            /// 실제 가짜 서버(<c>KFTCTaxCAP.RtmsMock</c>)용 — 주소만 받는다(<c>--reader-update-test mock</c>). <paramref name="holder"/>를 생략하면 이 묶음만의 ④ 보관소(운영 보관소와 섞이지 않음).
            /// <paramref name="versionTransform"/>은 0x61 결과를 바꿔 끼운다(호출 순번 1부터, 원래 결과) — 규칙 밖 버전·응답코드 실패·늦은 응답 재현.
            /// </summary>
            /// <param name="createClient">RTMS 클라이언트 만들기(생략하면 운영 시간 제한의 <c>new RtmsClient(baseUrl)</c>) — 시간 초과 검사는 짧은 제한을 넘긴다(8차 계약 C29).</param>
            internal ServiceContext(string baseUrl, FakeReaderFirmwareEndpointScenario scenario, Func<string?> loadKioskId, int readerNumber = 1,
                ReaderFirmwareConfirmHolder? holder = null, Func<int, ReaderVersionReadResult, ReaderVersionReadResult>? versionTransform = null,
                Func<RtmsClient>? createClient = null)
            {
                Clock = new VirtualClock();
                _ownsHolder = holder is null;
                Holder = holder ?? new ReaderFirmwareConfirmHolder();
                var fake = new FakeReaderFirmwareEndpoint(scenario, Clock.Delay, responseLatency: TimeSpan.FromMilliseconds(200), timeoutLatency: TimeSpan.FromSeconds(3));
                Endpoint = new RecordingEndpoint(fake, versionTransform);
                Service = new ReaderFirmwareUpdateService(readerNumber, Endpoint, createClient ?? (() => new RtmsClient(baseUrl)), loadKioskId, new ReaderFirmwareUpdateOptions
                {
                    Clock = Clock,
                    ConfirmRetryDelays = new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(50) },
                    ConfirmHolder = Holder,
                });
            }

            private readonly bool _ownsHolder;

            /// <summary>프로세스 안 가짜 RTMS + 리더기 번호·보관소·0x61 바꿔 끼우기.</summary>
            internal ServiceContext(InProcessRtmsServer server, FakeReaderFirmwareEndpointScenario scenario, int readerNumber, ReaderFirmwareConfirmHolder? holder,
                Func<int, ReaderVersionReadResult, ReaderVersionReadResult>? versionTransform = null)
                : this(server.BaseUrl, scenario, () => KioskId, readerNumber, holder, versionTransform)
            {
            }

            /// <summary>이 묶음의 ④ 보관소.</summary>
            internal ReaderFirmwareConfirmHolder Holder { get; }

            internal VirtualClock Clock { get; }

            internal RecordingEndpoint Endpoint { get; }

            internal ReaderFirmwareUpdateService Service { get; }

            /// <summary>창 닫힘(서비스 Dispose) — ④ 보관소는 멈추지 않는다(계약 C22).</summary>
            internal void CloseWindow() => Service.Dispose();

            /// <summary>하네스 정리 — 창 닫힘 + 이 묶음이 만든 보관소 전체 Stop(앱 종료와 같음 — 백그라운드 재전송이 하네스 뒤에 남지 않게). 넘겨받은 보관소는 건드리지 않는다.</summary>
            public void Dispose()
            {
                Service.Dispose();
                if (_ownsHolder)
                    Holder.StopAll("하네스 정리");
            }
        }

        /// <summary>가짜 엔드포인트를 감싸 전송에 넘긴 펌웨어 배열을 기억한다(끝난 뒤 지워졌는지 확인).</summary>
        internal sealed class RecordingEndpoint : IReaderFirmwareEndpoint
        {
            private readonly FakeReaderFirmwareEndpoint _inner;
            private readonly Func<int, ReaderVersionReadResult, ReaderVersionReadResult>? _versionTransform;
            private int _versionCalls;

            internal RecordingEndpoint(FakeReaderFirmwareEndpoint inner, Func<int, ReaderVersionReadResult, ReaderVersionReadResult>? versionTransform = null)
            {
                _inner = inner;
                _versionTransform = versionTransform;
            }

            internal IReadOnlyList<string> Calls => _inner.Calls;

            internal byte[]? LastFirmware { get; private set; }

            /// <summary>전송에 넘어온 순간의 바이트 사본(서버 파일과 같은지 비교 — 원본 배열은 전송 뒤 지워진다).</summary>
            internal byte[]? LastFirmwareCopy { get; private set; }

            public Task<ReaderCheckModeResult> CheckModeAsync(CancellationToken ct) => _inner.CheckModeAsync(ct);

            public async Task<ReaderVersionReadResult> ReadFirmwareVersionAsync(CancellationToken ct)
            {
                ReaderVersionReadResult r = await _inner.ReadFirmwareVersionAsync(ct).ConfigureAwait(false);
                return _versionTransform is null ? r : _versionTransform(Interlocked.Increment(ref _versionCalls), r);
            }

            public Task<ReaderTransferResult> TransferAsync(byte[] firmware, IProgress<(int sent, int total)>? progress)
            {
                LastFirmware = firmware;
                LastFirmwareCopy = (byte[])firmware.Clone();
                return _inner.TransferAsync(firmware, progress);
            }
        }

        /// <summary>고유번호 앞 3자리가 영숫자가 아닌 리더기(CP1 관찰 2).</summary>
        private sealed class BadSerialEndpoint : IReaderFirmwareEndpoint
        {
            public Task<ReaderCheckModeResult> CheckModeAsync(CancellationToken ct) =>
                Task.FromResult(ReaderCheckModeResult.FromInfo(new ReaderFirmwareInfo("SDR-300", "S-R25010001", "1006", true, "1006")));

            public Task<ReaderVersionReadResult> ReadFirmwareVersionAsync(CancellationToken ct) =>
                Task.FromResult(ReaderVersionReadResult.Version("1006", "1006", "00"));

            public Task<ReaderTransferResult> TransferAsync(byte[] firmware, IProgress<(int sent, int total)>? progress) =>
                Task.FromResult(new ReaderTransferResult(0, 0, TimeSpan.Zero));
        }

        /// <summary>
        /// 대본대로 0x61 결과를 주는 읽기기 — 토큰 <c>V1234</c>(버전), <c>T</c>(TIMEOUT, 3초), <c>C</c>(통신 오류), <c>F1234</c>(응답코드 실패 + 버전),
        /// <c>U</c>(응답코드 실패, 버전 없음), <c>X</c>(예외). 마지막 토큰을 계속 반복한다. 동시 호출 수와 "앞 결과 → 다음 시작" 간격을 잰다.
        /// </summary>
        private sealed class ScriptedReader
        {
            private readonly string[] _steps;
            private readonly VirtualClock _clock;
            private int _index;
            private int _concurrent;
            private TimeSpan? _lastEnd;

            internal ScriptedReader(string script, VirtualClock clock)
            {
                _steps = script.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                _clock = clock;
            }

            internal int MaxConcurrent { get; private set; }

            internal List<TimeSpan> Gaps { get; } = new();

            internal async Task<ReaderVersionReadResult> ReadAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                int now = Interlocked.Increment(ref _concurrent);
                MaxConcurrent = Math.Max(MaxConcurrent, now);
                if (_lastEnd.HasValue)
                    Gaps.Add(_clock.Now - _lastEnd.Value);
                try
                {
                    string step = _steps[Math.Min(_index, _steps.Length - 1)];
                    _index++;
                    switch (step[0])
                    {
                        case 'T':
                            await _clock.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                            return ReaderVersionReadResult.Timeout("대본 TIMEOUT");
                        case 'C':
                            await _clock.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                            return ReaderVersionReadResult.CommunicationError("대본 통신 오류");
                        case 'U':
                            await _clock.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                            return ReaderVersionReadResult.ResponseCodeFailure("01", null, null);
                        case 'F':
                            await _clock.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                            return ReaderVersionReadResult.ResponseCodeFailure("01", step.Substring(1), step.Substring(1));
                        case 'X':
                            throw new InvalidOperationException("대본 예외");
                        default:
                            await _clock.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                            return ReaderVersionReadResult.Version(step.Substring(1), step.Substring(1), "00");
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _concurrent);
                    _lastEnd = _clock.Now;
                }
            }
        }

        private sealed class ProgressRecorder : IProgress<ReaderFirmwareUpdateProgress>
        {
            private readonly Action<ReaderFirmwareUpdateProgress>? _onReport;

            internal ProgressRecorder(Action<ReaderFirmwareUpdateProgress>? onReport = null) => _onReport = onReport;

            internal List<ReaderFirmwareUpdateProgress> Items { get; } = new();

            internal List<(long done, long? total)> Download => Items.Where(i => i.Stage == ReaderFirmwareUpdateStage.Downloading && i.DoneBytes.HasValue).Select(i => (i.DoneBytes!.Value, i.TotalBytes)).ToList();

            internal List<(long done, long? total)> Transfer => Items.Where(i => i.Stage == ReaderFirmwareUpdateStage.Transferring && i.DoneBytes.HasValue).Select(i => (i.DoneBytes!.Value, i.TotalBytes)).ToList();

            public void Report(ReaderFirmwareUpdateProgress value)
            {
                lock (Items)
                    Items.Add(value);
                _onReport?.Invoke(value);
            }

            internal string StageOrder()
            {
                var order = new List<ReaderFirmwareUpdateStage>();
                foreach (ReaderFirmwareUpdateProgress p in Items)
                {
                    if (order.Count == 0 || order[order.Count - 1] != p.Stage)
                        order.Add(p.Stage);
                }
                return string.Join(">", order);
            }
        }

        /// <summary>실행 동안만 덧붙이는 기록용 싱크.</summary>
        internal sealed class CaptureSink : ILogSink
        {
            private readonly List<LogRecord> _records = new();

            public void Write(LogRecord record)
            {
                lock (_records)
                    _records.Add(record);
            }

            public void WriteThenBoundary(LogRecord record, string boundaryLabel) => Write(record);

            public void WriteBoundaryThenWrite(LogRecord record, string boundaryLabel) => Write(record);

            public void WriteStartupBanner()
            {
            }

            internal void Clear()
            {
                lock (_records)
                    _records.Clear();
            }

            internal int Count(LogLevel level, string code)
            {
                lock (_records)
                    return _records.Count(r => r.Level == level && r.Code == code);
            }

            internal int AlertCount()
            {
                lock (_records)
                    return _records.Count(r => r.Level == LogLevel.Alert);
            }

            internal int CountContaining(LogLevel level, string text)
            {
                lock (_records)
                    return _records.Count(r => r.Level == level && r.Message.Contains(text));
            }
        }
    }

    /// <summary>가상 시계 — <see cref="Delay"/>가 실제로 기다리지 않고 시각만 앞으로 민다(재부팅 확인 60초 시험용).</summary>
    internal sealed class VirtualClock : IReaderWaitClock
    {
        private long _ticks;

        public TimeSpan Now => TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

        public Task Delay(TimeSpan delay, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (delay > TimeSpan.Zero)
                Interlocked.Add(ref _ticks, delay.Ticks);
            return Task.CompletedTask;
        }
    }
}
