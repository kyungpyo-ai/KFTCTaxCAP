using System;
using System.Text.RegularExpressions;
using System.Threading;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// 새 앱 → 로딩창 exe "화면 준비됨" 신호(7차 Phase 49 P49-2, docs/app_update/development_plan.md 계약 C13 새 앱 쪽). WPF를 참조하지 않는다.
/// 로딩창 exe가 앱을 다시 실행할 때 환경 변수 <see cref="EnvironmentVariableName"/>에 이벤트 이름을 넣고, 새 앱은 화면이 실제로 준비된 뒤
/// (홈 창 <c>ContentRendered</c> / 트레이 아이콘 준비 뒤) 그 이벤트를 열어 Set한다. 진단 인자가 아니므로 배포본도 읽는다.
/// 값이 정해진 형식(<c>Local\KFTCTaxCAP_AppReady_&lt;숫자&gt;</c>)이 아니면 무시한다 — 다른 이름의 이벤트를 건드리지 않게.
/// </summary>
internal static class AppReadySignal
{
    internal const string EnvironmentVariableName = "KFTCTAXCAP_APP_READY_EVENT";

    private static readonly Regex NamePattern = new(@"^Local\\KFTCTaxCAP_AppReady_[0-9]{1,10}$", RegexOptions.CultureInvariant);

    /// <summary>형식 검사(하네스용으로도 노출).</summary>
    internal static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    /// <summary>
    /// 기동 직후 한 번 — 환경 변수를 읽고 <b>이 프로세스 환경에서 곧바로 지운다</b>(이 앱이 나중에 띄우는 프로세스 — 다음 업데이트의 로딩창 exe 등 — 가 물려받지 않게).
    /// 값이 없으면 null(로그 없음), 형식이 틀리면 WARN 후 null.
    /// </summary>
    internal static string? TakeFromEnvironment()
    {
        string? value;
        try
        {
            value = Environment.GetEnvironmentVariable(EnvironmentVariableName);
            if (value is null)
                return null;
            Environment.SetEnvironmentVariable(EnvironmentVariableName, null);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException || ex is ArgumentException)
        {
            FileLogger.Warn(LogCategory.Update, $"[화면 준비 신호] 환경 변수 읽기 실패(무시): {ex.GetType().Name}: {ex.Message}");
            return null;
        }

        if (!IsValidName(value))
        {
            FileLogger.Warn(LogCategory.Update,
                $"[화면 준비 신호] {EnvironmentVariableName} 값이 형식 밖이라 무시: \"{RtmsLogTextSafe(value)}\"");
            return null;
        }

        FileLogger.Info(LogCategory.Update, $"[화면 준비 신호] 로딩창 exe가 넘긴 이벤트 {value} — 환경 변수는 지움, 화면 준비 뒤 Set");
        return value;
    }

    /// <summary>이벤트를 열어 Set. 못 열면 WARN만(로딩창 exe는 Mutex 대체 경로로 닫힌다). 던지지 않는다.</summary>
    internal static bool Signal(string name, string when)
    {
        if (!IsValidName(name))
            return false;
        try
        {
            using EventWaitHandle handle = EventWaitHandle.OpenExisting(name);
            handle.Set();
            FileLogger.Info(LogCategory.Update, $"[화면 준비 신호] {name} Set — {when}");
            return true;
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Update, $"[화면 준비 신호] {name}을 열지 못함(무시 — 로딩창 exe는 대체 경로로 닫힘): {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static string RtmsLogTextSafe(string value) =>
        Protocol.Rtms.RtmsLogText.Sanitize(value, 80) ?? string.Empty;
}
