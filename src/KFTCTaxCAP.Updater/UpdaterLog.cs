using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe 로그(실행계획서 Phase 47 D7·계약 C3). 앱의 FileLogger를 쓸 수 없으므로(외부 dll 없음) 앱 로그 폴더에
/// 하위 폴더의 별도 파일 <c>C:\KFTC_PosAgent\KFTCTaxLog\Updater\KFTCUpdater{yyMMdd}.log</c>로 남긴다(2026-11-11 사용자 결정 — 앱 로그
/// <c>KFTCTaxCAP{yyMMdd}.log</c>와 같은 "접두어+yyMMdd" 규칙. 2026-12-07 사용자 결정 — 앱 로그와 섞이지 않게 <c>Updater</c> 하위 폴더로 분리,
/// 앱 <c>LogPaths.UpdaterLogDirectory</c>와 계약으로 맞춘다).
/// 줄 형식은 앱 로그(<c>LogLineRenderer</c>)와 똑같다: <c>[yyyy-MM-dd HH:mm:ss.fff] [레벨5] [UPDATER ] [-  ] [-           ] 메시지</c>
/// — 레벨 폭 5, 분류 폭 8, 코드 폭 3, 거래ID 폭 12, 메시지 개행은 <c>\n</c> 두 글자로. UTF-8(BOM 없음), 추가 쓰기.
/// 쓰기 실패는 무시한다 — 로그 때문에 설치 진행이 막히면 안 된다(P47-4 규칙).
/// </summary>
internal static class UpdaterLog
{
#if UPDATER_SELFTEST
    // 자체 검사 빌드(-p:UpdaterSelfTest=true)는 운영 로그 폴더에 섞이지 않게 %TEMP% 아래에 쓴다(E2E 때 읽는 updater 로그를 흐리지 않게).
    private static readonly string LogDirectory = Path.Combine(Path.GetTempPath(), "KFTCTaxCAP_UpdaterSelfTest", "log");
#else
    private const string LogDirectory = @"C:\KFTC_PosAgent\KFTCTaxLog\Updater";
#endif
    private static readonly object Gate = new object();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        DateTime now = DateTime.Now;
        Append(now, FormatLine(now, level, message));
    }

    /// <summary>
    /// 표시 줄(시작) + 원문 그대로의 본문 + 표시 줄(끝)을 한 번에 이어 붙인다 — 설치 실패 때 Inno 설치 로그를 옮기는 데 쓴다
    /// (계약 C3 4단계, CP1 M-1). 본문은 줄 형식을 입히지 않고 그대로 둔다.
    /// </summary>
    public static void InfoBlock(string startMessage, string body, string endMessage)
    {
        DateTime now = DateTime.Now;
        string text = FormatLine(now, "INFO", startMessage)
                      + body
                      + (body.Length == 0 || body.EndsWith("\n", StringComparison.Ordinal) ? "" : Environment.NewLine)
                      + FormatLine(DateTime.Now, "INFO", endMessage);
        Append(now, text);
    }

    /// <summary>앱 로그 파일명과 같은 "접두어+yyMMdd" 규칙의 접두어(앱 <c>LogPaths</c>의 90일 정리와 계약으로 맞춘다).</summary>
    internal const string FileNamePrefix = "KFTCUpdater";

    internal static string BuildFileName(DateTime date) =>
        FileNamePrefix + date.ToString("yyMMdd", CultureInfo.InvariantCulture) + ".log";

    /// <summary>앱 <c>LogLineRenderer.Render</c>와 같은 줄(슬롯 5개 고정폭). 분류는 <c>UPDATER</c>(폭 8), 코드·거래ID는 빈 슬롯.</summary>
    internal static string FormatLine(DateTime time, string level, string message) =>
        "[" + time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] "
        + "[" + level.PadRight(5) + "] "
        + "[" + "UPDATER".PadRight(8) + "] "
        + "[" + "-".PadRight(3) + "] "
        + "[" + "-".PadRight(12) + "] "
        + (message ?? "").Replace("\r\n", "\\n").Replace("\r", "\\n").Replace("\n", "\\n")
        + Environment.NewLine;

    private static void Append(DateTime now, string text)
    {
        try
        {
            string path = Path.Combine(LogDirectory, BuildFileName(now));

            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                // 새 앱이 같은 시점에 자기 로그를 읽을 수 있으므로 공유 모드로 연다.
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                byte[] bytes = Utf8NoBom.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        catch
        {
            // 로그 쓰기 실패는 무시한다(P47-4 규칙).
        }
    }
}
