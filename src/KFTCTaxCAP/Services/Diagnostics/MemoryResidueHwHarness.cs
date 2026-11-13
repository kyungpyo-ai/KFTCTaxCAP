using System;
using KFTCTaxCAP.Services.Payment;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 51 P51-3 — <c>--memscan-test hw</c> 배선(docs/operations/development_plan.md P51-3, PRD §4.8.4~§4.8.5).
/// <c>App.OnStartup</c>의 hw 분기에서만 부른다 — 인자 없는 실행·배포 빌드(<c>KFTC_DISTRIBUTION</c>은 인자를 버린다)에서는
/// 이 클래스가 쓰이지 않아 관측 장치(<see cref="MemoryResidueProbe.Observer"/>)는 null, 알림창·처리 위임은 원래 그대로다.
///
/// 하는 일: ① 관측 장치 설정(설정 직전 상태를 로그로 — CP1 L-6), ② 회차 실행기(② 대기 30초) 시작, ③ 운영 알림창을
/// 상태 알림 데코레이터로 감싸 돌려준다. 처리 위임 감싸기(응답코드 수집)는 호출자가 <see cref="MemoryResidueRoundRunner.WrapProcessor"/>로 한다.
/// 음성 대조는 hw에서 하지 않는다(패턴이 실카드 거래에서만 생긴다 — P51-3).
/// </summary>
internal static class MemoryResidueHwHarness
{
    internal const string Tag = "[memscan-hw]";

    /// <summary>② 검사까지 대기(PRD §4.8.4 "종료 30초 뒤").</summary>
    internal static readonly TimeSpan DelayedScanWait = TimeSpan.FromSeconds(30);

    /// <summary>hw 모드 실행기(설정 전 null).</summary>
    internal static MemoryResidueRoundRunner? Runner { get; private set; }

    /// <summary>관측 장치·실행기를 설정하고 감싼 알림창을 돌려준다. 두 번째 호출은 경고만 남기고 원래 presenter를 그대로 돌려준다.</summary>
    internal static IPaymentNoticePresenter Install(IPaymentNoticePresenter productionPresenter, out MemoryResidueRoundRunner? runner)
    {
        if (Runner != null)
        {
            FileLogger.Warn(LogCategory.App, $"{Tag} 이미 설정됨 — 다시 설정하지 않음");
            runner = null;
            return productionPresenter;
        }

        IMemoryResidueObserver? before = MemoryResidueProbe.Observer;
        FileLogger.Info(LogCategory.App,
            $"{Tag} 관측 장치 설정 직전 상태: Observer={(before == null ? "null" : before.GetType().Name)}");

        var observer = new MemoryResidueObserver();
        MemoryResidueProbe.Observer = observer;
        runner = new MemoryResidueRoundRunner(observer, Tag, DelayedScanWait);
        runner.Start();
        Runner = runner;

        FileLogger.Info(LogCategory.App,
            $"{Tag} 관측 장치 설정 완료: Observer={MemoryResidueProbe.Observer?.GetType().Name ?? "null"} · 알림창 데코레이터 배선 · " +
            $"양성 대조=902614 PIN 입력 대기 진입 / 800000 VAN 처리 진입 · 본 판정=거래 종료 ① 즉시 ② {MemoryResidueRoundRunner.FormatWait(DelayedScanWait)} 뒤 ③ 강제 GC 뒤(기록만)");
        return new MemoryResidueNoticePresenterProbe(productionPresenter, runner);
    }
}
