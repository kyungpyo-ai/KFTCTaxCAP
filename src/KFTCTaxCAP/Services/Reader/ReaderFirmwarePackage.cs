using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary><see cref="ReaderFirmwarePackage.ExtractSingleFile"/> 결과.</summary>
    internal sealed class ReaderFirmwareExtractResult
    {
        private ReaderFirmwareExtractResult(byte[]? firmware, string? entryName, int fileCount, string? failure)
        {
            Firmware = firmware;
            EntryName = entryName;
            FileCount = fileCount;
            Failure = failure;
        }

        internal bool IsSuccess => Firmware is not null;

        /// <summary>꺼낸 펌웨어 바이트(가공 없음). 호출자가 다 쓴 뒤 <see cref="Array.Clear(Array, int, int)"/>한다.</summary>
        internal byte[]? Firmware { get; }

        /// <summary>zip 안 파일 이름(로그용).</summary>
        internal string? EntryName { get; }

        /// <summary>zip 안 파일 수(폴더 제외).</summary>
        internal int FileCount { get; }

        /// <summary>실패 사유(로그용 한국어 한 줄). 성공이면 null.</summary>
        internal string? Failure { get; }

        internal static ReaderFirmwareExtractResult Ok(byte[] firmware, string entryName) => new(firmware, entryName, 1, null);

        internal static ReaderFirmwareExtractResult Fail(int fileCount, string failure, string? entryName = null) => new(null, entryName, fileCount, failure);
    }

    /// <summary>
    /// ③ 내려받은 zip에서 리더기 펌웨어 파일 하나를 <b>메모리로</b> 꺼낸다(docs/reader_update/PRD.md §4.1, development_plan.md 추가 확정 "③ 파일" — 디스크에 풀지 않음).
    /// zip 안 파일이 정확히 1개(폴더 항목 제외)여야 하고, 그 파일이 1바이트~<see cref="MaxFirmwareBytes"/>여야 한다(DLL <c>Reader_FirmwareUpdateXmodem</c>
    /// 인수 범위, PRD §3.6). 어긋나면 실패 — 서비스가 <see cref="ReaderFirmwareUpdateOutcomeKind.VerifyMismatch"/>로 돌려준다. 압축이 깨졌거나 선언 크기와
    /// 실제 크기가 다르면 실패. 크기·해시 검증(<c>DownloadVerifier</c>)은 zip 전체에 대해 호출자가 먼저 한다.
    /// </summary>
    internal static class ReaderFirmwarePackage
    {
        /// <summary>펌웨어 크기 상한 4MiB(DLL 상한 — 초과는 <c>INVALID_ARGUMENT</c>, PRD §3.6).</summary>
        internal const int MaxFirmwareBytes = 4 * 1024 * 1024;

        internal static ReaderFirmwareExtractResult ExtractSingleFile(ArraySegment<byte> zip, int maxFirmwareBytes = MaxFirmwareBytes)
        {
            if (zip.Array is null || zip.Count == 0)
                return ReaderFirmwareExtractResult.Fail(0, "내려받은 파일이 비어 있음");

            try
            {
                using var stream = new MemoryStream(zip.Array, zip.Offset, zip.Count, writable: false);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
                ZipArchiveEntry[] files = archive.Entries.Where(e => !IsDirectory(e)).ToArray();
                if (files.Length != 1)
                    return ReaderFirmwareExtractResult.Fail(files.Length,
                        $"zip 안 파일이 {files.Length}개(폴더 제외) — 정확히 1개여야 함" +
                        (files.Length == 0 ? string.Empty : $": {string.Join(", ", files.Take(5).Select(f => SafeName(f.FullName)))}{(files.Length > 5 ? " …" : string.Empty)}"));

                ZipArchiveEntry entry = files[0];
                string name = SafeName(entry.FullName);
                long declared = entry.Length;
                if (declared <= 0)
                    return ReaderFirmwareExtractResult.Fail(1, $"zip 안 파일 '{name}'이 0바이트", name);
                if (declared > maxFirmwareBytes)
                    return ReaderFirmwareExtractResult.Fail(1, $"zip 안 파일 '{name}'이 {declared}바이트 — 상한 {maxFirmwareBytes}바이트 초과", name);

                var firmware = new byte[declared];
                int read = 0;
                using (Stream entryStream = entry.Open())
                {
                    while (read < firmware.Length)
                    {
                        int n = entryStream.Read(firmware, read, firmware.Length - read);
                        if (n == 0)
                            break;
                        read += n;
                    }

                    // 선언보다 짧거나 길면(조작·손상) 실패 — 남은 바이트가 있는지 1바이트만 더 읽어 본다.
                    bool longer = read == firmware.Length && entryStream.Read(new byte[1], 0, 1) > 0;
                    if (read != firmware.Length || longer)
                    {
                        Array.Clear(firmware, 0, firmware.Length);
                        return ReaderFirmwareExtractResult.Fail(1, $"zip 안 파일 '{name}' 실제 크기가 선언({declared}바이트)과 다름", name);
                    }
                }

                return ReaderFirmwareExtractResult.Ok(firmware, name);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException || ex is ArgumentException)
            {
                return ReaderFirmwareExtractResult.Fail(0, $"zip을 읽지 못함 — {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static bool IsDirectory(ZipArchiveEntry entry) =>
            entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal) || entry.Name.Length == 0;

        /// <summary>로그용 — 제어 문자를 빼고 100자로 자른다(서버 유래 문자열).</summary>
        private static string SafeName(string name)
        {
            string cleaned = new string((name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray());
            return cleaned.Length <= 100 ? cleaned : cleaned.Substring(0, 100) + "…";
        }
    }
}
