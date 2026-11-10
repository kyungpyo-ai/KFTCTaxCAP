using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 응답 JSON을 직접 조립한다. 직렬화 라이브러리를 쓰지 않는 이유: 필드 순서·한글(이스케이프하지 않음)·
    /// <c>\r\n</c> 표기를 서버 샘플과 같게 바이트 단위로 통제하기 위해서다.
    /// </summary>
    internal static class Json
    {
        public static string Quote(string? s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string Array(IEnumerable<string> rawItems) => "[" + string.Join(",", rawItems) + "]";
    }

    /// <summary>필드 순서를 지키는 JSON 객체 조립기.</summary>
    internal sealed class JsonObj
    {
        private readonly List<KeyValuePair<string, string>> _props = new List<KeyValuePair<string, string>>();

        public JsonObj S(string name, string? value) { _props.Add(new KeyValuePair<string, string>(name, Json.Quote(value))); return this; }
        public JsonObj N(string name, long value) { _props.Add(new KeyValuePair<string, string>(name, value.ToString(CultureInfo.InvariantCulture))); return this; }
        public JsonObj B(string name, bool value) { _props.Add(new KeyValuePair<string, string>(name, value ? "true" : "false")); return this; }
        /// <summary>값이 JSON <c>null</c>인 필드(④ 응답의 <c>"nonce":null</c> — PRD §10 S13).</summary>
        public JsonObj Null(string name) { _props.Add(new KeyValuePair<string, string>(name, "null")); return this; }
        public JsonObj Raw(string name, string rawJson) { _props.Add(new KeyValuePair<string, string>(name, rawJson)); return this; }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append('{');
            for (int i = 0; i < _props.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Json.Quote(_props[i].Key)).Append(':').Append(_props[i].Value);
            }
            sb.Append('}');
            return sb.ToString();
        }
    }
}
