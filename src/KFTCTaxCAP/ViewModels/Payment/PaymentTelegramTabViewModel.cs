using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Services.Pos;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.ViewModels.Payment;

/// <summary>
/// Phase 29 P29-6(docs/payment_relay/development_plan.md "P29-6", PRD.md §12.5) — 결제 화면 탭 1개
/// (501008/800000/902614 중 하나)의 ViewModel. 요청 필드 목록(편집 가능) + 응답 필드 목록(읽기전용) +
/// 임의값 재생성/전송 커맨드를 갖는다.
///
/// <b>2026-09-18 사용자 지적으로 UI 재작업</b> — 처음엔 DataGrid 표 + hex/CP949 원문 패널까지 보여주는
/// "엔지니어 진단 화면"으로 만들었으나, 참고 이미지(<c>docs/home_reader_setup/screenshots/pay_screen.png</c>)
/// 처럼 "레이블+값" 카드/행 목록만 보여주는 쪽으로 단순화했다 — 원문 hex/텍스트 패널은 화면에서 완전히
/// 뺐다(development_plan.md P29-6 원문 지시보다 이 사용자 확정이 우선). 그 대신 실제 소켓에 나가는
/// 바이트는 여전히 <see cref="_requestTelegram"/>이 정확히 들고 있다 — 화면에 보여주지 않을 뿐 전송
/// 로직 자체는 바뀌지 않았다.
///
/// <b>전송 경로는 소켓(localhost:8002)뿐이다</b>(PRD §12.4) — <c>PaymentOrchestrator</c>를 직접 호출하지
/// 않는다. <see cref="PosClient"/> 인스턴스는 전송 1회(연결→전송→응답 수신)마다 새로 만들고 끝나면 버린다
/// (그 클래스 계약 — 실패 후 인스턴스는 재사용하지 않는다).
///
/// 이 클래스는 WPF 타입을 전혀 참조하지 않는다(ViewModels → Services → Protocol 단방향 계층 규칙,
/// docs/payment_relay/ROADMAP.md "계층 구조"). 로그는 이 화면이 직접 남기지 않는다 — <c>PosSocketServer</c>/
/// <c>PaymentOrchestrator</c>가 이미 자기 마스킹 규칙대로 로그를 남기므로, 여기서 또 남기면 화면이 일부러
/// 마스킹하지 않은 원문(PRD §12.5)이 로그로 새는 경로를 새로 만들게 된다.
/// </summary>
public sealed partial class PaymentTelegramTabViewModel : ObservableObject
{
    /// <summary>SPEC #4 거래 구분 코드 필드 번호. <see cref="PosRequestTelegram.Parse"/>가 이 필드만
    /// 보고 스키마를 라우팅하므로(<c>PosSchemaRegistry.TryResolve</c>), 임의값 생성기가 채운 무작위 값을
    /// 그대로 보내면 서버가 전문 자체를 식별하지 못해(E41) 이 화면의 왕복 검증 목적이 성립하지 않는다.
    /// <see cref="PosRandomValueGenerator"/>는 필드 이름/업무 의미를 보지 않는다는 원칙(PRD §12.3)을
    /// 지키려고 이 필드를 특별 취급하지 않으므로, 여기서 생성 직후 이 필드만 스키마의 고정값으로
    /// 되돌린다 — 이건 "값의 업무 의미"가 아니라 "전문을 어느 스키마로 파싱할지"를 결정하는 프로토콜
    /// 라우팅 키라 §12.3이 피하려는 것과 다른 층위다. (Phase 37부터는 <see cref="RealisticTestValueGenerator"/>가
    /// 이 필드도 고정값으로 채우지만, 전송 성립 전제라 생성 직후 덮어쓰기는 그대로 둔다.)
    /// </summary>
    private const int TransactionTypeFieldNumber = 4;

    /// <summary>응답 코드 필드 번호(3전문 공통 <c>#7</c>) — <see cref="SendCompleted"/> 판정에 쓴다.</summary>
    private const int ResponseCodeFieldNumber = 7;

    /// <summary>정상 응답 코드(SPEC p.6 — <see cref="NationalTaxReceiptAssembler"/>의 승인 판정과 같은 값).</summary>
    private const string SuccessResponseCode = "000";

    /// <summary>공통부 <c>#8</c> 전송 일시(N12, YYMMDDhhmmss) — 전송할 때마다 현재 시각으로 바꾼다
    /// (<see cref="RefreshPerSendCommonFields"/>).</summary>
    private const int SendDateTimeFieldNumber = 8;

    /// <summary>공통부 <c>#9</c> 요청기관 전문관리번호(AN12, <c>0EC0</c> + 일련번호 8자리) —
    /// <see cref="RefreshPerSendCommonFields"/> 참고.</summary>
    private const int ManagementNumberFieldNumber = 9;

    /// <summary><c>#9</c> 끝의 일련번호 자릿수(SPEC: 구분코드 3 + Reserved 1 + 일련번호 8).</summary>
    private const int ManagementSerialDigits = 8;

    /// <summary>이 탭이 직전에 보낸 <c>#9</c>. 아직 보낸 적이 없으면 <see langword="null"/>.</summary>
    private string? _lastSentManagementNumber;

    /// <summary>Phase 37 P37-1 — <see cref="RealisticTestValueGenerator"/>에 넘기는 난수원. 탭 인스턴스마다
    /// <c>new Random()</c>을 만들면 짧은 간격으로 생성된 세 탭이 같은 시드(시간 기반)를 받아 같은 값을 낼 수
    /// 있어(StubVanRelayService L-2와 같은 이유) static 하나를 공유한다. UI 스레드에서만 쓰인다.</summary>
    private static readonly Random TestValueRandom = new();

    private readonly PosTelegramSchema _schema;
    private readonly HashSet<int> _ownedByOneCap;

    /// <summary>2026-09-18 사용자 확정 — 요청 패널은 SET 장소에 kiosk가 포함된 필드만 보여준다(kiosk가
    /// 실제로 채워 보내는 자리이므로). kiosk가 전혀 없는 필드(원캡 단독/인터넷지로/VAN/디지털예산)는
    /// 요청에서 아예 빠지고 응답 쪽에서만 보인다 — "카드리딩 필드는 요청에 회색으로 보인다"던 이전 설계는
    /// 이 확정으로 대체됐다.</summary>
    private readonly HashSet<int> _kioskFieldNumbers;

    /// <summary>
    /// 응답 패널에 보여줄 필드 번호 — <b>kiosk 외의 주체가 하나라도 SET 장소에 있으면</b> 포함한다(2026-09-18
    /// 2차 재확정). 요청·응답은 배타적 분리가 아니다 — 같은 필드라도 "전문을 송신하는 기관에서 SET"하는
    /// 방향성 필드(예: `#6`/`#8`)는 kiosk가 요청에 값을 실어 보내고, 그 응답에서는 다른 주체(인터넷지로 등)가
    /// 다른 값으로 채워 돌려준다(SPEC p.6 각주) — 그래서 kiosk+다른 주체 조합 필드는 요청·응답 양쪽에 다
    /// 나타난다. 원캡 단독 담당 필드만 예외적으로 제외한다(원캡이 채운 카드번호/PIN 등은 화면에 노출할
    /// 이유가 없다) — <b>단 800000의 `#14`(마스킹 카드번호, SPEC 20260930 이전엔 BIN)</b>는 원캡 담당이어도 보여준다(카드 정보 조회 전문의
    /// 유일한 목적이 그 조회 결과이기 때문). 902614의 원캡 담당 8개(카드번호/PIN 등 민감정보)는 이 예외에
    /// 해당하지 않아 응답에도 나타나지 않는다.
    /// </summary>
    private readonly HashSet<int> _responseFieldNumbers;

    private readonly Func<TimeSpan> _responseTimeoutProvider;

    /// <summary>2026-09-28 P30-7 실기 검증 중 발견 — <c>PaymentOrchestrator</c>가 902614 카드 리딩
    /// 시작 전 <c>#42</c>(키오스크 고유번호)를 실제 설정값(<c>ShopSettings.KioskId</c>)과 대조해
    /// 불일치하면 <c>E06</c>으로 거부한다(P23-7, PRD §2.3.1/§2.3.2). 이 화면은 원래 모든 kiosk 소유
    /// 필드를 <see cref="PosRandomValueGenerator"/>로 채우는데, <c>#42</c>는 TelegramFieldChainMap의
    /// 연쇄 대상도 아니고(가맹점 설정값이지 다른 전문에서 오는 값이 아니다) 그렇다고 임의값이어도 되는
    /// 필드도 아니어서, 임의값을 그대로 두면 실제 전송 시 항상 E06으로 거부된다. `#4`(거래 구분 코드)를
    /// 스키마 고정값으로 되돌리는 것과 같은 성격의 보정이다. (Phase 37: 요청 생성기가
    /// <see cref="RealisticTestValueGenerator"/>로 바뀌었고 그 생성기는 <c>#42</c>를 공백 규칙으로 둔다 —
    /// 이 덮어쓰기가 설정값을 채우는 유일한 자리다.)</summary>
    private readonly Func<string> _kioskIdProvider;

    private PosTelegram _requestTelegram;
    private bool _suppressRowChangeHandling;

    /// <summary>Phase 30 P30-4(PRD §13.6) — 전송 성공 시 저장하는 마지막 응답 전문. 이 화면 창(정확히는
    /// 이 탭 VM 인스턴스) 생존 기간 동안만 메모리에 유지한다 — SQLite 등 영속 저장소에 쓰지 않는다.
    /// <see cref="Regenerate"/>가 호출되면 즉시 비운다: <see cref="HasResponse"/>가 false인데 이전 응답이
    /// 캐시에 남아 있으면 다른 탭이 그 값을 계속 읽어가는 모순이 생기기 때문이다.</summary>
    private PosTelegram? _lastResponseTelegram;

    /// <summary>
    /// Phase 52(PRD §18.1-1·§18.2) — 이번 전송에서 <b>실제로 보낸 요청 전문</b>의 사본(송신 스냅샷). 출처가 요청인 연쇄
    /// 항목(<see cref="TelegramFieldChainMap.ChainEntry.SourceIsRequest"/> — 902614 #27 ← 800000 요청 #15)이 읽는다.
    /// 화면 칸의 현재 값이 아니라 이 사본을 읽어, 보낸 뒤 사용자가 칸을 고쳐도 다음 전문에는 실제로 조회한 값이 간다.
    /// <see cref="_lastResponseTelegram"/>과 같은 수명 규칙(전송 시작·<see cref="Regenerate"/>에서 비움, 창 생존 기간 메모리만).
    /// 결제창 요청에는 kiosk 필드만 있어 카드 정보가 없다.
    /// </summary>
    private PosTelegram? _lastSentRequestTelegram;

    /// <summary>연쇄 적용·비움(<see cref="ApplyChainedValue"/>/<see cref="ClearChainedValue"/>)으로 값이 바뀌는 중인지 —
    /// 사용자가 직접 고친 편집과 구분해 <see cref="RequestSourcedChainEditHint"/> 안내를 띄울지 정한다(Phase 52).</summary>
    private int _chainApplyDepth;

    /// <summary>
    /// Phase 52(PRD §18.2) — 출처가 다른 전문의 요청인 연쇄 칸(902614 #27 납부 세액)을 사용자가 직접 고쳤을 때 상태 메시지
    /// 자리에 보이는 안내. 막지는 않는다(순서·값을 강제하지 않는 원칙, PRD §13.4).
    /// </summary>
    internal const string RequestSourcedChainEditHint =
        "금액을 바꾸려면 800000 #15를 고쳐 800000부터 다시 보내세요(#28 수수료가 이전 금액 기준입니다).";

    /// <summary>
    /// 요청 본문을 보내고 응답 본문을 받는 전송 함수. 운영 경로는 <see langword="null"/>(기본 =
    /// <see cref="PosClient"/>로 localhost:8002 왕복, PRD §12.4). <b>자가진단 전용 주입점</b>이다 — 결과 신호
    /// (<see cref="SendCompleted"/>)의 실패 분기(#7≠000, 파싱 실패, 전송 예외)는 스텁 VAN이 항상 <c>000</c>만
    /// 돌려주고 소켓 서버·리더기 없이는 만들 수 없어, 소켓 계층 대신 이 함수 하나만 바꿔 끼워 ViewModel만으로
    /// 5개 시나리오를 재현한다(서버/스텁/<c>Services/**</c>는 손대지 않는다).
    /// </summary>
    private readonly Func<byte[], TimeSpan, Task<byte[]>>? _transportOverride;

    public PaymentTelegramTabViewModel(
        string tabTitle, PosTelegramSchema schema, Func<TimeSpan> responseTimeoutProvider, Func<string> kioskIdProvider,
        Func<byte[], TimeSpan, Task<byte[]>>? transportOverride = null)
    {
        _transportOverride = transportOverride;
        _kioskIdProvider = kioskIdProvider;
        TabTitle = tabTitle;
        _schema = schema;
        _ownedByOneCap = new HashSet<int>(schema.FieldsOwnedByOneCap().Select(f => f.Number));
        _kioskFieldNumbers = new HashSet<int>(
            schema.Fields.Where(f => f.Owners.HasFlag(PosFieldOwner.Kiosk)).Select(f => f.Number));

        bool isCardInfoInquiry = schema.TransactionTypeCode == "800000";
        _responseFieldNumbers = new HashSet<int>(schema.Fields
            .Where(f => HasNonKioskOwner(f)
                && (!_ownedByOneCap.Contains(f.Number) || (isCardInfoInquiry && f.Number == 14)))
            .Select(f => f.Number));

        _responseTimeoutProvider = responseTimeoutProvider;

        RegenerateCommand = new RelayCommand(Regenerate);
        SendCommand = new AsyncRelayCommand(SendAsync);

        _requestTelegram = null!; // Regenerate()가 즉시 채운다(아래 호출).
        Regenerate();
        RefreshStatusBadge();
    }

    /// <summary>SET 장소에 kiosk 외의 주체(원캡/인터넷지로/VAN/디지털예산)가 하나라도 있는지 —
    /// kiosk 단독 필드만 이 조건을 만족하지 않는다.</summary>
    private static bool HasNonKioskOwner(PosField field) =>
        (field.Owners & ~PosFieldOwner.Kiosk) != PosFieldOwner.None;

    public string TabTitle { get; }

    public string TransactionTypeCode => _schema.TransactionTypeCode;

    public ObservableCollection<PosFieldRowViewModel> RequestRows { get; } = new();

    public ObservableCollection<PosFieldRowViewModel> ResponseRows { get; } = new();

    [ObservableProperty]
    private bool hasResponse;

    [ObservableProperty]
    private bool isSending;

    /// <summary>체크포인트 2 M-2 수정(2026-09-21) — 다른 탭이 전송 중일 때 true. 이 탭 자신의
    /// <see cref="IsSending"/>과는 별개다(자기 자신이 전송 중일 땐 이 값은 false로 유지된다 —
    /// <see cref="PaymentScreenViewModel"/>이 "나를 제외한 나머지 중 하나라도 전송 중"으로 계산해서
    /// 대입한다). <see cref="IsSendBlocked"/>가 두 값을 합쳐 전송/재생성 버튼을 막는다.</summary>
    [ObservableProperty]
    private bool isBlockedByOtherTab;

    /// <summary>전송/재생성 버튼을 막아야 하는지 — 자기 자신이 전송 중이거나 다른 탭이 전송 중일 때.
    /// XAML이 이 값 하나만 보고 두 버튼의 IsEnabled를 결정한다(Views/PaymentScreenWindow.xaml).</summary>
    public bool IsSendBlocked => IsSending || IsBlockedByOtherTab;

    partial void OnIsBlockedByOtherTabChanged(bool value) => OnPropertyChanged(nameof(IsSendBlocked));

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isStatusError;

    /// <summary>응답 카드 헤더의 상태 배지 문구(참고 이미지의 "정상 완료" 알약 — PRD §12.5 UI 재작업).
    /// <see cref="RefreshStatusBadge"/>가 <see cref="HasResponse"/>/<see cref="IsStatusError"/>/
    /// <see cref="IsSending"/> 변화마다 다시 계산한다.</summary>
    [ObservableProperty]
    private string statusBadgeText = "미전송";

    /// <summary>배지 색조 — true면 녹색(성공), false면 중립/오류(회색 또는 빨강, <see cref="StatusBadgeIsError"/>로 구분).</summary>
    [ObservableProperty]
    private bool statusBadgeIsPositive;

    /// <summary>배지 색조 — true면 빨강(오류). <see cref="StatusBadgeIsPositive"/>와 동시에 true가 될 수 없다.</summary>
    [ObservableProperty]
    private bool statusBadgeIsError;

    /// <summary>Phase 52(PRD §18.3) — 배지 색조 — true면 주의색("확인 필요 {코드}", 승인됐을 수 있음). 다른 두 색조와 동시에
    /// true가 될 수 없다. 표시 전용(결과 판정은 거절 그대로).</summary>
    [ObservableProperty]
    private bool statusBadgeIsCaution;

    /// <summary>Phase 52(PRD §18.3) — "확인 필요" 해설띠 ③ 출처 줄 뒤에 붙는 문구.</summary>
    internal const string ResultCheckSourceSuffix = " · 승인됐을 수 있으니 결과를 확인하세요";

    /// <summary>
    /// Phase 45(PRD §17.2) — 응답 파싱 성공 시의 응답코드 해설띠. 전송 시작·<see cref="Regenerate"/>·파싱 실패·전송 예외에서
    /// <see langword="null"/>로 비운다. 표시 전용이라 <see cref="SendCompleted"/> 판정(<c>#7 == "000"</c>)에는 영향이 없다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResponseCodeBand))]
    private ResponseCodeBand? responseCodeBand;

    public bool HasResponseCodeBand => ResponseCodeBand is not null;

    partial void OnResponseCodeBandChanged(ResponseCodeBand? value) => RefreshStatusBadge();

    public IRelayCommand RegenerateCommand { get; }

    public IAsyncRelayCommand SendCommand { get; }

    /// <summary>
    /// Phase 40 P40-3(PRD §14.3) — 전송 1회가 끝날 때마다 <b>정확히 한 번</b> 올라오는 결과 신호. 판정은
    /// <see cref="SendAsync"/>가 한다: 응답 파싱 성공 &amp;&amp; 응답 <c>#7</c>(트림) = <c>"000"</c> →
    /// <see cref="TelegramOutcome.Success"/>, 그 외(#7≠000 / 파싱 실패 / 전송 예외) →
    /// <see cref="TelegramOutcome.Failed"/>. <see cref="PaymentScreenViewModel"/>이 구독해 전문 간 연쇄를
    /// 적용(Success)하거나 이 탭에서 온 값을 비운다(Failed).
    ///
    /// <b>HasResponse와의 관계</b> — <see cref="HasResponse"/>의 의미·전이는 그대로다(응답을 받았는지; 902614
    /// 영수증 자동 출력이 그 false→true 전이를 쓴다). 응답이 오는 경로에서는 이 신호가 <c>HasResponse = true</c>
    /// <b>직전에</b> 올라간다(연쇄 적용 → 영수증 출력 순서 유지 — Phase 30·34와 같은 순서). 전송 예외는
    /// <c>HasResponse</c>가 false인 채 끝나므로 이 신호만이 실패를 알린다.
    /// </summary>
    public event EventHandler<TelegramOutcome>? SendCompleted;

    partial void OnHasResponseChanged(bool value) => RefreshStatusBadge();

    partial void OnIsStatusErrorChanged(bool value) => RefreshStatusBadge();

    partial void OnIsSendingChanged(bool value)
    {
        RefreshStatusBadge();
        OnPropertyChanged(nameof(IsSendBlocked));
    }

    private void RefreshStatusBadge()
    {
        // 2026-09-21 체크포인트 2 L-4 수정 — 원래는 !HasResponse를 IsStatusError보다 먼저 봐서, 전송
        // 계층 실패(연결 실패/타임아웃 등 SendAsync의 catch(Exception) 경로, HasResponse=false·
        // IsStatusError=true)와 필드 길이 초과(OnRequestRowValueChanged) 둘 다 배지가 "미전송"으로
        // 뜨고 좌측의 빨간 "전송 실패: ..." StatusMessage와 모순됐다. IsStatusError를 먼저 봐서 두
        // 경로 다 "오류" 배지가 뜨게 한다 — "미전송"은 이제 IsStatusError 없이 그냥 한 번도 안 보낸
        // 초기 상태(Regenerate 직후)에만 해당한다.
        StatusBadgeIsCaution = false;
        if (IsSending)
        {
            StatusBadgeText = "전송 중";
            StatusBadgeIsPositive = false;
            StatusBadgeIsError = false;
        }
        else if (IsStatusError)
        {
            StatusBadgeText = "오류";
            StatusBadgeIsPositive = false;
            StatusBadgeIsError = true;
        }
        else if (!HasResponse)
        {
            StatusBadgeText = "미전송";
            StatusBadgeIsPositive = false;
            StatusBadgeIsError = false;
        }
        else if (ResponseCodeBand is { RequiresResultCheck: true } checkBand)
        {
            // Phase 52(PRD §18.3) — Q24·Q26·Q27·Q28은 승인됐을 수 있어 "거절" 대신 "확인 필요"(주의색). 판정은 거절 그대로.
            StatusBadgeText = "확인 필요 " + checkBand.Code;
            StatusBadgeIsPositive = false;
            StatusBadgeIsError = false;
            StatusBadgeIsCaution = true;
        }
        else if (ResponseCodeBand is { } band)
        {
            // Phase 45(PRD §17.2) — 응답 파싱에 성공하면 #7 == "000"만 정상, 그 외는 코드를 달아 거절로 표시한다.
            StatusBadgeText = band.IsSuccess ? "정상" : "거절 " + band.Code;
            StatusBadgeIsPositive = band.IsSuccess;
            StatusBadgeIsError = !band.IsSuccess;
        }
        else
        {
            StatusBadgeText = "응답 수신";
            StatusBadgeIsPositive = true;
            StatusBadgeIsError = false;
        }
    }

    private void Regenerate()
    {
        if (IsSending)
            return;

        // P30-5(PRD §13.5) — 연쇄로 채워진 필드는 재생성 대상이 아니다. 재생성이 연쇄 값을 덮으면
        // 연쇄 결과를 화면에서 확인할 방법이 없어져 Phase 30 기능 자체가 검증 불가가 된다. 재생성으로
        // RequestRows가 통째로 교체되기 전(RebuildRequestRows가 Clear 후 다시 채운다) 현재 연쇄 값을
        // 스냅샷으로 떠 두고, 재생성 뒤 기존 ApplyChainedValue 파이프라인으로 그대로 복원한다 — 902614
        // #29 자기참조 합산 재계산도 이 경로를 타고 자동으로 다시 일어난다.
        // 체크포인트 2 M-2 수정(2026-09-23) — 자기참조 연쇄의 대상 필드(현재 902614 #29 1건)는
        // 스냅샷에서 제외한다. 복원 루프가 필드번호 오름차순으로 돌면서 #27→#28을 되돌릴 때마다
        // RecomputeSelfReferencingChainTargets가 #29를 자동으로 정확히 재계산하는데, #29 자신도
        // IsChainedField라 스냅샷에 포함되면 그 정확한 재계산 결과를 재생성 전의 낡은 값으로 다시
        // 덮어써 버린다(§13.7). #27/#28 복원 과정에서 알아서 다시 채워지므로 별도 복원이 필요 없다.
        var selfReferencingTargets = new HashSet<int>(
            TelegramFieldChainMap.Entries
                .Where(e => e.SourceTelegram == _schema.TransactionTypeCode && e.SourceTelegram == e.TargetTelegram)
                .Select(e => e.TargetFieldNumber));

        Dictionary<int, string> chainedSnapshot = RequestRows
            .Where(row => row.IsChainedField && !selfReferencingTargets.Contains(row.Number))
            .ToDictionary(row => row.Number, row => row.Value);

        // Phase 37 P37-1(docs/receipt_print/development_plan.md) — 요청값을 실제와 비슷한 테스트값으로 채운다
        // (RealisticTestValueGenerator 클래스 주석). 902614 #27/#28/#29 초기값도 그 생성기가 서로 맞게
        // (#28 = #27 × 0.8% 내림, #29 = #27+#28) 채우므로, 예전의 #27/#28 축소 난수 재작성(체크포인트 1
        // M-2 사전 조치)은 필요 없어져 삭제했다.
        _requestTelegram = RealisticTestValueGenerator.GenerateRequest(_schema, TestValueRandom, DateTime.Now);

        // TransactionTypeFieldNumber 주석 참고 — 라우팅 키는 생성기도 이미 채우지만, 이 화면의 전송이
        // 성립하는 전제라 여기서도 명시적으로 고정값을 쓴다.
        _requestTelegram.Write(TransactionTypeFieldNumber, _schema.TransactionTypeCode);

        if (_schema.TransactionTypeCode == TelegramFieldChainMap.CardApproval902614)
        {
            // _kioskIdProvider 클래스 주석 참고 — #42는 실기 전송 시 PaymentOrchestrator의 E06(키오스크
            // 고유번호 불일치) 검사 대상이다. 생성기는 #42를 공백 규칙으로 두므로(가맹점 설정값) 여기서
            // 설정값으로 덮는다. 설정값이 비어 있으면(개발 환경 등) 공백 그대로 둔다 — 그 경우 설정 자체가
            // 비어 있어 원캡도 검사를 건너뛴다(ShopSettingsService.ResolveKioskId 참고).
            // #36(수취 세무서 사업자등록번호)은 SPEC 20261028판 p.19 체계상 #42 앞 10자리와 같은 값이라 함께 채운다
            // (ShopSettings.KioskTaxOfficeBusinessNumber).
            string kioskId = _kioskIdProvider();
            if (!string.IsNullOrEmpty(kioskId))
            {
                _requestTelegram.Write(42, kioskId);
                _requestTelegram.Write(36, ShopSettings.KioskTaxOfficeBusinessNumber(kioskId));
            }
        }

        // Phase 40 P40-3(PRD §14.2) — 연쇄 대상 필드는 빈 칸으로 시작한다(앞 전문의 정상 응답이 오기 전에는 값이
        // 없다). 대상은 연쇄 표에서 얻는다(필드번호 하드코딩 금지) — 이 탭이 대상인 모든 항목, 자기참조(#29)
        // 포함. 생성기는 스텁 응답·영수증 하네스도 쓰는 공용 부품이라 고치지 않고 여기서 덮는다. 행은 이 아래
        // RebuildRequestRows가 이 전문에서 만들므로 IsChainedField는 자연히 false다.
        foreach (TelegramFieldChainMap.ChainEntry entry in TelegramFieldChainMap.Entries)
        {
            if (entry.TargetTelegram == _schema.TransactionTypeCode)
                _requestTelegram.Write(entry.TargetFieldNumber, string.Empty);
        }

        RebuildRequestRows();

        foreach (KeyValuePair<int, string> entry in chainedSnapshot)
            ApplyChainedValue(entry.Key, entry.Value);

        // _lastResponseTelegram을 비운다 — HasResponse=false인데 이전 응답이 캐시에 남아 있으면 다른
        // 탭이 그 값을 계속 읽어가는 모순이 생긴다(PRD §13.6). 송신 스냅샷도 같은 이유로 비운다(Phase 52).
        _lastResponseTelegram = null;
        _lastSentRequestTelegram = null;
        ResponseCodeBand = null;

        ResponseRows.Clear();
        HasResponse = false;
        StatusMessage = string.Empty;
        IsStatusError = false;
    }

    /// <summary>Phase 30 P30-4(PRD §13.3) — <see cref="PaymentScreenViewModel"/>(다른 탭 응답 연쇄) 및
    /// <see cref="RecomputeSelfReferencingChainTargets"/>(같은 탭 내부 자기참조 합산)가 공유하는 값 적용
    /// 경로. 기존 <see cref="OnRequestRowValueChanged"/> 파이프라인(Value setter → _requestTelegram.Write)을
    /// 그대로 재사용한다 — 새 파이프라인을 만들지 않는다.</summary>
    internal void ApplyChainedValue(int fieldNumber, string value)
    {
        PosFieldRowViewModel? row = RequestRows.FirstOrDefault(r => r.Number == fieldNumber);
        if (row is null)
            return; // 현재 연쇄 대상은 전부 kiosk 소유 필드라 RequestRows에 항상 있어야 정상 — 방어적 처리.

        // Phase 40 P40-3 — 값이 비면(예: 입력이 비어 SumAllRequired가 빈 칸을 낸 902614 #29) 연쇄 색도 남기지 않는다.
        row.IsChainedField = value.Length > 0;
        _chainApplyDepth++;
        try
        {
            row.Value = value; // Value setter가 OnRequestRowValueChanged를 통해 _requestTelegram.Write까지 반영.
        }
        finally
        {
            _chainApplyDepth--;
        }
    }

    /// <summary>
    /// Phase 40 P40-4(PRD §14.4) — 목록에서 고르는 필드(<see cref="FieldChainConversion.SelectFromList"/>)의 선택
    /// 목록을 갱신한다. <b>값을 쓰기 전에 먼저</b> 부른다(콤보가 목록 교체 중 칸 텍스트를 건드려도 뒤따르는
    /// <see cref="ApplyChainedValue"/>가 최종 값을 정한다). 표시 문구는 영수증 할부 표기와 같은 함수로 만든다.
    /// </summary>
    internal void ApplyChainedOptions(int fieldNumber, IReadOnlyList<string> codes)
    {
        PosFieldRowViewModel? row = RequestRows.FirstOrDefault(r => r.Number == fieldNumber);
        if (row is null)
            return;

        row.Options = codes
            .Select(code => new PosFieldOption(code, $"{code} ({KFTCTaxCAP.Services.Receipt.ReceiptValueFormatter.Installment(code)})"))
            .ToList();
    }

    /// <summary>
    /// Phase 40 P40-3(PRD §14.3) — 앞 전문이 실패했을 때 그 전문에서 온 연쇄 값을 비운다: 값 빈 칸 + 연쇄 표시
    /// 해제 + 선택 목록 비움. 값 변경은 기존 <see cref="OnRequestRowValueChanged"/> 파이프라인을 타므로 이 필드를
    /// 입력으로 삼는 자기참조 합산(902614 #29)도 같이 다시 계산돼 빈 칸이 된다.
    /// </summary>
    internal void ClearChainedValue(int fieldNumber)
    {
        PosFieldRowViewModel? row = RequestRows.FirstOrDefault(r => r.Number == fieldNumber);
        if (row is null)
            return;

        row.Options = Array.Empty<PosFieldOption>();
        row.IsChainedField = false;
        _chainApplyDepth++;
        try
        {
            row.Value = string.Empty;
        }
        finally
        {
            _chainApplyDepth--;
        }
    }

    /// <summary>Phase 30 P30-4(PRD §13.6) — 다른 탭(<see cref="PaymentScreenViewModel"/>)이 이 응답을
    /// 읽어 연쇄를 적용할 때 쓴다. 선행 응답이 없으면 null을 돌려주고, 호출자는 그 필드를 건드리지 않는다
    /// (PRD §13.4 — 순서를 강제하지 않는다).</summary>
    internal string? TryReadResponseField(int fieldNumber) => _lastResponseTelegram?.Read(fieldNumber);

    /// <summary>Phase 52(PRD §18.2) — 이번 전송에서 실제로 보낸 요청의 필드 값(송신 스냅샷 <see cref="_lastSentRequestTelegram"/>).
    /// 보낸 적이 없거나 비워졌으면 null. 출처가 요청인 연쇄 항목만 쓴다.</summary>
    internal string? TryReadSentRequestField(int fieldNumber) => _lastSentRequestTelegram?.Read(fieldNumber);

    /// <summary>Phase 30 P30-4 — 같은 전문 내부 자기참조 합산(현재 902614 #29 = #27+#28 1건)에 쓴다.</summary>
    internal string ReadRequestField(int fieldNumber) => _requestTelegram.Read(fieldNumber);

    /// <summary>Phase 30 P30-4 — 연쇄 값 변환(<see cref="TelegramFieldChainConverter.Convert"/>) 호출 시
    /// 대상 필드의 CP949 바이트 길이 한도를 넘긴다(절삭 변환에 필요).</summary>
    internal int GetFieldLength(int fieldNumber) => _schema[fieldNumber].Length;

    /// <summary>요청 패널 = kiosk 담당 필드만(클래스 필드 <see cref="_kioskFieldNumbers"/> 주석 참고).
    /// 전부 kiosk가 실제로 채워 보내는 값이므로 항상 편집 가능하다 — "카드리딩 필드를 회색으로 섞어
    /// 보여주는" 이전 설계는 더 이상 쓰지 않는다(그런 필드는 애초에 이 목록에 없다).</summary>
    private void RebuildRequestRows()
    {
        _suppressRowChangeHandling = true;
        try
        {
            RequestRows.Clear();
            Dictionary<int, string> chainHints = BuildChainSourceHints();
            foreach (PosField field in _schema.Fields)
            {
                if (!_kioskFieldNumbers.Contains(field.Number))
                    continue;

                RequestRows.Add(new PosFieldRowViewModel(
                    field,
                    _requestTelegram.Read(field.Number),
                    isReadOnly: false,
                    isCardReadingField: false,
                    onValueChanged: OnRequestRowValueChanged)
                {
                    ChainSourceHint = chainHints.TryGetValue(field.Number, out string? hint) ? hint : null,
                });
            }
        }
        finally
        {
            _suppressRowChangeHandling = false;
        }
    }

    /// <summary>Phase 40 후속(2026-10-06, PRD §14.2) — 이 탭이 대상인 연쇄 항목마다 빈 칸에 보일 출처 안내 문구를
    /// 만든다. 다른 전문 응답에서 오면 "← 501008 응답", 다른 전문의 보낸 요청에서 오면 "← 800000 #15"(Phase 52, PRD §18.2),
    /// 같은 전문 안에서 계산하면 "← #27 + #28". 필드번호는 연쇄 표에서
    /// 얻는다(하드코딩 없음). 화면 문구라 Protocol 계층(<see cref="TelegramFieldChainMap"/>)이 아니라 여기 둔다.</summary>
    private Dictionary<int, string> BuildChainSourceHints()
    {
        var hints = new Dictionary<int, string>();
        foreach (TelegramFieldChainMap.ChainEntry entry in TelegramFieldChainMap.Entries)
        {
            if (entry.TargetTelegram != _schema.TransactionTypeCode || entry.SourceTelegram is null)
                continue;

            hints[entry.TargetFieldNumber] = entry.SourceTelegram == entry.TargetTelegram
                ? "← " + string.Join(" + ", entry.SourceFieldNumbers.Select(n => $"#{n}"))
                : entry.SourceIsRequest
                    ? $"← {entry.SourceTelegram} " + string.Join(" + ", entry.SourceFieldNumbers.Select(n => $"#{n}"))
                    : $"← {entry.SourceTelegram} 응답";
        }
        return hints;
    }

    /// <summary>요청 카드 편집(PRD §12.5 "값은 편집 가능")이 있을 때마다 전송용 <see cref="_requestTelegram"/>
    /// 에 즉시 반영한다 — 화면에는 원문을 더 보여주지 않지만, 실제로 나갈 바이트는 이 시점에 확정된다.</summary>
    private void OnRequestRowValueChanged(PosFieldRowViewModel row)
    {
        if (_suppressRowChangeHandling)
            return;

        try
        {
            _requestTelegram.Write(row.Number, row.Value ?? string.Empty);

            if (IsStatusError)
            {
                StatusMessage = string.Empty;
                IsStatusError = false;
            }
        }
        catch (PosProtocolException ex)
        {
            // 필드 길이 초과 — Write가 부분 실패해도 _requestTelegram의 다른 필드는 이미 반영된 상태
            // 그대로 유지된다(PosField.Pad가 예외를 던지는 시점엔 아직 바이트를 옮겨 적지 않는다).
            StatusMessage = $"필드 #{row.Number}({row.Name}) 값이 길이({row.Length}바이트)를 초과합니다: {ex.Message}";
            IsStatusError = true;
            return;
        }

        // 체크포인트 2 L-1 수정(2026-09-23) — Phase 30 P30-4(PRD §13.7) 같은 전문 안의 자기참조 합산
        // (902614 #29 = #27+#28) 재계산은 위 Write 성공과 별개의 try/catch로 감싼다. 원래는 같은 try
        // 블록 안에서 호출했는데, 이 재계산이 던지는 PosProtocolException(예: #29 합산 자리수 초과/
        // 비숫자)이 위 catch에 잡혀 "실제로 값이 바뀐 필드(row)가 길이를 초과했다"는 부정확한 메시지를
        // 보여줬다 — 실제 원인은 row가 아니라 row 때문에 재계산된 다른 필드(#29)의 실패다. Write 자체는
        // 이미 성공했으므로 그 부분과 혼동되지 않게 구분한다.
        try
        {
            RecomputeSelfReferencingChainTargets(row.Number);
        }
        catch (PosProtocolException ex)
        {
            StatusMessage = $"연쇄 재계산 실패(필드 #{row.Number} 변경으로 유발됨): {ex.Message}";
            IsStatusError = true;
            return;
        }

        // Phase 52(PRD §18.2) — 출처가 다른 전문의 요청인 칸(902614 #27)을 사용자가 직접 고치면 안내만 한다(막지 않음).
        // 연쇄 적용·비움으로 바뀐 경우(_chainApplyDepth > 0)는 사용자 편집이 아니므로 띄우지 않는다.
        if (_chainApplyDepth == 0 && IsRequestSourcedChainTarget(row.Number))
        {
            StatusMessage = RequestSourcedChainEditHint;
            IsStatusError = false;
        }
    }

    /// <summary>이 탭에서 <paramref name="fieldNumber"/>가 출처가 다른 전문의 <b>요청</b>인 연쇄 대상인지(연쇄 표에서 판단).</summary>
    private bool IsRequestSourcedChainTarget(int fieldNumber) =>
        TelegramFieldChainMap.Entries.Any(e =>
            e.SourceIsRequest && e.TargetTelegram == _schema.TransactionTypeCode && e.TargetFieldNumber == fieldNumber);

    /// <summary>같은 전문(현재는 902614뿐) 안에서 방금 바뀐 필드를 출처로 삼는 연쇄를 재계산한다
    /// (PRD §13.7 — 현재 #29 = #27+#28 1건). 다른 전문에서 오는 연쇄는 <see cref="PaymentScreenViewModel"/>
    /// 이 처리하므로 여기서는 <c>SourceTelegram == TargetTelegram</c>인 항목만 본다.</summary>
    private void RecomputeSelfReferencingChainTargets(int changedFieldNumber)
    {
        foreach (TelegramFieldChainMap.ChainEntry entry in TelegramFieldChainMap.Entries)
        {
            if (entry.SourceTelegram != _schema.TransactionTypeCode || entry.TargetTelegram != _schema.TransactionTypeCode)
                continue; // 자기참조 항목만(다른 전문에서 오는 건 PaymentScreenViewModel이 처리).
            if (!entry.SourceFieldNumbers.Contains(changedFieldNumber))
                continue;

            var sourceValues = entry.SourceFieldNumbers.Select(ReadRequestField).ToList();
            string computed = TelegramFieldChainConverter.Convert(
                entry.Conversion, sourceValues, GetFieldLength(entry.TargetFieldNumber), entry.FixedValue);
            ApplyChainedValue(entry.TargetFieldNumber, computed);
        }
    }

    private async Task SendAsync()
    {
        if (IsSending)
            return;

        IsSending = true;
        StatusMessage = "전송 중...";
        IsStatusError = false;

        // 체크포인트 2 M-1 수정(2026-09-23) — [ObservableProperty] setter는 값이 실제로 바뀔 때만
        // PropertyChanged를 발생시킨다. 이전 전송이 이미 성공해 HasResponse가 true로 남아 있으면,
        // 이번 전송이 다시 true를 대입해도 값이 안 바뀌어 PropertyChanged가 안 뜨고
        // PaymentScreenViewModel.OnTabPropertyChanged가 호출되지 않아 연쇄가 재적용되지 않는다
        // (PRD §13.3 "앞 전문을 재전송하면 덮어쓴다"). 여기서 미리 false로 떨어뜨려 응답 도착 시
        // false→true 전이를 보장한다. Regenerate()와 같은 이유로 _lastResponseTelegram도 같이 비운다
        // — 전송 중에는 "아직 이번 전송의 새 응답이 없다"는 상태가 맞다.
        HasResponse = false;
        _lastResponseTelegram = null;
        _lastSentRequestTelegram = null;
        ResponseCodeBand = null;

        // Phase 40 P40-3 — SendCompleted를 정확히 한 번만 올리기 위한 표지. 응답이 온 경로는 아래 try 안에서
        // HasResponse=true 직전에 올리고, 그 전에(요청 직렬화·연결·전송·수신) 던진 예외는 catch에서 올린다.
        bool completionRaised = false;
        bool requestSent = false; // 연결이 끝나 전문을 보내기 시작했는가 — 연결 단계 시간 초과와 응답 대기 시간 초과를 가른다.

        try
        {
            RefreshPerSendCommonFields();

            byte[] requestBody = _requestTelegram.ToBody();
            // Phase 52 — 이번에 실제로 나가는 요청의 사본(송신 스냅샷). 보낸 뒤 칸을 고쳐도 이 값은 그대로다.
            _lastSentRequestTelegram = _requestTelegram.Clone();
            TimeSpan timeout = _responseTimeoutProvider();

            byte[] responseBody;
            if (_transportOverride is not null)
            {
                requestSent = true;
                responseBody = await _transportOverride(requestBody, timeout).ConfigureAwait(true);
            }
            else
            {
                using var client = new PosClient();
                await client.ConnectAsync().ConfigureAwait(true);
                requestSent = true;
                responseBody = await client.SendAsync(requestBody, timeout).ConfigureAwait(true);
            }

            TelegramOutcome outcome = TelegramOutcome.Failed;

            // Phase 30 P30-4(PRD §13.6) — _lastResponseTelegram을 HasResponse=true보다 먼저 채운다.
            // HasResponse setter가 PropertyChanged를 동기적으로 발생시키고, PaymentScreenViewModel이
            // 그 이벤트를 받아 곧장 TryReadResponseField로 캐시를 읽어 연쇄를 적용하므로(OnTabPropertyChanged
            // → ApplyChainMappingsFrom), 순서가 바뀌면 캐시가 아직 비어 있는 시점에 읽혀 연쇄가 조용히
            // 스킵된다(실제로 이 순서 오류로 501008→902614 #14 연쇄가 적용되지 않는 것을 화면 검증 중
            // 발견해 이 순서로 고쳤다).
            try
            {
                PosTelegram responseTelegram = PosTelegram.FromBytes(_schema, responseBody);
                _lastResponseTelegram = responseTelegram; // PRD §13.6 — 창 생존 기간 동안만 메모리 캐시.
                RebuildResponseRows(responseTelegram);
                ResponseCodeBand = BuildResponseCodeBand(responseTelegram);
                StatusMessage = "전송 완료 — 응답 수신됨";
                IsStatusError = false;

                // Phase 40 P40-3(PRD §14.3) — 결과 판정: 파싱 성공 && 응답 #7(트림) == "000"(AN 필드라 Read가
                // 이미 패딩을 뗀다. 기존 승인 판정 NationalTaxReceiptAssembler.IsApproved와 같은 방식).
                // 응답 #7은 3개 스키마 공통부 필드 번호(PosRequestTelegram.TransactionTypeFieldNumber 옆, SPEC p.5~7).
                outcome = responseTelegram.Read(ResponseCodeFieldNumber).Trim() == SuccessResponseCode
                    ? TelegramOutcome.Success
                    : TelegramOutcome.Failed;
            }
            catch (PosProtocolException ex)
            {
                // 이번 단계(P29-6)는 스텁 VAN이 요청을 clone하는 경로만 쓰므로 실제로는 항상 스키마
                // 총 길이와 일치해야 정상이다 — 그래도 예외를 화면 밖으로 흘려 창을 죽이지 않는다.
                // _lastResponseTelegram은 비어 있는 채로 남는다 — 파싱에 실패한 응답으로 연쇄를 적용하면
                // 안 되므로 의도된 동작이다.
                ResponseRows.Clear();
                ResponseCodeBand = null;
                StatusMessage = $"응답 필드 파싱 실패(길이 불일치): {ex.Message}";
                IsStatusError = true;
            }

            // 결과 신호는 HasResponse=true보다 먼저 — 연쇄 적용이 영수증 자동 출력(HasResponse 전이) 앞에 오는
            // 기존 순서를 유지한다(이 클래스 SendCompleted 주석).
            completionRaised = true;
            SendCompleted?.Invoke(this, outcome);

            HasResponse = true;
        }
        catch (Exception ex)
        {
            ResponseCodeBand = null;
            // 2026-11-17 P51-5 전 최종 점검 #8 — 응답 대기 시간 초과는 "실패"가 아니라 "결과를 알 수 없음"이다. 원캡은 그 뒤에도
            // 처리를 이어가 VAN 승인을 받았을 수 있다(대기 시간은 원캡 최악 처리 시간보다 길게 잡았지만 그래도 넘으면). 다시 보내면
            // 중복 승인이 될 수 있어 문구로 알린다. 연결 단계 시간 초과(전문 미전송)는 기존 "전송 실패" 그대로다. "승인" 표현은 승인
            // 전문(902614)에만 쓴다(2차 재검증 L-1).
            StatusMessage = ex is TimeoutException && requestSent
                ? (TransactionTypeCode == KFTCTaxCAP.Protocol.Pos.Schemas.CardApprovalSchema.FixedTransactionType
                    ? $"응답 대기 시간 초과 — 처리 결과를 알 수 없습니다(승인됐을 수 있음). 다시 보내기 전에 로그를 확인하세요. ({ex.Message})"
                    : $"응답 대기 시간 초과 — 처리 결과를 알 수 없습니다. 다시 보내기 전에 로그를 확인하세요. ({ex.Message})")
                : $"전송 실패: {ex.Message}";
            IsStatusError = true;

            // 전송 예외(연결 실패·타임아웃 등)는 HasResponse를 false로 둔 채 끝난다 — 연쇄 쪽에 실패를 알릴 수
            // 있는 유일한 신호다. 구독자 핸들러가 던진 예외로 여기 온 경우(이미 올렸음)에는 다시 올리지 않는다.
            if (!completionRaised)
            {
                completionRaised = true;
                SendCompleted?.Invoke(this, TelegramOutcome.Failed);
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>
    /// 2026-11-02 사용자 확정 — 전송 직전에 공통부 <c>#8</c>/<c>#9</c>를 이번 전송용으로 맞춘다.
    /// VAN 서버는 <c>#9</c>가 같은 요청을 중복으로 보고 이전 응답을 그대로 돌려준다(2026-10-28 501008 실서버
    /// 테스트에서 <c>#14</c>만 바꿔 다시 보냈더니 1번째 건 응답이 왔다). 그래서
    /// <list type="bullet">
    ///   <item><c>#9</c>가 이 탭이 직전에 보낸 값과 같으면 끝 일련번호 8자리를 +1 한다(99999999 → 00000000).
    ///   사용자가 칸을 직접 다른 값으로 고쳤으면 그 값을 그대로 보낸다. 탭마다 따로 센다.</item>
    ///   <item><c>#8</c>은 매번 현재 시각으로 바꾼다(서버가 <c>#8</c>까지 함께 보는지는 미확인).</item>
    /// </list>
    /// +1은 보낸 뒤가 아니라 보내기 직전에 한다 — 응답을 보는 동안 요청 칸에 실제로 나간 번호가 남아 있어야
    /// 응답 <c>#9</c>·로그와 대조하기 쉽다. 값은 행(<see cref="PosFieldRowViewModel.Value"/>)을 통해 바꿔 화면과
    /// <see cref="_requestTelegram"/>에 함께 반영한다.
    /// </summary>
    private void RefreshPerSendCommonFields()
    {
        string managementNumber = _requestTelegram.Read(ManagementNumberFieldNumber);
        if (_lastSentManagementNumber is not null && managementNumber == _lastSentManagementNumber)
            managementNumber = IncrementManagementNumber(managementNumber);

        SetRequestFieldValue(ManagementNumberFieldNumber, managementNumber);
        SetRequestFieldValue(SendDateTimeFieldNumber, DateTime.Now.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture));
        _lastSentManagementNumber = managementNumber;
    }

    /// <summary>끝 8자리가 숫자면 +1(자릿수 유지, 넘치면 0부터). 숫자가 아니면(사용자가 형식 밖 값을 넣은 경우)
    /// 그대로 돌려준다.</summary>
    internal static string IncrementManagementNumber(string value)
    {
        if (value.Length < ManagementSerialDigits)
            return value;

        string prefix = value.Substring(0, value.Length - ManagementSerialDigits);
        string serial = value.Substring(value.Length - ManagementSerialDigits);
        if (!serial.All(c => c >= '0' && c <= '9'))
            return value;

        long next = (long.Parse(serial, CultureInfo.InvariantCulture) + 1) % 100_000_000L;
        return prefix + next.ToString("D8", CultureInfo.InvariantCulture);
    }

    /// <summary>요청 행이 있으면 행 값으로(화면 반영 + <see cref="OnRequestRowValueChanged"/>가 전문에 기록),
    /// 없으면 전문에 직접 쓴다.</summary>
    private void SetRequestFieldValue(int fieldNumber, string value)
    {
        PosFieldRowViewModel? row = RequestRows.FirstOrDefault(r => r.Number == fieldNumber);
        if (row is null)
            _requestTelegram.Write(fieldNumber, value);
        else
            row.Value = value;
    }

    /// <summary>Phase 45(PRD §17.2) — 응답 <c>#7</c>(과 800000 <c>M01</c>의 <c>#27</c>)을 해설띠 값으로 만든다.</summary>
    private ResponseCodeBand BuildResponseCodeBand(PosTelegram responseTelegram)
    {
        string rawCode = responseTelegram.Read(ResponseCodeFieldNumber);
        PosResponseCodeInfo info = PosResponseCodeCatalog.Describe(rawCode);

        string? detail = null;
        if (PosResponseCodeCatalog.HasCardInfoDetail(TransactionTypeCode, rawCode))
        {
            string detailCode = responseTelegram.Read(PosResponseCodeCatalog.CardInfoDetailFieldNumber).Trim();
            detail = detailCode.Length == 0
                ? "세부 코드 없음"
                : $"세부 {detailCode} · {PosResponseCodeCatalog.DescribeCardInfoDetail(detailCode) ?? "정의되지 않은 코드"}";
        }

        // Phase 52(PRD §18.3) — "확인 필요" 코드는 ③ 출처 줄 뒤에 결과 확인 안내를 붙인다.
        bool requiresResultCheck = info.RequiresResultCheck;
        return new ResponseCodeBand(
            info.IsSuccess, info.DisplayCode, $"{info.DisplayCode} · {info.DisplayDescription}", detail,
            requiresResultCheck ? info.SourceLabel + ResultCheckSourceSuffix : info.SourceLabel,
            requiresResultCheck);
    }

    /// <summary>응답 패널 = kiosk 외 주체가 하나라도 있는 필드 중 원캡 담당은 제외(800000 #14 예외
    /// 포함) — <see cref="_responseFieldNumbers"/> 주석 참고. kiosk와 다른 주체가 같이 체크된 필드(예:
    /// #3/#6/#8)는 요청 패널에도 있지만 여기 응답 패널에도 나타난다 — 그 자리에 다른 주체가 채워 돌려준
    /// 값이 kiosk가 보낸 값과 다르기 때문이다(클래스 필드 주석 참고). VAN 스텁이 실제로 덮어쓰는 4개
    /// 필드(#3/#6/#7/#8)를 시각적으로 구분하던 것은 2026-09-18 사용자 지시로 없앴다 — 실 VAN이 붙으면
    /// 의미 없어질 표시라 지금부터 강조하지 않는다.</summary>
    private void RebuildResponseRows(PosTelegram responseTelegram)
    {
        ResponseRows.Clear();
        foreach (PosField field in _schema.Fields)
        {
            if (!_responseFieldNumbers.Contains(field.Number))
                continue;

            ResponseRows.Add(new PosFieldRowViewModel(
                field,
                responseTelegram.Read(field.Number),
                isReadOnly: true,
                isCardReadingField: _ownedByOneCap.Contains(field.Number)));
        }
    }
}
