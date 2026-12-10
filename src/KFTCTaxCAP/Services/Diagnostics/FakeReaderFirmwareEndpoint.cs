using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Services.Reader;

namespace KFTCTaxCAP.Services.Diagnostics
{
    /// <summary>가짜 리더기 펌웨어 엔드포인트 시나리오(docs/reader_update/development_plan.md 계약 C12 목록 + 무응답·업데이트 전 0x61 실패).</summary>
    internal enum FakeReaderFirmwareEndpointScenario
    {
        /// <summary>정상 SDR형 — 고유번호 <c>SDR25010001</c>, F/W <c>1006</c>→<c>1008</c>. 전송 뒤 0x61: TIMEOUT 2회 → 새 버전.</summary>
        NormalSdr,

        /// <summary>DP636X형 — 고유번호 <c>DP625030001</c>, 리더기 값 <c>K211</c>→<c>K212</c>(앱 값 <c>0211</c>→<c>0212</c>). 전송 뒤 0x61: 옛 버전 2회 → TIMEOUT 3회 → 새 버전.</summary>
        Dp636x,

        /// <summary>TCP형 같은 버전 재기록 — 고유번호 <c>TCP25020001</c>, <c>1002</c>→<c>1002</c>. 전송 뒤 0x61: TIMEOUT 3회 → 같은 버전.</summary>
        TcpSameVersion,

        /// <summary>전송 -1700(outDetail 22). 리더기 상태 그대로.</summary>
        TransferRejected,

        /// <summary>전송 -1701. 리더기 상태 그대로.</summary>
        TransferFailed,

        /// <summary>전송 -1702(EOT 미확인) — 실제로는 성공. 전송 뒤 0x61은 SDR형과 같음(TIMEOUT 2회 → 새 버전).</summary>
        UnconfirmedThenOk,

        /// <summary>재부팅 무응답 — 전송 성공 뒤 0x61이 계속 TIMEOUT.</summary>
        RestartNoResponse,

        /// <summary>재부팅 안 함 — 전송 성공 뒤 0x61이 계속 옛 버전(TIMEOUT 없음).</summary>
        NoRestart,

        /// <summary>CKMOD 미지원 — 설정 결과 공백 5.</summary>
        CkmodNotSupported,

        /// <summary>CKMOD 2바이트 거절(<c>22</c>).</summary>
        CkmodRejected,

        /// <summary>CKMOD 무응답(TIMEOUT).</summary>
        CkmodNoResponse,

        /// <summary>업데이트 전 0x61 실패 — 전송 전 0x61이 TIMEOUT(CKMOD는 정상 SDR형).</summary>
        PreVersionReadFails,
    }

    /// <summary>
    /// 하네스·P56-4용 가짜 <see cref="IReaderFirmwareEndpoint"/>(계약 C12). DLL·리더기를 부르지 않는다. 결정적이다 — 같은 시나리오·같은 호출 순서면 같은 결과.
    ///
    /// <para>응답은 **실제 바이트를 만들어 운영과 같은 파서·변환기**(<see cref="CkmodResponseParser"/>, <see cref="StatusResponseParser"/>,
    /// <see cref="ReaderFirmwareResponseMapper"/>)에 통과시킨다 — 가짜가 파서를 건너뛰지 않는다.</para>
    ///
    /// <para>시간: 기본은 지연 없음. <paramref name="delay"/>(생성자)로 지연 함수를 주입할 수 있고(테스트 시계와 맞추기), 명령 응답 지연·TIMEOUT 지연·전송 시간을 따로 준다.
    /// 고유번호 앞 3자리는 가짜 서버 <c>RtmsMock/ReaderCatalog</c>의 <c>ModelCodeSdr="SDR"</c>·<c>ModelCodeDp636x="DP6"</c>와 맞췄다(TCP형은 가짜 서버 목록에 없음).</para>
    /// </summary>
    internal sealed class FakeReaderFirmwareEndpoint : IReaderFirmwareEndpoint
    {
        internal const string SdrSerial = "SDR25010001";
        internal const string Dp636xSerial = "DP625030001";
        internal const string TcpSerial = "TCP25020001";

        private enum Step
        {
            OldVersion,
            Timeout,
            NewVersion,
        }

        private readonly object _gate = new();
        private readonly FakeReaderFirmwareEndpointScenario _scenario;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly TimeSpan _responseLatency;
        private readonly TimeSpan _timeoutLatency;
        private readonly TimeSpan _transferDuration;
        private readonly List<string> _calls = new();

        private readonly string _modelName;
        private readonly string _serial;
        private readonly string _oldRaw;
        private readonly string _newRaw;
        private string _currentRaw;
        private Step[] _afterTransfer = Array.Empty<Step>();
        private int _afterTransferIndex;
        private bool _transferred;

        /// <param name="scenario">동작.</param>
        /// <param name="delay">지연 함수(기본 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>). 테스트 시계를 쓰려면 주입.</param>
        /// <param name="responseLatency">CKMOD·0x61 정상 응답까지 걸리는 시간(기본 0).</param>
        /// <param name="timeoutLatency">TIMEOUT 결과까지 걸리는 시간(기본 0 — 실제는 DLL 3초).</param>
        /// <param name="transferDuration">전송 전체 시간(기본 0). 진행률 보고 사이에 나눠 기다린다.</param>
        internal FakeReaderFirmwareEndpoint(FakeReaderFirmwareEndpointScenario scenario,
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            TimeSpan? responseLatency = null, TimeSpan? timeoutLatency = null, TimeSpan? transferDuration = null)
        {
            _scenario = scenario;
            _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
            _responseLatency = responseLatency ?? TimeSpan.Zero;
            _timeoutLatency = timeoutLatency ?? TimeSpan.Zero;
            _transferDuration = transferDuration ?? TimeSpan.Zero;

            switch (scenario)
            {
                case FakeReaderFirmwareEndpointScenario.Dp636x:
                    (_modelName, _serial, _oldRaw, _newRaw) = ("DP636X", Dp636xSerial, "K211", "K212");
                    break;
                case FakeReaderFirmwareEndpointScenario.TcpSameVersion:
                    (_modelName, _serial, _oldRaw, _newRaw) = ("TCP-11", TcpSerial, "1002", "1002");
                    break;
                default:
                    (_modelName, _serial, _oldRaw, _newRaw) = ("SDR-300", SdrSerial, "1006", "1008");
                    break;
            }

            _currentRaw = _oldRaw;
        }

        internal FakeReaderFirmwareEndpointScenario Scenario => _scenario;

        /// <summary>리더기 원래 값 — 업데이트 전/후(예 DP636X <c>K211</c>/<c>K212</c>).</summary>
        internal string OldVersionRaw => _oldRaw;

        internal string NewVersionRaw => _newRaw;

        /// <summary>앱 값 — 업데이트 전/후(예 DP636X <c>0211</c>/<c>0212</c>).</summary>
        internal string OldVersion => ToApp(_oldRaw);

        internal string NewVersion => ToApp(_newRaw);

        internal string SerialNumber => _serial;

        /// <summary>호출 기록(순서대로, 예 <c>CKMOD→Info 1006</c>, <c>0x61→Timeout</c>, <c>Transfer→0</c>).</summary>
        internal IReadOnlyList<string> Calls
        {
            get
            {
                lock (_gate)
                    return _calls.ToArray();
            }
        }

        /// <summary>마지막 전송에서 보고한 진행률(순서대로).</summary>
        internal IReadOnlyList<(int sent, int total)> LastProgress { get; private set; } = Array.Empty<(int, int)>();

        public async Task<ReaderCheckModeResult> CheckModeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            RawReaderCommandResult raw;
            switch (_scenario)
            {
                case FakeReaderFirmwareEndpointScenario.CkmodNoResponse:
                    await _delay(_timeoutLatency, ct).ConfigureAwait(false);
                    raw = RawReaderCommandResult.Timeout("가짜 — DLL READER_EVENT_TIMEOUT");
                    break;
                case FakeReaderFirmwareEndpointScenario.CkmodRejected:
                    await _delay(_responseLatency, ct).ConfigureAwait(false);
                    raw = RawReaderCommandResult.Response(Encoding.ASCII.GetBytes("22"));
                    break;
                default:
                    await _delay(_responseLatency, ct).ConfigureAwait(false);
                    string setting = _scenario switch
                    {
                        FakeReaderFirmwareEndpointScenario.CkmodNotSupported => "     ",
                        FakeReaderFirmwareEndpointScenario.Dp636x => "XD   ",
                        _ => "X    ",
                    };
                    string current;
                    lock (_gate)
                        current = _currentRaw;
                    raw = RawReaderCommandResult.Response(BuildCkmodResponse(_modelName, current, _serial, setting));
                    break;
            }

            ReaderCheckModeResult result = ReaderFirmwareResponseMapper.MapCheckMode(raw);
            Record($"CKMOD→{(result.Kind == ReaderCheckModeKind.Info ? $"Info {result.Info!.FirmwareVersion}(raw {result.Info.FirmwareVersionRaw}) X={result.Info.SupportsXmodem}" : result.Kind == ReaderCheckModeKind.Rejected ? "Rejected " + result.ResponseCode : result.Kind.ToString())}");
            return result;
        }

        public async Task<ReaderVersionReadResult> ReadFirmwareVersionAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Step step;
            string current;
            lock (_gate)
            {
                if (!_transferred)
                {
                    step = _scenario == FakeReaderFirmwareEndpointScenario.PreVersionReadFails ? Step.Timeout : Step.OldVersion;
                }
                else if (_afterTransfer.Length == 0)
                {
                    step = Step.OldVersion;   // 전송 실패 시나리오 — 상태 그대로
                }
                else
                {
                    step = _afterTransfer[Math.Min(_afterTransferIndex, _afterTransfer.Length - 1)];
                    _afterTransferIndex++;
                    if (step == Step.NewVersion)
                        _currentRaw = _newRaw;
                }

                current = step == Step.NewVersion ? _newRaw : step == Step.OldVersion ? _oldRaw : _currentRaw;
            }

            StatusCommandOutcome outcome;
            if (step == Step.Timeout)
            {
                await _delay(_timeoutLatency, ct).ConfigureAwait(false);
                outcome = StatusCommandOutcome.Timeout("가짜 — DLL READER_EVENT_TIMEOUT");
            }
            else
            {
                await _delay(_responseLatency, ct).ConfigureAwait(false);
                outcome = StatusCommandOutcome.FromParsed(StatusResponseParser.Parse(BuildStatusResponse(_modelName, current)));
            }

            ReaderVersionReadResult result = ReaderFirmwareResponseMapper.MapVersion(outcome);
            Record($"0x61→{(result.Kind == ReaderVersionReadKind.Version ? $"Version {result.FirmwareVersion}(raw {result.FirmwareVersionRaw})" : result.Kind.ToString())}");
            return result;
        }

        public async Task<ReaderTransferResult> TransferAsync(byte[] firmware, IProgress<(int sent, int total)>? progress)
        {
            if (firmware is null || firmware.Length == 0)
            {
                Record("Transfer→-1001(INVALID_ARGUMENT)");
                return new ReaderTransferResult(-1001, 0, TimeSpan.Zero);
            }

            int total = firmware.Length;
            (int ret, int detail, int stopAt) = _scenario switch
            {
                FakeReaderFirmwareEndpointScenario.TransferRejected => (ReaderTransferReturnCodes.ModeRejected, 22, 0),
                FakeReaderFirmwareEndpointScenario.TransferFailed => (ReaderTransferReturnCodes.TransferFailed, 0, total / 2),
                FakeReaderFirmwareEndpointScenario.UnconfirmedThenOk => (ReaderTransferReturnCodes.ResultUnconfirmed, 0, total),
                _ => (ReaderTransferReturnCodes.Ok, 0, total),
            };

            // 진행률: 0 → … → stopAt(정상이면 total). -1700은 XMMOD 거절이라 진행률 없이 끝난다(DLL은 'C' 전 거절).
            var reported = new List<(int, int)>();
            if (ret != ReaderTransferReturnCodes.ModeRejected)
            {
                const int slices = 4;
                for (int i = 0; i <= slices; i++)
                {
                    int sent = (int)((long)stopAt * i / slices);
                    if (i > 0)
                        await _delay(TimeSpan.FromTicks(_transferDuration.Ticks / slices), CancellationToken.None).ConfigureAwait(false);
                    reported.Add((sent, total));
                    progress?.Report((sent, total));
                }
            }

            LastProgress = reported;
            lock (_gate)
            {
                if (ret == ReaderTransferReturnCodes.Ok || ret == ReaderTransferReturnCodes.ResultUnconfirmed)
                {
                    _transferred = true;
                    _afterTransferIndex = 0;
                    _afterTransfer = _scenario switch
                    {
                        FakeReaderFirmwareEndpointScenario.Dp636x => new[] { Step.OldVersion, Step.OldVersion, Step.Timeout, Step.Timeout, Step.Timeout, Step.NewVersion },
                        FakeReaderFirmwareEndpointScenario.TcpSameVersion => new[] { Step.Timeout, Step.Timeout, Step.Timeout, Step.NewVersion },
                        FakeReaderFirmwareEndpointScenario.RestartNoResponse => new[] { Step.Timeout },
                        FakeReaderFirmwareEndpointScenario.NoRestart => new[] { Step.OldVersion },
                        _ => new[] { Step.Timeout, Step.Timeout, Step.NewVersion },
                    };
                }
                else
                {
                    _transferred = true;
                    _afterTransfer = Array.Empty<Step>();
                }
            }

            var result = new ReaderTransferResult(ret, detail, _transferDuration);
            Record($"Transfer→{ret}({result.ReturnName}) detail={detail} size={total}");
            return result;
        }

        /// <summary>`CKMOD` 정상 응답 42바이트(SPEC §3.36 [1D] 표 순서). 하네스 파서 검사에서도 쓴다.</summary>
        internal static byte[] BuildCkmodResponse(string modelName, string fwRaw, string serial, string settingResult,
            string responseCode = "00", string programType = "1100", string programVersion = "0001") =>
            Encoding.ASCII.GetBytes(responseCode + AuthId(modelName, fwRaw) + serial + programType + programVersion + settingResult);

        /// <summary>상태체크 응답 28바이트(응답코드 2 + 인증식별번호 16 + 모듈ID 10).</summary>
        internal static byte[] BuildStatusResponse(string modelName, string fwRaw, string responseCode = "00", string moduleId = "SDR1P1####") =>
            Encoding.ASCII.GetBytes(responseCode + AuthId(modelName, fwRaw) + moduleId);

        /// <summary>인증식별번호 16 = 모델명 12('#' 왼쪽 패딩) + F/W 4.</summary>
        internal static string AuthId(string modelName, string fwRaw) => modelName.PadLeft(ReaderFirmwareVersion.ModelNameLength, '#') + fwRaw;

        private static string ToApp(string raw) => ReaderFirmwareVersion.TryToAppValue(raw, out string app) ? app : raw;

        private void Record(string entry)
        {
            lock (_gate)
                _calls.Add(entry);
        }
    }
}
