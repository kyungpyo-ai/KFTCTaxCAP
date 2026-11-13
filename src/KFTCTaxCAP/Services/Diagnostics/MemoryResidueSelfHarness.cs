using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Security;
using KFTCTaxCAP.Services.Payment;
using KFTCTaxCAP.Services.Pos;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Storage;
using KFTCTaxCAP.Services.Van;

namespace KFTCTaxCAP.Services.Diagnostics;

// =====================================================================================================
// Phase 51 P51-4 — <c>--memscan-test self</c>(docs/operations/development_plan.md P51-4, PRD §4.8.3~§4.8.5).
//
// 리더기 없이 거래 후 메모리 잔존 검사를 자동으로 반복한다. 실행마다 무작위 0x3B 원본을 만들어 운영과 같은 끝단
// (테스트 포트의 PosSocketServer → TransactionQueue → PaymentOrchestrator, 가짜 리더기·가짜 알림창·StubVanRelayService)으로
// 거래를 흘리고, 회차 판정은 P51-3의 실행기(MemoryResidueRoundRunner)·알림창 데코레이터(MemoryResidueNoticePresenterProbe)를
// 그대로 쓴다(② 대기만 30초 대신 3초).
//
// <b>S2 독립성</b> — 이 하네스는 관측 장치의 패턴 추출 구현을 보지 않고 만들었다. 하네스가 직접 심은 필드(위치·길이·구분)를
// 스스로 알고 있고, 관측 장치의 <b>공개 결과</b>(필드 이름·구분·길이·패턴 수, 패턴 목록)를 그 기대와 대조한다. 또 하네스가 자기
// 기준으로 가린 기대값(카드데이터 구간)으로 따로 검사해(독립 양성 / 독립 사후 검사) 관측 장치 판정과 어긋나지 않는지 본다.
//
// <b>평문 기대값을 들고 있지 않는다</b> — 무작위 값은 원본 배열 자리에 바로 쓰고, 기대값은 그 자리에서 곧바로 가린 사본
// (MaskedPatternSource.FromPlain)만 만든다. 원본은 가짜 리더기가 관측 → 파서 → 클리어 순서(ReaderService와 같음)로 소비하며,
// 하네스 쪽 참조는 그때 끊는다. 로그에는 필드 이름·길이·건수·영역 정보만 남긴다(내용 없음).
// =====================================================================================================

/// <summary>Phase 51 P51-4 <c>--memscan-test self</c> 하네스. <c>App.OnStartup</c>의 <c>--memscan-test self</c> 분기에서만 부른다.</summary>
internal static class MemoryResidueSelfHarness
{
    internal const string Tag = "[memscan-test self]";

    /// <summary>② 검사까지 대기(hw는 30초 — self는 회귀 시간을 줄이려고 짧게, P51-4).</summary>
    private static readonly TimeSpan DelayedScanWait = TimeSpan.FromSeconds(3);

    /// <summary>카드입력 초기 데드라인. 타임아웃 경로는 여기에 PIN 단계 연장(30초, 상수 1곳 원칙 — 우회 훅 없음)이 붙어 약 35초 걸린다.</summary>
    private static readonly TimeSpan InitialCardReadDeadline = TimeSpan.FromSeconds(5);

    /// <summary>회차 판정이 끝나기를 기다리는 상한(타임아웃 경로 35초 + 검사 3회 + 대기).</summary>
    private static readonly TimeSpan RoundWaitLimit = TimeSpan.FromSeconds(150);

    private static readonly TimeSpan PosResponseTimeout = TimeSpan.FromSeconds(120);

    private const string ConfiguredKioskId = "123456789001"; // SPEC 20261028판 p.19 체계(세무서 사업자번호 10 + 일련번호 2)
    private const string RequestAmount = "1000";

    private const string Digits = "0123456789";
    private const string HexAlphabet = "0123456789ABCDEF";
    private const string Alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    private static int _passCount;
    private static int _failCount;
    private static int _managementSequence;

    internal static async Task RunAll()
    {
        _passCount = 0;
        _failCount = 0;
        var pathVerdicts = new List<string>();

        IMemoryResidueObserver? before = MemoryResidueProbe.Observer;
        FileLogger.Info(LogCategory.App, $"{Tag} 시작 — 관측 장치 설정 직전 상태: Observer={(before == null ? "null" : before.GetType().Name)}, 프로세스 {(IntPtr.Size == 4 ? "x86" : "x64")}");

        MemoryResidueObserver? observer = null;
        MemoryResidueRoundRunner? runner = null;
        TransactionQueue? queue = null;
        PosSocketServer? server = null;
        string dbPath = Path.Combine(Path.GetTempPath(), $"p51-self-{Guid.NewGuid():N}.db");
        try
        {
            // ── 음성·양성 대조(검사기 기준선) — 결제 흐름에 넣기 전.
            RunBaselineControl();

            // ── 조립(B 제안 배선): 관측 장치 → 실행기 → 알림창 데코레이터 → 오케스트레이터 → 처리 위임 감싸기 → 큐 → 소켓 서버.
            observer = new MemoryResidueObserver();
            MemoryResidueProbe.Observer = observer;
            runner = new MemoryResidueRoundRunner(observer, Tag, DelayedScanWait);
            runner.Start();
            FileLogger.Info(LogCategory.App,
                $"{Tag} 관측 장치 설정 완료: Observer={MemoryResidueProbe.Observer?.GetType().Name ?? "null"} · ② 대기 {MemoryResidueRoundRunner.FormatWait(DelayedScanWait)}");

            var fakePresenter = new FakePaymentNoticePresenter();
            var probePresenter = new MemoryResidueNoticePresenterProbe(fakePresenter, runner);
            var signal = new SelfSignalPresenter(probePresenter);
            var reader1Inner = new FakeReaderEndpoint("COM 05");
            var reader1 = new SelfReaderEndpoint(reader1Inner);
            var reader2 = new FakeReaderEndpoint("COM 03");
            var orchestrator = new PaymentOrchestrator(
                new IReaderEndpoint[] { reader1, reader2 },
                new IntegrityCheckStore(dbPath),
                new ObservedIdentityStore(dbPath),
                new LastTransactionResponseStore(dbPath),
                signal,
                new FakeSetupScreenGate(),
                new StubVanRelayService(),
                () => new ReaderSettings { Port1 = "COM 05", Port2 = "미사용" },
                _ => InitialCardReadDeadline,
                () => new ShopSettings { KioskId = ConfiguredKioskId });

            queue = new TransactionQueue(runner.WrapProcessor(orchestrator.ProcessAsync));
            int port = FindFreeLoopbackPort();
            server = new PosSocketServer(queue, port);
            server.Start();
            if (!server.IsRunning)
            {
                Check("테스트 포트 소켓 서버 리스닝", false);
                return;
            }

            FileLogger.Info(LogCategory.App, $"{Tag} 테스트 포트 {port}에 PosSocketServer + TransactionQueue + PaymentOrchestrator(가짜 리더기·가짜 알림창·StubVanRelayService) 기동");

            var paths = new[]
            {
                new SelfPath("902614 정상(PIN 자동 입력)", "902614", SelfPathAction.PinAuto, ResidueRoundPath.Normal, "000"),
                new SelfPath("800000 카드정보조회", "800000", SelfPathAction.None, ResidueRoundPath.Normal, "000"),
                new SelfPath("902614 PIN 단계 취소", "902614", SelfPathAction.CancelAtPin, ResidueRoundPath.Canceled,
                    PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.UserCanceled)),
                new SelfPath("902614 PIN 단계 타임아웃", "902614", SelfPathAction.TimeoutAtPin, ResidueRoundPath.Timeout,
                    PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.Timeout)),
            };

            foreach (SelfPath path in paths)
            {
                string verdictLine = await RunPathAsync(path, port, observer, runner, fakePresenter, signal, reader1).ConfigureAwait(false);
                pathVerdicts.Add(verdictLine);
            }
        }
        catch (Exception ex)
        {
            Check("하네스 예외 없음(" + ex.GetType().Name + ")", false);
        }
        finally
        {
            try { server?.Stop(); } catch { /* 하네스 정리 — 삼킨다 */ }
            try { queue?.Stop(TimeSpan.FromSeconds(5)); } catch { /* 하네스 정리 — 삼킨다 */ }
            runner?.Dispose();
            if (observer != null && ReferenceEquals(MemoryResidueProbe.Observer, observer))
                MemoryResidueProbe.Observer = before;
            observer?.Reset();
            TryDelete(dbPath);

            foreach (string line in pathVerdicts)
                FileLogger.Info(LogCategory.App, $"{Tag} 경로 판정 — {line}");
            FileLogger.Info(LogCategory.App, $"{Tag} 완료 — 통과 {_passCount}건, 실패 {_failCount}건");
        }
    }

    // ================================================================ 경로 1건

    private static async Task<string> RunPathAsync(
        SelfPath path, int port, MemoryResidueObserver observer, MemoryResidueRoundRunner runner,
        FakePaymentNoticePresenter fakePresenter, SelfSignalPresenter signal, SelfReaderEndpoint reader)
    {
        string name = path.Name;
        FileLogger.Info(LogCategory.App, $"{Tag} ── 경로 시작: {name}");

        PlantedCardRead planted = PlantedCardRead.Create();
        char[] pin = RandomChars(4, Digits);
        var context = new PathContext(path, planted);
        try
        {
            fakePresenter.FirePinEnteredSynchronouslyOnChangeState = path.Action == SelfPathAction.PinAuto;
            fakePresenter.PinToFireSynchronously = pin;
            signal.Arm(context);
            reader.Arm(planted);
            int callsBefore = reader.CardReadCallCount;
            int reportsBefore = runner.Reports.Count;

            FileLogger.Info(LogCategory.App,
                $"{Tag}   가짜 0x3B 준비 — 전체 {planted.TotalLength}B · 카드번호 {planted.CardNumberLength}자(선두 {PlantedCardRead.LeadLength}자 + 구분자 + 뒤 {planted.TailAfterSeparatorLength}자) · " +
                $"암호화데이터 {planted.EncryptedLength}자 · EMV {planted.EmvLength}자 · 리더기 고유번호 {planted.SerialLength}자 · 하네스 기대값(가림) {planted.Expected.Count}개");

            byte[] body = BuildRequestBody(path.TelegramType);
            Task<byte[]> send = SendAsync(port, body);

            if (path.Action == SelfPathAction.CancelAtPin)
            {
                bool reached = await WaitAsync(context.PinEntryReturned.Task, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Check($"{name}: PIN 단계 진입(전제조건)", reached);
                fakePresenter.FireCanceled();
            }

            byte[]? response = null;
            try
            {
                response = await send.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                FileLogger.Warn(LogCategory.App, $"{Tag}   POS 응답 수신 실패({ex.GetType().Name})");
            }

            Check($"{name}: POS 응답 수신(소켓 왕복)", response != null);
            if (response != null)
                SecureClear.Clear(response);
            SecureClear.Clear(body);

            ResidueRoundReport? report = await WaitForNextReportAsync(runner, reportsBefore).ConfigureAwait(false);
            Check($"{name}: 회차 판정 도착", report != null);
            Check($"{name}: 가짜 리더기 카드리딩 1회", reader.CardReadCallCount - callsBefore == 1 && planted.Raw == null);
            if (report == null)
                return $"{name}: 회차 판정 없음 → 실패";

            Check($"{name}: 회차 전문={path.TelegramType}", report.TelegramType == path.TelegramType);
            Check($"{name}: 응답코드 {path.ExpectedResponseCode} · 경로 {report.PathLabel}", report.ResponseCode == path.ExpectedResponseCode && report.Path == path.ExpectedPath);
            Check($"{name}: 양성 대조 성공({report.PositiveControl?.ToSummary() ?? "미실시"})", report.PositiveControl is { Ran: true, Valid: true });
            Check($"{name}: 판정 통과({report.VerdictLabel}{(report.VerdictReason.Length > 0 ? " — " + report.VerdictReason : string.Empty)})",
                report.Verdict == ResidueRoundVerdict.Pass);

            // ── S2 독립 대조 ①: 관측 장치 공개 결과(필드 구분·길이·패턴 수) vs 하네스가 심은 필드.
            CheckObserverAgainstPlanted(name, observer.GetTransactionGroup(report.TransactionNumber), planted, path);

            // ── S2 독립 대조 ②: 하네스 자기 기대값으로 한 양성 검사(관측 장치 양성 대조 직후, 같은 워커 스레드).
            Check($"{name}: 독립 양성(하네스 기대값) — {context.IndependentPositiveSummary ?? "실시 안 됨"}", context.IndependentPositiveOk);

            // ── S2 독립 대조 ③: 회차 검사(①②③)가 다 끝난 뒤 하네스 기대값으로 다시 검사 — ③(강제 GC 뒤)와 견준다.
            RunIndependentAfterRound(name, planted, report);

            string line = $"{name}: 회차 #{report.TransactionNumber} 판정={report.VerdictLabel}" +
                          (report.VerdictReason.Length > 0 ? "(" + report.VerdictReason + ")" : string.Empty) +
                          $" · 양성 대조={report.PositiveControl?.ToSummary() ?? "미실시"} · {report.Immediate.ToSummary()} · {report.Delayed.ToSummary()} · {report.AfterGc.ToSummary()}";
            FileLogger.Info(LogCategory.App, $"{Tag}   {line}");
            return line;
        }
        finally
        {
            signal.Disarm();
            reader.Disarm();
            planted.Clear();
            SecureClear.Clear(pin);
            FileLogger.Info(LogCategory.App, $"{Tag} ── 경로 끝: {name}");
        }
    }

    private static async Task<byte[]> SendAsync(int port, byte[] body)
    {
        using var client = new PosClient(port);
        await client.ConnectAsync().ConfigureAwait(false);
        return await client.SendAsync(body, PosResponseTimeout).ConfigureAwait(false);
    }

    private static async Task<ResidueRoundReport?> WaitForNextReportAsync(MemoryResidueRoundRunner runner, int before)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < RoundWaitLimit)
        {
            IReadOnlyList<ResidueRoundReport> reports = runner.Reports;
            if (reports.Count > before)
            {
                await runner.WhenIdleAsync().ConfigureAwait(false);
                return reports[before];
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<bool> WaitAsync(Task task, TimeSpan limit)
    {
        Task first = await Task.WhenAny(task, Task.Delay(limit)).ConfigureAwait(false);
        return first == task;
    }

    // ================================================================ S2 독립 대조 ① — 관측 장치 공개 결과

    /// <summary>PRD §4.8.3 기준으로 하네스가 아는 0x3B 필드(이름 → 구분·길이). 이름은 관측 장치 공개 결과의 <c>FieldName</c>.</summary>
    private static Dictionary<string, (ResidueCategory Category, int Length)> ExpectedFields(PlantedCardRead p) =>
        new Dictionary<string, (ResidueCategory, int)>
        {
            ["응답코드"] = (ResidueCategory.Unsearchable, 2),
            ["거래구분"] = (ResidueCategory.Unsearchable, 1),
            ["키 버전"] = (ResidueCategory.Unsearchable, 2),
            ["TC"] = (ResidueCategory.NormallyRetained, 6),               // 902614 #45로 전문 로그에 원문(2026-11-13 확정)
            ["모듈 ID"] = (ResidueCategory.NormallyRetained, 10),
            ["FALLBACK 코드"] = (ResidueCategory.Unsearchable, 1),
            ["거래 금액"] = (ResidueCategory.Unsearchable, 18),
            ["카드번호 길이"] = (ResidueCategory.Unsearchable, 2),
            ["카드번호(전체 원문)"] = (ResidueCategory.CardData, p.CardNumberLength),
            ["카드번호(선두 숫자·*)"] = (ResidueCategory.NormallyRetained, PlantedCardRead.LeadLength),
            ["카드번호(구분자 뒤)"] = (ResidueCategory.CardData, -1),       // 구분자 포함 여부는 아래에서 따로 본다
            ["암호화 구분자"] = (ResidueCategory.Unsearchable, 3),
            ["WCC"] = (ResidueCategory.Unsearchable, 1),
            ["암호화데이터 길이"] = (ResidueCategory.Unsearchable, 3),
            ["암호화데이터"] = (ResidueCategory.CardData, p.EncryptedLength),
            ["EMV 인코딩 방식"] = (ResidueCategory.Unsearchable, 1),
            ["EMV 데이터 길이"] = (ResidueCategory.Unsearchable, 4),
            ["EMV 인코딩 데이터"] = (ResidueCategory.NormallyRetained, p.EmvLength), // 902614 #53으로 전문 로그에 원문
            ["리더기 인증 식별번호"] = (ResidueCategory.NormallyRetained, 16),
            ["리더기 고유번호 암호화 구분자"] = (ResidueCategory.Unsearchable, 3),
            ["리더기 고유번호 길이"] = (ResidueCategory.Unsearchable, 3),
            ["리더기 고유번호"] = (ResidueCategory.NormallyRetained, p.SerialLength),
            ["리더기 암호화 정보"] = (ResidueCategory.CardData, 20),
            ["TC3"] = (ResidueCategory.CardData, 6),
            ["Pay-On 인증코드"] = (ResidueCategory.CardData, 32),
        };

    private static void CheckObserverAgainstPlanted(string name, TransactionPatternGroupInfo? group, PlantedCardRead planted, SelfPath path)
    {
        Check($"{name}: [S2] 관측 묶음 있음", group != null);
        if (group == null)
            return;

        ResidueObservation[] reads = group.Observations.Where(o => o.Source == "0x3B").ToArray();
        ResidueObservation[] pins = group.Observations.Where(o => o.Source == "902614 #51").ToArray();
        Check($"{name}: [S2] 0x3B 관측 1건·레이아웃 정상", reads.Length == 1 && reads[0].LayoutValid && group.LayoutBrokenCount == 0);
        bool expectPin = path.Action == SelfPathAction.PinAuto;
        Check($"{name}: [S2] #51 관측 {(expectPin ? "1건" : "0건(PIN 미입력)")}", pins.Length == (expectPin ? 1 : 0) && pins.All(o => o.LayoutValid));
        if (reads.Length != 1)
            return;

        var expected = ExpectedFields(planted);
        var mismatches = new List<string>();
        var seen = new HashSet<string>();
        foreach (FieldObservation f in reads[0].Fields)
        {
            if (!expected.TryGetValue(f.FieldName, out var e))
            {
                mismatches.Add($"{f.FieldName}: 하네스가 모르는 필드");
                continue;
            }

            seen.Add(f.FieldName);
            if (f.Category != e.Category)
                mismatches.Add($"{f.FieldName}: 구분 {CategoryName(f.Category)} ≠ 기대 {CategoryName(e.Category)}");

            int expectedLength = e.Length;
            if (f.FieldName == "카드번호(구분자 뒤)")
            {
                // PRD §4.8.3 "구분자(=) 뒤 구간". 구분자를 포함해 세든 빼고 세든 뒤 구간 전체를 덮으면 맞다 — 어느 쪽인지 기록한다.
                int withSep = planted.TailAfterSeparatorLength + 1;
                if (f.FieldLength != withSep && f.FieldLength != planted.TailAfterSeparatorLength)
                    mismatches.Add($"{f.FieldName}: 길이 {f.FieldLength} ≠ 기대 {planted.TailAfterSeparatorLength}(또는 구분자 포함 {withSep})");
                else
                    FileLogger.Info(LogCategory.App, $"{Tag}   [S2] 카드번호 뒤 구간 길이 {f.FieldLength} — {(f.FieldLength == withSep ? "구분자 포함" : "구분자 제외")}");
                expectedLength = f.FieldLength;
            }
            else if (f.FieldLength != expectedLength)
            {
                mismatches.Add($"{f.FieldName}: 길이 {f.FieldLength} ≠ 기대 {expectedLength}");
            }

            // 패턴 수 — PRD §4.8.3(2026-11-13 갱신): 6자 미만 0개, 6~16자는 필드 전체 1개, 16자 초과는 16자 구간을 0·16·32…로 이어 붙이고
            // 마지막 구간은 필드 끝에 맞춰 필드 전체를 덮는다(상한 없음) → 구간 수 = ceil(L/16). 기준에 못 미치는 구간은 건너뛰고
            // LowEntropySkipped로 세므로 "PatternCount + LowEntropySkipped == 구간 수"로 본다. 이 규칙은 "카드번호(전체 원문)"에도 같다.
            if (e.Category == ResidueCategory.Unsearchable)
            {
                if (f.PatternCount != 0 || f.LowEntropySkipped != 0)
                    mismatches.Add($"{f.FieldName}: 검색 불가인데 패턴 {f.PatternCount}개·제외 {f.LowEntropySkipped}건");
            }
            else
            {
                // PRD §4.8.3 예외(2026-11-13 확정) — "카드번호(전체 원문)"은 필드 전체를 한 덩어리 패턴 1개로 쓴다(16자로 쪼개면 첫 구간이
                // 정상 출력되는 선두 숫자·* 구간과 같아져 정상 값을 잔존으로 잡는다).
                int windows = f.FieldName == "카드번호(전체 원문)" ? 1 : ExpectedWindowCount(expectedLength);
                if (f.PatternCount + f.LowEntropySkipped != windows)
                    mismatches.Add($"{f.FieldName}: 패턴 {f.PatternCount}개 + 저엔트로피 제외 {f.LowEntropySkipped}건 ≠ 기대 구간 {windows}개(길이 {expectedLength})");
                if (f.LowEntropySkipped != 0)
                    FileLogger.Info(LogCategory.App, $"{Tag}   [S2] 참고 — {f.FieldName}: 저엔트로피 제외 {f.LowEntropySkipped}건(심은 값 기준 검색되지 않는 구간)");
            }
        }

        foreach (string missing in expected.Keys.Where(k => !seen.Contains(k)))
            mismatches.Add($"{missing}: 관측 결과에 없음");

        // 관측 결과 그대로(내용 없음 — 이름·구분·길이·패턴 수).
        foreach (ResidueObservation o in group.Observations)
        {
            foreach (FieldObservation f in o.Fields.Where(f => f.Category != ResidueCategory.Unsearchable))
            {
                FileLogger.Info(LogCategory.App,
                    $"{Tag}   [S2] 관측 {o.Source} {f.FieldName}: {CategoryName(f.Category)} · 길이 {f.FieldLength} · 패턴 {f.PatternCount} · 저엔트로피 제외 {f.LowEntropySkipped}");
            }
        }

        foreach (PatternSourceInfo pi in group.Patterns.Where(pi => pi.Length < 6 || pi.Length > 16))
            FileLogger.Info(LogCategory.App, $"{Tag}   [S2] 16자 구간이 아닌 패턴 — {pi.Kind} · {CategoryName(pi.Category)} · 길이 {pi.Length}");

        foreach (string m in mismatches)
            FileLogger.Warn(LogCategory.App, $"{Tag}   [S2] 불일치 — {m}");
        Check($"{name}: [S2] 0x3B 필드 {reads[0].Fields.Count}개 구분·길이·패턴 수가 심은 값과 일치(불일치 {mismatches.Count}건)", mismatches.Count == 0);

        // #51 — HEX 96자 카드데이터, 원문·UTF-16LE만(PRD §4.8.3).
        if (expectPin && pins.Length == 1)
        {
            bool hasCipher = pins[0].Fields.Any(f => f.Category == ResidueCategory.CardData && f.FieldLength == 96 && f.PatternCount == ExpectedWindowCount(96));
            PatternSourceInfo[] pinPatterns = group.Patterns.Where(p => p.Kind.StartsWith("902614 #51", StringComparison.Ordinal)).ToArray();
            bool encodingsOk = pinPatterns.Length > 0 && pinPatterns.All(p => p.Category == ResidueCategory.CardData && p.Encodings == (PatternEncodings.Ascii | PatternEncodings.Utf16Le));
            Check($"{name}: [S2] #51 암호문 96자 카드데이터 패턴 {pinPatterns.Length}개 · 인코딩 원문+UTF-16LE만", hasCipher && encodingsOk);
        }

        // 패턴 목록과 필드별 패턴 수·묶음 집계가 서로 맞는지, 길이 범위·인코딩.
        int fieldCard = group.Observations.SelectMany(o => o.Fields).Where(f => f.Category == ResidueCategory.CardData).Sum(f => f.PatternCount);
        int fieldRetained = group.Observations.SelectMany(o => o.Fields).Where(f => f.Category == ResidueCategory.NormallyRetained).Sum(f => f.PatternCount);
        int listCard = group.Patterns.Count(p => p.Category == ResidueCategory.CardData);
        int listRetained = group.Patterns.Count(p => p.Category == ResidueCategory.NormallyRetained);
        // 16자 초과 필드는 16자 구간으로 덮으므로 패턴은 6~16자다. 예외는 카드번호 전체 원문 한 덩어리 1개(PRD §4.8.3) — 16자를 넘는
        // 패턴은 그것 하나뿐이고 길이는 심은 카드번호 길이(구분자 포함 전체)와 같아야 한다.
        PatternSourceInfo[] longPatterns = group.Patterns.Where(p => p.Length > 16).ToArray();
        bool lengthsOk = group.Patterns.All(p => p.Length >= 6)
                         && longPatterns.Length == 1 && longPatterns[0].Category == ResidueCategory.CardData
                         && longPatterns[0].Length == planted.CardNumberLength;
        bool readEncodingsOk = group.Patterns.Where(p => !p.Kind.StartsWith("902614 #51", StringComparison.Ordinal)).All(p => p.Encodings == PatternEncodings.All);
        Check($"{name}: [S2] 패턴 집계 일치 — 카드데이터 필드합 {fieldCard}/목록 {listCard}/묶음 {group.CardDataPatternCount}, 정상 보관 {fieldRetained}/{listRetained}/{group.NormallyRetainedPatternCount}, 패턴 길이(16자 구간 6~16 + 전체 원문 1개={planted.CardNumberLength})={lengthsOk}, 0x3B 인코딩 4종={readEncodingsOk}",
            fieldCard == listCard && listCard == group.CardDataPatternCount && fieldRetained == listRetained && listRetained == group.NormallyRetainedPatternCount
            && lengthsOk && readEncodingsOk);
    }

    /// <summary>PRD §4.8.3 — 필드 길이별 패턴 구간 수(6자 미만 0, 6~16자 1, 16자 초과 ceil(L/16)).</summary>
    private static int ExpectedWindowCount(int length) => length < 6 ? 0 : length <= 16 ? 1 : (length + 15) / 16;

    // ================================================================ S2 독립 대조 ②③ — 하네스 기대값 검사

    /// <summary>알림창 상태 진입 직후(관측 장치 양성 대조가 끝난 뒤, 같은 워커 스레드)에 부른다 — 하네스 기대값 카드데이터 필드가
    /// 전부 UTF-16LE(<c>CardReadData</c>의 <c>char[]</c>)로 잡히는지.</summary>
    private static void RunIndependentPositive(PathContext context, string trigger)
    {
        MaskedPatternSet set = MaskedPatternSet.Create(context.Planted.Expected.Select(e => e.Source));
        try
        {
            MemoryScanResult r = MemoryResidueScanner.Scan(set);
            if (!r.Completed)
            {
                context.IndependentPositiveSummary = trigger + " 검사 실패";
                return;
            }

            var missing = new List<string>();
            foreach (string field in context.Planted.Expected.Select(e => e.Field).Distinct())
            {
                HitCounts c = r.CountFor(p => p.Kind.StartsWith("self " + field + " @", StringComparison.Ordinal) && p.Encoding == PatternEncodings.Utf16Le);
                if (c.Writable == 0)
                    missing.Add(field);
            }

            HitCounts ascii = r.CountFor(p => p.Encoding == PatternEncodings.Ascii);
            HitCounts utf16 = r.CountFor(p => p.Encoding == PatternEncodings.Utf16Le);
            context.IndependentPositiveOk = missing.Count == 0;
            context.IndependentPositiveSummary = $"{trigger}: 원문 [{ascii}] · UTF-16LE [{utf16}] · {r.Elapsed.TotalMilliseconds:F0}ms" +
                                                 (missing.Count > 0 ? " · UTF-16LE 미검출 필드: " + string.Join(", ", missing) : " · 카드데이터 필드 전부 UTF-16LE 검출");
        }
        finally
        {
            set.Clear();
        }
    }

    private static void RunIndependentAfterRound(string name, PlantedCardRead planted, ResidueRoundReport report)
    {
        MaskedPatternSet set = MaskedPatternSet.Create(planted.Expected.Select(e => e.Source));
        try
        {
            MemoryScanResult r = MemoryResidueScanner.Scan(set);
            HitCounts all = r.CountFor(_ => true);
            FileLogger.Info(LogCategory.App,
                $"{Tag}   [S2] ④ 독립 사후 검사(③ 뒤, 하네스 기대값 {planted.Expected.Count}개) {r.Elapsed.TotalMilliseconds:F0}ms → [{all}] · ③ 관측 장치 카드데이터 [{report.AfterGc.CardData}]");
            foreach (MemoryScanHit h in r.Hits.Take(40))
            {
                FileLogger.Warn(LogCategory.App,
                    $"{Tag}   [S2] ④   일치: {h.Pattern.Label} · {MemoryScanResult.RegionClassName(h.RegionClass)} · 주소 0x{h.Address:X8} · 영역 0x{h.RegionBase:X8} 크기 0x{h.RegionSize:X} {h.TypeName} {h.ProtectName}");
            }

            // 관측 장치가 ③에서 실패 일치 0건인데 하네스 기대값은 잡히면 관측 장치 패턴이 무언가를 놓친 것이다.
            bool consistent = r.Completed && !(report.AfterGc.Usable && report.AfterGc.CardData.Failing == 0 && all.Failing > 0);
            Check($"{name}: [S2] ④ 독립 사후 검사가 관측 장치 ③과 모순 없음(하네스 실패 일치 {all.Failing}건, 관측 ③ {(report.AfterGc.Usable ? report.AfterGc.CardData.Failing.ToString(CultureInfo.InvariantCulture) : "-")}건)", consistent);
        }
        finally
        {
            set.Clear();
        }
    }

    // ================================================================ 음성·양성 대조(기준선)

    /// <summary>결제 흐름에 넣기 전 1회 — 무작위 가린 표식을 심은 상태에서는 찾아지고(양성), 지운 뒤 0건(음성).</summary>
    private static void RunBaselineControl()
    {
        byte[] maskedA = NewMaskedMarker(24);
        byte[] maskedB = NewMaskedMarker(24);
        byte[] arrA = new byte[64];
        char[] arrB = new char[64];
        GCHandle pinA = GCHandle.Alloc(arrA, GCHandleType.Pinned); // 검사기 기준선만 본다 — GC 사본이 음성을 흔들지 않게 고정
        GCHandle pinB = GCHandle.Alloc(arrB, GCHandleType.Pinned);
        MaskedPatternSet set = MaskedPatternSet.Create(new[]
        {
            MaskedPatternSource.FromMasked("self 표식A(byte[])", ResidueCategory.CardData, PatternEncodings.Ascii | PatternEncodings.Utf16Le, maskedA),
            MaskedPatternSource.FromMasked("self 표식B(char[])", ResidueCategory.CardData, PatternEncodings.Ascii | PatternEncodings.Utf16Le, maskedB),
        });
        try
        {
            for (int i = 0; i < 24; i++)
            {
                arrA[9 + i] = (byte)(maskedA[i] ^ MemoryResidueMask.Key);
                arrB[5 + i] = (char)(maskedB[i] ^ MemoryResidueMask.Key);
            }

            MemoryScanResult r1 = MemoryResidueScanner.Scan(set);
            HitCounts a = r1.CountFor(p => p.Kind == "self 표식A(byte[])" && p.Encoding == PatternEncodings.Ascii);
            HitCounts b = r1.CountFor(p => p.Kind == "self 표식B(char[])" && p.Encoding == PatternEncodings.Utf16Le);
            Check($"기준선 양성 — 심은 표식 byte[] 원문 [{a}] · char[] UTF-16LE [{b}] · {r1.Elapsed.TotalMilliseconds:F0}ms · 읽음 {r1.BytesRead / (1024.0 * 1024.0):F1}MB",
                r1.Completed && a.Writable >= 1 && b.Writable >= 1);

            SecureClear.Clear(arrA);
            SecureClear.Clear(arrB);
            MemoryScanResult r2 = MemoryResidueScanner.Scan(set);
            HitCounts total = r2.CountFor(_ => true);
            Check($"기준선 음성 — 지운 뒤 [{total}] · {r2.Elapsed.TotalMilliseconds:F0}ms", r2.Completed && total.Total == 0);
        }
        finally
        {
            SecureClear.Clear(arrA);
            SecureClear.Clear(arrB);
            pinA.Free();
            pinB.Free();
            set.Clear();
            SecureClear.Clear(maskedA);
            SecureClear.Clear(maskedB);
        }
    }

    // ================================================================ 요청 전문

    private static byte[] BuildRequestBody(string transactionType)
    {
        if (!PosSchemaRegistry.TryResolve(transactionType, out PosTelegramSchema? schema) || schema is null)
            throw new InvalidOperationException($"알 수 없는 거래구분: {transactionType}");

        var telegram = PosTelegram.CreateEmpty(schema);
        telegram.Write(1, "IGN");
        telegram.Write(2, "095");
        telegram.Write(3, "0200");
        telegram.Write(4, transactionType);
        telegram.Write(6, "G");
        telegram.Write(9, "0MS0" + Interlocked.Increment(ref _managementSequence).ToString("D8", CultureInfo.InvariantCulture));
        if (transactionType == "902614")
        {
            telegram.Write(29, RequestAmount);
            telegram.Write(42, ConfiguredKioskId);
        }
        else
        {
            telegram.Write(15, RequestAmount);
        }

        return telegram.ToBody();
    }

    // ================================================================ 도우미

    private static void Check(string name, bool ok)
    {
        if (ok)
        {
            _passCount++;
            FileLogger.Info(LogCategory.App, $"{Tag}[OK] {name}");
        }
        else
        {
            _failCount++;
            FileLogger.Error(LogCategory.App, $"{Tag}[FAIL] {name}");
        }
    }

    private static string CategoryName(ResidueCategory c) => c switch
    {
        ResidueCategory.CardData => "카드데이터",
        ResidueCategory.NormallyRetained => "정상 보관",
        _ => "검색 불가",
    };

    private static int FindFreeLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static void TryDelete(string path)
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 임시 DB 정리 실패는 무시(하네스 보조 기능).
        }
    }

    /// <summary>무작위 가린 표식 — 원문을 만들지 않는다(무작위 색인 → 글자 → 바로 가림).</summary>
    private static byte[] NewMaskedMarker(int length)
    {
        byte[] rnd = new byte[length];
        byte[] masked = new byte[length];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(rnd);
        for (int i = 0; i < length; i++)
            masked[i] = MemoryResidueMask.Mask((byte)Alphanumeric[rnd[i] % Alphanumeric.Length]);
        SecureClear.Clear(rnd);
        return masked;
    }

    private static char[] RandomChars(int length, string alphabet)
    {
        byte[] rnd = new byte[length];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(rnd);
        char[] r = new char[length];
        for (int i = 0; i < length; i++)
            r[i] = alphabet[rnd[i] % alphabet.Length];
        SecureClear.Clear(rnd);
        return r;
    }

    // ================================================================ 경로 정의·문맥

    private enum SelfPathAction
    {
        None,
        PinAuto,
        CancelAtPin,
        TimeoutAtPin,
    }

    private sealed class SelfPath
    {
        internal SelfPath(string name, string telegramType, SelfPathAction action, ResidueRoundPath expectedPath, string expectedResponseCode)
        {
            Name = name;
            TelegramType = telegramType;
            Action = action;
            ExpectedPath = expectedPath;
            ExpectedResponseCode = expectedResponseCode;
        }

        internal string Name { get; }
        internal string TelegramType { get; }
        internal SelfPathAction Action { get; }
        internal ResidueRoundPath ExpectedPath { get; }
        internal string ExpectedResponseCode { get; }
    }

    private sealed class PathContext
    {
        internal PathContext(SelfPath path, PlantedCardRead planted)
        {
            Path = path;
            Planted = planted;
        }

        internal SelfPath Path { get; }
        internal PlantedCardRead Planted { get; }

        /// <summary>PIN 입력 대기 진입(관측 장치 양성 대조가 끝난 뒤) 신호 — 취소 경로가 기다린다.</summary>
        internal TaskCompletionSource<bool> PinEntryReturned { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool IndependentPositiveDone { get; set; }
        internal bool IndependentPositiveOk { get; set; }
        internal string? IndependentPositiveSummary { get; set; }
    }

    // ================================================================ 가짜 0x3B 원본 + 하네스 기대값(가림)

    /// <summary>
    /// 무작위 0x3B 원본(응답코드 "00", <c>CardReadResponseParser</c>와 같은 순서·길이 — 암호화리더기설계서 §3.39 [3B]). 값은 RNG에서
    /// 원본 배열 자리에 바로 쓰고, 카드데이터 구간은 쓰는 즉시 가린 기대값을 만든다(평문 사본 없음). 원본 참조는 가짜 리더기가 소비할 때 끊는다.
    /// 카드번호는 리더기 형태 — BIN 8 + <c>****</c> + 숫자 3 + <c>*</c>(선두 16자) + <c>=</c> + 뒤 구간(무작위 숫자).
    /// </summary>
    private sealed class PlantedCardRead
    {
        internal const int LeadLength = 16;

        private PlantedCardRead()
        {
        }

        internal byte[]? Raw { get; set; }
        internal int TotalLength { get; private set; }
        internal int CardNumberLength { get; private set; }
        internal int TailAfterSeparatorLength { get; private set; }
        internal int EncryptedLength { get; private set; }
        internal int EmvLength { get; private set; }
        internal int SerialLength { get; private set; }

        /// <summary>하네스 기준 카드데이터 기대값(가린 사본) — 필드 이름 + 패턴 원본.</summary>
        internal List<(string Field, MaskedPatternSource Source)> Expected { get; } = new List<(string, MaskedPatternSource)>();

        internal void Clear()
        {
            if (Raw != null)
            {
                SecureClear.Clear(Raw);
                Raw = null;
            }

            foreach (var e in Expected)
                e.Source.Clear();
            Expected.Clear();
        }

        internal static PlantedCardRead Create()
        {
            var p = new PlantedCardRead
            {
                TailAfterSeparatorLength = RandomBetween(16, 24),
                EncryptedLength = RandomBetween(96, 192),    // 902614 #46 = 4 + 최대 192
                EmvLength = RandomBetween(200, 600),         // 902614 #53 = 4 + 최대 600
                SerialLength = RandomBetween(10, 16),
            };
            p.CardNumberLength = LeadLength + 1 + p.TailAfterSeparatorLength;

            int total = 2 + 1 + 2 + 6 + 10 + 1 + 18 + 2 + p.CardNumberLength + 3 + 1 + 3 + p.EncryptedLength + 1 + 4 + p.EmvLength
                        + 16 + 3 + 3 + p.SerialLength + 20 + 6 + 32;
            byte[] d = new byte[total];
            p.TotalLength = total;
            int pos = 0;

            void Text(string s)
            {
                foreach (char c in s)
                    d[pos++] = (byte)c;
            }

            void Number(int value, int digits)
            {
                for (int i = digits - 1; i >= 0; i--)
                {
                    d[pos + i] = (byte)('0' + value % 10);
                    value /= 10;
                }

                pos += digits;
            }

            // 무작위 필드. expectField가 있으면 하네스 기대값(카드데이터)을 가린 사본으로 만든다 — 앞 16자·뒤 16자(16자 이하면 전체).
            void Rand(int length, string alphabet, int minDistinct, string? expectField)
            {
                FillDistinct(d, pos, length, alphabet, minDistinct);
                if (expectField != null)
                {
                    int w = Math.Min(16, length);
                    p.Expected.Add((expectField, MaskedPatternSource.FromPlain($"self {expectField} @0", ResidueCategory.CardData,
                        PatternEncodings.Ascii | PatternEncodings.Utf16Le, d, pos, w)));
                    if (length > 16)
                    {
                        p.Expected.Add((expectField, MaskedPatternSource.FromPlain($"self {expectField} @{length - 16}", ResidueCategory.CardData,
                            PatternEncodings.Ascii | PatternEncodings.Utf16Le, d, pos + length - 16, 16)));
                    }
                }

                pos += length;
            }

            Text("00");                                         // 응답코드
            Text("I");                                          // 거래구분
            Rand(2, Digits, 1, null);                         // 키 버전
            Rand(6, HexAlphabet, 5, null);                    // TC(정상 보관)
            Rand(10, Alphanumeric, 8, null);                  // 모듈 ID(정상 보관)
            Text("0");                                          // FALLBACK 코드
            Text("000000000000001000");                         // 거래 금액(18)
            Number(p.CardNumberLength, 2);                      // 카드번호 길이
            Rand(8, Digits, 5, null);                         // 카드번호 선두 — BIN 8
            Text("****");
            Rand(3, Digits, 1, null);
            Text("*");
            Text("=");                                          // 구분자
            Rand(p.TailAfterSeparatorLength, Digits, 6, "카드번호 뒤 구간");
            Text("ENC");                                        // 암호화 구분자
            Text("I");                                          // WCC(IC)
            Number(p.EncryptedLength, 3);
            Rand(p.EncryptedLength, HexAlphabet, 7, "암호화데이터");
            Text("B");                                          // EMV 인코딩 방식
            Number(p.EmvLength, 4);
            Rand(p.EmvLength, HexAlphabet, 7, null);          // EMV 인코딩 데이터(정상 보관)
            Rand(16, Alphanumeric, 10, null);                 // 리더기 인증 식별번호(정상 보관)
            Text("NOE");                                        // 리더기 고유번호 암호화 구분자
            Number(p.SerialLength, 3);
            Rand(p.SerialLength, Alphanumeric, 8, null);      // 리더기 고유번호(정상 보관)
            Rand(20, Alphanumeric, 10, "리더기 암호화 정보");
            Rand(6, HexAlphabet, 6, "TC3");
            Rand(32, Alphanumeric, 10, "Pay-On 인증코드");

            if (pos != total)
            {
                SecureClear.Clear(d);
                p.Clear();
                throw new InvalidOperationException("가짜 0x3B 길이 계산 오류");
            }

            p.Raw = d;
            return p;
        }

        /// <summary>무작위 문자로 채우되, 길이 min(16, L) 창마다 서로 다른 문자가 <paramref name="minDistinct"/>개 이상이 될 때까지 다시 뽑는다
        /// (관측 장치의 저엔트로피 제외에 걸리지 않게 — 하네스가 "패턴이 나와야 한다"고 기대하는 근거).</summary>
        private static void FillDistinct(byte[] dst, int offset, int length, string alphabet, int minDistinct)
        {
            byte[] rnd = new byte[length];
            using (var rng = new RNGCryptoServiceProvider())
            {
                for (int attempt = 0; attempt < 1000; attempt++)
                {
                    rng.GetBytes(rnd);
                    for (int i = 0; i < length; i++)
                        dst[offset + i] = (byte)alphabet[rnd[i] % alphabet.Length];
                    if (WindowsDistinctEnough(dst, offset, length, minDistinct))
                        break;
                }
            }

            SecureClear.Clear(rnd);
        }

        private static bool WindowsDistinctEnough(byte[] d, int offset, int length, int minDistinct)
        {
            int w = Math.Min(16, length);
            int need = Math.Min(minDistinct, w);
            bool[] seen = new bool[128];
            for (int start = 0; start + w <= length; start++)
            {
                Array.Clear(seen, 0, seen.Length);
                int distinct = 0;
                for (int i = 0; i < w; i++)
                {
                    int c = d[offset + start + i] & 0x7F;
                    if (!seen[c])
                    {
                        seen[c] = true;
                        distinct++;
                    }
                }

                if (distinct < need)
                    return false;
            }

            return true;
        }

        private static int RandomBetween(int min, int max)
        {
            byte[] b = new byte[4];
            using (var rng = new RNGCryptoServiceProvider())
                rng.GetBytes(b);
            uint v = BitConverter.ToUInt32(b, 0);
            return min + (int)(v % (uint)(max - min + 1));
        }
    }

    // ================================================================ 가짜 리더기 — ReaderService 순서 재현

    /// <summary>
    /// 카드리딩 명령을 받으면 심어 둔 0x3B 원본으로 <c>ReaderService</c>와 같은 순서를 밟는다 — 관측 장치(<c>OnReaderResponse(0x3B, 원본)</c>,
    /// ReaderService.OnReaderCallback 자리) → 실제 <see cref="CardReadResponseParser.Parse"/> → 원본 클리어(ReaderService.SendCardReadCommandAsync의
    /// finally 자리). 파싱 결과는 <see cref="FakeReaderEndpoint"/>가 돌려준다. 그 밖의 명령(무결성·0x60)은 그대로 넘긴다.
    /// </summary>
    private sealed class SelfReaderEndpoint : IReaderEndpoint
    {
        private readonly FakeReaderEndpoint _inner;
        private PlantedCardRead? _armed;
        private int _cardReadCalls;

        internal SelfReaderEndpoint(FakeReaderEndpoint inner)
        {
            _inner = inner;
        }

        public string ComPortDisplay => _inner.ComPortDisplay;

        internal int CardReadCallCount => Volatile.Read(ref _cardReadCalls);

        internal void Arm(PlantedCardRead planted) => Volatile.Write(ref _armed, planted);

        internal void Disarm() => Volatile.Write(ref _armed, null);

        public Task<IntegrityCheckSequenceOutcome> RunIntegrityCheckAsync(TimeSpan statusTimeout, TimeSpan integrityTimeout) =>
            _inner.RunIntegrityCheckAsync(statusTimeout, integrityTimeout);

        public Task<CardReadCommandOutcome> SendCardReadCommandAsync(TransactionInfoRequest request, TimeSpan timeout)
        {
            Interlocked.Increment(ref _cardReadCalls);
            PlantedCardRead? planted = Volatile.Read(ref _armed);
            byte[]? raw = planted?.Raw;
            if (planted != null)
                planted.Raw = null; // 하네스 쪽 참조를 끊는다 — 이제 원본은 이 메서드만 들고 있다.

            if (raw == null)
                return Task.FromResult(CardReadCommandOutcome.CommunicationError("SelfReaderEndpoint: 심어 둔 0x3B 없음"));

            CardReadCommandOutcome outcome;
            try
            {
                MemoryResidueProbe.Observer?.OnReaderResponse(0x3B, raw);
                outcome = CardReadCommandOutcome.FromParsed(CardReadResponseParser.Parse(raw));
            }
            finally
            {
                SecureClear.Clear(raw);
            }

            _inner.EnqueueCardReadOutcome(outcome);
            return _inner.SendCardReadCommandAsync(request, timeout);
        }

        public int SendInvalidationInit() => _inner.SendInvalidationInit();

        public Task<InitCommandOutcome> SendInvalidationInitAsync(TimeSpan timeout) => _inner.SendInvalidationInitAsync(timeout);
    }

    // ================================================================ 알림창 바깥 데코레이터 — 하네스 신호·독립 양성

    /// <summary>
    /// <see cref="MemoryResidueNoticePresenterProbe"/> 바깥에 한 겹 더 씌운다(오케스트레이터 → 이것 → 관측 데코레이터 → 가짜 알림창).
    /// 안쪽 호출이 끝난 뒤(=관측 장치 양성 대조 검사가 끝난 뒤) 같은 워커 스레드에서 하네스 기대값 독립 양성 검사를 하고, PIN 단계 진입을
    /// 하네스에 알린다(취소 경로). 이벤트 구독·해제는 그대로 넘긴다.
    /// </summary>
    private sealed class SelfSignalPresenter : IPaymentNoticePresenter
    {
        private readonly IPaymentNoticePresenter _inner;
        private PathContext? _context;
        private bool _cardRequested;

        internal SelfSignalPresenter(IPaymentNoticePresenter inner)
        {
            _inner = inner;
        }

        public event EventHandler? Canceled
        {
            add => _inner.Canceled += value;
            remove => _inner.Canceled -= value;
        }

        public event EventHandler<PinEnteredEventArgs>? PinEntered
        {
            add => _inner.PinEntered += value;
            remove => _inner.PinEntered -= value;
        }

        internal void Arm(PathContext context)
        {
            _cardRequested = false;
            Volatile.Write(ref _context, context);
        }

        internal void Disarm() => Volatile.Write(ref _context, null);

        public void Show(PaymentNoticeState state)
        {
            _inner.Show(state);
            After(state);
        }

        public void ChangeState(PaymentNoticeState state)
        {
            _inner.ChangeState(state);
            After(state);
        }

        public void Close() => _inner.Close();

        private void After(PaymentNoticeState state)
        {
            PathContext? context = Volatile.Read(ref _context);
            if (context == null)
                return;

            try
            {
                switch (state)
                {
                    case PaymentNoticeState.IcCardRequest:
                    case PaymentNoticeState.FallbackCardRequest:
                        _cardRequested = true;
                        break;
                    case PaymentNoticeState.PinEntry:
                        if (!context.IndependentPositiveDone)
                        {
                            context.IndependentPositiveDone = true;
                            RunIndependentPositive(context, "PIN 입력 대기 진입");
                        }

                        context.PinEntryReturned.TrySetResult(true);
                        break;
                    case PaymentNoticeState.VanProcessing:
                        if (_cardRequested && context.Path.TelegramType == "800000" && !context.IndependentPositiveDone)
                        {
                            context.IndependentPositiveDone = true;
                            RunIndependentPositive(context, "VAN 처리 진입");
                        }

                        break;
                }
            }
            catch (Exception ex)
            {
                context.IndependentPositiveSummary = "독립 양성 내부 예외: " + ex.GetType().Name; // 결제 흐름으로 새지 않게 막는다
            }
        }
    }
}
