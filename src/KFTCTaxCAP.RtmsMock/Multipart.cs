using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KFTCTaxCAP.RtmsMock
{
    internal sealed class MultipartPart
    {
        public MultipartPart(string name, string contentType, byte[] content, string? fileName = null)
        {
            Name = name;
            ContentType = contentType;
            Content = content;
            FileName = fileName;
        }

        public string Name { get; }
        public string? FileName { get; }
        public string ContentType { get; }
        public byte[] Content { get; }

        public static MultipartPart Text(string name, string value) =>
            new MultipartPart(name, MockConstants.ContentTypeText, Encoding.UTF8.GetBytes(value));
    }

    /// <summary>
    /// ③ 응답 multipart 본문 조립. 구조는 서버 샘플 (1) 그대로다.
    /// <code>
    /// --{boundary}\r\n
    /// Content-Disposition: form-data; name="..."[; filename="..."]\r\n
    /// Content-Type: ...\r\n
    /// Content-Length: {바이트 수}\r\n
    /// \r\n
    /// {본문 바이트}\r\n
    /// --{boundary}\r\n ... (다음 파트)
    /// {마지막 파트 본문}\r\n
    /// --{boundary}--\r\n
    /// </code>
    /// 첫 경계 앞에는 아무것도 없다(샘플이 경계로 시작). 끝 경계 뒤 <c>\r\n</c>은 샘플에서 보이지 않는다(복사본이라
    /// 판단 불가) — Spring 계열 서버가 붙이는 형태를 따라 넣었다(RFC 2046상 epilogue로 무시되어야 한다).
    /// 파트 <c>Content-Length</c>는 UTF-8 바이트 수(정상 완료 = 13).
    /// </summary>
    internal static class Multipart
    {
        private const string Alnum = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

        /// <summary>영숫자 무작위 경계 문자열. 샘플에 32자(정상)·33자(320 오류)가 있다.</summary>
        public static string NewBoundary(int length)
        {
            var bytes = new byte[length];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = Alnum[bytes[i] % Alnum.Length];
            return new string(chars);
        }

        public static byte[] Build(string boundary, IList<MultipartPart> parts)
        {
            var ascii = Encoding.ASCII;
            using (var ms = new MemoryStream())
            {
                foreach (var p in parts)
                {
                    var header = new StringBuilder();
                    header.Append("--").Append(boundary).Append("\r\n");
                    header.Append("Content-Disposition: form-data; name=\"").Append(p.Name).Append('"');
                    if (p.FileName != null) header.Append("; filename=\"").Append(p.FileName).Append('"');
                    header.Append("\r\n");
                    header.Append("Content-Type: ").Append(p.ContentType).Append("\r\n");
                    header.Append("Content-Length: ").Append(p.Content.Length).Append("\r\n");
                    header.Append("\r\n");
                    // 헤더 값은 전부 ASCII(파일명 포함 — KFTCTaxCAP_Update_0104.zip). 한글이 섞이면 UTF-8로.
                    byte[] hb = Encoding.UTF8.GetBytes(header.ToString());
                    ms.Write(hb, 0, hb.Length);
                    ms.Write(p.Content, 0, p.Content.Length);
                    ms.Write(new byte[] { 0x0D, 0x0A }, 0, 2);
                }
                byte[] end = ascii.GetBytes("--" + boundary + "--\r\n");
                ms.Write(end, 0, end.Length);
                return ms.ToArray();
            }
        }

        public static string ContentTypeHeader(string boundary) => "multipart/form-data; boundary=" + boundary;
    }

    internal static class Hash
    {
        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder(64);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>hash-mismatch 시나리오용 — 마지막 글자 하나만 바꾼다(소문자 hex 64자 형식은 유지).</summary>
        public static string Corrupt(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "0";
            char last = hex[hex.Length - 1];
            char repl = last == '0' ? '1' : '0';
            return hex.Substring(0, hex.Length - 1) + repl;
        }
    }
}
