namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// 로딩창 exe에 넘길 화면 정보(7차 Phase 49, docs/app_update/development_plan.md 계약 C12·D25). 앱이 기동 때 실제로 고른 모드(컴팩트 여부)를
/// 한 번 기록하고, <see cref="UpdaterHandoff"/>가 로딩창 exe 인자(<c>--compact</c>)를 만들 때 읽는다. 엔진·핸드오프가 WPF를 모르게 하려고
/// <c>App</c>이 아니라 이 정적 값을 거친다. 기본값 false(일반) — 하네스처럼 <c>App</c>이 값을 쓰지 않은 경로는 일반 모드로 넘어간다.
/// </summary>
internal static class UpdaterDisplay
{
    /// <summary>앱이 컴팩트 리소스(화면 높이 ≤ 800, 또는 갤러리 강제)로 떠 있으면 true. <c>App.OnStartup</c>이 리소스 병합 때 기록한다.</summary>
    internal static bool IsCompact { get; set; }
}
