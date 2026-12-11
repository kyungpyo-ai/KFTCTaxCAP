using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>리더기 펌웨어 카탈로그의 모델 한 개(② 버전 목록 · ③ 내려줄 펌웨어 파일 이름·크기).</summary>
    internal sealed class ReaderModel
    {
        public ReaderModel(string modelCode, string modelName, int firmwareLength, IReadOnlyList<VersionEntry> versions)
        {
            ModelCode = modelCode;
            ModelName = modelName;
            FirmwareLength = firmwareLength;
            Versions = versions;
        }

        /// <summary>서버 요청 <c>model_code</c> = 리더기 고유번호 앞 3자리(docs/reader_update/PRD.md §4.1).</summary>
        public string ModelCode { get; }
        /// <summary>파일 이름에만 쓰는 모델 이름(예 <c>SDR-300</c>).</summary>
        public string ModelName { get; }
        /// <summary>시험용 펌웨어 파일 크기(바이트) — 4MiB 미만(앱 쪽 검증 상한, 개발 계획 "③ 파일").</summary>
        public int FirmwareLength { get; }
        /// <summary>버전 오름차순.</summary>
        public IReadOnlyList<VersionEntry> Versions { get; }

        public string Latest => Versions[Versions.Count - 1].VerCode;
    }

    /// <summary>
    /// 리더기 펌웨어 시나리오(8차 Phase 56 계약 C16). 근거: docs/reader_update/PRD.md §4.1, docs/reader_update/development_plan.md C16 —
    /// 앱 통신 코드에서 가져오지 않는다(독립성 원칙 S2).
    ///
    /// 규칙: ②③④ 요청의 <c>model_code</c>가 <see cref="AppModelCode"/>(<c>P92</c>)이면 기존 앱 업데이트 동작 그대로이고,
    /// 그 밖이면 이 카탈로그로 답한다. 모델코드 값은 아래 상수 한 곳에서 바꾼다(실리더기 고유번호 앞 3자리가 정해지면 여기만).
    /// </summary>
    internal static class ReaderCatalog
    {
        /// <summary>앱 업데이트의 model_code(docs/app_update/PRD.md §3.1 고정 요청값). 이 값이면 리더기 분기를 타지 않는다.</summary>
        public const string AppModelCode = "P92";

        /// <summary>리더기 요청의 prog_type_code — 앱과 같은 <c>1100</c> 고정(PRD §4.1). 다르면 등록 안 된 프로그램(320).</summary>
        public const string ReaderProgTypeCode = "1100";

        /// <summary>SDR형 리더기 모델코드(가상값 — 실제 고유번호 앞 3자리 미확인). 버전 1006·1008.</summary>
        public const string ModelCodeSdr = "SDR";
        /// <summary>DP636X형 리더기 모델코드(가상값 — 실제 고유번호 앞 3자리 미확인). 버전 0211·0212(리더기 표기 K211·K212를 앱이 바꾼 값).</summary>
        public const string ModelCodeDp636x = "DP6";

        /// <summary>③ 이상 파일 시나리오 이름(리더기 요청에만 적용 — 앱 요청은 영향 없음, 계약 C24).</summary>
        public const string ScenarioFileEmpty = "reader-file-empty";
        public const string ScenarioFileLarge = "reader-file-large";
        public const string ScenarioFileZip = "reader-file-zip";

        /// <summary>앱 상한(4MiB, DLL 인수 범위 — PRD §3.6). reader-file-large는 이보다 1바이트 크다.</summary>
        public const int AppMaxFirmwareBytes = 4 * 1024 * 1024;

        public static readonly IReadOnlyList<ReaderModel> Models = new[]
        {
            new ReaderModel(ModelCodeSdr, "SDR-300", 393_216 + 123, new[]
            {
                new VersionEntry("1006", "SDR-300 펌웨어 1006 (테스트)",
                    "- [테스트] IC 카드 인식 안정성 개선\r\n- [테스트] MS 리딩 재시도 횟수 조정"),
                new VersionEntry("1008", "SDR-300 펌웨어 1008 (테스트)",
                    "- [테스트] 신규 IC 카드 응답 지연 대응\r\n- [테스트] PIN 입력 화면 문구 수정\r\n- [테스트] 장시간 대기 후 첫 거래 오류 수정"),
            }),
            new ReaderModel(ModelCodeDp636x, "DP636X", 262_144 + 4_567, new[]
            {
                new VersionEntry("0211", "DP636X 펌웨어 0211 (테스트)",
                    "- [테스트] 듀얼 리더 전환 시간 단축\r\n- [테스트] 키패드 입력 반응 개선"),
                new VersionEntry("0212", "DP636X 펌웨어 0212 (테스트)",
                    "- [테스트] 재부팅 후 초기화 순서 정리\r\n- [테스트] 카드 삽입 감지 오류 수정"),
            }),
        };

        /// <summary>요청 model_code가 앱(P92)이 아니면 리더기 요청이다(값이 비었으면 기존 파라미터 누락 검사가 먼저 걸린다).</summary>
        public static bool IsReaderRequest(string modelCode) => !string.Equals(modelCode, AppModelCode, StringComparison.Ordinal);

        /// <summary>등록된 모델이면 그 모델, 아니면 null(model_code 미등록 또는 prog_type_code ≠ 1100 → 320).</summary>
        public static ReaderModel? Find(string modelCode, string progTypeCode)
        {
            if (!string.Equals(progTypeCode, ReaderProgTypeCode, StringComparison.Ordinal)) return null;
            return Models.FirstOrDefault(m => string.Equals(m.ModelCode, modelCode, StringComparison.Ordinal));
        }

        /// <summary>펌웨어 파일 이름(③ fileDisposition·filename) — 예 <c>KFTC_SDR-300_1008_test.bin</c>.</summary>
        public static string FirmwareFileName(ReaderModel m, string ver) => "KFTC_" + m.ModelName + "_" + ver + "_test.bin";

        private static readonly ConcurrentDictionary<string, UpdateFile> Cache = new ConcurrentDictionary<string, UpdateFile>(StringComparer.Ordinal);

        /// <summary>③ 파일 모양 — 정상(원본 펌웨어) / 이상: 0바이트·4MiB 초과·zip 바이트(앱은 풀지 않고 그대로 보내야 함).</summary>
        public enum FileShape { Normal, Empty, TooLarge, Zip }

        /// <summary>요청 시나리오에서 고른 ③ 파일 모양(시나리오 이름 → 모양).</summary>
        public static FileShape ShapeOf(string scenarioName) =>
            scenarioName == ScenarioFileEmpty ? FileShape.Empty :
            scenarioName == ScenarioFileLarge ? FileShape.TooLarge :
            scenarioName == ScenarioFileZip ? FileShape.Zip :
            FileShape.Normal;

        /// <summary>③ fileDisposition·filename — 정상·0바이트·초과는 <c>.bin</c>, zip 모양은 <c>.zip</c>(확장자는 앱이 검사하지 않는다).</summary>
        public static string FileName(ReaderModel m, string ver, FileShape shape) =>
            shape == FileShape.Zip ? "KFTC_" + m.ModelName + "_" + ver + "_test.zip" : FirmwareFileName(m, ver);

        /// <summary>
        /// ③에 실을 펌웨어 파일 — <b>원본 그대로</b>(zip 아님, docs/reader_update/PRD.md §4.1 ③·development_plan.md 계약 C24, 사용자 확정 2026-12-10).
        /// 메모리 생성, 같은 입력이면 같은 바이트. SHA-256·fileLength는 이 파일 바이트 그대로(이상 모양도 크기·해시는 일치).
        /// </summary>
        public static UpdateFile File(ReaderModel m, string ver, FileShape shape = FileShape.Normal) =>
            Cache.GetOrAdd(m.ModelCode + "|" + ver + "|" + shape, _ => new UpdateFile(Build(m, ver, shape), FileName(m, ver, shape), isDefault: true));

        private static readonly DateTimeOffset FixedTime = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(9));

        private static byte[] Build(ReaderModel m, string ver, FileShape shape)
        {
            switch (shape)
            {
                case FileShape.Empty:
                    return new byte[0];
                case FileShape.TooLarge:
                    return new byte[AppMaxFirmwareBytes + 1];
                case FileShape.Zip:
                    // 펌웨어 1개를 담은 무압축 zip(고정 시각) — 앱은 이 zip 바이트 자체를 리더기로 보내야 한다.
                    using (var ms = new MemoryStream())
                    {
                        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                        {
                            var entry = zip.CreateEntry(FirmwareFileName(m, ver), CompressionLevel.NoCompression);
                            entry.LastWriteTime = FixedTime;
                            byte[] fw = Firmware(m, ver);
                            using (var s = entry.Open()) s.Write(fw, 0, fw.Length);
                        }
                        return ms.ToArray();
                    }
                default:
                    return Firmware(m, ver);
            }
        }

        /// <summary>
        /// 시험용 펌웨어 바이트 — 실제 펌웨어 아님. 앞 64바이트는 사람이 알아볼 머리말(ASCII), 나머지는 모델·버전으로 시드를 정한
        /// xorshift32(System.Random 구현 차이에 기대지 않는다). 하네스가 리더기로 보낸 바이트를 같은 규칙으로 다시 만들어 비교할 수 있다.
        /// </summary>
        public static byte[] Firmware(ReaderModel m, string ver)
        {
            var data = new byte[m.FirmwareLength];
            uint x = 2166136261;
            foreach (char c in m.ModelCode + ver) { x ^= c; x *= 16777619; }   // FNV-1a → 시드
            if (x == 0) x = 0x20261210;
            for (int i = 0; i < data.Length; i++)
            {
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                data[i] = (byte)x;
            }
            byte[] head = Encoding.ASCII.GetBytes(("KFTC RtmsMock TEST FIRMWARE " + m.ModelName + " " + ver).PadRight(63) + "\n");
            Buffer.BlockCopy(head, 0, data, 0, head.Length);
            return data;
        }

        /// <summary>창·/__mock/info 표시용 한 줄 — 예 <c>SDR(SDR-300) 1006·1008 / DP6(DP636X) 0211·0212</c>.</summary>
        public static string Summary() =>
            string.Join(" / ", Models.Select(m => m.ModelCode + "(" + m.ModelName + ") " + string.Join("·", m.Versions.Select(v => v.VerCode))));
    }
}
