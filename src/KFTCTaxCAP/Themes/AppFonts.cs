using System;
using System.IO;
using System.Windows.Media;

namespace KFTCTaxCAP.Themes;

/// <summary>
/// 앱 글꼴(Pretendard) FontFamily의 유일한 정의처. <c>Themes/Typography.xaml</c>이 <c>x:Static</c>으로 이 값을
/// <c>PretendardFontFamily</c>·<c>PretendardMediumFontFamily</c> 키에 넣고, 나머지 XAML은 그 키를 그대로 쓴다.
///
/// 2026-11-18(Phase 51 장시간 실행 — docs/operations/development_plan.md): 글꼴을 exe 내장 리소스
/// (<c>pack://application:,,,/Assets/Fonts/#Pretendard</c>)로 쓰면 .NET Framework WPF 결함으로 창을 만들 때마다
/// 관리 힙이 늘었다 — dotnet/wpf #7289(FontSource.GetUnmanagedStream이 만든 UnmanagedMemoryStream을 닫지 않아
/// ResourcePart 목록에 쌓임, .NET 4.5부터, 수정 PR #9948은 .NET(Core) WPF에만 있음). 그래서 글꼴 파일을 출력 폴더
/// <c>Assets\Fonts\</c>에 Content로 배포하고(KFTCTaxCAP.csproj) <b>실행 폴더 기준 절대 파일 경로</b>로 연다.
/// 파일 글꼴은 WPF가 파일에서 직접 읽어 이 결함 경로를 타지 않는다.
///
/// 파일 글꼴에 pack URI 폴더 참조(<c>pack://application:,,,/Assets/Fonts/#...</c>, <c>pack://siteoforigin:,,,/...</c>)를
/// 쓰면 WPF가 폴더 안 글꼴을 찾지 못하고 대체 글꼴(맑은 고딕)로 떨어진다(2026-11-18 <c>--alert-dialog-test self</c>
/// P39-4(B)로 실측). 절대 파일 경로만 Bold·Regular 모두 Pretendard 파일로 로드됐다.
///
/// 폴더나 파일이 없으면 WPF가 뒤의 "Malgun Gothic"으로 대체한다(PRD 2.2 폰트 우선순위와 같음).
/// </summary>
public static class AppFonts
{
    /// <summary>글꼴 폴더(실행 파일 옆 <c>Assets\Fonts\</c>). 끝에 구분자를 붙여야 상대 참조가 폴더 안을 가리킨다.</summary>
    public static Uri FontFolderUri { get; } =
        new(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Fonts") + Path.DirectorySeparatorChar);

    /// <summary>Pretendard Regular·Bold(내부 family 이름 "Pretendard", FontWeight로 구분) + 맑은 고딕 대체.</summary>
    public static FontFamily Pretendard { get; } = new(FontFolderUri, "./#Pretendard, Malgun Gothic");

    /// <summary>Pretendard Medium(내부 family 이름 "Pretendard Medium"으로 별도) + 맑은 고딕 대체.</summary>
    public static FontFamily PretendardMedium { get; } = new(FontFolderUri, "./#Pretendard Medium, Malgun Gothic");
}
