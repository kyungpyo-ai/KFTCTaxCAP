using System;
using System.Globalization;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using Microsoft.Win32;

namespace KFTCTaxCAP.Services.Update;

/// <summary>완료 보고 대기(<c>PENDING_VER</c>) 읽기 결과 상태.</summary>
internal enum PendingStatus
{
    /// <summary>값(또는 키)이 없음 — 보낼 완료 보고 없음.</summary>
    None,

    /// <summary>숫자 4자리 — <see cref="PendingRecord.VerCode"/>를 그대로 <c>RtmsClient</c>에 넘겨도 된다.</summary>
    Valid,

    /// <summary>값은 있는데 숫자 4자리가 아님(빈 문자열·<c>1.04</c>·문자열이 아닌 형식 등) — 호출자가 지우고 ERROR.</summary>
    Invalid,
}

/// <summary>
/// 업데이트를 시작한 경로(docs/app_update/development_plan.md 계약 C24, 2026-11-10 통신 PC 실기 개선) — 엔진이 대기 기록 때 <c>PENDING_TRIGGER</c>로
/// 남기고, 새 앱이 기동 때 읽어 결과 알림 모양(수동 → 알림창, 자동·없음 → 오른쪽 아래 카드)을 고른다.
/// </summary>
internal enum UpdateTrigger
{
    /// <summary>값 없음·알 수 없는 값(개발용 <c>--update-apply</c>, 이전 버전이 남긴 대기 등) — 지금처럼 카드.</summary>
    Unspecified,

    /// <summary>업데이트 창(홈 화면 "최신 버전 업데이트")에서 시작 — <c>manual</c>.</summary>
    Manual,

    /// <summary>기동 때 자동 업데이트 확인에서 시작 — <c>auto</c>.</summary>
    Auto,
}

/// <summary>완료 보고 대기 한 건(계약 C1 <c>PENDING_VER</c>·<c>PENDING_AT</c>).</summary>
internal sealed class PendingRecord
{
    internal PendingRecord(PendingStatus status, string? verCode, string? rawVer, string? rawAt)
    {
        Status = status;
        VerCode = verCode;
        RawVer = rawVer;
        RawAt = rawAt;
    }

    internal PendingStatus Status { get; }

    /// <summary>목표 버전 4자리. <see cref="PendingStatus.Valid"/>일 때만 null이 아니다.</summary>
    internal string? VerCode { get; }

    /// <summary><c>PENDING_VER</c> 원문(로그용, 정리됨). 값이 없으면 null.</summary>
    internal string? RawVer { get; }

    /// <summary><c>PENDING_AT</c> 원문(<c>yyyyMMddHHmmss</c> 기대, 로그용). 없으면 null.</summary>
    internal string? RawAt { get; }

    public override string ToString() =>
        $"{Status} PENDING_VER={(RawVer is null ? "-" : "\"" + RawVer + "\"")} PENDING_AT={RawAt ?? "-"}";
}

/// <summary>
/// 로딩창 exe가 남긴 설치 결과(계약 C1 <c>INSTALL_RESULT</c> = <c>&lt;목표 4자리&gt;|&lt;종료 코드 또는 TIMEOUT 또는 START_FAILED&gt;|&lt;yyyyMMddHHmmss&gt;|&lt;설치 로그 전체 경로&gt;</c>).
/// 형식이 틀리면 <see cref="IsWellFormed"/> = false이고 <see cref="Raw"/>만 로그에 쓴다.
/// </summary>
internal sealed class InstallResultRecord
{
    internal const string TimeoutCode = "TIMEOUT";
    internal const string StartFailedCode = "START_FAILED";

    /// <summary>4번째 칸 "설치 로그 경로를 정하지 못함"(계약 C1, CP1 L-1).</summary>
    internal const string NoLogPathMark = "-";

    private InstallResultRecord(string raw, bool wellFormed, string? targetVerCode, string? resultCode, string? timestamp, string? logPath)
    {
        Raw = raw;
        IsWellFormed = wellFormed;
        TargetVerCode = targetVerCode;
        ResultCode = resultCode;
        Timestamp = timestamp;
        LogPath = logPath;
    }

    /// <summary>원문(정리됨 — 제어 문자 공백, 길이 상한).</summary>
    internal string Raw { get; }

    internal bool IsWellFormed { get; }

    internal string? TargetVerCode { get; }

    /// <summary>설치 파일 종료 코드(정수 문자열) 또는 <see cref="TimeoutCode"/>/<see cref="StartFailedCode"/>.</summary>
    internal string? ResultCode { get; }

    internal string? Timestamp { get; }

    /// <summary>설치 로그 전체 경로. 4번째 칸이 <c>-</c>(정하지 못함)면 null.</summary>
    internal string? LogPath { get; }

    /// <summary>
    /// 설치 실패(종료 코드 ≠ 0 또는 <see cref="TimeoutCode"/>) — 로딩창 exe가 설치 로그 내용을 <c>Updater\KFTCUpdater{yyMMdd}.log</c>에 붙인 경우(계약 C3 4단계,
    /// CP1 M-1). <see cref="StartFailedCode"/>는 설치 로그가 없으므로 해당하지 않는다.
    /// </summary>
    internal bool IsInstallFailure =>
        IsWellFormed && (ResultCode == TimeoutCode || (ResultCode != StartFailedCode && ResultCode != "0"));

    /// <summary>
    /// 설치 실패면 "설치 로그 내용은 …KFTCUpdater{yyMMdd}.log에 있음" 안내(앞에 <c>. </c> 포함), 아니면 빈 문자열. <c>%TEMP%</c>의 설치 로그는 곧 정리되므로
    /// 로그 폴더의 updater 로그를 가리킨다(날짜는 기록 시각 기준).
    /// </summary>
    internal string UpdaterLogHint =>
        IsInstallFailure && Timestamp is { Length: >= 8 }
            ? $". 설치 로그 내용은 {System.IO.Path.Combine(LogPaths.UpdaterLogDirectory, LogPaths.UpdaterFileNamePrefix + Timestamp.Substring(2, 6) + ".log")}에 있음"
            : string.Empty;

    /// <summary>종료 코드가 정수 0 — 설치 파일이 성공으로 끝남(최종 판정은 새 앱의 자기 버전 = 목표, PRD §4.2 8단계).</summary>
    internal bool IsExitCodeZero => IsWellFormed && ResultCode == "0";

    /// <summary>계약 C1 형식 파싱. <paramref name="raw"/>가 null이면 null.</summary>
    internal static InstallResultRecord? Parse(string? raw)
    {
        if (raw is null)
            return null;

        string clean = RtmsLogText.Sanitize(raw, 600) ?? string.Empty;
        // 정확히 4칸(`|` 3개)일 때만 정상 — 5칸 이상은 형식 오류(CP2 L-1, 사용자 결정). 원문은 Raw로 로그에 남는다.
        string[] parts = raw.Split('|');
        if (parts.Length != 4)
            return new InstallResultRecord(clean, false, null, null, null, null);

        string target = parts[0];
        string code = parts[1];
        string timestamp = parts[2];
        string logPath = parts[3];

        bool ok = RtmsVersion.TryParseCode(target, out _)
                  && IsResultCode(code)
                  && DateTime.TryParseExact(timestamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                  && logPath.Length > 0 && logPath.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0;
        return ok
            ? new InstallResultRecord(clean, true, target, code, timestamp, logPath == NoLogPathMark ? null : logPath)
            : new InstallResultRecord(clean, false, null, null, null, null);
    }

    private static bool IsResultCode(string code)
    {
        if (code == TimeoutCode || code == StartFailedCode)
            return true;
        return int.TryParse(code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }

    public override string ToString() =>
        IsWellFormed
            ? $"목표 {TargetVerCode}, 결과 {ResultCode}, 시각 {Timestamp}, 설치 로그 {LogPath ?? "(경로 없음)"}"
            : $"형식 오류 원문 \"{Raw}\"";
}

/// <summary>
/// 완료 보고 대기·설치 결과 레지스트리 저장소(docs/app_update/development_plan.md 계약 C1, P47-1). 키 <c>HKCU\{키 경로}</c>, 값은 모두
/// <c>REG_SZ</c>.
/// <list type="bullet">
/// <item><c>PENDING_VER</c>·<c>PENDING_AT</c> — 앱(엔진)이 핸드오프 직전에 쓰고, 새 앱이 ④ 종료 때(또는 핸드오프 실패 때 앱이) 지운다.</item>
/// <item><c>INSTALL_RESULT</c> — 로딩창 exe가 쓰고 새 앱이 기동 때 로그로 옮긴 뒤 지운다. 이 앱의 운영 경로는 쓰지 않는다.</item>
/// <item><c>PENDING_TRIGGER</c>(계약 C24) — <c>manual</c>|<c>auto</c>. 엔진이 <c>PENDING_VER</c>와 함께 쓰고(경로를 모르면 지움), 새 앱이 기동 때
/// <c>INSTALL_RESULT</c>와 함께 읽고(④ 보고기 시작 전), 보고기가 <c>INSTALL_RESULT</c>와 함께 지운다. 대기 삭제·원복 때도 지운다.</item>
/// </list>
/// 키 경로는 생성자 인자(테스트는 별도 하위 키 — 실제 <c>UPDATE\RTMS_BASE_URL</c>을 건드리지 않게). 레지스트리 오류는 결과로 돌려주고
/// 던지지 않는다(읽기 오류는 <see cref="PendingStatus.None"/> + WARN).
/// </summary>
internal sealed class UpdatePendingStore
{
    /// <summary>운영 키(<c>HKCU</c> 기준). <c>RTMS_BASE_URL</c>(개발용)과 같은 키.</summary>
    internal const string DefaultKeyPath = @"Software\KFTC_VAN\KFTCTaxCAP\UPDATE";

    internal const string PendingVerValueName = "PENDING_VER";
    internal const string PendingAtValueName = "PENDING_AT";
    internal const string InstallResultValueName = "INSTALL_RESULT";
    internal const string PendingTriggerValueName = "PENDING_TRIGGER";

    /// <summary><c>PENDING_TRIGGER</c> 값(계약 C24).</summary>
    internal const string TriggerManualText = "manual";

    internal const string TriggerAutoText = "auto";

    internal const string TimestampFormat = "yyyyMMddHHmmss";

    internal UpdatePendingStore()
        : this(DefaultKeyPath)
    {
    }

    internal UpdatePendingStore(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
            throw new ArgumentException("키 경로가 비어 있음", nameof(keyPath));
        KeyPath = keyPath;
    }

    internal string KeyPath { get; }

    // ------------------------------------------------------------------
    // PENDING_VER / PENDING_AT
    // ------------------------------------------------------------------

    /// <summary>
    /// 완료 보고 대기 기록. <paramref name="verCode"/>는 숫자 4자리(아니면 <see cref="ArgumentException"/>). 레지스트리 오류면 false + <paramref name="error"/>.
    /// </summary>
    internal bool TryWritePending(string verCode, DateTime recordedAt, out string? error) =>
        TryWritePending(verCode, recordedAt, UpdateTrigger.Unspecified, out error);

    /// <summary>
    /// 완료 보고 대기 + 시작 경로(계약 C24) 기록. <paramref name="trigger"/>가 <see cref="UpdateTrigger.Unspecified"/>면 <c>PENDING_TRIGGER</c>를 지운다
    /// (지난 실행의 값이 남아 이번 결과 알림 모양을 바꾸지 않게).
    /// </summary>
    internal bool TryWritePending(string verCode, DateTime recordedAt, UpdateTrigger trigger, out string? error)
    {
        if (!RtmsVersion.TryParseCode(verCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{verCode}\"", nameof(verCode));
        error = null;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath)
                                    ?? throw new InvalidOperationException("키를 만들지 못함");
            key.SetValue(PendingVerValueName, verCode, RegistryValueKind.String);
            key.SetValue(PendingAtValueName, recordedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture), RegistryValueKind.String);
            string? triggerText = ToText(trigger);
            if (triggerText is null)
                key.DeleteValue(PendingTriggerValueName, throwOnMissingValue: false);
            else
                key.SetValue(PendingTriggerValueName, triggerText, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>완료 보고 대기 읽기. 숫자 4자리가 아니면 <see cref="PendingStatus.Invalid"/>(Phase 46 인계 주의 2 — 클라이언트에 넘기기 전 검증).</summary>
    internal PendingRecord ReadPending()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key is null)
                return new PendingRecord(PendingStatus.None, null, null, null);

            object? verValue = key.GetValue(PendingVerValueName);
            object? atValue = key.GetValue(PendingAtValueName);
            string? rawAt = atValue is null ? null : RtmsLogText.Sanitize(Convert.ToString(atValue, CultureInfo.InvariantCulture), 40);
            if (verValue is null)
                return new PendingRecord(PendingStatus.None, null, null, rawAt);

            string? text = verValue as string;
            string rawVer = RtmsLogText.Sanitize(text ?? $"({verValue.GetType().Name})", 40) ?? string.Empty;
            if (text is not null && RtmsVersion.TryParseCode(text, out _))
                return new PendingRecord(PendingStatus.Valid, text, rawVer, rawAt);
            return new PendingRecord(PendingStatus.Invalid, null, rawVer, rawAt);
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            FileLogger.Warn(LogCategory.Update, $"[완료 보고 대기] 읽기 실패 — 없음으로 처리: {ex.GetType().Name}: {ex.Message}");
            return new PendingRecord(PendingStatus.None, null, null, null);
        }
    }

    /// <summary><c>PENDING_VER</c>·<c>PENDING_AT</c>(+ <c>PENDING_TRIGGER</c>, 계약 C24) 삭제(없으면 그대로 성공).</summary>
    internal bool TryClearPending(out string? error) =>
        TryDeleteValues(out error, PendingVerValueName, PendingAtValueName, PendingTriggerValueName);

    /// <summary>
    /// 지금 값이 <paramref name="expectedVerCode"/>일 때만 지운다(그사이 다른 목표가 기록됐으면 그대로 둔다). 지웠거나 이미 없으면 true.
    /// </summary>
    internal bool TryClearPendingIf(string expectedVerCode, out string? error)
    {
        PendingRecord current = ReadPending();
        if (current.Status == PendingStatus.Valid && current.VerCode != expectedVerCode)
        {
            error = $"대기 값이 바뀜(지금 {current.VerCode}, 기대 {expectedVerCode}) — 지우지 않음";
            return false;
        }
        return TryClearPending(out error);
    }

    /// <summary>
    /// 이전 대기 값을 그대로 되돌린다(엔진이 덮어쓴 뒤 핸드오프가 실패했을 때 — 이전 버전의 ④ 재전송 근거를 잃지 않게).
    /// <paramref name="previous"/>가 <see cref="PendingStatus.None"/>이면 삭제와 같다.
    /// </summary>
    internal bool TryRestorePending(PendingRecord previous, out string? error)
    {
        if (previous.Status == PendingStatus.None || previous.RawVer is null)
            return TryClearPending(out error);
        error = null;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath)
                                    ?? throw new InvalidOperationException("키를 만들지 못함");
            key.SetValue(PendingVerValueName, previous.VerCode ?? previous.RawVer, RegistryValueKind.String);
            // 시작 경로는 이번(실패한) 실행 것이라 되돌릴 이전 값이 없다 — 이전 대기의 경로는 그 버전 기동 때 이미 소비됐다(계약 C24).
            key.DeleteValue(PendingTriggerValueName, throwOnMissingValue: false);
            if (previous.RawAt is null)
                key.DeleteValue(PendingAtValueName, throwOnMissingValue: false);
            else
                key.SetValue(PendingAtValueName, previous.RawAt, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    // ------------------------------------------------------------------
    // INSTALL_RESULT
    // ------------------------------------------------------------------

    /// <summary>설치 결과 읽기. 없으면 null, 형식이 틀리면 <see cref="InstallResultRecord.IsWellFormed"/> = false.</summary>
    internal InstallResultRecord? ReadInstallResult()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
            object? value = key?.GetValue(InstallResultValueName);
            if (value is null)
                return null;
            return InstallResultRecord.Parse(value as string ?? $"({value.GetType().Name})");
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            FileLogger.Warn(LogCategory.Update, $"[설치 결과] 읽기 실패 — 없음으로 처리: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    internal bool TryClearInstallResult(out string? error) => TryDeleteValues(out error, InstallResultValueName);

    /// <summary>④ 보고기가 설치 결과를 로그로 옮긴 뒤 — <c>INSTALL_RESULT</c>와 <c>PENDING_TRIGGER</c>를 함께 지운다(계약 C24).</summary>
    internal bool TryClearInstallResultAndTrigger(out string? error) =>
        TryDeleteValues(out error, InstallResultValueName, PendingTriggerValueName);

    // ------------------------------------------------------------------
    // PENDING_TRIGGER (계약 C24)
    // ------------------------------------------------------------------

    /// <summary>
    /// 시작 경로 읽기. 없음·알 수 없는 값·문자열이 아닌 형식·읽기 오류는 <see cref="UpdateTrigger.Unspecified"/>(지금처럼 카드).
    /// <paramref name="raw"/>는 로그용 원문(정리됨, 값이 없으면 null).
    /// </summary>
    internal UpdateTrigger ReadTrigger(out string? raw)
    {
        raw = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
            object? value = key?.GetValue(PendingTriggerValueName);
            if (value is null)
                return UpdateTrigger.Unspecified;
            string? text = value as string;
            raw = RtmsLogText.Sanitize(text ?? $"({value.GetType().Name})", 40);
            return ParseTrigger(text);
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            FileLogger.Warn(LogCategory.Update, $"[업데이트 시작 경로] 읽기 실패 — 값 없음으로 처리: {ex.GetType().Name}: {ex.Message}");
            return UpdateTrigger.Unspecified;
        }
    }

    /// <summary><c>manual</c>/<c>auto</c>(정확히 일치) → 해당 값, 그 밖 → <see cref="UpdateTrigger.Unspecified"/>.</summary>
    internal static UpdateTrigger ParseTrigger(string? text) =>
        text switch
        {
            TriggerManualText => UpdateTrigger.Manual,
            TriggerAutoText => UpdateTrigger.Auto,
            _ => UpdateTrigger.Unspecified,
        };

    /// <summary>레지스트리에 쓸 값. <see cref="UpdateTrigger.Unspecified"/>면 null(값을 지움).</summary>
    internal static string? ToText(UpdateTrigger trigger) =>
        trigger switch
        {
            UpdateTrigger.Manual => TriggerManualText,
            UpdateTrigger.Auto => TriggerAutoText,
            _ => null,
        };

    /// <summary>시작 경로 원문 기록 — <b>하네스·자체 검사 전용</b>(알 수 없는 값 처리 확인용).</summary>
    internal bool TryWriteTriggerRaw(string raw, out string? error)
    {
        error = null;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath)
                                    ?? throw new InvalidOperationException("키를 만들지 못함");
            key.SetValue(PendingTriggerValueName, raw, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 설치 결과 원문 기록 — <b>하네스·자체 검사 전용</b>(운영에서는 로딩창 exe만 쓴다, 계약 C1).
    /// </summary>
    internal bool TryWriteInstallResultRaw(string raw, out string? error)
    {
        error = null;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath)
                                    ?? throw new InvalidOperationException("키를 만들지 못함");
            key.SetValue(InstallResultValueName, raw, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    // ------------------------------------------------------------------

    private bool TryDeleteValues(out string? error, params string[] names)
    {
        error = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (key is null)
                return true;
            foreach (string name in names)
                key.DeleteValue(name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (IsRegistryException(ex))
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static bool IsRegistryException(Exception ex) =>
        ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is System.IO.IOException
        || ex is InvalidOperationException || ex is ArgumentException;
}
