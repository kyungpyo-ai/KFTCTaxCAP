namespace KFTCTaxCAP.Services.Payment;

/// <summary>
/// 결제 알림창(<see cref="ViewModels.PaymentNoticeViewModel"/>, PRD §5.2)이 표시할 수 있는 4가지 화면 상태.
/// Phase 15의 결제 워커(Services 계층)가 이 값을 넘겨 화면을 전환시키므로, ViewModels가 아니라
/// Services 아래에 둔다(계층 규칙: ViewModels → Services 단방향, Services는 ViewModels 타입을 모른다.
/// docs/payment_relay/development_plan.md P13-2). WPF 타입은 참조하지 않는 순수 열거형이다.
/// </summary>
public enum PaymentNoticeState
{
    /// <summary>IC 카드 삽입 요청 — "그림과 같이 카드를 넣어주세요." (PRD §5.2 BG_IMG_IC)</summary>
    IcCardRequest,

    /// <summary>MS(마그네틱, Fallback) 카드 리딩 요청 — "그림과 같이 카드를 긁어주세요." (BG_IMG_MS)</summary>
    FallbackCardRequest,

    /// <summary>VAN 서버 통신 중 — "처리 중입니다." (BG_IMG_PROCESSING, 2026-10-12 이전 "거래중입니다."). 이 상태에서는 취소가 막힌다
    /// (development_plan.md P13-2 "취소 가능 구간" — 이 Phase 시각 데모 범위에서는 버튼 IsEnabled에만 반영).</summary>
    VanProcessing,

    /// <summary>카드 비밀번호(PIN) 입력 요청 — <c>902614</c>(신용카드 승인요청) 전용, 카드리딩 성공
    /// 후 화면 키패드로 4자리를 입력받는다(docs/payment_relay/development_plan.md Phase 18). 이 상태는
    /// <see cref="VanProcessing"/>이 아니므로 취소가 계속 가능하다(<c>PaymentNoticeViewModel.IsCancelAllowed</c>
    /// 판정식이 그대로 적용됨 — 이 값을 추가해도 그 식을 고칠 필요가 없다).</summary>
    PinEntry,

    /// <summary>IC 카드 재삽입 요청 — 리더기 <c>0x3B</c> 응답코드 <c>12</c>("MS거래 불가! IC카드로 진행", IC 카드를 MS로 긁음,
    /// 암호화리더기설계서 p.10) 뒤 재요청 동안 보인다. 카드 그림·애니메이션은 <see cref="IcCardRequest"/>와 같고 문구만
    /// "그림과 같이 IC 카드를 넣어주세요. / IC칩이 있는 카드는 긁지 말고 넣어주세요."(배지 "IC 우선 거래")로 바뀐다(2026-12-02 보안인증
    /// 수정사항 3, 사용자 확정 — 07이 MS 화면으로 바뀌는 것과 같은 방식). 취소 가능(VanProcessing이 아님). 순서값을 바꾸지
    /// 않으려고 맨 뒤에 둔다.</summary>
    IcRetryCardRequest,
}
