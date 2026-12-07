using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 60 P60-1(docs/operations/development_plan.md, PRD §8.2) — 최근 자동 재시작 이력. 환경 변수
/// <see cref="EnvironmentVariableName"/>로 감시 프로세스 → 다시 켜는 앱 → 그 앱의 감시 프로세스로 전달된다(파일 없음).
///
/// 형식(착수 전 확정 #4 + P60-1 세부): <c>v1;exit=C0000005;at=20261207T011500Z,20261207T011812Z</c>
/// - <c>;</c>로 나눈 첫 토큰이 정확히 <c>v1</c>(대소문자 무시).
/// - <c>exit=&lt;16진 8자리&gt;</c>(대소문자 무시, 생략 가능) — 직전 종료 코드(감시→앱일 때만).
/// - <c>at=&lt;yyyyMMddTHHmmssZ 목록, 쉼표 구분&gt;</c>(생략·빈 값 가능) — 최근 재시작 시각(UTC).
/// - 키 이름도 대소문자 무시. 모르는 키·빈 토큰은 무시. <c>exit=</c>(빈 값)·<c>at=A,</c>(빈 항목)·같은 키 두 번은 형식 오류.
/// - 하나라도 형식에 안 맞으면 <b>전체를 없는 것</b>으로 본다(<see cref="Empty"/> — 종료 코드 없음·이력 0).
///
/// 순수 로직(WPF·프로세스 API 미참조). 어떤 메서드도 예외를 밖으로 던지지 않는다. 불변 객체.
/// </summary>
internal sealed class RestartHistory
{
    /// <summary>이력을 실어 나르는 환경 변수 이름(PRD §8.2).</summary>
    public const string EnvironmentVariableName = "KFTCTAXCAP_RESTART_HISTORY";

    /// <summary><c>at</c> 항목 시각 형식(UTC, 초 단위).</summary>
    public const string TimeFormat = "yyyyMMdd'T'HHmmss'Z'";

    private const string Version1 = "v1";
    private const string KeyExit = "exit";
    private const string KeyAt = "at";

    /// <summary>없음(변수 없음·형식 오류). <see cref="IsValid"/>는 false.</summary>
    public static RestartHistory Empty { get; } = new(false, null, Array.Empty<DateTime>());

    private RestartHistory(bool isValid, uint? lastExitCode, IReadOnlyList<DateTime> timesUtc)
    {
        IsValid = isValid;
        LastExitCode = lastExitCode;
        TimesUtc = timesUtc;
    }

    /// <summary>환경 변수 값이 형식에 맞았거나(<see cref="Parse"/>) 코드로 만든 이력이면 true. 없음·형식 오류는 false.</summary>
    public bool IsValid { get; }

    /// <summary>직전 종료 코드(부호 없는 값). 생략·형식 오류면 null.</summary>
    public uint? LastExitCode { get; }

    /// <summary>재시작 시각 목록(UTC, <see cref="DateTimeKind.Utc"/>, 초 단위). 정리 전 값일 수 있다.</summary>
    public IReadOnlyList<DateTime> TimesUtc { get; }

    /// <summary>종료 코드·시각으로 이력을 만든다(<see cref="IsValid"/> = true). 시각은 UTC로 바꾸고 초 단위로 자른다.</summary>
    public static RestartHistory Create(uint? lastExitCode, IEnumerable<DateTime>? timesUtc)
    {
        try
        {
            List<DateTime> list = (timesUtc ?? Array.Empty<DateTime>()).Select(NormalizeUtc).ToList();
            return new RestartHistory(true, lastExitCode, list.AsReadOnly());
        }
        catch (Exception)
        {
            return new RestartHistory(true, lastExitCode, Array.Empty<DateTime>());
        }
    }

    /// <summary>환경 변수 값을 읽는다. null·빈 문자열·형식 오류는 <see cref="Empty"/>. 절대 던지지 않는다.</summary>
    public static RestartHistory Parse(string? env)
    {
        try
        {
            if (env is null)
                return Empty;

            string[] tokens = env.Trim().Split(';');
            if (tokens.Length == 0 || !string.Equals(tokens[0], Version1, StringComparison.OrdinalIgnoreCase))
                return Empty;

            uint? exit = null;
            bool seenExit = false;
            List<DateTime>? times = null;

            for (int i = 1; i < tokens.Length; i++)
            {
                string token = tokens[i];
                if (token.Length == 0)
                    continue;

                int eq = token.IndexOf('=');
                string key = eq < 0 ? token : token.Substring(0, eq);
                string? value = eq < 0 ? null : token.Substring(eq + 1);

                if (string.Equals(key, KeyExit, StringComparison.OrdinalIgnoreCase))
                {
                    if (seenExit || value is null || !TryParseExitCode(value, out uint code))
                        return Empty;
                    exit = code;
                    seenExit = true;
                }
                else if (string.Equals(key, KeyAt, StringComparison.OrdinalIgnoreCase))
                {
                    if (times is not null || value is null || !TryParseTimes(value, out List<DateTime> parsed))
                        return Empty;
                    times = parsed;
                }
                // 모르는 키는 무시(앞으로 키 추가 대비).
            }

            return new RestartHistory(true, exit, (times ?? new List<DateTime>()).AsReadOnly());
        }
        catch (Exception)
        {
            return Empty;
        }
    }

    /// <summary>
    /// 환경 변수 값을 만든다. <paramref name="exitCode"/>가 null이면 <c>exit</c>를 생략, 있으면 대문자 8자리.
    /// <c>at</c>는 항상 쓴다(빈 목록이면 <c>at=</c>). 시각은 UTC로 바꿔 초 단위로 쓴다.
    /// </summary>
    public static string Format(uint? exitCode, IEnumerable<DateTime>? timesUtc)
    {
        try
        {
            string at = string.Join(",", (timesUtc ?? Array.Empty<DateTime>())
                .Select(t => NormalizeUtc(t).ToString(TimeFormat, CultureInfo.InvariantCulture)));
            return Version1
                   + (exitCode is uint code ? ";" + KeyExit + "=" + code.ToString("X8", CultureInfo.InvariantCulture) : string.Empty)
                   + ";" + KeyAt + "=" + at;
        }
        catch (Exception)
        {
            return Version1 + ";" + KeyAt + "=";
        }
    }

    /// <summary>이 이력을 환경 변수 값으로(<see cref="LastExitCode"/> 포함).</summary>
    public string Format() => Format(LastExitCode, TimesUtc);

    /// <summary>
    /// 10분 창(<see cref="AutoRestartPolicy.Window"/>) 밖 항목을 버린 새 이력. 남는 조건: <c>t &lt;= now</c> 그리고 <c>now - t &lt; 10분</c>
    /// (정확히 10분 전은 버림, 판정 시각과 같은 시각은 남음, 미래 시각은 버림 — 시계가 뒤로 간 경우). 종료 코드·<see cref="IsValid"/>는 그대로.
    /// </summary>
    public RestartHistory Prune(DateTime nowUtc)
    {
        try
        {
            DateTime now = NormalizeUtcKeepTicks(nowUtc);
            List<DateTime> kept = TimesUtc.Where(t => t <= now && now - t < AutoRestartPolicy.Window).ToList();
            return new RestartHistory(IsValid, LastExitCode, kept.AsReadOnly());
        }
        catch (Exception)
        {
            return new RestartHistory(IsValid, LastExitCode, Array.Empty<DateTime>());
        }
    }

    /// <summary>
    /// 종료 코드를 뺀 이력(앱 → 자기 감시 프로세스로 넘길 때 — <c>exit</c>는 감시→앱일 때만 싣는다).
    /// 이력이 없음(<see cref="IsValid"/> false)이면 그대로 <see cref="Empty"/>.
    /// </summary>
    public RestartHistory WithoutExitCode() => IsValid ? new RestartHistory(true, null, TimesUtc) : Empty;

    /// <summary>시각 목록 끝에 하나를 더한 새 이력(종료 코드는 인자로 바꾼다).</summary>
    public RestartHistory Append(DateTime nowUtc, uint? lastExitCode)
    {
        try
        {
            List<DateTime> list = TimesUtc.ToList();
            list.Add(NormalizeUtc(nowUtc));
            return new RestartHistory(true, lastExitCode, list.AsReadOnly());
        }
        catch (Exception)
        {
            return new RestartHistory(true, lastExitCode, TimesUtc);
        }
    }

    public override string ToString() => IsValid ? Format() : "(없음)";

    private static bool TryParseExitCode(string value, out uint code)
    {
        code = 0;
        if (value.Length != 8)
            return false;
        foreach (char c in value)
        {
            bool hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
            if (!hex)
                return false;
        }
        return uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code);
    }

    private static bool TryParseTimes(string value, out List<DateTime> times)
    {
        times = new List<DateTime>();
        if (value.Length == 0)
            return true; // at= 빈 값 — 이력 0개(유효)

        foreach (string item in value.Split(','))
        {
            if (item.Length != 16) // yyyyMMddTHHmmssZ
                return false;
            if (!DateTime.TryParseExact(item, TimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime t))
                return false;
            times.Add(DateTime.SpecifyKind(t, DateTimeKind.Utc));
        }
        return true;
    }

    /// <summary>UTC로 바꾸고 초 단위로 자른다(Unspecified는 UTC로 본다).</summary>
    private static DateTime NormalizeUtc(DateTime value)
    {
        DateTime utc = NormalizeUtcKeepTicks(value);
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    internal static DateTime NormalizeUtcKeepTicks(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}

/// <summary>감시 프로세스가 앱 종료 뒤 내린 결정(<see cref="AutoRestartPolicy.Decide(int, uint?, AbnormalExitMarker?, RestartHistory?, DateTime)"/>).</summary>
internal sealed class AutoRestartDecision
{
    internal AutoRestartDecision(AutoRestartDecisionKind kind, string reason, uint? exitCode, RestartHistory prunedHistory, RestartHistory? newHistory)
    {
        Kind = kind;
        Reason = reason;
        ExitCode = exitCode;
        PrunedHistory = prunedHistory;
        NewHistory = newHistory;
    }

    /// <summary>결정 종류(규칙 1~7).</summary>
    public AutoRestartDecisionKind Kind { get; }

    /// <summary>로그용 사유(한국어 한 줄). 로그를 쓸지·레벨은 호출부가 <see cref="Kind"/>로 정한다(규칙 1 <c>ERROR</c>, 규칙 6 <c>S14</c> <c>ALERT</c>).</summary>
    public string Reason { get; }

    /// <summary>판정에 쓴 종료 코드.</summary>
    public uint? ExitCode { get; }

    /// <summary>10분 창으로 정리한 입력 이력(종료 코드는 입력 그대로). 반복 제한 로그의 횟수 표시용.</summary>
    public RestartHistory PrunedHistory { get; }

    /// <summary>
    /// <see cref="AutoRestartDecisionKind.Restart"/>일 때만 — 다시 켜는 앱에 넘길 새 이력(정리한 이력 + 현재 시각,
    /// <see cref="RestartHistory.LastExitCode"/> = 이번 종료 코드). <c>NewHistory.Format()</c>이 그대로 환경 변수 값이다. 그 밖에는 null.
    /// </summary>
    public RestartHistory? NewHistory { get; }

    /// <summary>다시 켜는 결정인가.</summary>
    public bool IsRestart => Kind == AutoRestartDecisionKind.Restart;

    public override string ToString() => $"{Kind}: {Reason}";
}

/// <summary>
/// Phase 60 P60-1(docs/operations/development_plan.md, PRD §8.1) — 앱이 끝난 뒤 다시 켤지 판정. 순수 로직(WPF·프로세스 API 미참조),
/// 예외를 밖으로 던지지 않는다. 호출부(감시 프로세스, P60-2)는 3초 대기 뒤 표시 파일을 <b>다시 읽어</b> 한 번 더 부르고, 두 번 다
/// <see cref="AutoRestartDecisionKind.Restart"/>일 때만 켠다.
///
/// 규칙(위에서부터 먼저 맞는 것 하나):
/// 1. 종료 코드 모름 → <see cref="AutoRestartDecisionKind.SkipExitCodeUnknown"/>
/// 2. 표시 파일 없음 → <see cref="AutoRestartDecisionKind.SkipNoMarker"/>
/// 3. 표시 파일 깨짐·pid 다름 → <see cref="AutoRestartDecisionKind.SkipMarkerMismatch"/>
/// 4. <c>session-ending</c> → <see cref="AutoRestartDecisionKind.SkipSessionEnding"/>
/// 5. 일부러 끈 종료 코드(정확히 <c>0</c>·<c>1</c>·<c>0xFFFFFFFF</c> — 블랙리스트, 2026-12-07 사용자 확정) → <see cref="AutoRestartDecisionKind.SkipNotCrash"/>.
///    그 밖의 종료 코드(<c>c0000005</c>·<c>80131623</c>·DLL <c>exit(3)</c> 등)는 모두 켜는 쪽.
/// 6. 정리한 이력 ≥ 3 → <see cref="AutoRestartDecisionKind.StopLimitReached"/> — 3번째 재시작까지 하고 4번째 비정상 종료에서 멈춘다
/// 7. 그 밖 → <see cref="AutoRestartDecisionKind.Restart"/>
/// </summary>
internal static class AutoRestartPolicy
{
    /// <summary>반복 제한 창(PRD §8.1 "10분에 3회").</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>창 안 최대 재시작 횟수.</summary>
    public const int Limit = 3;

    /// <summary>
    /// 일부러 끈 것으로 보는 종료 코드(PRD §8.1 블랙리스트) — <c>0</c>(정상), <c>1</c>(작업 관리자·<c>taskkill /f</c>),
    /// <c>0xFFFFFFFF</c>(<c>Stop-Process</c>·.NET <c>Process.Kill</c>). 이 셋 말고는 모두 다시 켠다.
    /// </summary>
    public static readonly IReadOnlyList<uint> DeliberateExitCodes = new uint[] { 0u, 1u, 0xFFFFFFFFu };

    /// <summary>앱 종료 뒤 재확인 전 대기(PRD §8.1 — 호출부가 쓴다).</summary>
    public static readonly TimeSpan RecheckDelay = TimeSpan.FromSeconds(3);

    /// <summary>일부러 끈 종료 코드(<see cref="DeliberateExitCodes"/> — 정확히 <c>0</c>·<c>1</c>·<c>0xFFFFFFFF</c>)인가. 부호 없는 값으로 정확히 비교.</summary>
    public static bool IsDeliberateExitCode(uint exitCode) => exitCode == 0u || exitCode == 1u || exitCode == 0xFFFFFFFFu;

    /// <summary>로그용 종료 코드 표기(<c>0x80131623</c>, 모름이면 <c>(모름)</c>).</summary>
    public static string FormatExitCode(uint? exitCode) =>
        exitCode is uint c ? "0x" + c.ToString("X8", CultureInfo.InvariantCulture) : "(모름)";

    /// <summary>표시 파일 원문으로 판정. <paramref name="markerText"/> null = 파일 없음(그 밖은 <see cref="AbnormalExitMarker.Parse"/>).</summary>
    public static AutoRestartDecision Decide(int targetPid, uint? exitCode, string? markerText, RestartHistory? history, DateTime nowUtc)
    {
        AbnormalExitMarker? marker;
        try
        {
            marker = markerText is null ? null : AbnormalExitMarker.Parse(markerText);
        }
        catch (Exception ex)
        {
            return Failed(exitCode, ex);
        }
        return Decide(targetPid, exitCode, marker, history, nowUtc);
    }

    /// <summary>읽은 표시 파일로 판정(<see cref="AbnormalExitMarkerFile.ReadPrevious"/> 결과를 그대로 넣는다 — null = 파일 없음).</summary>
    public static AutoRestartDecision Decide(int targetPid, uint? exitCode, AbnormalExitMarker? marker, RestartHistory? history, DateTime nowUtc)
    {
        try
        {
            DateTime now = RestartHistory.NormalizeUtcKeepTicks(nowUtc);
            RestartHistory pruned = (history ?? RestartHistory.Empty).Prune(now);
            string pidText = targetPid.ToString(CultureInfo.InvariantCulture);
            string codeText = FormatExitCode(exitCode);

            // 1. 종료 코드 모름
            if (exitCode is not uint code)
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipExitCodeUnknown,
                    $"감시 시작 전 종료 — 대상 pid {pidText}의 종료 코드를 알 수 없어 다시 켜지 않음", exitCode, pruned, null);

            // 2. 표시 파일 없음 — 정상 종료
            if (marker is null)
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipNoMarker,
                    $"표시 파일 없음(정상 종료) — 종료 코드 {codeText}, 다시 켜지 않음", exitCode, pruned, null);

            // 3. 표시 파일 깨짐·다른 pid
            if (marker.IsMalformed)
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipMarkerMismatch,
                    $"표시 파일 형식 오류({marker.MalformedReason}) — 다른 실행의 것으로 보고 다시 켜지 않음", exitCode, pruned, null);
            if (marker.ProcessId != targetPid)
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipMarkerMismatch,
                    $"표시 파일 pid {marker.ProcessId.ToString(CultureInfo.InvariantCulture)} ≠ 감시 대상 pid {pidText} — 다른 실행의 것, 다시 켜지 않음", exitCode, pruned, null);

            // 4. Windows 종료·로그오프
            if (marker.State == AbnormalExitMarkerState.SessionEnding)
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipSessionEnding,
                    $"표시 파일 상태 session-ending(Windows 종료·로그오프) — 종료 코드 {codeText}, 다시 켜지 않음", exitCode, pruned, null);

            // 5. 일부러 끈 종료 코드(0·1·0xFFFFFFFF) — 블랙리스트
            if (IsDeliberateExitCode(code))
                return new AutoRestartDecision(AutoRestartDecisionKind.SkipNotCrash,
                    $"일부러 끈 종료 코드(0/1/0xFFFFFFFF) {codeText} — 다시 켜지 않음", exitCode, pruned, null);

            string countText = pruned.TimesUtc.Count.ToString(CultureInfo.InvariantCulture);
            string limitText = Limit.ToString(CultureInfo.InvariantCulture);

            // 6. 반복 제한
            if (pruned.TimesUtc.Count >= Limit)
                return new AutoRestartDecision(AutoRestartDecisionKind.StopLimitReached,
                    $"자동 재시작 중단 — 10분에 {limitText}회 넘게 비정상 종료(최근 10분 재시작 {countText}회, 이번 종료 코드 {codeText})", exitCode, pruned, null);

            // 7. 다시 켬
            RestartHistory next = pruned.Append(now, code);
            string nextCount = next.TimesUtc.Count.ToString(CultureInfo.InvariantCulture);
            return new AutoRestartDecision(AutoRestartDecisionKind.Restart,
                $"비정상 종료(종료 코드 {codeText}) — 자동 재시작(최근 10분 {nextCount}/{limitText}회)", exitCode, pruned, next);
        }
        catch (Exception ex)
        {
            return Failed(exitCode, ex);
        }
    }

    // 판정 중 예외(실제로는 나지 않아야 함) — 다시 켜지 않는 쪽으로. 계약 열거형에 별도 값이 없어 규칙 1(ERROR 로그 대상)로 돌려준다.
    private static AutoRestartDecision Failed(uint? exitCode, Exception ex)
    {
        string reason;
        try
        {
            reason = $"판정 중 예외로 다시 켜지 않음 — {ex.GetType().Name}: {ex.Message}";
        }
        catch (Exception)
        {
            reason = "판정 중 예외로 다시 켜지 않음";
        }
        return new AutoRestartDecision(AutoRestartDecisionKind.SkipExitCodeUnknown, reason, exitCode, RestartHistory.Empty, null);
    }
}
