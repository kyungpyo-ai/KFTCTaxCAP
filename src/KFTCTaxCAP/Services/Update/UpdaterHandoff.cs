using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Update;

/// <summary>핸드오프 실행 방식.</summary>
internal enum HandoffMode
{
    /// <summary>운영 — 로딩창 exe를 <c>%TEMP%</c> 사본으로 실행하고 준비됨을 기다린다.</summary>
    Launch,

    /// <summary>하네스용 — 아무것도 복사·실행하지 않고 계약 C2 인자만 만들어 기록한 뒤 성공으로 돌려준다.</summary>
    RecordOnly,
}

/// <summary>핸드오프 실패 종류(PRD §4.3, 착수 전 확정 D5).</summary>
internal enum HandoffFailure
{
    None,

    /// <summary><c>{앱 폴더}\KFTCTaxCAP.Updater.exe</c> 없음.</summary>
    UpdaterMissing,

    /// <summary><c>%TEMP%</c> 사본 만들기 실패.</summary>
    CopyFailed,

    /// <summary>준비됨 이벤트를 만들지 못함.</summary>
    EventFailed,

    /// <summary><c>Process.Start</c> 실패(백신 차단 등).</summary>
    StartFailed,

    /// <summary>로딩창 exe가 준비됨 전에 끝남(인자 오류 등).</summary>
    UpdaterExitedEarly,

    /// <summary>준비됨 대기 시간 초과 — 띄운 로딩창 exe는 강제 종료한다.</summary>
    ReadyTimeout,
}

/// <summary>핸드오프 요청 값(계약 C2, Phase 49 C12).</summary>
internal sealed class HandoffRequest
{
    /// <param name="currentVerCode">현재(옛) 버전 4자리 — 로딩창 exe 부제용 <c>--current</c>(계약 C12). null이면 붙이지 않는다(로딩창 exe는 부제에서 현재 쪽 생략).</param>
    internal HandoffRequest(string setupPath, string targetVerCode, bool relaunchInTray, string? currentVerCode = null)
    {
        if (string.IsNullOrWhiteSpace(setupPath))
            throw new ArgumentException("설치 파일 경로가 비어 있음", nameof(setupPath));
        if (!RtmsVersion.TryParseCode(targetVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{targetVerCode}\"", nameof(targetVerCode));
        if (currentVerCode is not null && !RtmsVersion.TryParseCode(currentVerCode, out _))
            throw new ArgumentException($"현재 버전 코드가 숫자 4자리가 아님: \"{currentVerCode}\"", nameof(currentVerCode));
        SetupPath = setupPath;
        TargetVerCode = targetVerCode;
        RelaunchInTray = relaunchInTray;
        CurrentVerCode = currentVerCode;
    }

    internal string SetupPath { get; }
    internal string TargetVerCode { get; }
    internal bool RelaunchInTray { get; }

    /// <summary>현재(옛) 버전 4자리(<c>--current</c>, 계약 C12). 없으면 null.</summary>
    internal string? CurrentVerCode { get; }
}

/// <summary>핸드오프 결과.</summary>
internal sealed class HandoffResult
{
    private HandoffResult(HandoffFailure failure, string? message, string arguments, string? updaterPath, int? updaterPid, bool recordedOnly)
    {
        Failure = failure;
        Message = message;
        Arguments = arguments;
        UpdaterPath = updaterPath;
        UpdaterPid = updaterPid;
        RecordedOnly = recordedOnly;
    }

    internal bool IsSuccess => Failure == HandoffFailure.None;

    internal HandoffFailure Failure { get; }

    /// <summary>실패 사유. 성공이면 null.</summary>
    internal string? Message { get; }

    /// <summary>로딩창 exe에 넘긴(넘길) 인자 문자열(계약 C2).</summary>
    internal string Arguments { get; }

    /// <summary>실행한(<see cref="HandoffMode.RecordOnly"/>면 실행했을) <c>%TEMP%</c> 사본 경로. 복사 전 실패면 null.</summary>
    internal string? UpdaterPath { get; }

    /// <summary>띄운 로딩창 exe PID. 실행 전 실패·기록 전용이면 null.</summary>
    internal int? UpdaterPid { get; }

    /// <summary><see cref="HandoffMode.RecordOnly"/>로 만든 결과(실제 실행 없음).</summary>
    internal bool RecordedOnly { get; }

    internal static HandoffResult Succeeded(string arguments, string updaterPath, int? pid, bool recordedOnly) =>
        new(HandoffFailure.None, null, arguments, updaterPath, pid, recordedOnly);

    internal static HandoffResult Failed(HandoffFailure failure, string message, string arguments, string? updaterPath, int? pid) =>
        new(failure, message, arguments, updaterPath, pid, false);

    public override string ToString() =>
        IsSuccess
            ? $"{(RecordedOnly ? "기록만" : "준비됨 수신")} — {UpdaterPath} {Arguments}"
            : $"실패({Failure}) — {Message}";
}

/// <summary>
/// 로딩창 exe 핸드오프(docs/app_update/PRD.md §4.2 4단계·§4.3, development_plan.md 계약 C2·P47-2, 착수 전 확정 D5).
///
/// <para>순서: <c>{앱 폴더}\KFTCTaxCAP.Updater.exe</c> 존재 확인 → <c>%TEMP%\KFTCTaxCAP_update\&lt;yyyyMMddHHmmss&gt;\</c>로 복사(<c>{app}</c>에서 바로
/// 실행하면 설치 파일이 그 exe를 교체하지 못한다) → 이름 있는 이벤트 <c>Local\KFTCTaxCAP_UpdaterReady_&lt;앱 PID&gt;</c> 생성 → 계약 C2 인자로
/// ShellExecute로 실행(핸들 상속 없음 — P49-6 A0) → 준비됨 최대 10초 대기. 어느 단계든 실패하면 실패 결과(D5 — 호출자는 앱을 종료하지 않는다).
/// 대기 시간 초과면 이미 뜬 로딩창 exe를 강제 종료한다 — 앱이 살아 있는데 설치가 시작되면 안 되므로(설치는 앱 PID 종료 뒤라 아직 시작 전).</para>
/// WPF를 참조하지 않는다. 완료 보고 대기(<c>PENDING_VER</c>)는 다루지 않는다 — 엔진이 쓰고 지운다.
/// </summary>
internal sealed class UpdaterHandoff
{
    internal const string UpdaterExeName = "KFTCTaxCAP.Updater.exe";

    /// <summary>준비됨 이벤트 이름 접두사(계약 C2) — 뒤에 앱 PID.</summary>
    internal const string ReadyEventPrefix = @"Local\KFTCTaxCAP_UpdaterReady_";

    /// <summary>준비됨 대기 상한(계약 C5).</summary>
    internal static readonly TimeSpan DefaultReadyTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>운영 <c>%TEMP%\KFTCTaxCAP_update</c>.</summary>
    internal static string DefaultTempRoot => Path.Combine(Path.GetTempPath(), "KFTCTaxCAP_update");

    /// <summary>운영 생성자 — 앱 폴더·앱 exe 경로는 이 어셈블리(<c>KFTCTaxCAP.exe</c>) 위치, PID는 현재 프로세스.</summary>
    internal UpdaterHandoff()
        : this(HandoffMode.Launch, GetAppExePath(), null, DefaultTempRoot, CurrentProcessId(), DefaultReadyTimeout, null)
    {
    }

    /// <param name="mode">실행 / 인자만 기록.</param>
    /// <param name="appExePath"><c>--app</c>로 넘길 <c>{app}\KFTCTaxCAP.exe</c> 전체 경로.</param>
    /// <param name="updaterSourceDirectory">로딩창 exe를 찾을 폴더. null이면 <paramref name="appExePath"/>의 폴더.</param>
    /// <param name="tempRoot">사본을 둘 폴더(<c>%TEMP%\KFTCTaxCAP_update</c>).</param>
    /// <param name="appPid"><c>--pid</c>·이벤트 이름에 쓰는 앱 PID.</param>
    /// <param name="readyTimeout">준비됨 대기 상한.</param>
    /// <param name="clock">사본 폴더 이름 시각(null이면 <see cref="DateTime.Now"/>).</param>
    internal UpdaterHandoff(
        HandoffMode mode, string appExePath, string? updaterSourceDirectory, string tempRoot, int appPid,
        TimeSpan readyTimeout, Func<DateTime>? clock)
    {
        if (string.IsNullOrWhiteSpace(appExePath))
            throw new ArgumentException("앱 exe 경로가 비어 있음", nameof(appExePath));
        if (string.IsNullOrWhiteSpace(tempRoot))
            throw new ArgumentException("임시 폴더가 비어 있음", nameof(tempRoot));
        Mode = mode;
        AppExePath = Path.GetFullPath(appExePath);
        UpdaterSourceDirectory = Path.GetFullPath(updaterSourceDirectory ?? Path.GetDirectoryName(AppExePath) ?? ".");
        TempRoot = Path.GetFullPath(tempRoot);
        AppPid = appPid;
        ReadyTimeout = readyTimeout;
        _clock = clock ?? (() => DateTime.Now);
    }

    private readonly Func<DateTime> _clock;

    internal HandoffMode Mode { get; }
    internal string AppExePath { get; }
    internal string UpdaterSourceDirectory { get; }
    internal string TempRoot { get; }
    internal int AppPid { get; }
    internal TimeSpan ReadyTimeout { get; }

    internal string ReadyEventName => ReadyEventPrefix + AppPid.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 계약 C2 인자 문자열 + Phase 49 선택 인자(계약 C12). 경로 값은 항상 큰따옴표로 감싼다(사용자 폴더에 공백이 흔함 — 계약 표기 그대로).
    /// 경로에 큰따옴표가 들어 있으면(Windows 경로에는 올 수 없음) <see cref="ArgumentException"/>.
    /// <para>선택 인자는 C2 인자 뒤에 붙인다 — <c>--current &lt;4자리&gt;</c>(<paramref name="currentVerCode"/>가 있을 때), <c>--compact</c>(<paramref name="compact"/>).
    /// 둘 다 없으면 Phase 47과 같은 문자열이다. 새 앱 준비됨 이벤트 이름(C12 초안의 <c>--app-ready</c>)은 넘기지 않는다 — 로딩창 exe가 자기 PID로
    /// 정해 새 앱에 환경 변수로 넘긴다(계약 C13).</para>
    /// </summary>
    internal static string BuildArguments(
        string setupPath, string appExePath, int appPid, bool relaunchInTray, string targetVerCode, string readyEventName,
        string? currentVerCode = null, bool compact = false)
    {
        var builder = new StringBuilder();
        builder.Append("--setup ").Append(QuotePath(setupPath, nameof(setupPath)))
            .Append(" --app ").Append(QuotePath(appExePath, nameof(appExePath)))
            .Append(" --pid ").Append(appPid.ToString(CultureInfo.InvariantCulture))
            .Append(" --mode ").Append(relaunchInTray ? "tray" : "normal")
            .Append(" --target ").Append(targetVerCode)
            .Append(" --ready ").Append(readyEventName);
        if (currentVerCode is not null)
            builder.Append(" --current ").Append(currentVerCode);
        if (compact)
            builder.Append(" --compact");
        return builder.ToString();
    }

    /// <summary>
    /// 핸드오프 실행. 실패는 결과로 돌려준다. 호출자 취소는 <see cref="OperationCanceledException"/>(띄운 로딩창 exe는 강제 종료한 뒤).
    /// </summary>
    internal async Task<HandoffResult> HandOffAsync(HandoffRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();

        // 컴팩트 여부는 앱이 기동 때 실제로 고른 모드(App이 UpdaterDisplay에 기록, D25) — 이 클래스는 WPF를 모른다.
        string arguments = BuildArguments(request.SetupPath, AppExePath, AppPid, request.RelaunchInTray, request.TargetVerCode, ReadyEventName,
            request.CurrentVerCode, UpdaterDisplay.IsCompact);
        string source = Path.Combine(UpdaterSourceDirectory, UpdaterExeName);
        string copyDirectory = Path.Combine(TempRoot, _clock().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        string copyPath = Path.Combine(copyDirectory, UpdaterExeName);

        if (Mode == HandoffMode.RecordOnly)
        {
            FileLogger.Info(LogCategory.Update, $"[핸드오프] 기록만(실행 안 함) — {copyPath} {arguments}");
            return HandoffResult.Succeeded(arguments, copyPath, null, recordedOnly: true);
        }

        // 1) 원본 확인
        if (!File.Exists(source))
            return Fail(HandoffFailure.UpdaterMissing, $"로딩창 exe 없음: {source}", arguments, null, null);

        // 2) %TEMP% 사본(매번 새 폴더 — 이전 사본이 잠겨 있어도 충돌 없음)
        try
        {
            copyDirectory = MakeUniqueDirectory(copyDirectory);
            copyPath = Path.Combine(copyDirectory, UpdaterExeName);
            File.Copy(source, copyPath, overwrite: false);
            // 설정 파일(.exe.config)이 있으면 같이 둔다(없어도 실행에는 지장 없음).
            string config = source + ".config";
            if (File.Exists(config))
                File.Copy(config, copyPath + ".config", overwrite: false);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException
                                   || ex is ArgumentException || ex is System.Security.SecurityException)
        {
            return Fail(HandoffFailure.CopyFailed, $"임시 폴더 복사 실패: {ex.GetType().Name}: {ex.Message}", arguments, copyPath, null, copyDirectory);
        }

        // 3) 준비됨 이벤트(앱이 만든다 — 로딩창 exe는 열어서 Set)
        EventWaitHandle readyEvent;
        try
        {
            readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName, out bool createdNew);
            if (!createdNew)
                readyEvent.Reset(); // 같은 프로세스의 이전 시도가 남긴 신호를 지운다.
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is WaitHandleCannotBeOpenedException
                                   || ex is ArgumentException)
        {
            return Fail(HandoffFailure.EventFailed, $"준비됨 이벤트 생성 실패: {ex.GetType().Name}: {ex.Message}", arguments, copyPath, null, copyDirectory);
        }

        using (readyEvent)
        {
            // 4) 실행
            // ShellExecute로 실행한다(Phase 49 P49-6 E2E A0 결함 수정). UseShellExecute=false는 CreateProcess(bInheritHandles=TRUE)라
            // 이 앱의 상속 가능 핸들(.NET Framework 소켓 — 결제 서버 8002 리스닝 소켓 등)이 로딩창 exe로, 다시 새 앱으로 넘어가
            // 옛 앱이 끝난 뒤에도 8002가 열려 새 앱이 리스닝에 실패했다. ShellExecuteEx는 핸들을 물려주지 않는다.
            // 관리자 권한: 로딩창 exe는 asInvoker라 ShellExecute(동사 없음 = open)로도 이 앱의 토큰(관리자)을 그대로 받는다 — 로딩창 exe가 시작 로그에 권한을 남긴다.
            // 인자 문자열·작업 폴더·준비됨 이벤트(이름으로 엶)는 이전과 같다.
            Process? process;
            try
            {
                var startInfo = new ProcessStartInfo(copyPath, arguments)
                {
                    UseShellExecute = true,
                    WorkingDirectory = copyDirectory,
                };
                FileLogger.Info(LogCategory.Update, $"[핸드오프] 로딩창 exe 실행(ShellExecute — 핸들 상속 없음) — {copyPath} {arguments}");
                process = Process.Start(startInfo);
                if (process is null)
                {
                    // ShellExecute는 새 프로세스 핸들을 못 받으면 null을 준다(exe 실행에서는 드묾). 떠 있는데 놓치면 앱이 살아 있는 채 설치가
                    // 시작될 수 있으므로 사본 경로로 찾아 본다. 못 찾으면 실행 실패로 본다.
                    process = FindProcessByPath(copyPath);
                    if (process is null)
                        return Fail(HandoffFailure.StartFailed, "로딩창 exe 실행 실패(ShellExecute가 프로세스를 돌려주지 않았고 사본 경로로도 찾지 못함)", arguments, copyPath, null, copyDirectory);
                    FileLogger.Warn(LogCategory.Update, $"[핸드오프] ShellExecute가 프로세스를 돌려주지 않아 사본 경로로 찾음 — PID {process.Id}");
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException
                                       || ex is IOException || ex is UnauthorizedAccessException)
            {
                return Fail(HandoffFailure.StartFailed, $"로딩창 exe 실행 실패: {ex.GetType().Name}: {ex.Message}", arguments, copyPath, null, copyDirectory);
            }

            using (process)
            {
                int pid = process.Id;

                // 5) 준비됨 대기(최대 ReadyTimeout). 로딩창 exe가 먼저 끝나면 즉시 실패.
                var watch = Stopwatch.StartNew();
                while (true)
                {
                    if (readyEvent.WaitOne(0))
                    {
                        FileLogger.Info(LogCategory.Update,
                            $"[핸드오프] 준비됨 수신({watch.ElapsedMilliseconds}ms) — 로딩창 exe PID {pid}");
                        return HandoffResult.Succeeded(arguments, copyPath, pid, recordedOnly: false);
                    }

                    if (process.HasExited)
                    {
                        // 끝나기 직전에 Set했을 수도 있으니 한 번 더 본다.
                        if (readyEvent.WaitOne(0))
                        {
                            FileLogger.Info(LogCategory.Update, $"[핸드오프] 준비됨 수신(로딩창 exe는 이미 끝남) — PID {pid}");
                            return HandoffResult.Succeeded(arguments, copyPath, pid, recordedOnly: false);
                        }
                        return Fail(HandoffFailure.UpdaterExitedEarly,
                            $"로딩창 exe가 준비됨 전에 끝남(종료 코드 {SafeExitCode(process)}, {watch.ElapsedMilliseconds}ms)", arguments, copyPath, pid, copyDirectory);
                    }

                    if (watch.Elapsed >= ReadyTimeout)
                    {
                        KillQuietly(process);
                        return Fail(HandoffFailure.ReadyTimeout,
                            $"준비됨 대기 {ReadyTimeout.TotalSeconds:0.#}초 초과 — 로딩창 exe(PID {pid}) 강제 종료", arguments, copyPath, pid, copyDirectory);
                    }

                    if (cancellationToken.IsCancellationRequested)
                    {
                        KillQuietly(process);
                        FileLogger.Info(LogCategory.Update, $"[핸드오프] 호출자가 취소함 — 로딩창 exe(PID {pid}) 강제 종료");
                        TryDeleteDirectory(copyDirectory);
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    try
                    {
                        await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // 위 취소 분기에서 정리한다.
                    }
                }
            }
        }
    }

    private static HandoffResult Fail(HandoffFailure failure, string message, string arguments, string? updaterPath, int? pid, string? copyDirectory = null)
    {
        FileLogger.Error(LogCategory.Update, $"[핸드오프] 실패({failure}) — {message}");
        if (copyDirectory is not null)
            TryDeleteDirectory(copyDirectory);
        return HandoffResult.Failed(failure, message, arguments, updaterPath, pid);
    }

    private static string QuotePath(string path, string paramName)
    {
        if (string.IsNullOrEmpty(path) || path.IndexOf('"') >= 0)
            throw new ArgumentException($"경로가 비었거나 큰따옴표가 들어 있음: {path}", paramName);
        // 끝이 \이면 CommandLineToArgv가 \" 를 따옴표 문자로 읽는다 — 파일 경로라 생기지 않지만 방어적으로 두 번 쓴다.
        string body = path.EndsWith("\\", StringComparison.Ordinal) ? path + "\\" : path;
        return "\"" + body + "\"";
    }

    private static string MakeUniqueDirectory(string directory)
    {
        string candidate = directory;
        for (int i = 2; Directory.Exists(candidate); i++)
            candidate = directory + "_" + i.ToString(CultureInfo.InvariantCulture);
        Directory.CreateDirectory(candidate);
        return candidate;
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is NotSupportedException)
        {
            FileLogger.Warn(LogCategory.Update, $"[핸드오프] 로딩창 exe 강제 종료 실패: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // 강제 종료 직후 사본이 아직 잠겨 있을 수 있다 — ④ 종료 뒤 정리(UpdateConfirmReporter)가 다시 지운다.
            FileLogger.Warn(LogCategory.Update, $"[핸드오프] 임시 사본 정리 실패(무시): {directory} — {ex.GetType().Name}");
        }
    }

    /// <summary>실행 파일 경로가 <paramref name="exePath"/>인 프로세스(로딩창 exe 사본 — 사본 폴더는 매번 새로 만들어 겹치지 않음). 없으면 null.</summary>
    private static Process? FindProcessByPath(string exePath)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        foreach (Process candidate in Process.GetProcessesByName(name))
        {
            try
            {
                if (string.Equals(candidate.MainModule?.FileName, exePath, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                // 다른 권한의 프로세스 등 — 건너뛴다.
            }
            candidate.Dispose();
        }
        return null;
    }

    private static string SafeExitCode(Process process)
    {
        try { return process.ExitCode.ToString(CultureInfo.InvariantCulture); }
        catch (InvalidOperationException) { return "?"; }
    }

    private static string GetAppExePath() =>
        typeof(UpdaterHandoff).Assembly.Location is { Length: > 0 } location
            ? location
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "KFTCTaxCAP.exe");

    private static int CurrentProcessId()
    {
        using Process current = Process.GetCurrentProcess();
        return current.Id;
    }
}
