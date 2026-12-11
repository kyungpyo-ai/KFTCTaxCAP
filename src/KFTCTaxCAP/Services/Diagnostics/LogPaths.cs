using System;
using System.Globalization;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 22(docs/operations/development_plan.md P22-0/P22-3/P22-5, PRD.md §1.1.1) 로그 파일이
/// 저장되는 디렉터리 경로와 파일명 규칙의 유일한 출처.
///
/// P22-3에서는 이 상수가 <c>FileLogSink</c> 안에만 있었다 — P22-5(90일 보관 정리)가 같은 경로를
/// 필요로 하게 되면서 여기로 뽑아 <see cref="FileLogSink"/>와 <see cref="LogRetentionCleaner"/>가
/// 공용으로 참조한다(문자열 하드코딩 중복 금지).
///
/// 2026-09-17 사용자 요청 — 파일명을 <c>yyyy-MM-dd.log</c>에서 <c>KFTCTaxCAP{yyMMdd}.log</c>로
/// 바꿨다(예: <c>KFTCTaxCAP260917.log</c>). 리더기 로그(<c>KFTCReaderLog</c>)가 이미 같은
/// "접두어+yyMMdd" 규칙(<c>KFTCReader260917.log</c>)을 쓰고 있어 맞춘 것 — 파일명만으로 어느
/// 프로그램의 로그인지 구분할 수 있다.
/// </summary>
public static class LogPaths
{
    /// <summary>로그 파일 저장 디렉터리(<see cref="BuildFileName"/> 파일들이 여기 쌓인다).</summary>
    public const string LogDirectory = @"C:\KFTC_PosAgent\KFTCTaxLog";

    /// <summary>
    /// RTMS 원본 덤프 폴더 이름(<see cref="LogDirectory"/> 바로 아래, 그 아래 <c>yyyyMMdd</c> 날짜 폴더 — docs/app_update/PRD.md §8, Phase 50 C20).
    /// 덤프 기록(<c>Services/Update/RtmsDump</c>, 개발용 빌드만)과 90일 정리(<see cref="LogRetentionCleaner"/>, 배포본 포함)가 같이 쓴다.
    /// </summary>
    public const string RtmsDumpFolderName = "rtms_dump";

    private const string FileNamePrefix = "KFTCTaxCAP";
    private const string DateFormat = "yyMMdd";

    /// <summary>주어진 날짜의 로그 파일명(디렉터리 제외)을 만든다 — <see cref="FileLogSink"/>와
    /// <see cref="LogFileReader"/>가 "날짜 → 파일명" 방향으로 공유한다.</summary>
    public static string BuildFileName(DateTime date) =>
        $"{FileNamePrefix}{date.ToString(DateFormat, CultureInfo.InvariantCulture)}.log";

    /// <summary><see cref="LogRetentionCleaner"/> 전용 — 파일명(디렉터리 제외)에서 날짜를 파싱한다.
    /// 패턴에 맞지 않으면 <see langword="false"/>(그 파일은 삭제 후보에서 제외된다, PRD.md §1.2
    /// "패턴에 맞지 않는 파일은 건드리지 않는다").</summary>
    public static bool TryParseDateFromFileName(string fileName, out DateTime date)
    {
        date = default;

        if (!fileName.StartsWith(FileNamePrefix, StringComparison.Ordinal)
            || !fileName.EndsWith(".log", StringComparison.Ordinal))
        {
            return false;
        }

        string datePart = fileName.Substring(
            FileNamePrefix.Length,
            fileName.Length - FileNamePrefix.Length - ".log".Length);

        return DateTime.TryParseExact(
            datePart,
            DateFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    /// <summary>
    /// 업데이트 로딩창 exe(<c>KFTCTaxCAP.Updater.exe</c>) 로그 폴더 이름 — <see cref="LogDirectory"/> 바로 아래 <c>Updater</c>
    /// (2026-12-07 사용자 결정 — 앱 로그와 한 폴더에 섞여 헷갈리지 않게 분리, 덤프 <c>Dump</c> 폴더와 같은 방식).
    /// </summary>
    public const string UpdaterLogFolderName = "Updater";

    /// <summary>로딩창 exe 로그 폴더(<c>C:\KFTC_PosAgent\KFTCTaxLog\Updater</c>). 로딩창 exe는 이 앱 코드를 참조하지 않으므로
    /// 경로는 계약으로만 맞춘다(<c>KFTCTaxCAP.Updater/UpdaterLog.LogDirectory</c>).</summary>
    public const string UpdaterLogDirectory = LogDirectory + @"\" + UpdaterLogFolderName;

    /// <summary>
    /// 로딩창 exe 로그 파일명 접두어 — <see cref="UpdaterLogDirectory"/>에 <c>KFTCUpdater{yyMMdd}.log</c>로 남는다
    /// (docs/app_update/PRD.md §4.3, 2026-11-11 사용자 결정 — 앱 로그와 같은 "접두어+yyMMdd" 규칙). 이름은 계약으로만 맞춘다
    /// (<c>KFTCTaxCAP.Updater/UpdaterLog.FileNamePrefix</c>).
    /// </summary>
    public const string UpdaterFileNamePrefix = "KFTCUpdater";
    private const string UpdaterDateFormat = "yyMMdd";

    /// <summary>주어진 날짜의 로딩창 exe 로그 파일명(디렉터리 제외).</summary>
    public static string BuildUpdaterFileName(DateTime date) =>
        $"{UpdaterFileNamePrefix}{date.ToString(UpdaterDateFormat, CultureInfo.InvariantCulture)}.log";

    /// <summary>
    /// 로딩창 exe 로그 파일명(<c>KFTCUpdater{yyMMdd}.log</c>)에서 날짜를 파싱한다. 그 밖 이름
    /// (<c>KFTCUpdaterabc.log</c>, 없는 날짜, 자릿수 다름)은 <see langword="false"/>.
    /// </summary>
    public static bool TryParseUpdaterLogDate(string fileName, out DateTime date) =>
        TryParsePrefixedDate(fileName, UpdaterFileNamePrefix, UpdaterDateFormat, out date);

    /// <summary>이전 로딩창 exe 로그 이름(<c>updater_yyyyMMdd.log</c>, 2026-11-11 전 빌드).</summary>
    private const string LegacyUpdaterFileNamePrefix = "updater_";
    private const string LegacyUpdaterDateFormat = "yyyyMMdd";

    /// <summary>
    /// <see cref="LogRetentionCleaner"/> 전용 — 2026-12-07 전 빌드가 로그 폴더 <b>바로 아래</b> 남긴 로딩창 exe 로그
    /// (<c>KFTCUpdater{yyMMdd}.log</c>, 그보다 전 이름 <c>updater_yyyyMMdd.log</c>)의 날짜. 이미 설치된 PC에 남은 파일도 90일 정리되게
    /// 루트 폴더에서 계속 인식한다(2026-12-11 사용자 결정). 앱 로그 판정·<see cref="LogFileReader"/>는 이 메서드를 쓰지 않는다.
    /// </summary>
    public static bool TryParseLegacyRootUpdaterLogDate(string fileName, out DateTime date) =>
        TryParsePrefixedDate(fileName, UpdaterFileNamePrefix, UpdaterDateFormat, out date)
        || TryParsePrefixedDate(fileName, LegacyUpdaterFileNamePrefix, LegacyUpdaterDateFormat, out date);

    private static bool TryParsePrefixedDate(string fileName, string prefix, string format, out DateTime date)
    {
        date = default;

        if (!fileName.StartsWith(prefix, StringComparison.Ordinal)
            || !fileName.EndsWith(".log", StringComparison.Ordinal))
        {
            return false;
        }

        string datePart = fileName.Substring(
            prefix.Length,
            fileName.Length - prefix.Length - ".log".Length);
        if (datePart.Length != format.Length)
            return false;
        foreach (char c in datePart)
        {
            if (c < '0' || c > '9')
                return false;
        }

        return DateTime.TryParseExact(
            datePart,
            format,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }
}
