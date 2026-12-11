using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>실제 서비스 조정값 — 운영은 기본값, 하네스는 시계·간격을 주입한다.</summary>
    internal sealed class ReaderFirmwareUpdateOptions
    {
        /// <summary>재부팅 확인 간격(기본 <see cref="ReaderRestartWait.DefaultInterval"/>).</summary>
        internal TimeSpan RestartInterval { get; set; } = ReaderRestartWait.DefaultInterval;

        /// <summary>재부팅 확인 제한(기본 <see cref="ReaderRestartWait.DefaultTimeout"/>).</summary>
        internal TimeSpan RestartTimeout { get; set; } = ReaderRestartWait.DefaultTimeout;

        /// <summary>재부팅 확인 시계·지연(기본 실제 시계).</summary>
        internal IReaderWaitClock Clock { get; set; } = SystemReaderWaitClock.Instance;

        /// <summary>④ 재전송 간격(기본 앱 업데이트와 같은 <see cref="UpdateConfirmReporter.DefaultRetryDelays"/>).</summary>
        internal IReadOnlyList<TimeSpan> ConfirmRetryDelays { get; set; } = UpdateConfirmReporter.DefaultRetryDelays;

        /// <summary>④ 보관소(기본 앱 수명 <see cref="ReaderFirmwareConfirmHolder.Shared"/>, 계약 C22). 하네스는 새 인스턴스를 넣어 서로 섞이지 않게 한다.</summary>
        internal ReaderFirmwareConfirmHolder ConfirmHolder { get; set; } = ReaderFirmwareConfirmHolder.Shared;

        /// <summary>
        /// ④ 첫 시도를 기다리는 상한(안전장치). 첫 시도 자체는 ①·④ 요청 시간 제한(각 15초, <see cref="RtmsClient.DefaultRequestTimeout"/>)으로 끝나므로
        /// 보통 이 값에 닿지 않는다. 닿으면 기다리지 않고 성공을 돌려주며 시도는 보관소에서 이어진다.
        /// </summary>
        internal TimeSpan ConfirmFirstAttemptLimit { get; set; } = TimeSpan.FromSeconds(40);

        /// <summary>펌웨어 크기 상한(기본 4MiB, DLL 상한).</summary>
        internal int MaxFirmwareBytes { get; set; } = ReaderFirmwarePackage.MaxFirmwareBytes;
    }

    /// <summary>
    /// 리더기 펌웨어 업데이트 실제 서비스(docs/reader_update/development_plan.md 계약 C14, PRD §3.6·§4·§4.1). Phase 55 계약 C1~C4
    /// (<see cref="IReaderFirmwareUpdateService"/>)를 그대로 구현한다 — 리더기는 <see cref="IReaderFirmwareEndpoint"/>(DLL을 모름), 서버는
    /// <see cref="RtmsClient"/>(<see cref="RtmsProgram.Reader"/> — <c>model_code</c> = 고유번호 앞 3자리, 계약 C9)로만 다룬다.
    ///
    /// <para><b>수명</b>: 인스턴스 하나 = 리더기 하나 = 업데이트 창 하나. ④ 완료 보고는 업데이트 안에서 첫 시도 결과까지 기다리고(진행 카드 4단계), 응답을 못 받으면
    /// 앱 수명 보관소(<see cref="ReaderFirmwareConfirmHolder"/>, 리더기별 1개)가 KFTCTaxCAP 종료 전까지 다시 보낸다(계약 C22). 창이 닫힐 때의 <see cref="Dispose"/>는
    /// 보관소를 멈추지 않는다.</para>
    ///
    /// <para><b>상태</b>: 마지막 `CKMOD` 정보(<see cref="LastInfo"/>)를 기억해 ②·③·④의 모델코드와 현재 F/W에 쓴다. 정보가 없으면 ② 전에 `CKMOD`를 한 번 보낸다.</para>
    ///
    /// <para>펌웨어 바이트·③ 응답 버퍼는 끝나면 <see cref="Array.Clear(Array, int, int)"/>하고 로그에 남기지 않는다. 로그(<see cref="LogCategory.Reader"/>)에는 단계·버전 쌍(원래 값 포함)·
    /// 크기·소요 시간·DLL 반환값 이름·outDetail만 남긴다. 서버 요청·응답 줄은 <see cref="RtmsClient"/>가 UPDATE 로그로 남긴다.</para>
    /// </summary>
    internal sealed class ReaderFirmwareUpdateService : IReaderFirmwareUpdateService, IDisposable
    {
        private readonly IReaderFirmwareEndpoint _endpoint;
        private readonly Func<RtmsClient> _createClient;
        private readonly Func<string?> _loadKioskId;
        private readonly ReaderFirmwareUpdateOptions _options;
        private readonly object _gate = new();
        private ReaderFirmwareInfo? _lastInfo;
        private ReaderFirmwareConfirmReporter? _confirm;

        /// <summary>
        /// 전송까지 마쳤지만 ④를 보내지 못한 업데이트(재부팅 무응답 등)의 목표 — "다시 시도"(<see cref="WaitForReaderAsync"/>)에서 확인한 버전이 이것과 같으면 ④를 보낸다
        /// (CP2 L-1). ④를 시작하면 지운다.
        /// </summary>
        private (RtmsProgram program, string target)? _unreportedTransfer;

        /// <param name="readerNumber">리더기 번호(1 또는 2).</param>
        /// <param name="endpoint">그 리더기의 엔드포인트(운영 <see cref="ReaderFirmwareEndpoint"/>).</param>
        /// <param name="createClient">RTMS 클라이언트 — 호출마다 부른다(VAN Mode가 바뀌었을 수 있음).</param>
        /// <param name="loadKioskId">키오스크 고유번호 — ④ 시도마다 부른다.</param>
        internal ReaderFirmwareUpdateService(int readerNumber, IReaderFirmwareEndpoint endpoint, Func<RtmsClient> createClient, Func<string?> loadKioskId,
            ReaderFirmwareUpdateOptions? options = null)
        {
            ReaderNumber = readerNumber;
            _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            _createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
            _loadKioskId = loadKioskId ?? throw new ArgumentNullException(nameof(loadKioskId));
            _options = options ?? new ReaderFirmwareUpdateOptions();
        }

        /// <summary>운영 구성 — 설정(<see cref="ShopSettingsService"/>)의 VAN Mode로 RTMS 주소(<see cref="RtmsEndpoint.Resolve(string?)"/>), 키오스크 고유번호는 ④ 시도마다 읽는다.</summary>
        internal static ReaderFirmwareUpdateService CreateDefault(int readerNumber, IReaderFirmwareEndpoint endpoint) =>
            new(readerNumber, endpoint,
                () => new RtmsClient(RtmsEndpoint.Resolve(new ShopSettingsService().Load().VanMode)),
                () => new ShopSettingsService().Load().KioskId);

        public int ReaderNumber { get; }

        /// <summary>마지막으로 확인한 리더기 정보(`CKMOD`). 없으면 null.</summary>
        internal ReaderFirmwareInfo? LastInfo
        {
            get
            {
                lock (_gate)
                    return _lastInfo;
            }
        }

        /// <summary>진행 중이거나 끝난 마지막 ④ 보고기(하네스용). 없으면 null.</summary>
        internal ReaderFirmwareConfirmReporter? ConfirmReporter
        {
            get
            {
                lock (_gate)
                    return _confirm;
            }
        }

        private string Tag => $"[리더기{ReaderNumber} 펌웨어]";

        // ------------------------------------------------------------------
        // CKMOD
        // ------------------------------------------------------------------

        public async Task<ReaderFirmwareInfoResult> CheckReaderAsync(CancellationToken ct)
        {
            ReaderCheckModeResult raw;
            try
            {
                raw = await _endpoint.CheckModeAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Reader, $"{Tag} CKMOD 예외 — {ex.GetType().Name}: {ex.Message}");
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, $"CKMOD 예외 {ex.GetType().Name}"), null);
            }

            switch (raw.Kind)
            {
                case ReaderCheckModeKind.Info:
                    ReaderFirmwareInfo info = raw.Info!;
                    // CP1 관찰 2 — 고유번호 앞 3자리가 영숫자 3자리가 아니면 서버 요청(model_code)을 만들 수 없다(RtmsProgram.Reader 예외).
                    // 예외를 흘리지 않고 리더기 정보 오류(확인 실패)로 돌려준다. XMODEM 미지원이면 모델코드를 쓰지 않으므로 그대로 미지원으로 보인다.
                    if (info.SupportsXmodem && !RtmsProgram.IsValidModelCode(info.ModelCode))
                    {
                        FileLogger.Error(LogCategory.Reader,
                            $"{Tag} CKMOD 정보 오류 — 고유번호 '{info.SerialNumber}' 앞 3자리 '{info.ModelCode}'가 영숫자 3자리가 아님(서버 model_code를 만들 수 없음), 확인 실패로 처리");
                        return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse,
                            $"모델코드 형식 오류 '{info.ModelCode}'"), null);
                    }

                    lock (_gate)
                        _lastInfo = info;
                    FileLogger.Info(LogCategory.Reader,
                        $"{Tag} CKMOD — 모델 {info.ModelName}, 고유번호 {info.SerialNumber}(모델코드 {info.ModelCode}), F/W {info.FirmwareVersion}(원래 값 {info.FirmwareVersionRaw}), XMODEM {(info.SupportsXmodem ? "지원" : "미지원")}");
                    return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Success(), info);

                case ReaderCheckModeKind.Rejected:
                    FileLogger.Warn(LogCategory.Reader, $"{Tag} CKMOD 거절 — 응답코드 {raw.ResponseCode} {raw.Detail}");
                    return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.ReaderRejected(raw.ResponseCode ?? "-", $"CKMOD 거절 {raw.Detail}".Trim()), null);

                default:
                    FileLogger.Warn(LogCategory.Reader, $"{Tag} CKMOD 실패 — {raw.Kind} ({raw.Detail})");
                    return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, $"CKMOD {raw.Kind} {raw.Detail}".Trim()), null);
            }
        }

        // ------------------------------------------------------------------
        // 서버 ①②
        // ------------------------------------------------------------------

        public async Task<ReaderFirmwareVersionsResult> GetVersionsAsync(CancellationToken ct)
        {
            try
            {
                ReaderFirmwareInfo? info = LastInfo;
                if (info is null)
                {
                    ReaderFirmwareInfoResult check = await CheckReaderAsync(ct).ConfigureAwait(false);
                    if (check.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled)
                        return new ReaderFirmwareVersionsResult(check.Outcome, null);
                    if (check.Info is null)
                        return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError(null, null, $"리더기 정보 없음 — {check.Outcome}"), null);
                    info = check.Info;
                }

                if (!TryProgram(info, out RtmsProgram? program, out string? programError))
                    return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError(null, null, programError), null);
                if (!RtmsVersion.TryParseCode(info.FirmwareVersion, out _))
                {
                    FileLogger.Error(LogCategory.Reader, $"{Tag} ② 현재 F/W '{info.FirmwareVersion}'(원래 값 {info.FirmwareVersionRaw})가 숫자 4자리가 아님 — 요청하지 않음");
                    return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError(null, null, "현재 F/W 형식 오류"), null);
                }

                RtmsClient client = _createClient();
                RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
                if (token.Value is null)
                    return new ReaderFirmwareVersionsResult(ServerFailure("①", token.Outcome), null);

                RtmsResult<VersionResponse> version = await client.GetVersionAsync(program!, token.Value.Token, info.FirmwareVersion, ct).ConfigureAwait(false);
                if (version.Value is null)
                    return new ReaderFirmwareVersionsResult(ServerFailure("②", version.Outcome), null);

                VersionResponse v = version.Value;
                var entries = v.GetUpdatesNewestFirst().Select(e => new ReaderFirmwareVersionEntry(e.VerCode, e.Summary, e.Detail)).ToArray();
                FileLogger.Info(LogCategory.Reader,
                    $"{Tag} ② 버전 확인 — {program}, 현재 {info.FirmwareVersion}, 최신 {v.LatestVerCode}, 내역 {entries.Length}건({string.Join(",", entries.Select(e => e.Version))})");
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.Success(), new ReaderFirmwareVersions(v.LatestVerCode, entries));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Reader, $"{Tag} 버전 확인 예외 — {ex.GetType().Name}: {ex.Message}");
                return new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError(null, null, $"예외 {ex.GetType().Name}"), null);
            }
        }

        // ------------------------------------------------------------------
        // 다시 시도(재부팅 대기)
        // ------------------------------------------------------------------

        /// <summary>
        /// 업데이트 창 "다시 시도"·업데이트 성공 뒤 재조회(계약 C13) — 업데이트 전 버전을 모르므로 <c>0x61</c> <b>첫 버전 응답 = 완료</b>로 같은 반복기를 돌린 뒤,
        /// 화면에 필요한 정보(고유번호·XMODEM 지원 여부)를 위해 `CKMOD`를 한 번 보내 그 결과를 돌려준다. 시간 안에 버전 응답이 없으면
        /// <see cref="ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse"/>(창은 재부팅 무응답 문구를 유지한다).
        /// </summary>
        public async Task<ReaderFirmwareInfoResult> WaitForReaderAsync(CancellationToken ct)
        {
            ReaderRestartWaitResult wait = await ReaderRestartWait.WaitAsync(_endpoint.ReadFirmwareVersionAsync, null, ct,
                _options.RestartInterval, _options.RestartTimeout, _options.Clock).ConfigureAwait(false);
            if (wait.Kind == ReaderRestartWaitKind.Cancelled)
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
            if (wait.Kind != ReaderRestartWaitKind.Completed)
            {
                FileLogger.Warn(LogCategory.Reader, $"{Tag} 리더기 응답 대기(다시 시도) 실패 — {wait}");
                return new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, $"0x61 {wait.Kind}"), null);
            }

            FileLogger.Info(LogCategory.Reader, $"{Tag} 리더기 응답 확인(다시 시도) — {wait}");

            // CP2 L-1 — 방금 이 서비스로 전송까지 마친 목표 버전이 확인되면 ④(업데이트와 같은 방식: 첫 시도까지 기다리고 응답 없으면 보관소).
            (RtmsProgram program, string target)? pending;
            lock (_gate)
                pending = _unreportedTransfer;
            if (pending is { } p)
            {
                if (string.Equals(wait.FirmwareVersion, p.target, StringComparison.Ordinal))
                {
                    FileLogger.Info(LogCategory.Reader, $"{Tag} 다시 시도로 목표 버전 {p.target} 확인 — ④ 완료 보고");
                    await ConfirmAndWaitFirstAsync(p.program, p.target).ConfigureAwait(false);
                }
                else
                {
                    FileLogger.Info(LogCategory.Reader, $"{Tag} 다시 시도로 확인한 F/W {wait.FirmwareVersion} ≠ 목표 {p.target} — ④ 보내지 않음");
                }
            }

            return await CheckReaderAsync(ct).ConfigureAwait(false);
        }

        // ------------------------------------------------------------------
        // 업데이트
        // ------------------------------------------------------------------

        public async Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress>? progress, CancellationToken ct)
        {
            Stopwatch total = Stopwatch.StartNew();
            ReaderFirmwareInfo? info = LastInfo;
            FileLogger.Info(LogCategory.Reader,
                $"{Tag} 업데이트 시작 — 목표 {targetVersion}, 현재 {info?.FirmwareVersion ?? "-"}(원래 값 {info?.FirmwareVersionRaw ?? "-"}), 고유번호 {info?.SerialNumber ?? "-"}");

            ReaderFirmwareUpdateResult result;
            try
            {
                result = await UpdateCoreAsync(targetVersion, info, progress, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 계약 — 예외 대신 결과. 여기 오는 것은 전송 뒤 예상 밖 예외뿐이다(전송 전 취소는 안쪽에서 처리).
                FileLogger.Error(LogCategory.Reader, $"{Tag} 업데이트 예외 — {ex.GetType().Name}: {ex.Message}");
                result = new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed, $"예외 {ex.GetType().Name}"));
            }

            string line = $"{Tag} 업데이트 끝 — {result.Outcome}{(result.NewFirmwareVersion is null ? string.Empty : $", 새 F/W {result.NewFirmwareVersion}")}, 전체 {total.Elapsed.TotalSeconds:0.0}초";
            if (result.Outcome.IsSuccess || result.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled)
                FileLogger.Info(LogCategory.Reader, line);
            else
                FileLogger.Error(LogCategory.Reader, line);
            return result;
        }

        private async Task<ReaderFirmwareUpdateResult> UpdateCoreAsync(string targetVersion, ReaderFirmwareInfo? info, IProgress<ReaderFirmwareUpdateProgress>? progress,
            CancellationToken ct)
        {
            if (!RtmsVersion.TryParseCode(targetVersion, out _))
                return Fail(ReaderFirmwareUpdateOutcomeKind.DownloadFailed, $"목표 버전 '{targetVersion}'이 숫자 4자리가 아님 — 시작하지 않음");
            if (info is null)
                return Fail(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, "리더기 정보 없음(CKMOD 전) — 시작하지 않음");
            if (!info.SupportsXmodem)
                return Fail(ReaderFirmwareUpdateOutcomeKind.NotSupported, "XMODEM 미지원 — 시작하지 않음");
            if (!TryProgram(info, out RtmsProgram? program, out string? programError))
                return Fail(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, programError!);

            // 계약 C21(사용자 확정 2026-12-10) — 키오스크 고유번호가 없으면 앱 업데이트처럼 시작하지 않는다(④ term_unique_no를 만들 수 없음).
            // 화면이 업데이트 명령 시작 때 먼저 막는다 — 여기는 방어선. 기준은 ④와 같은 UpdateIdentity.ToPosUniqueNo.
            string? kioskId;
            try
            {
                kioskId = _loadKioskId();
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Reader, $"{Tag} 키오스크 고유번호 읽기 실패 — {ex.GetType().Name}: {ex.Message}");
                kioskId = null;
            }
            if (UpdateIdentity.ToPosUniqueNo(kioskId) is null)
                return Fail(ReaderFirmwareUpdateOutcomeKind.NoKioskId, "키오스크 고유번호 빈 값 — 시작하지 않음");

            byte[]? firmware = null;
            string? versionBefore;
            string? versionBeforeRaw;
            try
            {
                // ---------------- 1 확인(① 토큰) ----------------
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Checking));
                RtmsClient client = _createClient();
                RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
                if (token.Value is null)
                    return new ReaderFirmwareUpdateResult(UpdateServerFailure("①", token.Outcome));

                // ---------------- 2 내려받기(③) + 검증 — 파일은 펌웨어 원본 그대로(압축 해제 없음, 계약 C24) ----------------
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, 0, null));
                IProgress<(long received, long? total)>? byteProgress = progress is null
                    ? null
                    : new SyncProgress<(long received, long? total)>(p => progress.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, p.received, p.total)));
                Stopwatch downloadSw = Stopwatch.StartNew();
                RtmsResult<DownloadParts> download = await client.DownloadAsync(program!, token.Value.Token, targetVersion, byteProgress, ct).ConfigureAwait(false);
                if (download.Value is null)
                    return new ReaderFirmwareUpdateResult(UpdateServerFailure("③", download.Outcome));

                ArraySegment<byte> file = download.Value.File;
                try
                {
                    DownloadVerification verification = DownloadVerifier.Verify(download.Value);
                    if (!verification.IsValid)
                        return Fail(ReaderFirmwareUpdateOutcomeKind.VerifyMismatch, $"③ 크기·해시 불일치 — {verification.Failure}");

                    string fileName = ReaderFirmwarePackage.SafeName(download.Value.FileName);
                    ReaderFirmwareFileResult taken = ReaderFirmwarePackage.TakeFirmware(file, _options.MaxFirmwareBytes);
                    if (!taken.IsSuccess)
                        return Fail(ReaderFirmwareUpdateOutcomeKind.VerifyMismatch, $"③ 펌웨어 파일 '{fileName}' 크기 범위 밖 — {taken.Failure}");

                    firmware = taken.Firmware!;
                    FileLogger.Info(LogCategory.Reader,
                        $"{Tag} ③ 내려받기·검증 완료 — 목표 {targetVersion}, 펌웨어 파일 '{fileName}' {firmware.Length}바이트(가공 없이 그대로 전송), {downloadSw.Elapsed.TotalSeconds:0.0}초");
                }
                finally
                {
                    // ③ 응답 버퍼는 더 쓰지 않는다 — 지운다(펌웨어 사본은 firmware에만 남는다).
                    if (file.Array is not null)
                        Array.Clear(file.Array, 0, file.Array.Length);
                }

                // ---------------- 전송 직전: 업데이트 전 버전 저장(0x61) ----------------
                ct.ThrowIfCancellationRequested();
                ReaderVersionReadResult before = await _endpoint.ReadFirmwareVersionAsync(ct).ConfigureAwait(false);
                // CP2 L-4(계약 C23) — 응답코드가 00이 아니어도 버전이 읽히면 전송(재부팅 판정과 같은 기준). 무응답·형식 오류면 전송하지 않음.
                if (ReaderRestartJudge.Classify(before) != ReaderRestartObservation.Version || string.IsNullOrEmpty(before.FirmwareVersion))
                {
                    ClearFirmware(firmware);
                    return Fail(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, $"업데이트 전 0x61 실패 — {before} — 전송하지 않음");
                }
                versionBefore = before.FirmwareVersion;
                versionBeforeRaw = before.FirmwareVersionRaw;
                if (!string.Equals(versionBefore, info.FirmwareVersion, StringComparison.Ordinal))
                    FileLogger.Warn(LogCategory.Reader, $"{Tag} 업데이트 전 0x61 F/W {versionBefore}가 CKMOD F/W {info.FirmwareVersion}와 다름 — 0x61 값을 기준으로 판정");
                if (before.Kind != ReaderVersionReadKind.Version)
                    FileLogger.Warn(LogCategory.Reader, $"{Tag} 업데이트 전 0x61 응답코드 {before.ResponseCode} — 버전 {versionBefore}가 읽혀 전송함(PRD §4-6)");
                FileLogger.Info(LogCategory.Reader, $"{Tag} 업데이트 전 버전 저장 — {versionBefore}(원래 값 {versionBeforeRaw}), 목표 {targetVersion}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ClearFirmware(firmware);
                return Fail(ReaderFirmwareUpdateOutcomeKind.Cancelled, "확인·내려받기 단계에서 취소");
            }
            catch
            {
                ClearFirmware(firmware);
                throw;
            }

            // ---------------- 3 리더기 전송 — 여기부터 ct 무시(계약 C3) ----------------
            ReaderTransferResult transfer;
            try
            {
                int size = firmware!.Length;
                progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 0, size));
                IProgress<(int sent, int total)>? sendProgress = progress is null
                    ? null
                    : new SyncProgress<(int sent, int total)>(p => progress.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, p.sent, p.total)));
                FileLogger.Info(LogCategory.Reader, $"{Tag} 리더기 전송 시작 — {size}바이트, {versionBefore} → {targetVersion}");
                transfer = await _endpoint.TransferAsync(firmware, sendProgress).ConfigureAwait(false);
            }
            finally
            {
                ClearFirmware(firmware);
            }

            string transferLine = $"{Tag} 리더기 전송 끝 — 반환 {transfer.ReturnCode}({transfer.ReturnName}), outDetail {transfer.Detail}, {transfer.Elapsed.TotalSeconds:0.0}초";
            switch (transfer.ReturnCode)
            {
                case ReaderTransferReturnCodes.Ok:
                    FileLogger.Info(LogCategory.Reader, transferLine);
                    break;

                case ReaderTransferReturnCodes.ResultUnconfirmed:
                    // PRD §3.6 — 실패로 보지 않고 재부팅 확인으로 진행, 로그에만 기록.
                    FileLogger.Warn(LogCategory.Reader, transferLine + " — 종료(EOT) 미확인, 재부팅 확인으로 진행");
                    break;

                case ReaderTransferReturnCodes.ModeRejected:
                    FileLogger.Error(LogCategory.Reader, transferLine + " — 리더기 거절(XMMOD)");
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.ReaderRejected(
                        transfer.Detail < 0 ? "-" : transfer.Detail.ToString("D2", System.Globalization.CultureInfo.InvariantCulture),
                        $"{transfer.ReturnName} outDetail={transfer.Detail}"));

                case ReaderTransferReturnCodes.TransferFailed:
                    FileLogger.Error(LogCategory.Reader, transferLine + " — 전송 실패(세부 원인은 DLL 로그 reason=)", InternalFaultCodes.ReaderFirmwareTransferFailure, null);
                    RaiseAlert(InternalFaultCodes.ReaderFirmwareTransferFailure);
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed, transfer.ReturnName));

                case ReaderTransferReturnCodes.UserCancelled:
                    FileLogger.Warn(LogCategory.Reader, transferLine + " — 사용자 취소(전송 중 취소는 쓰지 않음 — 방어)");
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled, transfer.ReturnName));

                default:
                    // 시작 전 거절(포트 미개방·BUSY·인수 오류 등) — PRD §3.6: TransferFailed로 묶고 세부는 로그에만. 알림 대상 아님(-1701만 S15).
                    FileLogger.Error(LogCategory.Reader, transferLine + " — 시작 전 거절, 전송 실패로 처리");
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed, transfer.ReturnName));
            }

            // ---------------- 4 버전 확인(재부팅 확인, 계약 C13) ----------------
            lock (_gate)
                _unreportedTransfer = (program!, targetVersion); // 재부팅 확인이 실패해도 "다시 시도"에서 목표 버전이면 ④(CP2 L-1)
            progress?.Report(new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Verifying));
            ReaderRestartWaitResult wait = await ReaderRestartWait.WaitAsync(
                _endpoint.ReadFirmwareVersionAsync, versionBefore, CancellationToken.None,
                _options.RestartInterval, _options.RestartTimeout, _options.Clock,
                (n, r, elapsed) => FileLogger.Info(LogCategory.Reader, $"{Tag} 재부팅 확인 {n}회 — {r} ({elapsed.TotalSeconds:0.0}초)")).ConfigureAwait(false);

            switch (wait.Kind)
            {
                case ReaderRestartWaitKind.Completed:
                    break;

                case ReaderRestartWaitKind.VersionMismatch:
                    return Fail(ReaderFirmwareUpdateOutcomeKind.VersionMismatch,
                        $"재부팅 안 함 — {_options.RestartTimeout.TotalSeconds:0}초 동안 옛 버전 {versionBefore}로만 응답, 목표 {targetVersion} / {wait}");

                default:
                    FileLogger.Error(LogCategory.Reader,
                        $"{Tag} 재부팅 뒤 응답 없음 — {_options.RestartTimeout.TotalSeconds:0}초 안에 재부팅 완료를 확인하지 못함, {versionBefore} → {targetVersion} / {wait}",
                        InternalFaultCodes.ReaderFirmwareRestartNoResponse, null);
                    RaiseAlert(InternalFaultCodes.ReaderFirmwareRestartNoResponse);
                    return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.RestartNoResponse, wait.ToString()));
            }

            string newVersion = wait.FirmwareVersion!;
            FileLogger.Info(LogCategory.Reader,
                $"{Tag} 재부팅 완료 — F/W {newVersion}(원래 값 {wait.FirmwareVersionRaw}), 업데이트 전 {versionBefore}(원래 값 {versionBeforeRaw}), 목표 {targetVersion} / {wait}");
            if (!string.Equals(newVersion, targetVersion, StringComparison.Ordinal))
                return Fail(ReaderFirmwareUpdateOutcomeKind.VersionMismatch, $"재부팅 뒤 F/W {newVersion}(원래 값 {wait.FirmwareVersionRaw}) ≠ 목표 {targetVersion}");

            // ④ 첫 시도 결과까지 기다린다(진행 카드는 4단계 "버전 확인"에 머문다 — 계약 C22). ④가 실패해도 결과는 성공(리더기는 이미 새 버전).
            await ConfirmAndWaitFirstAsync(program!, newVersion).ConfigureAwait(false);
            return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Success(), newVersion);
        }

        // ------------------------------------------------------------------
        // ④
        // ------------------------------------------------------------------

        /// <summary>
        /// ④ 보고기를 만들어 보관소에 맡기고(같은 리더기의 이전 보고기는 멈춤) 시작한 뒤, 첫 시도 결과까지 기다린다(상한 <see cref="ReaderFirmwareUpdateOptions.ConfirmFirstAttemptLimit"/>).
        /// 응답이 없으면 보관소가 KFTCTaxCAP 종료 전까지 재전송한다. 서버 거절이면 보고기가 스스로 멈춘다. 결과와 무관하게 업데이트 결과는 바꾸지 않는다.
        /// </summary>
        private async Task ConfirmAndWaitFirstAsync(RtmsProgram program, string verCode)
        {
            var reporter = new ReaderFirmwareConfirmReporter(program, verCode, _loadKioskId, _createClient, _options.ConfirmRetryDelays, Tag);
            lock (_gate)
            {
                _confirm = reporter;
                _unreportedTransfer = null;
            }

            _options.ConfirmHolder.Adopt(ReaderNumber, reporter);
            reporter.Start();

            Task<ReaderConfirmOutcome?> first = reporter.FirstAttempt;
            Task finished = await Task.WhenAny(first, Task.Delay(_options.ConfirmFirstAttemptLimit)).ConfigureAwait(false);
            if (!ReferenceEquals(finished, first))
            {
                FileLogger.Warn(LogCategory.Reader,
                    $"{Tag} ④ 첫 시도가 {_options.ConfirmFirstAttemptLimit.TotalSeconds:0}초 안에 끝나지 않음 — 기다리지 않고 업데이트 성공으로 끝냄, 시도는 보관소에서 계속(버전 {verCode})");
                return;
            }

            switch (first.Result)
            {
                case ReaderConfirmOutcome.Confirmed:
                    FileLogger.Info(LogCategory.Reader, $"{Tag} ④ 첫 시도 성공 — 버전 {verCode} 보고 완료");
                    break;
                case ReaderConfirmOutcome.Rejected:
                    FileLogger.Warn(LogCategory.Reader, $"{Tag} ④ 서버 거절 — 재전송 안 함, 업데이트 결과는 성공 그대로(버전 {verCode})");
                    break;
                case ReaderConfirmOutcome.Stopped:
                    break;
                default:
                    FileLogger.Warn(LogCategory.Reader,
                        $"{Tag} ④ 첫 시도 응답 없음 — 업데이트 결과는 성공 그대로, KFTCTaxCAP이 종료되기 전까지 백그라운드로 다시 보냄(재시작하면 버려짐, 버전 {verCode})");
                    break;
            }
        }

        /// <summary>업데이트 창이 닫힐 때. ④ 재전송은 보관소가 들고 있어 멈추지 않는다(계약 C22 — 앱 종료 때 <see cref="ReaderFirmwareConfirmHolder.StopAll"/>). 여러 번 불러도 된다.</summary>
        public void Dispose()
        {
            ReaderFirmwareConfirmReporter? reporter = ConfirmReporter;
            if (reporter?.Completion is { IsCompleted: false })
                FileLogger.Info(LogCategory.Reader, $"{Tag} 업데이트 창 닫힘 — ④(버전 {reporter.TargetVerCode}) 재전송은 보관소에서 계속(KFTCTaxCAP 종료 전까지)");
        }

        // ------------------------------------------------------------------
        // 도우미
        // ------------------------------------------------------------------

        private bool TryProgram(ReaderFirmwareInfo info, out RtmsProgram? program, out string? error)
        {
            try
            {
                program = RtmsProgram.Reader(info.ModelCode);
                error = null;
                return true;
            }
            catch (ArgumentException ex)
            {
                program = null;
                error = $"모델코드 형식 오류 '{info.ModelCode}' — {ex.Message}";
                FileLogger.Error(LogCategory.Reader, $"{Tag} {error}");
                return false;
            }
        }

        /// <summary>
        /// ①② 실패(버전 조회) → 서버 오류. 서버가 응답했으면 코드·메시지, 연결 실패(시간 초과·연결 불가)면 <see cref="ReaderFirmwareUpdateOutcome.IsNetworkError"/>
        /// (화면은 "서버에 연결하지 못했습니다" — 계약 C29), 형식 오류면 코드 없음(화면은 "서버가 요청을 처리하지 못했습니다").
        /// </summary>
        private ReaderFirmwareUpdateOutcome ServerFailure(string api, RtmsOutcome outcome)
        {
            FileLogger.Warn(LogCategory.Reader, $"{Tag} {api} 실패 — {outcome.Kind} respCode={outcome.RespCode ?? "-"} {outcome.Detail ?? string.Empty}".TrimEnd());
            if (outcome.ServerAnswered)
                return ReaderFirmwareUpdateOutcome.ServerError(outcome.RespCode, outcome.RespMessage, $"{api} {outcome.Kind}");
            string detail = $"{api} {outcome.Kind} {outcome.Detail}".Trim();
            return IsNetworkFailure(outcome)
                ? ReaderFirmwareUpdateOutcome.NetworkFailure(ReaderFirmwareUpdateOutcomeKind.ServerError, detail)
                : ReaderFirmwareUpdateOutcome.ServerError(null, null, detail);
        }

        /// <summary>
        /// 업데이트 중 ①③ 실패 → 서버가 거절했으면 서버 오류(코드·메시지), 응답을 못 받았거나 형식 오류면 내려받기 실패. 그중 연결 실패(시간 초과·연결 불가)는
        /// <see cref="ReaderFirmwareUpdateOutcome.IsNetworkError"/>를 켠다(계약 C29).
        /// </summary>
        private ReaderFirmwareUpdateOutcome UpdateServerFailure(string api, RtmsOutcome outcome)
        {
            FileLogger.Warn(LogCategory.Reader, $"{Tag} {api} 실패 — {outcome.Kind} respCode={outcome.RespCode ?? "-"} {outcome.Detail ?? string.Empty}".TrimEnd());
            if (outcome.ServerAnswered)
                return ReaderFirmwareUpdateOutcome.ServerError(outcome.RespCode, outcome.RespMessage, $"{api} {outcome.Kind}");
            string detail = $"{api} {outcome.Kind} {outcome.Detail}".Trim();
            return IsNetworkFailure(outcome)
                ? ReaderFirmwareUpdateOutcome.NetworkFailure(ReaderFirmwareUpdateOutcomeKind.DownloadFailed, detail)
                : ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.DownloadFailed, detail);
        }

        /// <summary>연결 실패 = RTMS 시간 초과·네트워크 오류(앱 업데이트 창 <c>UpdateWindowViewModel.ApplyLoadFailure</c>와 같은 기준).</summary>
        private static bool IsNetworkFailure(RtmsOutcome outcome) =>
            outcome.Kind is RtmsOutcomeKind.Timeout or RtmsOutcomeKind.NetworkError;

        private ReaderFirmwareUpdateResult Fail(ReaderFirmwareUpdateOutcomeKind kind, string detail)
        {
            if (kind != ReaderFirmwareUpdateOutcomeKind.Cancelled)
                FileLogger.Warn(LogCategory.Reader, $"{Tag} {kind} — {detail}");
            return new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(kind, detail));
        }

        private static void ClearFirmware(byte[]? firmware)
        {
            if (firmware is not null)
                Array.Clear(firmware, 0, firmware.Length);
        }

        private static void RaiseAlert(string code)
        {
            try
            {
                FaultAlertJudge.OnCodeObserved(code, LogCategory.Reader, null);
            }
            catch
            {
                // OnCodeObserved는 던지지 않는다 — 이중 방어.
            }
        }

        /// <summary>호출한 스레드에서 바로 보고(<see cref="Progress{T}"/>는 동기화 문맥으로 넘겨 순서가 섞일 수 있다 — 화면 쪽 IProgress가 알아서 넘긴다).</summary>
        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;

            internal SyncProgress(Action<T> handler) => _handler = handler;

            public void Report(T value) => _handler(value);
        }
    }
}
