using System;
using System.Threading;
using KFTCTaxCAP.Services.Diagnostics;
#if !KFTC_DISTRIBUTION
using Microsoft.Win32;
#endif

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// RTMS 서버 기준 주소 선택(docs/app_update/PRD.md §3.1·§8, development_plan.md P46-2).
/// <list type="bullet">
/// <item>VAN Mode <c>R</c> → <see cref="ProductionBaseUrl"/>, <c>OT</c>/<c>IT</c> → <see cref="TestBaseUrl"/>. 그 밖 값은
/// <c>ShopSettings.VanMode</c>와 같은 원칙으로 <c>R</c>로 본다.</item>
/// <item><b>개발용 덮어쓰기</b>: <c>HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\RTMS_BASE_URL</c>에 http/https 절대 주소가 있으면 그 주소
/// (끝 <c>/</c> 정리). 쓰는 동안 기동당 한 번 WARN. 로컬 가짜 서버(<c>KFTCTaxCAP.RtmsMock</c>)로 ①~④를 보내는 유일한 방법이다
/// (업데이트 후 재기동된 새 버전은 실행 인자를 받지 않으므로 — PRD §8).</item>
/// <item><b>배포본(<c>KFTC_DISTRIBUTION</c>)은 레지스트리를 아예 읽지 않는다</b> — 읽기 코드와 값 이름이 컴파일 단계에서 빠진다
/// (현장에 남은 값 때문에 엉뚱한 서버로 가는 것 방지).</item>
/// </list>
/// </summary>
internal static class RtmsEndpoint
{
    /// <summary>운영 서버(VAN Mode <c>R</c>).</summary>
    internal const string ProductionBaseUrl = "https://biz.kftcvan.or.kr";

    /// <summary>테스트 서버(VAN Mode <c>OT</c>/<c>IT</c>).</summary>
    internal const string TestBaseUrl = "https://tbiz.kftcvan.or.kr";

#if !KFTC_DISTRIBUTION
    private const string OverrideKeyPath = @"Software\KFTC_VAN\KFTCTaxCAP\UPDATE";
    private const string OverrideValueName = "RTMS_BASE_URL";

    // 덮어쓰기 WARN을 기동(프로세스)당 한 번만 남기기 위한 표시. 0 = 아직 안 남김.
    private static int _overrideWarned;
#endif

    /// <summary>VAN Mode만으로 정한 주소(덮어쓰기 무시).</summary>
    internal static string GetBaseUrlForVanMode(string? vanMode) =>
        vanMode == "OT" || vanMode == "IT" ? TestBaseUrl : ProductionBaseUrl;

    /// <summary>운영 진입점 — VAN Mode + (배포본이 아니면) 레지스트리 덮어쓰기.</summary>
    internal static string Resolve(string? vanMode) =>
#if KFTC_DISTRIBUTION
        GetBaseUrlForVanMode(vanMode);
#else
        Resolve(vanMode, ReadOverrideFromRegistry);
#endif

    /// <summary>
    /// 덮어쓰기 값 읽기를 주입받는 형태(자체 검사용 — 실제 레지스트리를 건드리지 않는다). 배포본에서는 <paramref name="readOverride"/>를
    /// 호출하지 않는다.
    /// </summary>
    internal static string Resolve(string? vanMode, Func<string?> readOverride)
    {
#if KFTC_DISTRIBUTION
        return GetBaseUrlForVanMode(vanMode);
#else
        string? raw;
        try
        {
            raw = readOverride();
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Update, $"[RtmsEndpoint] 개발용 서버 주소 읽기 실패 — 기본 주소 사용: {ex.GetType().Name}: {ex.Message}");
            raw = null;
        }

        if (string.IsNullOrWhiteSpace(raw))
            return GetBaseUrlForVanMode(vanMode);

        string? normalized = NormalizeOverride(raw);
        if (normalized is null)
        {
            FileLogger.Warn(LogCategory.Update, $"[RtmsEndpoint] 개발용 서버 주소 '{raw}'가 http/https 절대 주소가 아님 — 무시하고 기본 주소 사용");
            return GetBaseUrlForVanMode(vanMode);
        }

        if (Interlocked.Exchange(ref _overrideWarned, 1) == 0)
            FileLogger.Warn(LogCategory.Update, $"[RtmsEndpoint] 개발용 서버 주소 사용 중: {normalized} (VAN Mode {vanMode ?? "-"} 기본값 대신)");
        return normalized;
#endif
    }

    /// <summary>앞뒤 공백·끝 <c>/</c> 정리. http/https 절대 주소가 아니면 null.</summary>
    internal static string? NormalizeOverride(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string trimmed = raw!.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        return trimmed;
    }

#if !KFTC_DISTRIBUTION
    private static string? ReadOverrideFromRegistry()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(OverrideKeyPath);
        return key?.GetValue(OverrideValueName) as string;
    }
#endif
}
