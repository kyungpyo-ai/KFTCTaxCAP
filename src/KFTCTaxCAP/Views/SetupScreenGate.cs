using System;
using System.Threading;
using KFTCTaxCAP.Services.Payment;

namespace KFTCTaxCAP.Views;

/// <summary>
/// Phase 15(docs/payment_relay/development_plan.md P15-4) — <see cref="ISetupScreenGate"/>의 운영
/// 구현. <see cref="ReaderSetupWindow"/>와 가맹점 설정 화면(<c>ShopSetupWindow</c>, Phase 23)이 각각
/// (워밍업이 아닌) 실제로 열려 있는 인스턴스 수를 같은 카운터에 합산한다 — <b>리더기 설정 화면과
/// 가맹점 설정 화면 둘 다 센다</b>(PRD.md §2.7, 2026-09-01 사용자 확정으로 게이트를 재사용).
///
/// 등록/해제 지점을 이 클래스가 아니라 각 화면 자신의 <c>Loaded</c>/<c>Closed</c>에 두는 이유: 호출자가
/// "창을 열 때마다 잊지 않고 알려야 한다"는 규칙을 지킬 필요가 없게 하기 위함이다(창 자신이 자기
/// 생애주기를 보고한다) — 창 생성/종료 지점이 여러 곳(정상 오픈, <c>HomeWindow.WarmUpReaderSetupWindow</c>의
/// 워밍업 인스턴스)이라도 이 카운터를 건드리는 코드는 늘지 않는다.
///
/// 워밍업 인스턴스(<see cref="ReaderSetupWindow.IsWarmupInstance"/>)는 화면 밖에서 만들어졌다가
/// <c>Loaded</c> 직후 바로 닫히는 순수 성능 최적화용 인스턴스라 사용자에게 보이지 않는다 — 이
/// 인스턴스를 카운트에 포함시키면 앱 기동 직후 짧은 순간 결제 요청이 스푸리어스하게 거부될 수
/// 있으므로, <see cref="ReaderSetupWindow"/>가 등록을 호출할 때 그 판단을 자신이 하고 워밍업이면
/// 아예 호출하지 않는다(이 클래스는 그 판단을 모른다 — 호출 여부만으로 카운트한다). 가맹점 설정
/// 화면은 워밍업 인스턴스가 없으므로 이 분기 자체가 필요 없다.
///
/// <see cref="Interlocked"/>로 여닫음: 창은 UI 스레드에서만 열리고 닫히므로 실제 경합은 없지만,
/// <see cref="IsSetupScreenOpen"/>은 결제 워커 스레드(별도 스레드)에서 읽으므로 그 읽기/쓰기 사이의
/// 메모리 가시성을 보장하기 위해 원자적 연산을 쓴다.
///
/// Phase 23(docs/operations/development_plan.md P23-2)에서 <c>ReaderSetupWindowGate</c>에서
/// 리네임했다 — 순수 리네임이며 동작은 바뀌지 않았다.
/// </summary>
internal sealed class SetupScreenGate : ISetupScreenGate
{
    private int _openCount;

    /// <summary>2026-11-17 P51-5 전 최종 점검 #3 — 읽기를 <c>Interlocked</c>(완전 펜스)로 한다. 결제 워커는
    /// <c>TransactionQueue._isProcessing = true</c>(쓰기) 뒤에 이 값을 읽고, 홈 화면은 <see cref="TryReserve"/>에서
    /// 등록(쓰기) 뒤에 <c>IsProcessing</c>을 읽는다. 두 쪽 모두 "쓰기 → 펜스 → 읽기"라 적어도 한쪽은 반드시 상대의
    /// 쓰기를 본다(volatile 읽기만으로는 앞선 쓰기와 순서가 바뀔 수 있다).</summary>
    public bool IsSetupScreenOpen => Interlocked.CompareExchange(ref _openCount, 0, 0) > 0;

    internal void Register() => Interlocked.Increment(ref _openCount);

    internal void Unregister() => Interlocked.Decrement(ref _openCount);

    /// <summary>
    /// 2026-11-17 P51-5 전 최종 점검 #3 — 설정 화면을 열기 <b>전에</b> 게이트를 먼저 잡는다. 예전에는 "결제 중인가"를
    /// 확인한 뒤 창의 <c>Loaded</c>에서야 등록해, 그 사이(창 생성·레이아웃 수백 ms)에 큐에서 나온 거래가 게이트를 통과해
    /// 설정 창과 결제가 같은 리더기를 동시에 썼다. 이제 등록 → <paramref name="isPaymentProcessing"/> 확인 순서이고,
    /// 결제 중이면 바로 해제하고 false를 돌려준다. true면 호출자가 창이 닫힌 뒤 <see cref="Unregister"/>를 한 번 부른다
    /// (창 자신의 Loaded/Closed 등록은 그대로 둔다 — 카운터라 겹쳐도 짝이 맞는다).
    /// </summary>
    internal bool TryReserve(Func<bool> isPaymentProcessing)
    {
        Register();
        if (isPaymentProcessing())
        {
            Unregister();
            return false;
        }

        return true;
    }
}
