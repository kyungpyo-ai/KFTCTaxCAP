using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 3단계 "설치" 안의 세부 단계(실행계획서 P50-13·계약 C23). Inno 설치 로그(<c>/LOG=</c>)의 줄로 정한다 — 순서는 실측(2026-11-10, Inno 6.7.1,
/// 스크래치 시험 설치 파일)대로 <c>Log opened.</c> → (<c>PrepareToInstall</c> — 앱 taskkill) → <c>Starting the installation process.</c> →
/// 파일마다 <c>-- File entry --</c> + <c>Dest filename: …</c>(첫 항목은 <c>{app}\unins000.exe</c>, 마지막은 <c>{tmp}\vc_redist.x86.exe</c>) →
/// <c>Saving uninstall information.</c> → <c>Installation process succeeded.</c> → <c>[Run]</c> 항목마다 <c>-- Run entry --</c> + <c>Filename: …</c>
/// (vc_redist·schtasks·PowerShell) → (<c>ssPostInstall</c> — Defender 예외, 로그 줄 없음) → <c>Log closed.</c>
/// </summary>
internal enum InstallStage
{
    /// <summary>로그를 아직 못 읽음(없음·잠김·형식 다름) — 흐르는 막대 + 기존 문구(계약 C23 대체 표시).</summary>
    Unknown = 0,
    /// <summary>로그는 열렸고 첫 파일 전(실행 중인 앱 정리·설치 시작).</summary>
    Preparing = 1,
    /// <summary>파일 복사 중.</summary>
    Copying = 2,
    /// <summary>파일 복사 뒤(제거 정보 저장·작업 스케줄러 등록·Defender 예외).</summary>
    Finishing = 3,
    /// <summary>파일 복사 뒤 VC++ 런타임 설치(처음 한 번, 몇 분 걸릴 수 있음).</summary>
    Runtime = 4,
}

/// <summary>설치 진행 한 순간(백그라운드 → UI). 불변.</summary>
internal sealed class InstallProgressSnapshot
{
    public InstallProgressSnapshot(InstallStage stage, int copiedFiles, int expectedFiles, TimeSpan elapsed, bool succeeded)
    {
        Stage = stage;
        CopiedFiles = copiedFiles;
        ExpectedFiles = expectedFiles;
        Elapsed = elapsed;
        Succeeded = succeeded;
    }

    public InstallStage Stage { get; }

    /// <summary>복사를 시작한 파일 수(Inno 임시 폴더로 가는 파일 제외).</summary>
    public int CopiedFiles { get; }

    /// <summary>예상 파일 수 = 설치 전 앱 폴더 파일 수(0이면 진행률 없이 문구만 — 계약 C23).</summary>
    public int ExpectedFiles { get; }

    /// <summary>설치 파일 실행부터 지난 시간.</summary>
    public TimeSpan Elapsed { get; }

    /// <summary>설치 파일이 종료 코드 0으로 끝남(이때만 100%).</summary>
    public bool Succeeded { get; }
}

/// <summary>3단계 세부 문구(계약 C23). 앱에 같은 문구가 없으므로 <see cref="UpdaterTexts"/>(앱 상수와 이름별 비교 대상)에 넣지 않는다.</summary>
internal static class InstallProgressTexts
{
    public const string CaptionPreparing = "설치를 준비하는 중";
    /// <summary>{0} = 복사한 파일 수, {1} = 예상 파일 수.</summary>
    public const string CaptionCopyingFormat = "파일 복사 중 {0}/{1}";
    /// <summary>예상 파일 수를 모를 때. {0} = 복사한 파일 수.</summary>
    public const string CaptionCopyingNoTotalFormat = "파일 복사 중 {0}";
    public const string CaptionFinishing = "설치를 마무리하는 중";
    public const string CaptionRuntime = "Visual C++ 런타임 설치 중";

    /// <summary>경과 시간 <c>m:ss</c>(분은 앞 0 없이 — "0:42", "1:05", "12:30").</summary>
    public static string FormatElapsed(TimeSpan elapsed)
    {
        long total = Math.Max(0, (long)elapsed.TotalSeconds);
        return (total / 60).ToString(CultureInfo.InvariantCulture) + ":" + (total % 60).ToString("00", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Inno 설치 로그를 이어 읽어 세부 단계·복사 파일 수를 센다(계약 C23). 설치 파일이 쓰는 중인 파일을
/// <c>FileShare.ReadWrite | FileShare.Delete</c>로 열고, 지난번 위치부터 새로 붙은 바이트만 읽는다. 줄바꿈이 없는 마지막 조각은
/// 다음 읽기까지 남겨 둔다(쓰는 도중의 반쪽 줄). <see cref="Poll"/>은 <b>예외를 던지지 않는다</b> — 읽기 실패는 기록만 하고 설치를 막지 않는다.
/// 한 스레드(설치 대기 스레드)에서만 부른다.
/// </summary>
internal sealed class InstallLogTracker
{
    // 한 번에 읽는 상한 — 로그가 갑자기 커져도(수 MB) 한 번에 다 잡지 않게. 남은 것은 다음 Poll에서.
    private const int MaxReadPerPoll = 1024 * 1024;

    // "2026-11-10 14:45:29.281   Dest filename: …" — 시각 뒤 공백 3칸(실측). 형식이 다르면 줄 전체를 본다.
    private static readonly Regex TimestampPrefix = new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}\s+", RegexOptions.CultureInvariant);

    private const string LogOpened = "Log opened.";
    private const string TempDirPrefix = "Created temporary directory: ";
    private const string StartingInstall = "Starting the installation process.";
    private const string FileEntry = "-- File entry --";
    private const string DestFilenamePrefix = "Dest filename: ";
    private const string SavingUninstall = "Saving uninstall information.";
    private const string InstallSucceeded = "Installation process succeeded.";
    private const string RunEntry = "-- Run entry --";
    private const string RunFilenamePrefix = "Filename: ";
    private const string ProcessExitCodePrefix = "Process exit code:";
    private const string VcRedistName = "vc_redist.x86.exe";

    private readonly string _path;
    private long _offset;
    private byte[] _pending = new byte[0];
    private string? _innoTempDir;
    private bool _inRunEntry;
    private bool _inFileEntry;

    public InstallLogTracker(string path)
    {
        _path = path;
    }

    public InstallStage Stage { get; private set; } = InstallStage.Unknown;

    public int CopiedFiles { get; private set; }

    /// <summary>설치 파일이 아직 도는 동안 읽은 줄 수 — 0보다 크면 로그가 실시간으로 써진 것이다(요약 로그용).</summary>
    public int LinesReadWhileRunning { get; private set; }

    public int LinesRead { get; private set; }

    public TimeSpan? FirstCopyAt { get; private set; }

    public TimeSpan? LastCopyAt { get; private set; }

    public bool SawRuntimeInstall { get; private set; }

    /// <summary>마지막 읽기 실패 사유(성공하면 null로 돌아가지 않는다 — 요약 로그용). 파일이 아직 없는 것은 실패가 아니다.</summary>
    public string? LastReadError { get; private set; }

    public int ReadErrorCount { get; private set; }

    /// <param name="elapsed">설치 파일 실행부터 지난 시간(첫·마지막 파일 시각 기록용).</param>
    /// <param name="final">설치 파일이 끝난 뒤 마지막 읽기 — 줄바꿈 없는 마지막 조각도 한 줄로 본다.</param>
    public void Poll(TimeSpan elapsed, bool final)
    {
        try
        {
            ReadNew(elapsed, final);
        }
        catch (Exception ex)
        {
            ReadErrorCount++;
            LastReadError = ex.GetType().Name + ": " + ex.Message;
        }
    }

    private void ReadNew(TimeSpan elapsed, bool final)
    {
        byte[] chunk;
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length < _offset)
            {
                // 파일이 줄었다(다시 만들어짐) — 처음부터 다시 센다.
                _offset = 0;
                _pending = new byte[0];
                CopiedFiles = 0;
                Stage = InstallStage.Unknown;
            }
            int toRead = (int)Math.Min(MaxReadPerPoll, length - _offset);
            chunk = new byte[toRead];
            if (toRead > 0)
            {
                stream.Seek(_offset, SeekOrigin.Begin);
                int read = 0;
                while (read < toRead)
                {
                    int n = stream.Read(chunk, read, toRead - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < toRead) Array.Resize(ref chunk, read);
            }
        }
        catch (FileNotFoundException)
        {
            return; // 아직 안 만들어짐(실측: 설치 파일 실행 뒤 약 1.5~2초) — 실패 아님
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        bool atStart = _offset == 0;
        _offset += chunk.Length;

        byte[] data;
        if (_pending.Length == 0)
        {
            data = chunk;
        }
        else
        {
            data = new byte[_pending.Length + chunk.Length];
            Buffer.BlockCopy(_pending, 0, data, 0, _pending.Length);
            Buffer.BlockCopy(chunk, 0, data, _pending.Length, chunk.Length);
        }

        int start = 0;
        if (atStart && data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            start = 3;

        // 0x0A는 UTF-8·CP949 어느 쪽에서도 다른 글자의 일부가 아니므로 여기서 자르면 글자가 깨지지 않는다.
        int lastNewline = Array.LastIndexOf(data, (byte)0x0A);
        int completeEnd = final ? data.Length : lastNewline + 1;
        if (completeEnd < start) completeEnd = start;

        int rest = data.Length - completeEnd;
        _pending = new byte[rest];
        if (rest > 0) Buffer.BlockCopy(data, completeEnd, _pending, 0, rest);

        if (completeEnd - start <= 0)
            return;

        string text = Decode(data, start, completeEnd - start);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            LinesRead++;
            if (!final) LinesReadWhileRunning++;
            HandleLine(line, elapsed);
        }
    }

    private static string Decode(byte[] bytes, int offset, int count)
    {
        // Inno 6은 UTF-8(BOM)로 쓴다(실측). 방어적으로 엄격한 UTF-8 → CP949 순(UpdaterFlow.DecodeInstallLog와 같은 규칙).
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, count);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(949).GetString(bytes, offset, count);
        }
    }

    private void HandleLine(string line, TimeSpan elapsed)
    {
        Match m = TimestampPrefix.Match(line);
        string msg = (m.Success ? line.Substring(m.Length) : line).Trim();

        if (msg.StartsWith(LogOpened, StringComparison.Ordinal))
        {
            Raise(InstallStage.Preparing);
        }
        else if (msg.StartsWith(TempDirPrefix, StringComparison.Ordinal))
        {
            _innoTempDir = NormalizeDir(msg.Substring(TempDirPrefix.Length));
            Raise(InstallStage.Preparing);
        }
        else if (msg == StartingInstall)
        {
            Raise(InstallStage.Preparing);
        }
        else if (msg == FileEntry)
        {
            _inRunEntry = false;
            _inFileEntry = true;
        }
        else if (msg != RunEntry && msg.StartsWith("-- ", StringComparison.Ordinal) && msg.EndsWith(" entry --", StringComparison.Ordinal))
        {
            // "-- Icon entry --" 등 — 바로가기([Icons])도 "Dest filename:" 줄을 남긴다(통신 PC 실측 2026-11-10: 파일 20 + 바로가기 3 = 23으로 셌음).
            _inFileEntry = false;
            _inRunEntry = false;
        }
        else if (msg.StartsWith(DestFilenamePrefix, StringComparison.Ordinal))
        {
            // 파일 항목만 센다. Inno 임시 폴더({tmp} — vc_redist.x86.exe)로 가는 파일은 앱 폴더 파일이 아니므로 세지 않는다.
            string dest = msg.Substring(DestFilenamePrefix.Length).Trim();
            if (_inFileEntry && !IsUnderInnoTemp(dest) && Stage <= InstallStage.Copying)
            {
                CopiedFiles++;
                FirstCopyAt ??= elapsed;
                LastCopyAt = elapsed;
                Raise(InstallStage.Copying);
            }
        }
        else if (msg == SavingUninstall || msg == InstallSucceeded)
        {
            Raise(InstallStage.Finishing);
        }
        else if (msg == RunEntry)
        {
            _inRunEntry = true;
            _inFileEntry = false;
            if (Stage < InstallStage.Finishing) Stage = InstallStage.Finishing;
        }
        else if (_inRunEntry && msg.StartsWith(RunFilenamePrefix, StringComparison.Ordinal))
        {
            string file = msg.Substring(RunFilenamePrefix.Length).Trim().Trim('"');
            if (file.EndsWith(VcRedistName, StringComparison.OrdinalIgnoreCase))
            {
                Stage = InstallStage.Runtime;
                SawRuntimeInstall = true;
            }
            else
            {
                Stage = InstallStage.Finishing;
            }
        }
        else if (msg.StartsWith(ProcessExitCodePrefix, StringComparison.Ordinal))
        {
            _inRunEntry = false;
            if (Stage == InstallStage.Runtime) Stage = InstallStage.Finishing;
        }
    }

    /// <summary>단계는 앞으로만(Runtime ↔ Finishing 왕복은 Run 항목 처리에서 직접 정한다).</summary>
    private void Raise(InstallStage stage)
    {
        if (stage > Stage && Stage != InstallStage.Runtime) Stage = stage;
    }

    private bool IsUnderInnoTemp(string dest)
    {
        if (_innoTempDir != null)
            return dest.StartsWith(_innoTempDir, StringComparison.OrdinalIgnoreCase);
        // 임시 폴더 줄을 못 봤으면(형식 다름) %TEMP%\is-*.tmp\ 아래로 본다.
        string temp = NormalizeDir(Path.GetTempPath());
        return dest.StartsWith(temp + "is-", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDir(string dir)
    {
        string d = dir.Trim();
        return d.EndsWith("\\", StringComparison.Ordinal) ? d : d + "\\";
    }

    /// <summary>
    /// 예상 파일 수 = 설치 전 앱 폴더(하위 폴더 제외, 아래 글꼴 폴더만 포함)의 파일 수(계약 C23). Inno 제거 기록 <c>unins???.dat</c>는 빼고 센다 — 설치 로그에
    /// 파일 항목으로 나오지 않는다(실측: 앱 폴더 항목은 <c>unins000.exe</c> + <c>[Files]</c> 파일들). 못 세면 0(진행률 없이 문구만).
    /// 2026-11-18: 설치 스크립트가 담는 하위 폴더 <c>Assets\Fonts\</c>(앱 글꼴 — exe 내장에서 파일 배포로 바뀜, 앱 Themes/AppFonts.cs)의
    /// 파일도 더한다. 설치 로그는 그 파일도 "Dest filename:"으로 남기므로 빼면 마지막 몇 개를 복사하는 동안 99%에 머문다.
    /// 다른 하위 폴더는 설치 파일이 만들지 않으므로 세지 않는다(installer/KFTCTaxCAP_Setup.iss [Files]와 맞춤).
    /// 이 폴더가 아직 없는 이전 버전에서 올릴 때는 그만큼 덜 세며, 그 경우는 지금처럼 99%로 자른다.
    /// </summary>
    public static int CountExpectedFiles(string appDir)
    {
        try
        {
            int top = Directory.GetFiles(appDir).Count(f =>
            {
                string name = Path.GetFileName(f);
                return !(name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase));
            });
            string fonts = Path.Combine(appDir, "Assets", "Fonts");
            int fontFiles = Directory.Exists(fonts) ? Directory.GetFiles(fonts, "*.ttf").Length : 0;
            return top + fontFiles;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>로그용 한 줄 요약.</summary>
    public string Summarize(int expected, TimeSpan total)
    {
        string live = LinesReadWhileRunning > 0
            ? $"설치 중 실시간으로 읽음({LinesReadWhileRunning}/{LinesRead}줄)"
            : LinesRead > 0 ? $"끝난 뒤에만 읽힘({LinesRead}줄)" : "읽지 못함";
        string err = ReadErrorCount > 0 ? $", 읽기 실패 {ReadErrorCount}회(마지막 {LastReadError})" : "";
        string first = FirstCopyAt is TimeSpan f ? f.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "초" : "-";
        string last = LastCopyAt is TimeSpan l ? l.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "초" : "-";
        return $"설치 진행 요약 — 설치 로그 {live}{err}, 앱 폴더 파일 복사 {CopiedFiles}개(예상 {expected}개), 첫 파일 {first} · 마지막 파일 {last}, " +
               $"VC++ 런타임 설치 {(SawRuntimeInstall ? "있음" : "없음")}, 마지막 단계 {Stage}, 전체 {total.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}초";
    }
}

/// <summary>
/// 설치 파일 종료를 기다리며 주기적으로(<see cref="PollInterval"/>) 로그를 읽어 진행을 알린다(계약 C23 — ≤500ms). 운영(<see cref="UpdaterFlow"/>)과
/// 개발용 데모가 같은 길을 쓴다. 알림 콜백 예외는 삼킨다(설치 흐름을 막지 않음).
/// </summary>
internal static class InstallProgressPump
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <returns>시간 안에 끝났으면 true.</returns>
    internal static bool WaitForExit(Process setup, Stopwatch sw, TimeSpan timeout, InstallLogTracker tracker, int expected,
        Action<InstallProgressSnapshot>? report)
    {
        Report(report, tracker, expected, sw.Elapsed, false);
        while (true)
        {
            TimeSpan left = timeout - sw.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                if (!setup.WaitForExit(0))
                    return false;
                break;
            }
            int wait = (int)Math.Min(PollInterval.TotalMilliseconds, Math.Max(1, left.TotalMilliseconds));
            if (setup.WaitForExit(wait))
                break;
            tracker.Poll(sw.Elapsed, final: false);
            Report(report, tracker, expected, sw.Elapsed, false);
        }

        bool ok = false;
        try { ok = setup.ExitCode == 0; }
        catch (InvalidOperationException) { ok = false; }
        tracker.Poll(sw.Elapsed, final: true);
        Report(report, tracker, expected, sw.Elapsed, ok);
        return true;
    }

    private static void Report(Action<InstallProgressSnapshot>? report, InstallLogTracker tracker, int expected, TimeSpan elapsed, bool succeeded)
    {
        if (report == null) return;
        try
        {
            report(new InstallProgressSnapshot(tracker.Stage, tracker.CopiedFiles, expected, elapsed, succeeded));
        }
        catch (Exception)
        {
            // 화면 알림 실패는 무시한다(설치를 막지 않음).
        }
    }
}
