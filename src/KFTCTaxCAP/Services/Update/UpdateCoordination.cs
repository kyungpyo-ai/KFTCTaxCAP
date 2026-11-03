using System;
using System.Collections.Generic;

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// 같은 프로세스 안에서 업데이트 엔진(<see cref="UpdateEngine"/> — <c>--update-apply</c>, Phase 48 수동 업데이트)과 ④ 완료 보고기
/// (<see cref="UpdateConfirmReporter"/>)가 겹칠 때의 상호 배제(development_plan.md Phase 47 CP1 L-2).
///
/// <para>막는 것 두 가지:
/// <list type="number">
/// <item><b>정리가 엔진 파일을 지움</b> — 보고기의 정리(<c>update\*</c>·<c>%TEMP%\KFTCTaxCAP_update\*</c>)가 엔진이 방금 푼 <c>update\&lt;목표&gt;</c>나
/// 로딩창 exe 사본을 지우는 것. → 정리는 <see cref="Sync"/> 잠금 안에서 엔진이 실행 중이 아닐 때만 하고, 엔진은 같은 잠금 안에서 실행 표시를
/// 켠다(정리가 도는 동안 엔진은 시작을 잠깐 기다린다 — 파일 몇 개 삭제라 짧다). 핸드오프에 성공하면 표시를 끄지 않는다(곧 앱이 끝나고,
/// 설치 파일·사본이 쓰이는 중이므로).</item>
/// <item><b>원복이 끝난 대기를 되살림</b> — 엔진이 이전 대기 X를 기억한 뒤 목표 Y를 쓰고, 그사이 보고기가 X를 종료 처리(성공·거절·불일치)했는데,
/// 엔진 핸드오프가 실패해 X를 원복하는 것(④ 재전송·중복 보고). → 보고기는 종료 처리한 버전을 <see cref="MarkPendingConcluded"/>로 남기고,
/// 엔진의 원복은 잠금 안에서 "지금 값이 엔진이 쓴 Y일 때만", "X가 종료 처리되지 않았을 때만" 한다(종료됐으면 원복 대신 삭제).</item>
/// </list></para>
/// 프로세스 전역 정적 상태다(엔진·보고기 모두 앱 수명에 하나씩이라 DI 없이 둔다 — <c>App</c> 정적 접근점과 같은 이유). 종료 처리 기록은
/// 키 경로별로 구분한다(하네스가 별도 하위 키를 쓰므로).
/// </summary>
internal static class UpdateCoordination
{
    /// <summary>대기 레지스트리 읽기-비교-쓰기·정리·엔진 실행 표시를 묶는 잠금.</summary>
    internal static readonly object Sync = new();

    private static int _activeEngines;
    private static readonly HashSet<string> ConcludedPending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>엔진이 실행 중(또는 핸드오프 성공 뒤 앱 종료 대기 중)인가. 잠금 밖에서 읽으면 참고값이다.</summary>
    internal static bool IsEngineActive
    {
        get { lock (Sync) return _activeEngines > 0; }
    }

    /// <summary>엔진 실행 표시 켜기. 보고기 정리가 도는 중이면 끝날 때까지 기다린다.</summary>
    internal static void EnterEngine()
    {
        lock (Sync) _activeEngines++;
    }

    /// <summary>엔진 실행 표시 끄기(핸드오프 성공이 아닌 모든 종료 — 실패·취소·예외·기록 전용 핸드오프).</summary>
    internal static void ExitEngine()
    {
        lock (Sync)
        {
            if (_activeEngines > 0)
                _activeEngines--;
        }
    }

    /// <summary>보고기가 대기 <paramref name="verCode"/>를 종료 처리함(잠금 안에서 부른다).</summary>
    internal static void MarkPendingConcluded(string keyPath, string verCode)
    {
        lock (Sync) ConcludedPending.Add(keyPath + "|" + verCode);
    }

    /// <summary>대기 <paramref name="verCode"/>가 이 프로세스에서 이미 종료 처리됐는가.</summary>
    internal static bool IsPendingConcluded(string keyPath, string? verCode)
    {
        if (verCode is null)
            return false;
        lock (Sync) return ConcludedPending.Contains(keyPath + "|" + verCode);
    }

    /// <summary>하네스·자체 검사 전용 — 상태 초기화.</summary>
    internal static void ResetForTest()
    {
        lock (Sync)
        {
            _activeEngines = 0;
            ConcludedPending.Clear();
        }
    }
}
