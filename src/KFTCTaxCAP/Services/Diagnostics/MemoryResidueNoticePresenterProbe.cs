using System;
using KFTCTaxCAP.Services.Payment;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 51 P51-3 — 결제 알림창 상태 알림 데코레이터(<c>--memscan-test hw|self</c> 전용, 운영 경로에는 배선하지 않는다).
/// 원래 presenter에 모든 호출을 그대로 넘기고, 상태 전이를 보고 양성 대조 시점을 잡는다(PRD §4.8.4):
/// <list type="bullet">
/// <item>902614 — <c>ChangeState(PinEntry)</c>(카드데이터가 아직 쓰이는 시점, PIN 입력 대기 진입).</item>
/// <item>800000 — 카드 요청(<c>IcCardRequest</c>/<c>FallbackCardRequest</c>)을 거친 거래에서 PIN 단계 없이 <c>VanProcessing</c>에 들어갈 때.</item>
/// <item>501008 — 카드 요청 없이 곧바로 <c>Show(VanProcessing)</c> → 양성 대조 없음(패턴도 없다).</item>
/// </list>
/// 거래 하나 = <c>Show</c> ~ <c>Close</c>. <c>Show</c>는 실행기에 "거래 시작"으로 알린다(대기 중 다음 거래 판단용).
///
/// <b>이벤트</b>: <see cref="Canceled"/>·<see cref="PinEntered"/>는 구독·해제를 원래 presenter에 그대로 넘긴다(이 클래스는
/// 대리자를 보관하지 않는다) — 발화 순서·스레드·sender가 원래와 같다. 결제 흐름은 sender를 쓰지 않는다.
///
/// <b>순서</b>: 원래 presenter 호출을 먼저 하고 그 뒤에 검사한다 — 화면 상태가 먼저 바뀌고, 결제 흐름의 구독 순서
/// (<c>PinEntered</c> 구독 → <c>ChangeState(PinEntry)</c>)도 그대로다. 양성 대조는 호출 스레드(결제 워커)를 검사 시간만큼
/// 막는다(소요 시간을 로그로 남김). 검사 예외는 결제 흐름으로 새지 않는다.
/// </summary>
internal sealed class MemoryResidueNoticePresenterProbe : IPaymentNoticePresenter
{
    private readonly IPaymentNoticePresenter _inner;
    private readonly MemoryResidueRoundRunner _runner;
    private readonly object _lock = new object();

    // 이번 거래(Show ~ Close) 상태.
    private bool _cardRequested;
    private bool _pinEntrySeen;
    private bool _positiveControlDone;

    internal MemoryResidueNoticePresenterProbe(IPaymentNoticePresenter inner, MemoryResidueRoundRunner runner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    /// <summary>감싼 원래 presenter.</summary>
    internal IPaymentNoticePresenter Inner => _inner;

    public event EventHandler? Canceled
    {
        add => _inner.Canceled += value;
        remove => _inner.Canceled -= value;
    }

    public event EventHandler<PinEnteredEventArgs>? PinEntered
    {
        add => _inner.PinEntered += value;
        remove => _inner.PinEntered -= value;
    }

    public void Show(PaymentNoticeState state)
    {
        _runner.NotifyTransactionActivity();
        _inner.Show(state);
        OnStateEntered(state);
    }

    public void ChangeState(PaymentNoticeState state)
    {
        _inner.ChangeState(state);
        OnStateEntered(state);
    }

    public void Close()
    {
        _inner.Close();
        lock (_lock)
        {
            _cardRequested = false;
            _pinEntrySeen = false;
            _positiveControlDone = false;
        }
    }

    private void OnStateEntered(PaymentNoticeState state)
    {
        string? trigger = null;
        lock (_lock)
        {
            switch (state)
            {
                case PaymentNoticeState.IcCardRequest:
                case PaymentNoticeState.FallbackCardRequest:
                case PaymentNoticeState.IcRetryCardRequest:
                    _cardRequested = true;
                    break;
                case PaymentNoticeState.PinEntry:
                    _pinEntrySeen = true;
                    if (!_positiveControlDone)
                    {
                        _positiveControlDone = true;
                        trigger = "PIN 입력 대기 진입(902614)";
                    }

                    break;
                case PaymentNoticeState.VanProcessing:
                    if (_cardRequested && !_pinEntrySeen && !_positiveControlDone)
                    {
                        _positiveControlDone = true;
                        trigger = "VAN 처리 진입(800000)";
                    }

                    break;
            }
        }

        if (trigger == null)
            return;

        try
        {
            _runner.RunPositiveControl(trigger);
        }
        catch
        {
            // RunPositiveControl은 던지지 않지만, 결제 흐름 보호를 위해 한 번 더 막는다.
        }
    }
}
