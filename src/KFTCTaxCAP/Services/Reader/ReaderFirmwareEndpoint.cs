using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// <see cref="IReaderFirmwareEndpoint"/>의 운영 구현(계약 C12) — <see cref="ReaderService"/> 위 얇은 어댑터. 바이트 해석은 Protocol(<see cref="CkmodResponseParser"/>,
    /// <see cref="StatusResponseParser"/>, <see cref="ReaderFirmwareVersion"/>)이 하고, 결과 종류 변환은 <see cref="ReaderFirmwareResponseMapper"/>(가짜 엔드포인트와 공유)가 한다.
    ///
    /// <para>명령 타임아웃 기본값 5초 — 근거: 같은 앱의 리더기 단독 명령 관례 <c>KeyDownloadService.DefaultReaderCommandTimeout</c>(5초)와
    /// <c>PaymentOrchestrator.ReaderStatusCommandTimeout</c>(0x61, 5초). DLL 일반 응답 타임아웃(3초, docs/reader_dll/DLL연동가이드.md)이 먼저 와서
    /// 보통은 DLL <c>READER_EVENT_TIMEOUT</c>이 결과가 되고, 5초는 콜백이 오지 않을 때의 안전망이다. 재부팅 확인(PRD §4-7)은 응답·TIMEOUT 뒤 3초 쉬므로
    /// 한 번의 0x61이 길어도 약 5초다. (리더기 설정 화면 버튼들의 10초 <c>ReaderSetupViewModel.CommandTimeout</c>보다 짧게 둔 것은 재부팅 반복 조회 때문)</para>
    /// </summary>
    internal sealed class ReaderFirmwareEndpoint : IReaderFirmwareEndpoint
    {
        internal static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

        private readonly ReaderService _reader;
        private readonly TimeSpan _commandTimeout;

        internal ReaderFirmwareEndpoint(ReaderService reader, TimeSpan? commandTimeout = null)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
        }

        public async Task<ReaderCheckModeResult> CheckModeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            RawReaderCommandResult raw = await WithCancellation(_reader.SendSettingCommandAsync(ReaderSettingRequestBuilder.CheckMode, _commandTimeout), ct).ConfigureAwait(false);
            ReaderCheckModeResult result = ReaderFirmwareResponseMapper.MapCheckMode(raw);
            FileLogger.Info(LogCategory.Reader, $"[펌웨어] COM{_reader.PortNumber} CKMOD → {result}");
            return result;
        }

        public async Task<ReaderVersionReadResult> ReadFirmwareVersionAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StatusCommandOutcome outcome = await WithCancellation(_reader.SendStatusCommandAsync(_commandTimeout), ct).ConfigureAwait(false);
            ReaderVersionReadResult result = ReaderFirmwareResponseMapper.MapVersion(outcome);
            FileLogger.Info(LogCategory.Reader, $"[펌웨어] COM{_reader.PortNumber} 0x61 버전 → {result}");
            return result;
        }

        public async Task<ReaderTransferResult> TransferAsync(byte[] firmware, IProgress<(int sent, int total)>? progress)
        {
            var sw = Stopwatch.StartNew();
            (int ret, int detail) = await _reader.FirmwareUpdateXmodemAsync(firmware, progress).ConfigureAwait(false);
            sw.Stop();
            return new ReaderTransferResult(ret, detail, sw.Elapsed);
        }

        // 리더기 명령은 취소를 모른다 — 취소되면 기다리기만 멈추고(명령은 뒤에서 앱 타임아웃 안에 끝난다) OperationCanceledException.
        private static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken ct)
        {
            if (!ct.CanBeCanceled)
                return await task.ConfigureAwait(false);

            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false) != task)
                    throw new OperationCanceledException(ct);
            }

            return await task.ConfigureAwait(false);
        }
    }

    /// <summary>리더기 응답 → 펌웨어 엔드포인트 결과 변환. 운영(<see cref="ReaderFirmwareEndpoint"/>)과 하네스 가짜가 같은 규칙을 쓰도록 한 곳에 둔다.</summary>
    internal static class ReaderFirmwareResponseMapper
    {
        internal static ReaderCheckModeResult MapCheckMode(RawReaderCommandResult raw)
        {
            switch (raw.Kind)
            {
                case RawReaderCommandKind.Response:
                    CkmodResponseResult parsed = CkmodResponseParser.Parse(raw.Data);
                    switch (parsed.Kind)
                    {
                        case CkmodResponseKind.Ok:
                            return ReaderCheckModeResult.FromInfo(new ReaderFirmwareInfo(parsed.ModelName, parsed.SerialNumber, parsed.FirmwareVersion,
                                parsed.SupportsXmodem, parsed.FirmwareVersionRaw));
                        case CkmodResponseKind.Rejected:
                            return ReaderCheckModeResult.Rejected(parsed.ResponseCode, $"0x1D 응답코드 {parsed.ResponseCode}");
                        default:
                            return ReaderCheckModeResult.CommunicationError($"0x1D 형식 오류 — {parsed.FailReason}");
                    }
                case RawReaderCommandKind.Timeout:
                    return ReaderCheckModeResult.NoResponse(raw.Detail);
                case RawReaderCommandKind.CommunicationError:
                    return ReaderCheckModeResult.CommunicationError(raw.Detail);
                default:
                    return ReaderCheckModeResult.CommunicationError($"DLL {raw.DllResult}({raw.DllResultName}) {raw.Detail}");
            }
        }

        internal static ReaderVersionReadResult MapVersion(StatusCommandOutcome outcome)
        {
            switch (outcome.Kind)
            {
                case ReaderCommandOutcomeKind.Success:
                    return ReaderFirmwareVersion.TryFromAuthId(outcome.ReaderAuthId, out string raw, out string app)
                        ? ReaderVersionReadResult.Version(app, raw, outcome.ResponseCode)
                        : ReaderVersionReadResult.VersionFormatInvalid(outcome.ResponseCode, raw); // 계약 C23 — 응답은 왔음(무응답 아님), 판정 보류
                case ReaderCommandOutcomeKind.BusinessFailure:
                    bool ok = ReaderFirmwareVersion.TryFromAuthId(outcome.ReaderAuthId, out string raw2, out string app2);
                    return ReaderVersionReadResult.ResponseCodeFailure(outcome.ResponseCode, ok ? app2 : null, raw2.Length > 0 ? raw2 : null);
                case ReaderCommandOutcomeKind.Timeout:
                    return ReaderVersionReadResult.Timeout(outcome.Detail);
                case ReaderCommandOutcomeKind.CommunicationError:
                    return ReaderVersionReadResult.CommunicationError(outcome.Detail);
                default:
                    return ReaderVersionReadResult.CommunicationError($"DLL {outcome.DllResult}({outcome.DllResultName}) {outcome.Detail}");
            }
        }
    }
}
