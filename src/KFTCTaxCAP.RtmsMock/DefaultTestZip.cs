using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 파일을 고르지 않았을 때 ③에 실어 보내는 기본 테스트 zip. 메모리에서 만들고, 실행할 때마다 **같은 바이트**가
    /// 나오도록 고정한다(고정 시드 의사난수, 고정 항목 시각, 무압축 저장) — 하네스가 해시를 미리 알 수 있게.
    ///
    /// payload.bin 안에는 multipart 파서가 잘못 자르기 쉬운 바이트열(<c>\r\n--</c>, 경계처럼 보이는 줄, 빈 줄 +
    /// 헤더처럼 보이는 줄)을 일부러 심었다. 무압축이라 이 바이트가 zip 안에 그대로 남는다 — 파서가 경계 문자열
    /// 전체(<c>\r\n--{boundary}</c>)가 아니라 <c>\r\n--</c>만 보고 자르면 크기·해시가 어긋나 바로 드러난다.
    /// </summary>
    internal static class DefaultTestZip
    {
        public const string FileName = "(기본 테스트 zip — 메모리 생성)";
        private const int PayloadLength = 40000;
        private const uint Seed = 0x20261102;
        private static readonly DateTimeOffset FixedTime = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.FromHours(9));

        public static byte[] Create()
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddEntry(zip, "readme.txt", Encoding.UTF8.GetBytes(
                        "KFTCTaxCAP RTMS 가짜 서버(테스트 도구) 기본 테스트 파일입니다.\r\n" +
                        "실제 업데이트 패키지가 아닙니다. 설치 파일이 들어 있지 않습니다.\r\n" +
                        "payload.bin은 고정 시드 의사난수이며 multipart 경계 오인 검사용 바이트열을 포함합니다.\r\n"));
                    AddEntry(zip, "payload.bin", CreatePayload());
                }
                return ms.ToArray();
            }
        }

        private static void AddEntry(ZipArchive zip, string name, byte[] data)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.LastWriteTime = FixedTime;
            using (var s = entry.Open()) s.Write(data, 0, data.Length);
        }

        private static byte[] CreatePayload()
        {
            var data = new byte[PayloadLength];
            uint x = Seed;
            for (int i = 0; i < data.Length; i++)
            {
                // xorshift32 — System.Random 구현 차이에 기대지 않는다.
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                data[i] = (byte)x;
            }
            Plant(data, 1000, "\r\n--");
            Plant(data, 8000, "\r\n--mS2YEzc9HvYMFqs7TVeOV2OW0sfklPYK\r\n");
            Plant(data, 15000, "\r\n\r\nContent-Disposition: form-data; name=\"respCode\"\r\nContent-Length: 3\r\n\r\n999\r\n");
            Plant(data, 30000, "\r\n--\r\n--");
            Plant(data, PayloadLength - 2, "\r\n");
            return data;
        }

        private static void Plant(byte[] data, int offset, string ascii)
        {
            byte[] b = Encoding.ASCII.GetBytes(ascii);
            Buffer.BlockCopy(b, 0, data, offset, b.Length);
        }
    }
}
