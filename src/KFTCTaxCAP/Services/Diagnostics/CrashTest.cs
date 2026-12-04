using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-3(docs/operations/PRD.md §7.7) — 개발용 인자 <c>--crash-test &lt;종류&gt;</c>로 앱을 일부러 죽인다. 덤프·다음 기동 판정(<c>S13</c>)이
/// 사유별로 남는지 확인하는 용도다. 배포 빌드(<c>KFTC_DISTRIBUTION</c>)는 <c>App.OnStartup</c>이 인자를 버리므로 여기까지 오지 않는다.
///
/// 방식마다 이름이 드러나는 메서드를 따로 두고 인라인을 막는다 — 덤프 스택에서 어느 방식으로 죽었는지 바로 알아보게.
/// WPF 타입에 의존하지 않는다(계층 규칙). 어느 스레드에서 부르는지는 호출자(App)가 정한다 — <see cref="ThrowOnUiThread"/>는 UI 스레드에서 불러야 한다.
/// </summary>
internal static class CrashTest
{
    /// <summary>받는 종류(소문자). 순서는 PRD §7.7 표 그대로.</summary>
    public static readonly string[] Kinds = { "ui", "thread", "av", "native-thread", "stackoverflow", "failfast" };

    public static bool IsKnownKind(string kind) => Array.IndexOf(Kinds, kind) >= 0;

    /// <summary>
    /// 지정한 방식으로 죽는다. 죽기 직전 INFO 한 줄을 남긴다(FileLogSink는 동기 기록이라 프로세스가 곧 끝나도 남는다).
    /// <c>thread</c>·<c>native-thread</c>는 다른 스레드를 띄우고 바로 돌아온다(그 스레드가 프로세스를 끝낸다).
    /// </summary>
    public static void Crash(string kind)
    {
        FileLogger.Info(LogCategory.App, $"[crash-test] {kind} 지금 종료 시작");
        switch (kind)
        {
            case "ui": ThrowOnUiThread(); break;
            case "thread": ThrowOnWorkerThread(); break;
            case "av": WriteToNullAddress(); break;
            case "native-thread": RaiseOnNativeThread(); break;
            case "stackoverflow": RecurseForever(0); break;
            case "failfast": FailFastNow(); break;
            default: FileLogger.Warn(LogCategory.App, $"[crash-test] 모르는 종류 — {kind}"); break;
        }
    }

    /// <summary><c>ui</c> — 호출한(UI) 스레드에서 처리되지 않은 관리 예외. <c>DispatcherUnhandledException</c> 기록 뒤 프로세스 종료(.NET 1026 + 1000 <c>e0434352</c>).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowOnUiThread()
    {
        throw new InvalidOperationException("[crash-test] ui — UI 스레드 처리되지 않은 예외 시험");
    }

    /// <summary><c>thread</c> — 새 관리 스레드에서 처리되지 않은 관리 예외.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowOnWorkerThread()
    {
        var thread = new Thread(ThrowOnWorkerThreadBody) { IsBackground = true, Name = "crash-test thread" };
        thread.Start();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOnWorkerThreadBody()
    {
        throw new InvalidOperationException("[crash-test] thread — 작업 스레드 처리되지 않은 예외 시험");
    }

    /// <summary>
    /// <c>av</c> — 잘못된 주소 쓰기(메모리 접근 위반). P/Invoke로 부른 네이티브 코드(<c>ntdll!RtlZeroMemory</c>) 안에서 주소 0에 쓴다 —
    /// "우리 코드가 부른 DLL 안에서 죽음"(PRD §7.2)의 대역이다. 1000 예외 코드 <c>c0000005</c>·죽은 모듈 <c>ntdll.dll</c>, 1026에 이 메서드까지의 스택.
    /// <para>
    /// <c>Marshal.WriteInt32(IntPtr.Zero, 0)</c>는 쓰지 않는다 — net48에서는 관리 코드 안 널 주소 쓰기를 <c>Marshal</c>이 관리 예외
    /// <c>AccessViolationException</c>으로 바꿔 던져, 1000 예외 코드가 <c>e0434352</c>(CLR 예외)로 남는다(2026-12-04 실측). PRD §7.7이 기대하는
    /// <c>0xc0000005</c>가 나오지 않는다.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WriteToNullAddress()
    {
        RtlZeroMemory(IntPtr.Zero, new UIntPtr(4));
    }

    [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")]
    private static extern void RtlZeroMemory(IntPtr destination, UIntPtr length);

    /// <summary>
    /// <c>native-thread</c> — CLR이 모르는 순수 네이티브 스레드에서 예외(리더기 DLL 콜백 스레드에서 죽는 경우의 대역).
    /// <para>
    /// 시작 루틴으로 관리 대리자를 넘기면 역 P/Invoke 썽크가 그 스레드를 CLR 스레드로 만들어 버리므로 쓰지 않는다. 대신 <c>CreateThread</c>의
    /// 시작 주소로 잘못된 주소 <c>1</c>을 준다 — 새 스레드는 <c>BaseThreadInitThunk</c>에서 곧장 주소 1로 뛰어 그 자리에서 <c>0xc0000005</c>
    /// (실행 위반)로 죽는다. 관리 코드는 한 줄도 돌지 않지만 Application Error 1000(죽은 모듈 <c>unknown</c>, 오프셋 <c>0x00000001</c>)과
    /// 함께 .NET Runtime 1026도 남는다(P59-3 실측: "예외 코드 c0000005, 예외 주소 00000001" — 관리 스택 없음). <c>RaiseException</c>을 시작 주소로 바로 쓰면 인자 4개 중 3개가 스택 쓰레기라 결과가 일정하지 않다.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RaiseOnNativeThread()
    {
        IntPtr handle = CreateThread(IntPtr.Zero, UIntPtr.Zero, new IntPtr(1), IntPtr.Zero, 0, out uint threadId);
        if (handle == IntPtr.Zero)
        {
            FileLogger.Error(LogCategory.App, $"[crash-test] native-thread — CreateThread 실패(오류 {Marshal.GetLastWin32Error()})");
            return;
        }
        FileLogger.Info(LogCategory.App, $"[crash-test] native-thread — 네이티브 스레드 {threadId} 시작(시작 주소 0x1)");
        CloseHandle(handle);
    }

    /// <summary><c>stackoverflow</c> — 무한 재귀. 반환값을 더해 꼬리 호출이 되지 않게 한다(<c>0xc00000fd</c>, <c>UnhandledException</c> 안 불림).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RecurseForever(int depth)
    {
        return RecurseForever(depth + 1) + depth;
    }

    /// <summary><c>failfast</c> — <see cref="Environment.FailFast(string)"/>(<c>UnhandledException</c> 안 불림).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FailFastNow()
    {
        Environment.FailFast("[crash-test] failfast — Environment.FailFast 시험");
    }

    // WINAPI(stdcall) — DllImport 기본 호출 규약(Winapi)이 x86에서 stdcall이다.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateThread(IntPtr lpThreadAttributes, UIntPtr dwStackSize, IntPtr lpStartAddress,
        IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
