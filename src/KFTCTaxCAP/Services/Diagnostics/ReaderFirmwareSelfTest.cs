using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Interop;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Services.Reader;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// <c>--reader-firmware-test self</c>(개발 전용, docs/reader_update/development_plan.md P56-2 확인). 창·리더기 없이 검증한다 —
/// F1 `[0D]` 요청 조립, F2 F/W 버전 변환(<see cref="ReaderFirmwareVersion"/>), F3 `CKMOD` 응답 파서(42바이트·2바이트 거절·길이·패딩·설정 결과),
/// F4 `0x71` 버전 추출, F5 가짜 엔드포인트(<see cref="FakeReaderFirmwareEndpoint"/>) 시나리오별 결과와 0x61 응답 순서, F6 실제 엔드포인트의 포트 미개방 경로
/// (예외 없이 실패)·DLL 진입점·전송 중 BUSY 방어. P56-5가 <c>--reader-update-test</c>로 합칠 수 있게 정적 함수 <see cref="RunAll"/> 하나로 둔다.
/// 결과는 로그에 <c>[reader-firmware-test self]</c> 줄로 남기고 마지막 줄에 <c>완료 — 통과 N건, 실패 M건</c>을 쓴다.
/// </summary>
internal static class ReaderFirmwareSelfTest
{
    private const string Prefix = "[reader-firmware-test self]";
    private static int _passed;
    private static int _failed;

    internal static bool RunAll()
    {
        _passed = 0;
        _failed = 0;
        FileLogger.Info($"{Prefix} 시작 — 리더기 전문·가짜 엔드포인트·실제 엔드포인트(포트 없음)");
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

        Run("F1 설정 요청 조립", RequestBuilder);
        Run("F2 F/W 버전 변환", VersionConversion);
        Run("F3 CKMOD 응답 파서", CkmodParser);
        Run("F4 0x71 버전 추출", StatusVersion);
        Run("F5 가짜 엔드포인트 시나리오", FakeScenarios);
        Run("F6 실제 엔드포인트(포트 없음)·DLL 진입점·BUSY 방어", RealEndpointWithoutPort);

        bool all = _failed == 0;
        FileLogger.Info($"{Prefix} 완료 — 통과 {_passed}건, 실패 {_failed}건 | " +
                        string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}")) +
                        $", 종합={(all ? "통과" : "실패")}");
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

    private static void Eq(string scenario, string what, object? expected, object? actual) =>
        Check(scenario, $"{what} = {expected}", Equals(expected, actual), $"{actual}");

    // ---------------- F1 ----------------
    private static void RequestBuilder()
    {
        const string s = "F1";
        Eq(s, "CKMOD Data", "05CKMOD", Encoding.ASCII.GetString(ReaderSettingRequestBuilder.BuildCheckMode()));
        Eq(s, "CKMOD 길이", 7, ReaderSettingRequestBuilder.BuildCheckMode().Length);
        Eq(s, "RE Data(길이 0패딩)", "02RE", Encoding.ASCII.GetString(ReaderSettingRequestBuilder.Build("RE")));
        Eq(s, "XMMOD 거절(앱이 보내지 않음)", true, Throws<ArgumentException>(() => ReaderSettingRequestBuilder.Build("XMMOD")));
        Eq(s, "xmmod(소문자) 거절", true, Throws<ArgumentException>(() => ReaderSettingRequestBuilder.Build("xmmod")));
        Eq(s, "빈 문자열 거절", true, Throws<ArgumentException>(() => ReaderSettingRequestBuilder.Build("")));
        Eq(s, "100자 거절", true, Throws<ArgumentException>(() => ReaderSettingRequestBuilder.Build(new string('A', 100))));
        Eq(s, "명령 코드 0x0D/0x1D", "0D/1D", $"{ReaderCommandCodes.SETTING_REQUEST:X2}/{ReaderCommandCodes.SETTING_RESPONSE:X2}");
    }

    // ---------------- F2 ----------------
    private static void VersionConversion()
    {
        const string s = "F2";
        void Conv(string raw, string? expectedApp)
        {
            bool ok = ReaderFirmwareVersion.TryToAppValue(raw, out string app);
            if (expectedApp is null)
                Check(s, $"'{raw}' 거부", !ok, ok ? $"통과됨 → {app}" : "거부");
            else
                Check(s, $"'{raw}' → '{expectedApp}'", ok && app == expectedApp, ok ? app : "거부");
        }

        Conv("K212", "0212");
        Conv("K211", "0211");
        Conv("k212", "0212");
        Conv("1008", "1008");
        Conv("1002", "1002");
        Conv("0212", "0212");
        Conv("KA12", null);
        Conv("12AB", null);
        Conv("1A08", null);
        Conv("#212", null);
        Conv(" 212", null);
        Conv("212", null);
        Conv("10080", null);

        bool ok1 = ReaderFirmwareVersion.TryFromAuthId("######DP636XK212", out string raw1, out string app1);
        Check(s, "인증식별번호 끝 4자리(DP636X)", ok1 && raw1 == "K212" && app1 == "0212", $"{raw1}→{app1}");
        bool ok2 = ReaderFirmwareVersion.TryFromAuthId("#####SDR-3001008", out string raw2, out string app2);
        Check(s, "인증식별번호 끝 4자리(SDR)", ok2 && raw2 == "1008" && app2 == "1008", $"{raw2}→{app2}");
        Check(s, "인증식별번호 15자리 거부", !ReaderFirmwareVersion.TryFromAuthId("#####SDR-300100", out _, out _), "거부");
        Eq(s, "모델명 '#' 패딩 제거", "DP636X", ReaderFirmwareVersion.ModelNameFromAuthId("######DP636XK212"));
    }

    // ---------------- F3 ----------------
    private static void CkmodParser()
    {
        const string s = "F3";
        Eq(s, "오프셋 2/18/29/33/37, 총 42", "2/18/29/33/37/42",
            $"{CkmodResponseParser.AuthIdOffset}/{CkmodResponseParser.SerialNumberOffset}/{CkmodResponseParser.ProgramTypeOffset}/{CkmodResponseParser.ProgramVersionOffset}/{CkmodResponseParser.SettingResultOffset}/{CkmodResponseParser.TotalLength}");

        // 필드마다 다른 값을 넣어 오프셋이 어긋나면 드러나게 한다.
        byte[] sdr = FakeReaderFirmwareEndpoint.BuildCkmodResponse("SDR-300", "1006", "SDR25010001", "X    ", programType: "1100", programVersion: "0107");
        Eq(s, "SDR 응답 길이", 42, sdr.Length);
        var r = CkmodResponseParser.Parse(sdr);
        Eq(s, "SDR 종류", CkmodResponseKind.Ok, r.Kind);
        Eq(s, "SDR 응답코드", "00", r.ResponseCode);
        Eq(s, "SDR 모델명('#' 제거)", "SDR-300", r.ModelName);
        Eq(s, "SDR F/W 원래 값", "1006", r.FirmwareVersionRaw);
        Eq(s, "SDR F/W 앱 값", "1006", r.FirmwareVersion);
        Eq(s, "SDR 고유번호", "SDR25010001", r.SerialNumber);
        Eq(s, "SDR 프로그램 종류", "1100", r.ProgramType);
        Eq(s, "SDR 프로그램 버전", "0107", r.ProgramVersion);
        Eq(s, "SDR 설정 결과", "X    ", r.SettingResult);
        Eq(s, "SDR XMODEM 지원", true, r.SupportsXmodem);
        Eq(s, "SDR 인증식별번호 원문", "#####SDR-3001006", r.ReaderAuthId);

        var dp = CkmodResponseParser.Parse(FakeReaderFirmwareEndpoint.BuildCkmodResponse("DP636X", "K212", "DP625030001", "XD   "));
        Check(s, "DP636X K212 → 0212, 원래 값 보존", dp.Kind == CkmodResponseKind.Ok && dp.FirmwareVersion == "0212" && dp.FirmwareVersionRaw == "K212",
            $"{dp.Kind} {dp.FirmwareVersionRaw}→{dp.FirmwareVersion}");
        Eq(s, "DP636X 모델명", "DP636X", dp.ModelName);

        void Setting(string setting, bool expected)
        {
            var x = CkmodResponseParser.Parse(FakeReaderFirmwareEndpoint.BuildCkmodResponse("SDR-300", "1008", "SDR25010001", setting));
            Check(s, $"설정 결과 \"{setting}\" → 지원 {expected}", x.Kind == CkmodResponseKind.Ok && x.SupportsXmodem == expected, $"{x.Kind} {x.SupportsXmodem}");
        }

        Setting("X    ", true);
        Setting("XD   ", true);
        Setting("DX   ", true);
        Setting("D    ", false);
        Setting("     ", false);

        var rej = CkmodResponseParser.Parse(Encoding.ASCII.GetBytes("22"));
        Check(s, "2바이트 거절 22 → Rejected(코드 보존)", rej.Kind == CkmodResponseKind.Rejected && rej.ResponseCode == "22", $"{rej.Kind} {rej.ResponseCode}");
        var rej09 = CkmodResponseParser.Parse(Encoding.ASCII.GetBytes("09"));
        Check(s, "2바이트 거절 09", rej09.Kind == CkmodResponseKind.Rejected && rej09.ResponseCode == "09", $"{rej09.Kind} {rej09.ResponseCode}");
        Eq(s, "2바이트 '00' → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(Encoding.ASCII.GetBytes("00")).Kind);
        Eq(s, "41바이트 → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(sdr.Take(41).ToArray()).Kind);
        Eq(s, "43바이트 → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(sdr.Concat(new byte[] { 0x20 }).ToArray()).Kind);
        Eq(s, "1바이트 → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(new byte[] { 0x30 }).Kind);
        Eq(s, "빈 배열 → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(Array.Empty<byte>()).Kind);
        Eq(s, "null → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(null).Kind);
        Eq(s, "거절 코드 + 5바이트 → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(Encoding.ASCII.GetBytes("22ABC")).Kind);
        Eq(s, "F/W 'KA12' → 파싱 실패", CkmodResponseKind.ParseFailed,
            CkmodResponseParser.Parse(FakeReaderFirmwareEndpoint.BuildCkmodResponse("DP636X", "KA12", "DP625030001", "X    ")).Kind);
        Eq(s, "F/W '12AB' → 파싱 실패", CkmodResponseKind.ParseFailed,
            CkmodResponseParser.Parse(FakeReaderFirmwareEndpoint.BuildCkmodResponse("SDR-300", "12AB", "SDR25010001", "X    ")).Kind);
        byte[] nonAscii = (byte[])sdr.Clone();
        nonAscii[20] = 0xB0;
        Eq(s, "비-ASCII → 파싱 실패", CkmodResponseKind.ParseFailed, CkmodResponseParser.Parse(nonAscii).Kind);

        // 엔드포인트 결과 변환(운영·가짜 공유) — Info의 FirmwareVersion은 앱 값, FirmwareVersionRaw는 원래 값.
        var mapped = ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.Response(FakeReaderFirmwareEndpoint.BuildCkmodResponse("DP636X", "K211", "DP625030001", "XD   ")));
        Check(s, "변환: Info(앱 값 0211, 원래 K211, 모델코드 DP6)",
            mapped.Kind == ReaderCheckModeKind.Info && mapped.Info!.FirmwareVersion == "0211" && mapped.Info.FirmwareVersionRaw == "K211" && mapped.Info.ModelCode == "DP6",
            mapped.ToString());
        Eq(s, "변환: 2바이트 거절 → Rejected", ReaderCheckModeKind.Rejected, ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.Response(Encoding.ASCII.GetBytes("23"))).Kind);
        Eq(s, "변환: 파싱 실패 → CommunicationError", ReaderCheckModeKind.CommunicationError, ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.Response(sdr.Take(30).ToArray())).Kind);
        Eq(s, "변환: TIMEOUT → NoResponse", ReaderCheckModeKind.NoResponse, ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.Timeout("t")).Kind);
        Eq(s, "변환: 통신 오류 → CommunicationError", ReaderCheckModeKind.CommunicationError, ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.CommunicationError("READER_EVENT_NAK")).Kind);
        Eq(s, "변환: DLL 실패 → CommunicationError", ReaderCheckModeKind.CommunicationError, ReaderFirmwareResponseMapper.MapCheckMode(RawReaderCommandResult.DllCallFailure(-1004, "READER_ERR_BUSY", "x")).Kind);
    }

    // ---------------- F4 ----------------
    private static void StatusVersion()
    {
        const string s = "F4";
        ReaderVersionReadResult Map(byte[] bytes) => ReaderFirmwareResponseMapper.MapVersion(StatusCommandOutcome.FromParsed(StatusResponseParser.Parse(bytes)));

        var parsed = StatusResponseParser.Parse(FakeReaderFirmwareEndpoint.BuildStatusResponse("DP636X", "K212"));
        Eq(s, "기존 StatusResponseParser의 인증식별번호(오프셋 2, 16자리)", "######DP636XK212", parsed.ReaderAuthId);

        var dp = Map(FakeReaderFirmwareEndpoint.BuildStatusResponse("DP636X", "K212"));
        Check(s, "0x71 DP636X → Version 0212(raw K212)", dp.Kind == ReaderVersionReadKind.Version && dp.FirmwareVersion == "0212" && dp.FirmwareVersionRaw == "K212", dp.ToString());
        var sdr = Map(FakeReaderFirmwareEndpoint.BuildStatusResponse("SDR-300", "1008"));
        Check(s, "0x71 SDR → Version 1008", sdr.Kind == ReaderVersionReadKind.Version && sdr.FirmwareVersion == "1008", sdr.ToString());
        var ic = Map(FakeReaderFirmwareEndpoint.BuildStatusResponse("SDR-300", "1008", responseCode: "08"));
        Check(s, "0x71 응답코드 08(IC 삽입) → Version(기존 상태체크 판정과 같음)", ic.Kind == ReaderVersionReadKind.Version, ic.ToString());
        var fail = Map(FakeReaderFirmwareEndpoint.BuildStatusResponse("SDR-300", "1008", responseCode: "01"));
        Check(s, "0x71 응답코드 01 → ResponseCodeFailure(버전 함께)", fail.Kind == ReaderVersionReadKind.ResponseCodeFailure && fail.ResponseCode == "01" && fail.FirmwareVersion == "1008", fail.ToString());
        var bad = Map(FakeReaderFirmwareEndpoint.BuildStatusResponse("SDR-300", "12AB"));
        // 계약 C23(CP2 L-3) — 응답은 왔으므로 통신 오류가 아니라 규칙 밖 버전(판정 보류), 원래 값 유지.
        Check(s, "0x71 버전 '12AB' → VersionFormatInvalid(원래 값 12AB)", bad.Kind == ReaderVersionReadKind.VersionFormatInvalid && bad.FirmwareVersionRaw == "12AB" && bad.FirmwareVersion is null, bad.ToString());
        Eq(s, "0x71 27바이트 → CommunicationError", ReaderVersionReadKind.CommunicationError, Map(new byte[27]).Kind);
        Eq(s, "TIMEOUT → Timeout(별도 종류)", ReaderVersionReadKind.Timeout, ReaderFirmwareResponseMapper.MapVersion(StatusCommandOutcome.Timeout("DLL")).Kind);
        Eq(s, "DLL 실패 → CommunicationError", ReaderVersionReadKind.CommunicationError, ReaderFirmwareResponseMapper.MapVersion(StatusCommandOutcome.DllCallFailure(-1004, "READER_ERR_BUSY", "x")).Kind);
        Eq(s, "통신 오류 → CommunicationError", ReaderVersionReadKind.CommunicationError, ReaderFirmwareResponseMapper.MapVersion(StatusCommandOutcome.CommunicationError("NAK")).Kind);
    }

    // ---------------- F5 ----------------
    private static void FakeScenarios()
    {
        foreach (FakeReaderFirmwareEndpointScenario sc in Enum.GetValues(typeof(FakeReaderFirmwareEndpointScenario)))
            RunFakeScenario(sc);

        // 취소: 리더기 명령은 취소 토큰이면 OperationCanceledException.
        var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var fake = new FakeReaderFirmwareEndpoint(FakeReaderFirmwareEndpointScenario.NormalSdr);
        Eq("F5 취소", "CKMOD 취소 → OperationCanceledException", true, ThrowsAsync<OperationCanceledException>(() => fake.CheckModeAsync(cancelled.Token)));
        Eq("F5 취소", "0x61 취소 → OperationCanceledException", true, ThrowsAsync<OperationCanceledException>(() => fake.ReadFirmwareVersionAsync(cancelled.Token)));

        // 시간 주입: 주입한 지연 함수가 불린다(결정적 — 실제로 기다리지 않음).
        var waits = new List<TimeSpan>();
        var timed = new FakeReaderFirmwareEndpoint(FakeReaderFirmwareEndpointScenario.Dp636x,
            delay: (d, _) => { lock (waits) waits.Add(d); return Task.CompletedTask; },
            responseLatency: TimeSpan.FromMilliseconds(300), timeoutLatency: TimeSpan.FromSeconds(3), transferDuration: TimeSpan.FromSeconds(8));
        timed.CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult();
        timed.TransferAsync(new byte[1000], null).GetAwaiter().GetResult();
        for (int i = 0; i < 3; i++)
            timed.ReadFirmwareVersionAsync(CancellationToken.None).GetAwaiter().GetResult();
        Eq("F5 시간 주입", "지연 순서(응답 0.3 / 전송 2×4 / 옛 버전 0.3×2 / TIMEOUT 3)",
            "0.3,2,2,2,2,0.3,0.3,3", string.Join(",", waits.Select(w => w.TotalSeconds.ToString("0.#"))));
    }

    private static void RunFakeScenario(FakeReaderFirmwareEndpointScenario sc)
    {
        string s = "F5 " + sc;
        var fake = new FakeReaderFirmwareEndpoint(sc);
        var progress = new List<(int sent, int total)>();
        var sink = new SyncProgress(p => progress.Add(p));
        const int fwSize = 200_792;   // SDR-300 실측 파일 크기(펌웨어업데이트_앱세션전달.md §6)

        ReaderCheckModeResult ck = fake.CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult();
        ReaderVersionReadResult? pre = null;
        ReaderTransferResult? tr = null;
        var after = new List<ReaderVersionReadResult>();
        if (ck.Kind == ReaderCheckModeKind.Info && ck.Info!.SupportsXmodem)
        {
            pre = fake.ReadFirmwareVersionAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (pre.Kind == ReaderVersionReadKind.Version)
            {
                tr = fake.TransferAsync(new byte[fwSize], sink).GetAwaiter().GetResult();
                for (int i = 0; i < 8; i++)
                    after.Add(fake.ReadFirmwareVersionAsync(CancellationToken.None).GetAwaiter().GetResult());
            }
        }

        FileLogger.Info($"{Prefix}   ..  {s} 호출 순서: {string.Join(" | ", fake.Calls)}");
        string seq = string.Join(",", after.Select(a => a.Kind == ReaderVersionReadKind.Version ? a.FirmwareVersion : "T"));
        string progressText = string.Join(",", progress.Select(p => p.sent));

        switch (sc)
        {
            case FakeReaderFirmwareEndpointScenario.NormalSdr:
                Check(s, "CKMOD Info SDR 1006 X 지원, 모델코드 SDR", ck.Kind == ReaderCheckModeKind.Info && ck.Info!.FirmwareVersion == "1006" && ck.Info.SupportsXmodem && ck.Info.ModelCode == "SDR" && ck.Info.SerialNumber == "SDR25010001", ck.ToString());
                Eq(s, "업데이트 전 0x61", "1006", pre?.FirmwareVersion);
                Eq(s, "전송 반환", 0, tr?.ReturnCode);
                Eq(s, "진행률 0→total", $"0,50198,100396,150594,{fwSize}", progressText);
                Check(s, "진행률 total 값", progress.All(p => p.total == fwSize), $"{progress.FirstOrDefault().total}");
                Eq(s, "전송 뒤 0x61 순서", "T,T,1008,1008,1008,1008,1008,1008", seq);
                Eq(s, "성공 뒤 CKMOD 새 버전", "1008", fake.CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult().Info?.FirmwareVersion);
                break;
            case FakeReaderFirmwareEndpointScenario.Dp636x:
                Check(s, "CKMOD Info 앱 값 0211(원래 K211) XD 지원, 모델코드 DP6", ck.Kind == ReaderCheckModeKind.Info && ck.Info!.FirmwareVersion == "0211" && ck.Info.FirmwareVersionRaw == "K211" && ck.Info.SupportsXmodem && ck.Info.ModelCode == "DP6", ck.ToString());
                Check(s, "업데이트 전 0x61 0211(raw K211)", pre?.FirmwareVersion == "0211" && pre.FirmwareVersionRaw == "K211", $"{pre}");
                Eq(s, "전송 반환", 0, tr?.ReturnCode);
                Eq(s, "전송 뒤 0x61 순서(옛 2 → TIMEOUT 3 → 새)", "0211,0211,T,T,T,0212,0212,0212", seq);
                Eq(s, "새 버전 원래 값", "K212", after.Last().FirmwareVersionRaw);
                break;
            case FakeReaderFirmwareEndpointScenario.TcpSameVersion:
                Eq(s, "CKMOD F/W", "1002", ck.Info?.FirmwareVersion);
                Eq(s, "전송 반환", 0, tr?.ReturnCode);
                Eq(s, "전송 뒤 0x61 순서(TIMEOUT 3 → 같은 버전)", "T,T,T,1002,1002,1002,1002,1002", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.TransferRejected:
                Check(s, "전송 -1700 outDetail 22", tr?.ReturnCode == -1700 && tr.Detail == 22 && tr.ReturnName == "READER_ERR_FW_MODE_REJECTED", $"{tr}");
                Eq(s, "진행률 없음(XMMOD 거절)", "", progressText);
                Eq(s, "전송 뒤 0x61 옛 버전 그대로", "1006,1006,1006,1006,1006,1006,1006,1006", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.TransferFailed:
                Check(s, "전송 -1701", tr?.ReturnCode == -1701 && tr.ReturnName == "READER_ERR_FW_TRANSFER_FAILED", $"{tr}");
                Check(s, "진행률 0으로 시작, total 전에 멈춤", progress.Count > 0 && progress[0].sent == 0 && progress.Last().sent < fwSize, progressText);
                Eq(s, "전송 뒤 0x61 옛 버전 그대로", "1006,1006,1006,1006,1006,1006,1006,1006", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.UnconfirmedThenOk:
                Check(s, "전송 -1702", tr?.ReturnCode == -1702 && tr.ReturnName == "READER_ERR_FW_RESULT_UNCONFIRMED", $"{tr}");
                Eq(s, "진행률 total까지", fwSize, progress.LastOrDefault().sent);
                Eq(s, "전송 뒤 0x61 순서", "T,T,1008,1008,1008,1008,1008,1008", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.RestartNoResponse:
                Eq(s, "전송 반환", 0, tr?.ReturnCode);
                Eq(s, "전송 뒤 0x61 계속 TIMEOUT", "T,T,T,T,T,T,T,T", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.NoRestart:
                Eq(s, "전송 반환", 0, tr?.ReturnCode);
                Eq(s, "전송 뒤 0x61 계속 옛 버전(TIMEOUT 없음)", "1006,1006,1006,1006,1006,1006,1006,1006", seq);
                break;
            case FakeReaderFirmwareEndpointScenario.CkmodNotSupported:
                Check(s, "CKMOD Info, XMODEM 미지원", ck.Kind == ReaderCheckModeKind.Info && !ck.Info!.SupportsXmodem, ck.ToString());
                Check(s, "전송까지 가지 않음", tr is null && pre is null, "없음");
                break;
            case FakeReaderFirmwareEndpointScenario.CkmodRejected:
                Check(s, "CKMOD Rejected 22", ck.Kind == ReaderCheckModeKind.Rejected && ck.ResponseCode == "22", ck.ToString());
                break;
            case FakeReaderFirmwareEndpointScenario.CkmodNoResponse:
                Eq(s, "CKMOD NoResponse", ReaderCheckModeKind.NoResponse, ck.Kind);
                break;
            case FakeReaderFirmwareEndpointScenario.PreVersionReadFails:
                Eq(s, "CKMOD Info", ReaderCheckModeKind.Info, ck.Kind);
                Eq(s, "업데이트 전 0x61 Timeout", ReaderVersionReadKind.Timeout, pre?.Kind);
                Check(s, "전송하지 않음(하네스가 멈춤)", tr is null, "없음");
                break;
            default:
                Check(s, "시나리오 검사 정의", false, "검사 없음");
                break;
        }
    }

    // ---------------- F6 ----------------
    private static void RealEndpointWithoutPort()
    {
        const string s = "F6";

        // ① OpenPort를 한 번도 하지 않은 서비스 — DLL을 부르지 않고 실패(재연결 대상 포트 없음 → PORT_NOT_FOUND).
        var reader = new ReaderService();
        var endpoint = new ReaderFirmwareEndpoint(reader);
        var ck = endpoint.CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check(s, "포트 없음 CKMOD → CommunicationError(예외 없음)", ck.Kind == ReaderCheckModeKind.CommunicationError, ck.ToString());
        var ver = endpoint.ReadFirmwareVersionAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check(s, "포트 없음 0x61 → CommunicationError(예외 없음)", ver.Kind == ReaderVersionReadKind.CommunicationError, ver.ToString());
        var tr = endpoint.TransferAsync(new byte[16], null).GetAwaiter().GetResult();
        Check(s, "포트 없음 전송 → -1103 PORT_NOT_OPEN(DLL 호출 안 함, 자동 재연결 안 함)", tr.ReturnCode == -1103, tr.ToString());
        Check(s, "전송 플래그 해제", !reader.IsFirmwareUpdateRunning, "해제");
        var empty = endpoint.TransferAsync(Array.Empty<byte>(), null).GetAwaiter().GetResult();
        Check(s, "빈 펌웨어 → -1001 INVALID_ARGUMENT", empty.ReturnCode == -1001, empty.ToString());
        Eq(s, "SendSettingCommandAsync(\"XMMOD\") 거절", true, Throws<ArgumentException>(() => reader.SendSettingCommandAsync("XMMOD", TimeSpan.FromSeconds(1))));

        // ② 없는 포트(COM250)로 실제 DLL 경로 — OpenPort 실패, 이후 명령은 DLL 자동 재연결도 실패해 예외 없이 CommunicationError.
        var open = reader.OpenPort(250, 115200);
        Check(s, "COM250 OpenPort 실패(실제 DLL)", !open.Success, $"{open.DllResult}({open.DllResultName})");
        var ck2 = endpoint.CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check(s, "COM250 CKMOD → CommunicationError(DLL 실패)", ck2.Kind == ReaderCheckModeKind.CommunicationError, ck2.ToString());
        var ver2 = endpoint.ReadFirmwareVersionAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check(s, "COM250 0x61 → CommunicationError(DLL 실패)", ver2.Kind == ReaderVersionReadKind.CommunicationError, ver2.ToString());

        // ③ DLL 진입점 확인(EntryPointNotFound 없음) — 없는 readerId라 -1003.
        var cb = new XmodemProgressCallback((_, _, _, _) => { });
        int ret = ReaderSerialNative.Reader_FirmwareUpdateXmodem(9999, new byte[16], 16, cb, IntPtr.Zero, out int detail);
        GC.KeepAlive(cb);
        Check(s, "Reader_FirmwareUpdateXmodem(없는 id) → -1003 INVALID_READER_ID", ret == -1003 && detail == 0, $"{ReaderNames.FormatResult(ret)} outDetail={detail}");
        int cret = ReaderSerialNative.Reader_FirmwareUpdateCancel(9999);
        Check(s, "Reader_FirmwareUpdateCancel(없는 id) → -1003", cret == -1003, ReaderNames.FormatResult(cret));
        Eq(s, "CancelFirmwareUpdate(포트 없음) → -1003", -1003, new ReaderService().CancelFirmwareUpdate());
        Eq(s, "오류 이름 -1700~-1703",
            "READER_ERR_FW_MODE_REJECTED/READER_ERR_FW_TRANSFER_FAILED/READER_ERR_FW_RESULT_UNCONFIRMED/READER_ERR_FW_USER_CANCELLED",
            string.Join("/", new[] { -1700, -1701, -1702, -1703 }.Select(ReaderNames.ReaderResultToString)));
        Eq(s, "오류 이름 -1600", "READER_ERR_READER_NOT_SUPPORTED", ReaderNames.ReaderResultToString(-1600));

        // ④ 전송 중 방어 — 진행 표시를 켠 상태에서 다른 명령은 DLL을 부르지 않고 BUSY(자동 재연결로 포트를 닫지 않음), 두 번째 전송도 BUSY.
        var busyReader = new ReaderService();
        FieldInfo flag = typeof(ReaderService).GetField("_xmodemRunning", BindingFlags.NonPublic | BindingFlags.Instance)!;
        flag.SetValue(busyReader, 1);
        try
        {
            var st = busyReader.SendStatusCommandAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            Check(s, "전송 중 0x61 → DllCallFailure BUSY", st.Kind == ReaderCommandOutcomeKind.DllCallFailure && st.DllResult == -1004, $"{st.Kind} {st.DllResult}({st.DllResultName})");
            var init = busyReader.SendInitCommandAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            Check(s, "전송 중 0x60 → DllCallFailure BUSY", init.Kind == ReaderCommandOutcomeKind.DllCallFailure && init.DllResult == -1004, $"{init.Kind} {init.DllResult}");
            var ckBusy = new ReaderFirmwareEndpoint(busyReader).CheckModeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check(s, "전송 중 CKMOD → CommunicationError(BUSY)", ckBusy.Kind == ReaderCheckModeKind.CommunicationError && ckBusy.Detail.Contains("READER_ERR_BUSY"), ckBusy.ToString());
            var second = busyReader.FirmwareUpdateXmodemAsync(new byte[16], null).GetAwaiter().GetResult();
            Check(s, "동시 두 번째 전송 → BUSY", second.ret == -1004, $"{second.ret}");
        }
        finally
        {
            flag.SetValue(busyReader, 0);
        }
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try
        {
            a();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    private static bool ThrowsAsync<T>(Func<Task> a) where T : Exception
    {
        try
        {
            a().GetAwaiter().GetResult();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    /// <summary>문맥 없이 그 자리에서 Report를 처리하는 진행률(Progress&lt;T&gt;는 스레드 풀로 넘겨 순서·시점이 흔들린다).</summary>
    private sealed class SyncProgress : IProgress<(int sent, int total)>
    {
        private readonly Action<(int sent, int total)> _on;

        internal SyncProgress(Action<(int sent, int total)> on) => _on = on;

        public void Report((int sent, int total) value) => _on(value);
    }
}
