using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// RTMS JSON 읽기·쓰기(docs/app_update/development_plan.md 착수 전 확정 D1 — <see cref="JavaScriptSerializer"/>,
/// .NET Framework 4.8 기본 포함, 패키지 추가 없음). 알 수 없는 모양의 오류 JSON도 <c>Dictionary</c>로 받아 <c>respCode</c>만 찾는다.
///
/// <para>응답 필드 이름은 서버 철자 그대로(<c>latestProgVerCode</c>, <c>progTypeName</c>, <c>updateList</c>, <c>progVerCode</c>,
/// <c>progSummary</c>, <c>progDetail</c> — 설계서 샘플의 오타 <c>progDeatil</c>은 읽지 않는다). 요청 필드 이름은 스네이크 표기,
/// <c>pos_uniqure_no</c>는 설계서 철자 그대로(PRD §3.5).</para>
/// </summary>
internal static class RtmsJson
{
    /// <summary>
    /// JSON 텍스트 → 최상위 객체. 최상위가 객체가 아니거나 해석 실패면 false.
    /// </summary>
    internal static bool TryParseObject(string? json, out IDictionary<string, object?>? obj, out string? error)
    {
        obj = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "JSON 본문이 비어 있음";
            return false;
        }

        object? parsed;
        try
        {
            parsed = CreateSerializer().DeserializeObject(json);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
        {
            // JavaScriptSerializer 메시지는 잘못된 부분의 원문을 붙인다("Invalid JSON primitive: <원문>." 등) — 따옴표 없는 토큰이면
            // 키 문맥이 없어 가리기로도 잡을 수 없으므로 메시지를 아예 싣지 않는다(CP1 M-1). 본문은 가린 미리보기로 남는다.
            error = $"JSON 해석 실패({ex.GetType().Name})";
            return false;
        }

        if (parsed is IDictionary<string, object?> dictionary)
        {
            obj = dictionary;
            return true;
        }

        error = "JSON 최상위가 객체가 아님";
        return false;
    }

    /// <summary>
    /// 객체에서 <c>respCode</c>·<c>respMessage</c>를 찾는다. <c>respCode</c>가 문자열·숫자가 아니거나 비었으면 찾지 못한 것으로 본다.
    /// </summary>
    internal static bool TryFindRespCode(IDictionary<string, object?> obj, out string respCode, out string? respMessage)
    {
        respMessage = GetScalar(obj, "respMessage");
        string? code = GetScalar(obj, "respCode")?.Trim();
        respCode = code ?? string.Empty;
        return !string.IsNullOrEmpty(code);
    }

    /// <summary>① 토큰 응답. <c>token</c>이 없거나 비었으면 false.</summary>
    internal static bool TryReadToken(IDictionary<string, object?> obj, out TokenResponse? token, out string? error)
    {
        token = null;
        error = null;
        string? value = GetScalar(obj, "token");
        if (string.IsNullOrEmpty(value))
        {
            error = "필드 누락: token";
            return false;
        }

        token = new TokenResponse(value!, GetScalar(obj, "expireDatetime"));
        return true;
    }

    /// <summary>
    /// ② 버전 확인 응답. <c>latestProgVerCode</c>는 필수, 4자리 숫자가 아닌 버전 코드(<c>latestProgVerCode</c> 또는
    /// <c>updateList[].progVerCode</c>)가 하나라도 있으면 응답 전체를 거부한다(PRD §2). <c>updateList</c>가 없거나 null이면 빈 목록.
    /// </summary>
    internal static bool TryReadVersion(IDictionary<string, object?> obj, out VersionResponse? version, out string? error)
    {
        version = null;
        error = null;

        string? latestCode = GetScalar(obj, "latestProgVerCode");
        if (latestCode is null)
        {
            error = "필드 누락: latestProgVerCode";
            return false;
        }
        if (!RtmsVersion.TryParseCode(latestCode, out RtmsVersion latest))
        {
            error = $"버전 코드가 숫자 4자리가 아님: latestProgVerCode=\"{RtmsLogText.Sanitize(latestCode, 40)}\"";
            return false;
        }

        var updates = new List<UpdateEntry>();
        obj.TryGetValue("updateList", out object? listValue);
        if (listValue is not null)
        {
            if (listValue is not IEnumerable list || listValue is string)
            {
                error = "updateList가 배열이 아님";
                return false;
            }

            int index = 0;
            foreach (object? item in list)
            {
                if (item is not IDictionary<string, object?> entry)
                {
                    error = $"updateList[{index}]가 객체가 아님";
                    return false;
                }

                string? code = GetScalar(entry, "progVerCode");
                if (!RtmsVersion.TryParseCode(code, out RtmsVersion entryVersion))
                {
                    error = $"버전 코드가 숫자 4자리가 아님: updateList[{index}].progVerCode=\"{RtmsLogText.Sanitize(code, 40) ?? "(없음)"}\"";
                    return false;
                }

                updates.Add(new UpdateEntry(entryVersion, GetScalar(entry, "progSummary") ?? string.Empty,
                    GetScalar(entry, "progDetail") ?? string.Empty));
                index++;
            }
        }

        version = new VersionResponse(latest, GetScalar(obj, "progTypeName") ?? string.Empty, updates);
        return true;
    }

    /// <summary>③ 다운로드 요청 본문(PRD §3.4). <paramref name="targetProgVerCode"/> = 받을 버전 4자리.</summary>
    internal static string WriteDownloadRequest(string targetProgVerCode)
    {
        if (!RtmsVersion.TryParseCode(targetProgVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{targetProgVerCode}\"", nameof(targetProgVerCode));

        var body = new Dictionary<string, object>
        {
            ["model_code"] = RtmsConstants.ModelCode,
            ["prog_type_code"] = RtmsConstants.ProgTypeCode,
            ["prog_ver_code"] = targetProgVerCode,
        };
        return CreateSerializer().Serialize(body);
    }

    /// <summary>④ 완료 보고 요청 본문(PRD §3.5). 필드 순서는 설계서 표 순서.</summary>
    internal static string WriteConfirmRequest(ConfirmRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrEmpty(request.PosUniqueNo))
            throw new ArgumentException("pos_uniqure_no가 비어 있음 — 호출 전에 중단해야 한다(PRD §3.5).", nameof(request));
        if (!RtmsVersion.TryParseCode(request.ProgVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{request.ProgVerCode}\"", nameof(request));

        var body = new Dictionary<string, object>
        {
            ["pos_uniqure_no"] = request.PosUniqueNo,
            ["model_code"] = RtmsConstants.ModelCode,
            ["prog_type_code"] = RtmsConstants.ProgTypeCode,
            ["prog_ver_code"] = request.ProgVerCode,
            ["reg_no"] = request.RegNo,
            ["term_no"] = request.TermNo,
        };
        return CreateSerializer().Serialize(body);
    }

    private static JavaScriptSerializer CreateSerializer() => new() { MaxJsonLength = 4 * 1024 * 1024 };

    /// <summary>문자열은 그대로, 숫자는 고정 문화권 문자열로. 그 밖(불리언·객체·배열·null·없음)은 null.</summary>
    private static string? GetScalar(IDictionary<string, object?> obj, string key)
    {
        if (!obj.TryGetValue(key, out object? value) || value is null)
            return null;
        return value switch
        {
            string text => text,
            IConvertible number when value is int || value is long || value is decimal || value is double =>
                number.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }
}
