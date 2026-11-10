using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe 문구(7차 Phase 49 P49-3, 계약 C13·C14). 앱 로딩창 3·4단계와 같은 문구다 — 외부 참조 금지라 값을 옮겨 두고,
/// <b>상수 이름은 앱 <c>KFTCTaxCAP.ViewModels.Update.UpdateProgressViewModel</c>의 상수 이름과 같게</b> 했다(하네스 P49-5가 이름별로 비교).
/// 출처는 각 상수 주석(앱 파일:줄, 옮길 때 2026-11-04 기준).
/// </summary>
public static class UpdaterTexts
{
    /// <summary>출처: 앱 ViewModels/Update/UpdateProgressViewModel.cs:56 <c>TitleUpdating</c>.</summary>
    public const string TitleUpdating = "프로그램을 업데이트하고 있습니다";

    /// <summary>출처: 앱 UpdateProgressViewModel.cs:60 <c>SubtitleUpdatingSuffix</c>(목표 버전 뒤에 붙는 부제 뒷부분).</summary>
    public const string SubtitleUpdatingSuffix = " · 잠시 후 자동으로 다시 시작됩니다";

    /// <summary>출처: 앱 UpdateProgressViewModel.cs:64 <c>CaptionInstalling</c>(3단계 막대 설명).</summary>
    public const string CaptionInstalling = "새 버전을 설치하는 중";

    /// <summary>출처: 앱 UpdateProgressViewModel.cs:65 <c>CaptionRestarting</c>(4단계 막대 설명, PRD §5.6 "세부 표시").</summary>
    public const string CaptionRestarting = "프로그램을 다시 시작하는 중";

    /// <summary>출처: 앱 UpdateProgressViewModel.cs:69 <c>FooterDoNotTurnOff</c>(3·4단계 아래 안내).</summary>
    public const string FooterDoNotTurnOff = "컴퓨터를 끄거나 프로그램을 실행하지 마세요.";

    /// <summary>출처: 앱 UpdateProgressViewModel.cs:87~90 단계 이름(버전 확인 → 내려받기 → 설치 → 다시 시작).</summary>
    public static readonly string[] StepLabels = { "버전 확인", "내려받기", "설치", "다시 시작" };

    /// <summary>출처: 앱 Views/Update/UpdateProgressWindow.xaml:10 창 제목(화면에는 보이지 않음 — 작업 관리자·접근성 이름).</summary>
    public const string WindowTitle = "KFTCTaxCAP 업데이트";

    /// <summary>출처: 앱 UpdateProgressWindow.xaml:93 로고 옆 글자.</summary>
    public const string LogoText = "KFTCTaxCAP";

    /// <summary>
    /// 4자리 버전 코드 → 화면 표기 <c>x.y.z</c>(PRD §2: 앞 2자리 = 주(앞 0 제거), 3번째 = 부, 4번째 = 수정). 앱 <c>RtmsVersion.ToDisplay</c>와 같은 규칙.
    /// 호출자가 숫자 4자리를 이미 검사했다(<see cref="UpdaterArguments"/>).
    /// </summary>
    public static string VersionDisplay(string code) =>
        ((code[0] - '0') * 10 + (code[1] - '0')).ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "." + code[2] + "." + code[3];
}

/// <summary>로딩창 exe 단계 표시기의 점 하나(앱 <c>UpdateStepViewModel</c>과 같은 속성 — 같은 DataTemplate 트리거를 쓴다).</summary>
public sealed class UpdaterStep : INotifyPropertyChanged
{
    private bool _isDone;
    private bool _isCurrent;

    public UpdaterStep(int number, string label)
    {
        Number = number;
        Label = label;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Number { get; }

    public string Label { get; }

    public bool IsDone
    {
        get => _isDone;
        set => Set(ref _isDone, value);
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set => Set(ref _isCurrent, value);
    }

    private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// 로딩창 exe 표시 값(계약 C13). 3단계 "설치"로 시작하고(1·2단계 체크) 앱을 다시 실행할 때 <see cref="EnterRestartStage"/>로 4단계 "다시 시작"으로 넘긴다.
/// 3단계는 설치 로그로 진행을 보인다(P50-13·계약 C23 — <see cref="ApplyInstallProgress"/>): 파일 복사 중·뒤에는 확정 막대(복사 수 / 예상 수, 99%에서 멈춤)
/// + 막대 오른쪽 "57% · 0:42", 로그를 못 읽거나 예상 수를 모르면 흐르는 막대 + 경과 시간. 4단계는 흐르는 막대(앱 로딩창 4단계와 같음). UI 스레드에서만 고친다.
/// </summary>
public sealed class UpdaterViewModel : INotifyPropertyChanged
{
    private int _currentStep;
    private string _caption = "";
    private bool _isIndeterminate = true;
    private double _percent;
    private string _percentText = "";
    private string _elapsedText = "";

    /// <param name="targetCode">목표 버전 4자리(<c>--target</c>).</param>
    /// <param name="currentCode">현재(옛) 버전 4자리(<c>--current</c>). 없으면 null — 부제에서 현재 쪽을 뺀다(계약 C12).</param>
    public UpdaterViewModel(string targetCode, string? currentCode)
    {
        TargetVersionText = "Ver " + UpdaterTexts.VersionDisplay(targetCode);
        CurrentVersionText = currentCode is null ? "" : "Ver " + UpdaterTexts.VersionDisplay(currentCode);
        ArrowText = currentCode is null ? "" : " → ";
        var steps = new List<UpdaterStep>();
        for (int i = 0; i < UpdaterTexts.StepLabels.Length; i++)
            steps.Add(new UpdaterStep(i + 1, UpdaterTexts.StepLabels[i]));
        Steps = steps;
        ApplyStep(3);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<UpdaterStep> Steps { get; }

    public string Title => UpdaterTexts.TitleUpdating;

    /// <summary>부제 앞 <c>Ver 1.0.3</c>(현재를 모르면 빈 문자열, 계약 C12).</summary>
    public string CurrentVersionText { get; }

    /// <summary>부제 화살표 <c> → </c>(현재를 모르면 빈 문자열). 앱처럼 별도 Run으로 둔다 — 한 Run으로 합치면 글자 배치가 달라져 화살표가 몇 픽셀 어긋난다(캡처 비교로 확인).</summary>
    public string ArrowText { get; }

    /// <summary>로그용 부제 앞부분.</summary>
    public string CurrentPrefixText => CurrentVersionText + ArrowText;

    /// <summary>부제 목표 쪽 <c>Ver 1.0.4</c>(굵게·주색).</summary>
    public string TargetVersionText { get; }

    public string SubtitleSuffix => UpdaterTexts.SubtitleUpdatingSuffix;

    public string Footer => UpdaterTexts.FooterDoNotTurnOff;

    public int CurrentStep
    {
        get => _currentStep;
        private set
        {
            if (_currentStep == value) return;
            _currentStep = value;
            OnPropertyChanged();
        }
    }

    public string Caption
    {
        get => _caption;
        private set
        {
            if (_caption == value) return;
            _caption = value;
            OnPropertyChanged();
        }
    }

    /// <summary>흐르는 막대(진행률 모름). false면 확정 막대(<see cref="Percent"/>).</summary>
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set
        {
            if (_isIndeterminate == value) return;
            _isIndeterminate = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDeterminate));
        }
    }

    public bool IsDeterminate => !_isIndeterminate;

    /// <summary>확정 막대 값 0~100.</summary>
    public double Percent
    {
        get => _percent;
        private set
        {
            if (_percent.Equals(value)) return;
            _percent = value;
            OnPropertyChanged();
        }
    }

    /// <summary>막대 오른쪽 굵은 글자 "57%"(흐르는 막대면 빈 문자열 — 앱 PercentText와 같은 자리).</summary>
    public string PercentText
    {
        get => _percentText;
        private set
        {
            if (_percentText == value) return;
            _percentText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPercent));
            OnPropertyChanged(nameof(HasSeparator));
        }
    }

    /// <summary>막대 오른쪽 경과 시간 "0:42"(설치 파일 실행 전·4단계는 빈 문자열 — 앱 SizeText와 같은 자리).</summary>
    public string ElapsedText
    {
        get => _elapsedText;
        private set
        {
            if (_elapsedText == value) return;
            _elapsedText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasElapsed));
            OnPropertyChanged(nameof(HasSeparator));
        }
    }

    public bool HasPercent => _percentText.Length > 0;

    public bool HasElapsed => _elapsedText.Length > 0;

    /// <summary>"57% · 0:42"의 가운데 점 — 둘 다 있을 때만.</summary>
    public bool HasSeparator => HasPercent && HasElapsed;

    /// <summary>4단계 "다시 시작"(앱을 다시 실행하기 직전, 계약 C13).</summary>
    public void EnterRestartStage() => ApplyStep(4);

    /// <summary>개발용 <c>--demo … 4</c>와 운영이 같은 길로 단계를 정한다. 단계를 정하면 막대는 흐르는 막대, 오른쪽 글자는 비운다(설치 진행은 <see cref="ApplyInstallProgress"/>가 채움).</summary>
    public void ApplyStep(int step)
    {
        CurrentStep = step;
        foreach (UpdaterStep s in Steps)
        {
            s.IsDone = s.Number < step;
            s.IsCurrent = s.Number == step;
        }
        Caption = step >= 4 ? UpdaterTexts.CaptionRestarting : UpdaterTexts.CaptionInstalling;
        IsIndeterminate = true;
        Percent = 0;
        PercentText = "";
        ElapsedText = "";
    }

    /// <summary>
    /// 3단계 설치 진행(계약 C23). 3단계가 아니면(이미 4단계로 넘어간 뒤 늦게 온 알림) 무시한다.
    /// <list type="bullet">
    /// <item>로그 못 읽음(<see cref="InstallStage.Unknown"/>) — 흐르는 막대 + "새 버전을 설치하는 중".</item>
    /// <item>준비 — 흐르는 막대 + "설치를 준비하는 중".</item>
    /// <item>복사 — 예상 수가 있으면 확정 막대(복사 수/예상 수, 최대 99%) + "파일 복사 중 12/21", 없으면 흐르는 막대 + "파일 복사 중 12".</item>
    /// <item>복사 뒤 — 흐르는 막대 + "설치를 마무리하는 중"(VC++ 런타임 설치 중이면 그 문구). 종료 코드 0이면 확정 막대 100%.</item>
    /// <item>경과 시간은 표시하지 않는다(2026-11-10 사용자 확정).</item>
    /// </list>
    /// </summary>
    internal void ApplyInstallProgress(InstallProgressSnapshot p)
    {
        if (CurrentStep != 3) return;

        // 경과 시간은 보이지 않는다(2026-11-10 사용자 확정 — 일반 설치 화면처럼 %만). 요약 로그에는 그대로 남는다.
        ElapsedText = "";
        int expected = p.ExpectedFiles;
        int shown = expected > 0 ? System.Math.Min(p.CopiedFiles, expected) : p.CopiedFiles;
        double? pct = null;
        switch (p.Stage)
        {
            case InstallStage.Preparing:
                Caption = InstallProgressTexts.CaptionPreparing;
                break;
            case InstallStage.Copying:
                Caption = expected > 0
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, InstallProgressTexts.CaptionCopyingFormat, shown, expected)
                    : string.Format(System.Globalization.CultureInfo.InvariantCulture, InstallProgressTexts.CaptionCopyingNoTotalFormat, shown);
                if (expected > 0) pct = System.Math.Min(99, p.CopiedFiles * 100 / expected);
                break;
            case InstallStage.Finishing:
            case InstallStage.Runtime:
                Caption = p.Stage == InstallStage.Runtime ? InstallProgressTexts.CaptionRuntime : InstallProgressTexts.CaptionFinishing;
                // 마무리(수 초)는 흐르는 막대 — 99%에 멈춰 보이지 않게(2026-11-10 사용자 확정). 종료 코드 0이면 100%.
                if (expected > 0 && p.Succeeded) pct = 100;
                break;
            default:
                Caption = UpdaterTexts.CaptionInstalling;
                break;
        }

        if (pct is double v)
        {
            if (p.Succeeded) v = 100;
            Percent = v;
            PercentText = v.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
            IsIndeterminate = false;
        }
        else
        {
            IsIndeterminate = true;
            Percent = 0;
            PercentText = "";
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
