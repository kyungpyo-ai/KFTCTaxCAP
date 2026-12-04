using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>표시 파일의 상태 값(PRD §7.4.1).</summary>
internal enum AbnormalExitMarkerState
{
    /// <summary><c>state=run</c> — 실행 중.</summary>
    Run,

    /// <summary><c>state=session-ending</c> — Windows 종료·로그오프가 시작됨.</summary>
    SessionEnding,
}

/// <summary>
/// Phase 59 P59-1(docs/operations/development_plan.md, PRD §7.4.1) — 실행 중 표시 파일 한 줄
/// <c>pid=&lt;10진&gt;;start=&lt;로컬 yyyy-MM-ddTHH:mm:ss&gt;;ver=&lt;버전&gt;;state=run|session-ending</c>을 읽은 값.
/// 깨진 내용도 예외 없이 <see cref="IsMalformed"/>로 돌려준다(판정은 "원인 기록 없음" 쪽으로 진행).
/// </summary>
internal sealed class AbnormalExitMarker
{
    /// <summary>기동 시각 형식(로컬, 초 단위).</summary>
    public const string StartFormat = "yyyy-MM-ddTHH:mm:ss";

    private const string StateRun = "run";
    private const string StateSessionEnding = "session-ending";

    private AbnormalExitMarker(string raw, bool isMalformed, string? malformedReason, int processId, DateTime startLocal, string version, AbnormalExitMarkerState state)
    {
        Raw = raw;
        IsMalformed = isMalformed;
        MalformedReason = malformedReason;
        ProcessId = processId;
        StartLocal = startLocal;
        Version = version;
        State = state;
    }

    /// <summary>파일 원문(앞뒤 공백 제거 전).</summary>
    public string Raw { get; }

    /// <summary><c>pid</c>·<c>start</c>를 읽지 못했으면 <see langword="true"/>. 이때 나머지 값은 의미 없다.</summary>
    public bool IsMalformed { get; }

    /// <summary>형식 오류 사유(정상이면 <see langword="null"/>).</summary>
    public string? MalformedReason { get; }

    /// <summary>이전 실행의 프로세스 ID(10진).</summary>
    public int ProcessId { get; }

    /// <summary>이전 실행의 기동 시각(로컬, 초 단위 절사).</summary>
    public DateTime StartLocal { get; }

    /// <summary>이전 실행의 앱 버전(없으면 빈 문자열).</summary>
    public string Version { get; }

    /// <summary>이전 실행의 상태(<c>state</c>가 없거나 모르는 값이면 <see cref="AbnormalExitMarkerState.Run"/>).</summary>
    public AbnormalExitMarkerState State { get; }

    /// <summary>
    /// 표시 파일 내용을 읽는다. 절대 던지지 않는다. <c>pid</c>(양의 10진 정수)와 <c>start</c>(<see cref="StartFormat"/>)가
    /// 둘 다 있어야 정상이다. <c>ver</c>는 없어도 되고, <c>state</c>는 없거나 모르는 값이면 <c>run</c>으로 본다.
    /// </summary>
    public static AbnormalExitMarker Parse(string? raw)
    {
        string text = raw ?? string.Empty;
        try
        {
            int? pid = null;
            DateTime? start = null;
            string version = string.Empty;
            AbnormalExitMarkerState state = AbnormalExitMarkerState.Run;

            foreach (string part in text.Trim().Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0)
                    continue;

                string key = part.Substring(0, eq).Trim();
                string value = part.Substring(eq + 1).Trim();

                if (string.Equals(key, "pid", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p > 0)
                        pid = p;
                }
                else if (string.Equals(key, "start", StringComparison.OrdinalIgnoreCase))
                {
                    if (DateTime.TryParseExact(value, StartFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime s))
                        start = DateTime.SpecifyKind(s, DateTimeKind.Local);
                }
                else if (string.Equals(key, "ver", StringComparison.OrdinalIgnoreCase))
                {
                    version = value;
                }
                else if (string.Equals(key, "state", StringComparison.OrdinalIgnoreCase))
                {
                    state = string.Equals(value, StateSessionEnding, StringComparison.OrdinalIgnoreCase)
                        ? AbnormalExitMarkerState.SessionEnding
                        : AbnormalExitMarkerState.Run;
                }
            }

            if (pid is null || start is null)
            {
                string reason = pid is null && start is null ? "pid·start 없음"
                    : pid is null ? "pid 없음"
                    : "start 없음";
                return Malformed(text, reason);
            }

            return new AbnormalExitMarker(text, false, null, pid.Value, start.Value, version, state);
        }
        catch (Exception ex)
        {
            return Malformed(text, ex.GetType().Name);
        }
    }

    /// <summary>표시 파일 한 줄을 만든다(시각은 초 단위, 버전의 <c>;</c>·줄바꿈은 <c>_</c>로 바꾼다).</summary>
    public static string Format(int processId, DateTime startLocal, string version, AbnormalExitMarkerState state)
    {
        string safeVersion = (version ?? string.Empty).Replace(';', '_').Replace('\r', '_').Replace('\n', '_');
        return "pid=" + processId.ToString(CultureInfo.InvariantCulture)
               + ";start=" + startLocal.ToString(StartFormat, CultureInfo.InvariantCulture)
               + ";ver=" + safeVersion
               + ";state=" + (state == AbnormalExitMarkerState.SessionEnding ? StateSessionEnding : StateRun);
    }

    /// <summary>로그용 짧은 설명(원문 그대로 포함).</summary>
    public override string ToString() =>
        IsMalformed
            ? $"표시 파일 형식 오류({MalformedReason}) 원문=\"{Raw.Trim()}\""
            : $"이전 실행 pid={ProcessId.ToString(CultureInfo.InvariantCulture)}, 기동 {StartLocal.ToString(StartFormat, CultureInfo.InvariantCulture)}, " +
              $"버전 {(Version.Length > 0 ? Version : "(없음)")}, 상태 {(State == AbnormalExitMarkerState.SessionEnding ? StateSessionEnding : StateRun)}";

    private static AbnormalExitMarker Malformed(string raw, string reason) =>
        new(raw, true, reason, 0, default, string.Empty, AbnormalExitMarkerState.Run);
}

/// <summary>
/// Phase 59 P59-1 — 실행 중 표시 파일(<c>C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP.running</c>)의 읽기·쓰기·삭제.
/// <b>모든 메서드는 예외를 밖으로 던지지 않는다</b> — 실패하면 <c>WARN</c> 한 줄(코드 없음)을 남기고 <see langword="false"/>/<see langword="null"/>을
/// 돌려준다(PRD §7.4.1 — 진단 장치 때문에 앱이 멈추면 안 된다).
///
/// 순서 규칙(development_plan "실수가 나기 쉬운 곳" ①): 호출부는 <see cref="ReadPrevious"/>로 이전 내용을 먼저 읽어 메모리에 보관한 뒤
/// <see cref="WriteCurrent"/>로 덮어쓴다. 이 클래스는 WPF에 의존하지 않는다.
/// </summary>
internal sealed class AbnormalExitMarkerFile
{
    /// <summary>표시 파일 이름(로그 폴더 바로 아래). 확장자가 <c>.log</c>가 아니라 90일 정리 대상이 아니다.</summary>
    public const string FileName = "KFTCTaxCAP.running";

    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private int _currentPid;
    private DateTime _currentStartLocal;
    private string _currentVersion = string.Empty;
    private bool _hasCurrent;

    /// <param name="path">표시 파일 경로. <see langword="null"/>이면 실제 경로(<see cref="DefaultPath"/>) — 자가검사는 임시 폴더 경로를 넣는다.</param>
    public AbnormalExitMarkerFile(string? path = null)
    {
        Path = path ?? DefaultPath;
    }

    /// <summary>실제 표시 파일 경로.</summary>
    public static string DefaultPath => System.IO.Path.Combine(LogPaths.LogDirectory, FileName);

    /// <summary>이 인스턴스가 다루는 표시 파일 경로.</summary>
    public string Path { get; }

    /// <summary>이전 실행이 남긴 표시 파일을 읽는다. 파일이 없거나 읽기에 실패하면 <see langword="null"/>. 깨진 내용은 <see cref="AbnormalExitMarker.IsMalformed"/>.</summary>
    public AbnormalExitMarker? ReadPrevious()
    {
        try
        {
            if (!File.Exists(Path))
                return null;

            string raw = File.ReadAllText(Path, FileEncoding);
            return AbnormalExitMarker.Parse(raw);
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 표시 파일 읽기 실패 — {ex.GetType().Name}: {ex.Message} ({Path})");
            return null;
        }
    }

    /// <summary>이번 실행의 표시 파일을 새로 쓴다(<c>state=run</c>, 임시 파일 쓰고 바꾸기). 성공하면 <see langword="true"/>.</summary>
    public bool WriteCurrent(int processId, DateTime startLocal, string version)
    {
        lock (_gate)
        {
            _currentPid = processId;
            _currentStartLocal = TruncateToSeconds(startLocal);
            _currentVersion = version ?? string.Empty;
            _hasCurrent = true;
            return WriteLine(AbnormalExitMarker.Format(_currentPid, _currentStartLocal, _currentVersion, AbnormalExitMarkerState.Run), "쓰기");
        }
    }

    /// <summary>
    /// 상태만 <c>session-ending</c>으로 다시 쓴다(Windows 종료·로그오프). <see cref="WriteCurrent"/>를 부르지 않은 인스턴스면 파일의 현재
    /// 내용을 읽어 상태만 바꾼다(읽지 못하면 쓰지 않고 <see langword="false"/>). 사유 로그는 호출부(<c>SessionEnding</c> 처리)가 남긴다.
    /// </summary>
    public bool MarkSessionEnding()
    {
        lock (_gate)
        {
            if (!_hasCurrent)
            {
                AbnormalExitMarker? existing = ReadPrevious();
                if (existing is null || existing.IsMalformed)
                {
                    FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 세션 종료 표시 생략 — 현재 표시 파일 없음 또는 형식 오류 ({Path})");
                    return false;
                }

                _currentPid = existing.ProcessId;
                _currentStartLocal = existing.StartLocal;
                _currentVersion = existing.Version;
                _hasCurrent = true;
            }

            return WriteLine(AbnormalExitMarker.Format(_currentPid, _currentStartLocal, _currentVersion, AbnormalExitMarkerState.SessionEnding), "세션 종료 표시");
        }
    }

    /// <summary>표시 파일을 지운다(정상 종료). 파일이 없으면 그대로 성공.</summary>
    public bool Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(Path))
                    File.Delete(Path);
                TryDeleteQuietly(TempPath);
                return true;
            }
            catch (Exception ex)
            {
                FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 표시 파일 삭제 실패 — {ex.GetType().Name}: {ex.Message} ({Path})");
                return false;
            }
        }
    }

    private string TempPath => Path + ".tmp";

    private bool WriteLine(string line, string action)
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(TempPath, line, FileEncoding);

            if (File.Exists(Path))
            {
                try
                {
                    File.Replace(TempPath, Path, destinationBackupFileName: null);
                }
                catch (Exception)
                {
                    // File.Replace를 지원하지 않는 볼륨 등 — 지우고 옮기기로 대신한다(그 사이 짧은 공백은 감수).
                    File.Delete(Path);
                    File.Move(TempPath, Path);
                }
            }
            else
            {
                File.Move(TempPath, Path);
            }

            return true;
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 표시 파일 {action} 실패 — {ex.GetType().Name}: {ex.Message} ({Path})");
            TryDeleteQuietly(TempPath);
            return false;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception)
        {
            // 임시 파일 정리 실패는 다음 쓰기가 덮어쓴다.
        }
    }

    private static DateTime TruncateToSeconds(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);
}
