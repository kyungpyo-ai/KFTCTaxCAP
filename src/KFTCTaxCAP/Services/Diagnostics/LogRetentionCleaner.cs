using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 22(docs/operations/development_plan.md P22-5, PRD.md §1.2) 90일 보관 정리.
///
/// - 삭제 기준은 <b>파일명(<see cref="LogPaths.BuildFileName"/>이 만드는 <c>KFTCTaxCAP{yyMMdd}.log</c>,
///   2026-09-17 변경)에서 파싱한 날짜</b>다. <c>LastWriteTime</c>은
///   복사·백업으로 바뀔 수 있어 쓰지 않는다(PRD.md §1.2). Phase 47(2026-11-02 사용자 결정)부터 같은 폴더의
///   업데이트 로딩창 exe 로그 <c>Updater\KFTCUpdater{yyMMdd}.log</c>(2026-12-07부터 하위 폴더)도 같은 90일 규칙으로 지운다(docs/app_update/PRD.md §4.3).
///   Phase 50(CP1 L-1)부터 RTMS 원본 덤프의 날짜 폴더 <c>rtms_dump\{yyyyMMdd}</c>도 폴더째 지운다(docs/app_update/PRD.md §8).
/// - 파일명 패턴에 맞지 않는 파일(사용자가 넣어둔 파일 등)은 건드리지 않는다.
/// - 실행 시점은 둘 — 앱 기동 시 1회(<see cref="RunAtStartup"/>, <c>App.xaml.cs</c> <c>OnStartup</c>)와
///   날짜가 바뀌어 새 로그 파일을 처음 쓸 때(<see cref="NotifyLogWritten"/>, <see cref="FileLogSink"/>가
///   매 기록마다 호출하지만 실제 정리는 마지막으로 트리거된 날짜와 다를 때만 한 번 돈다). 둘 다
///   <see cref="TriggerIfNeeded"/>로 합류하므로 같은 날짜에 대해 중복 실행되지 않는다.
/// - 정리 자체는 <see cref="Task.Run(Action)"/>으로 백그라운드 스레드에서 수행한다 — 호출자(기동
///   경로, 로그 기록 경로)를 블로킹하지 않는다.
/// - 파일 삭제 실패(다른 프로세스가 잠근 경우 등)는 그 파일만 조용히 건너뛰고 다음 기회에 다시
///   시도한다 — 정리 작업 전체가 예외로 죽지 않는다.
/// - 정리 결과를 <see cref="LogCategory.App"/> 카테고리로 한 줄 남긴다(PRD.md §1.3-c 예시).
/// </summary>
public static class LogRetentionCleaner
{
    /// <summary>보관 기간(일). 상수로 한 곳에 둔다(장래 설정화면 노출 가능성 대비, PRD.md §1.2).</summary>
    public const int RetentionDays = 90;

    private static readonly object TriggerSync = new();

    // 마지막으로 정리를 "트리거"한 날짜. 앱 기동 1회 + 날짜 전환마다의 호출이 모두 이 값을 거쳐
    // 같은 날짜에 대해 한 번만 실제로 실행되도록 합류한다.
    private static DateTime? _lastTriggeredDate;

    /// <summary>앱 기동 시 1회 호출한다(<c>App.xaml.cs</c> <c>OnStartup</c>).</summary>
    public static void RunAtStartup()
    {
        TriggerIfNeeded(DateTime.Now.Date);
    }

    /// <summary>
    /// 로그 한 줄이 기록될 때마다 호출된다(<see cref="FileLogSink.Write"/>). 실제로는 그 기록의
    /// 날짜가 마지막으로 정리를 트리거한 날짜와 다를 때만 백그라운드 정리를 새로 시작한다 — 매
    /// 호출이 정리를 도는 것이 아니라 "날짜가 바뀐 순간"만 걸린다.
    /// </summary>
    public static void NotifyLogWritten(DateTime recordDate)
    {
        TriggerIfNeeded(recordDate.Date);
    }

    private static void TriggerIfNeeded(DateTime date)
    {
        lock (TriggerSync)
        {
            if (_lastTriggeredDate == date)
            {
                return;
            }

            _lastTriggeredDate = date;
        }

        Task.Run(() => RunCore(date));
    }

    private static void RunCore(DateTime today)
    {
        try
        {
            string directory = LogPaths.LogDirectory;
            if (!Directory.Exists(directory))
            {
                return;
            }

            (int deletedCount, int failedCount) = CleanDirectory(directory, today);

            FileLogger.Info(LogCategory.App, $"로그 정리 — {RetentionDays}일 초과 {deletedCount}건 삭제");

            // P27-8(d) 결정 — 성공 요약(위 Info) 줄에 실패 건수를 합치지 않고 별도 WARN을 낸다.
            // 합치면 "실패가 있었는지"를 판정 로직이 성공 로그의 메시지 문자열을 파싱해서 가려내야
            // 하는데, 이 프로젝트의 알림 판정(Phase 28)은 code 슬롯만 보고 규칙을 매칭하는 것이
            // 계약이다(§1.12.4). 실패가 있을 때만 별도 줄을 내면 code 슬롯(S04)만으로 판정이 끝난다.
            if (failedCount > 0)
            {
                FileLogger.Warn(
                    LogCategory.App,
                    $"로그 정리 — 파일 삭제 실패 {failedCount}건(잠금 등, 다음 트리거 때 재시도)",
                    InternalFaultCodes.LogRetentionFailure, transactionId: null);
                Task.Run(() =>
                {
                    try { FaultAlertJudge.OnCodeObserved(InternalFaultCodes.LogRetentionFailure, LogCategory.App, null); }
                    catch { /* P27-9-(e) 이중 방어 — 삼킨다 */ }
                });
            }
        }
        catch
        {
            // 정리 작업 자체의 실패(권한 문제 등)가 앱 동작에 영향을 주면 안 된다.
        }
    }

    /// <summary>
    /// 폴더 하나를 정리한다(로그·알림 없이 건수만 돌려줌 — 자체 검사가 임시 폴더로 부른다). 대상은 앱 로그
    /// (<c>KFTCTaxCAP{yyMMdd}.log</c>)와 하위 <c>Updater\</c>의 로딩창 exe 로그(<c>KFTCUpdater{yyMMdd}.log</c>, Phase 47 — PRD §4.3, 2026-12-07 하위 폴더로 분리), 하위 <c>rtms_dump\{yyyyMMdd}</c> 덤프 날짜 폴더
    /// (Phase 50 — PRD §8, 폴더 하나 = 1건)이고, 그 밖 이름은 건드리지 않는다. 2026-12-07 전 빌드가 루트에 남긴 로딩창 exe 로그
    /// (<c>KFTCUpdater{yyMMdd}.log</c>·<c>updater_yyyyMMdd.log</c>)도 루트에서 계속 정리한다(2026-12-11 사용자 결정 — 설치 PC에 쌓이지 않게).
    /// </summary>
    internal static (int Deleted, int Failed) CleanDirectory(string directory, DateTime today)
    {
        DateTime cutoff = today.AddDays(-RetentionDays);
        int deletedCount = 0;
        int failedCount = 0;

        (int updDeleted, int updFailed) = CleanLogFiles(Path.Combine(directory, LogPaths.UpdaterLogFolderName), cutoff, LogPaths.TryParseUpdaterLogDate);
        (deletedCount, failedCount) = CleanLogFiles(directory, cutoff, RootLogDate);
        deletedCount += updDeleted;
        failedCount += updFailed;

        (int dumpDeleted, int dumpFailed) = CleanRtmsDumpFolders(Path.Combine(directory, LogPaths.RtmsDumpFolderName), cutoff);
        return (deletedCount + dumpDeleted, failedCount + dumpFailed);
    }

    private delegate bool DateParser(string fileName, out DateTime date);

    /// <summary>루트 폴더 정리 대상 — 앱 로그 또는 예전 위치의 로딩창 exe 로그.</summary>
    private static bool RootLogDate(string fileName, out DateTime date) =>
        LogPaths.TryParseDateFromFileName(fileName, out date) || LogPaths.TryParseLegacyRootUpdaterLogDate(fileName, out date);

    /// <summary>폴더 하나의 <c>*.log</c> 중 <paramref name="parse"/>가 날짜를 읽은 파일만, 그 날짜가 <paramref name="cutoff"/>보다 앞이면 지운다. 폴더가 없으면 (0, 0).</summary>
    private static (int Deleted, int Failed) CleanLogFiles(string directory, DateTime cutoff, DateParser parse)
    {
        int deletedCount = 0;
        int failedCount = 0;
        if (!Directory.Exists(directory))
            return (0, 0);

        foreach (string filePath in Directory.EnumerateFiles(directory, "*.log"))
        {
            string fileName = Path.GetFileName(filePath);
            if (!parse(fileName, out DateTime fileDate))
            {
                continue;
            }

            if (fileDate.Date >= cutoff.Date)
            {
                continue;
            }

            try
            {
                File.Delete(filePath);
                deletedCount++;
            }
            catch
            {
                // 잠긴 파일 등 실패는 조용히 무시하지 않는다(P27-8(d)) — 개별 파일마다 찍지 않고
                // 건수만 누적해 정리 1회당 한 줄로 남긴다. 다음 트리거(다음 날짜 전환 또는 다음
                // 기동) 때 다시 시도되는 것은 그대로다.
                failedCount++;
            }
        }

        return (deletedCount, failedCount);
    }

    /// <summary>
    /// RTMS 원본 덤프(docs/app_update/PRD.md §8 "로그 폴더라 90일 정리 대상", Phase 50 CP1 L-1) — <c>rtms_dump\yyyyMMdd</c> 날짜 폴더를 앱 로그와
    /// 같은 기준(폴더 이름의 날짜가 <paramref name="cutoff"/>보다 앞이면 — 정확히 90일 전은 남김)으로 폴더째 지운다. 이름이 정확히 숫자 8자리이고 실제
    /// 날짜인 폴더만 대상이고, 그 밖 폴더·파일은 건드리지 않는다. <c>rtms_dump</c>가 없으면 아무것도 하지 않는다(배포본은 덤프를 만들지 않으므로 보통 없음).
    /// 폴더 하나를 지우지 못하면(잠긴 파일 등) 실패 1건으로 세고 다음 트리거 때 다시 시도한다 — 로그 파일 정리와 같은 처리.
    /// </summary>
    private static (int Deleted, int Failed) CleanRtmsDumpFolders(string dumpRoot, DateTime cutoff)
    {
        int deleted = 0;
        int failed = 0;
        if (!Directory.Exists(dumpRoot))
            return (0, 0);

        foreach (string folder in Directory.EnumerateDirectories(dumpRoot))
        {
            string name = Path.GetFileName(folder);
            if (name.Length != 8 || !name.All(c => c >= '0' && c <= '9')
                || !DateTime.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime folderDate))
            {
                continue;
            }

            if (folderDate.Date >= cutoff.Date)
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
                deleted++;
            }
            catch
            {
                failed++;
            }
        }

        return (deleted, failed);
    }
}
