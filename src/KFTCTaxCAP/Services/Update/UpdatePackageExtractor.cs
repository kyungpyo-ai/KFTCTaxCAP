using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Update;

/// <summary>업데이트 zip 압축 해제 실패 종류(development_plan.md 계약 C4, P47-1).</summary>
internal enum UpdateExtractFailure
{
    /// <summary>성공.</summary>
    None,

    /// <summary>zip으로 읽을 수 없음(머리·중앙 디렉터리 손상, 압축 데이터 손상, 지원하지 않는 압축 방식).</summary>
    ZipCorrupt,

    /// <summary>항목 경로가 대상 폴더를 벗어남(<c>..\</c>·절대 경로·드라이브 문자) 또는 경로로 쓸 수 없는 이름 — 전체 실패.</summary>
    ZipSlip,

    /// <summary>루트에 <c>.exe</c>가 없음.</summary>
    NoRootExe,

    /// <summary>루트에 <c>.exe</c>가 2개 이상.</summary>
    MultipleRootExe,

    /// <summary>폴더 삭제·생성·파일 쓰기 실패(디스크 가득 참, 잠김, 권한 등).</summary>
    DiskError,
}

/// <summary>압축 해제 결과. 성공이면 <see cref="SetupPath"/>가 루트 <c>.exe</c>(설치 파일) 전체 경로다.</summary>
internal sealed class UpdateExtractResult
{
    private UpdateExtractResult(UpdateExtractFailure failure, string? setupPath, string targetDirectory, int entryCount, string? message)
    {
        Failure = failure;
        SetupPath = setupPath;
        TargetDirectory = targetDirectory;
        EntryCount = entryCount;
        Message = message;
    }

    internal bool IsSuccess => Failure == UpdateExtractFailure.None;

    internal UpdateExtractFailure Failure { get; }

    /// <summary>설치 파일(루트 <c>.exe</c>) 전체 경로. 실패면 null.</summary>
    internal string? SetupPath { get; }

    /// <summary>풀어 넣은(넣으려던) 폴더 <c>{기준}\&lt;4자리&gt;\</c>. 실패면 이 폴더는 남아 있지 않다.</summary>
    internal string TargetDirectory { get; }

    /// <summary>zip 항목 수(디렉터리 항목 포함). zip을 열지 못했으면 0.</summary>
    internal int EntryCount { get; }

    /// <summary>실패 사유(로그·화면용 한 줄). 성공이면 null.</summary>
    internal string? Message { get; }

    internal static UpdateExtractResult Succeeded(string setupPath, string targetDirectory, int entryCount) =>
        new(UpdateExtractFailure.None, setupPath, targetDirectory, entryCount, null);

    internal static UpdateExtractResult Failed(UpdateExtractFailure failure, string targetDirectory, int entryCount, string message) =>
        new(failure, null, targetDirectory, entryCount, message);

    public override string ToString() =>
        IsSuccess
            ? $"성공 — 항목 {EntryCount}개, 설치 파일 {SetupPath}"
            : $"실패({Failure}) — {Message}";
}

/// <summary>
/// 업데이트 zip 저장·압축 해제(docs/app_update/PRD.md §4.1·§4.2 2단계·§8, development_plan.md 계약 C4·P47-1).
///
/// <para>규칙:
/// <list type="bullet">
/// <item>대상 폴더는 <c>{기준}\&lt;목표 4자리&gt;\</c> — 기준 기본값 <c>%LOCALAPPDATA%\KFTCTaxCAP\update</c>. 서버 파일명(<c>fileDisposition</c>)은
/// 경로에 쓰지 않는다(Phase 46 인계 주의 3).</item>
/// <item>대상 폴더가 이미 있으면 지우고 다시 만든다(같은 버전 재시도).</item>
/// <item>버퍼는 복사하지 않는다 — 검증 통과한 응답 버퍼 구간을 <c>MemoryStream(writable:false)</c>로 감싸 연다(x86 메모리).</item>
/// <item><b>Zip Slip</b>: 항목마다 <c>GetFullPath(Combine(대상, FullName))</c>이 <c>대상 + \</c>로 시작하는지(대소문자 무시) 검사한다.
/// 형제 폴더(<c>update\0102evil</c>) 우회를 막으려고 구분자까지 붙여 비교한다. 하나라도 벗어나면 <b>아무것도 쓰지 않고 전체 실패</b>
/// (검사를 쓰기 전에 전부 끝낸다).</item>
/// <item>루트 <c>.exe</c>는 정확히 1개(하위 폴더·다른 파일은 허용).</item>
/// <item>실패하면 대상 폴더를 지운다 — 반쯤 푼 상태를 남기지 않는다.</item>
/// </list></para>
/// 로그는 시작·항목 수·설치 파일 이름·실패 사유만 남긴다(파일 내용 없음).
/// </summary>
internal sealed class UpdatePackageExtractor
{
    private const int CopyBufferBytes = 81920;

    /// <summary>운영 기준 폴더 <c>%LOCALAPPDATA%\KFTCTaxCAP\update</c>(PRD §4.2 2단계).</summary>
    internal static string DefaultBaseDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KFTCTaxCAP", "update");

    /// <summary>운영 생성자 — 기준 폴더 <see cref="DefaultBaseDirectory"/>.</summary>
    internal UpdatePackageExtractor()
        : this(DefaultBaseDirectory)
    {
    }

    /// <summary>기준 폴더 주입(자체 검사·하네스용 — 실제 <c>%LOCALAPPDATA%</c>를 건드리지 않게).</summary>
    internal UpdatePackageExtractor(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            throw new ArgumentException("기준 폴더가 비어 있음", nameof(baseDirectory));
        BaseDirectory = Path.GetFullPath(baseDirectory);
    }

    internal string BaseDirectory { get; }

    /// <summary><c>{기준}\&lt;4자리&gt;</c>. 4자리가 아니면 <see cref="ArgumentException"/>.</summary>
    internal string GetTargetDirectory(string targetVerCode)
    {
        if (!RtmsVersion.TryParseCode(targetVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{targetVerCode}\"", nameof(targetVerCode));
        return Path.Combine(BaseDirectory, targetVerCode);
    }

    /// <summary>
    /// <paramref name="zip"/>(검증 통과한 <c>fileAttachment</c> 파트)을 <c>{기준}\&lt;4자리&gt;\</c>에 푼다. 실패는 결과로 돌려주고 던지지 않는다
    /// (인자 오류만 <see cref="ArgumentException"/>).
    /// </summary>
    internal UpdateExtractResult Extract(ArraySegment<byte> zip, string targetVerCode)
    {
        string target = GetTargetDirectory(targetVerCode);
        if (zip.Array is null)
            throw new ArgumentException("zip 버퍼가 비어 있음", nameof(zip));

        FileLogger.Info(LogCategory.Update, $"[압축 해제] 시작 — 목표 {targetVerCode}, {zip.Count}바이트 → {target}");

        // 1) 이전 폴더 정리(같은 버전 재시도 — 덮어쓰기 대신 비우고 다시 만든다).
        try
        {
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
        catch (Exception ex) when (IsDiskException(ex))
        {
            return Fail(UpdateExtractFailure.DiskError, target, 0, $"이전 폴더를 지우지 못함: {ex.GetType().Name}: {ex.Message}", deleteTarget: false);
        }

        // 2) zip 열기 + 쓰기 전 전체 검사(Zip Slip·루트 exe 개수).
        string targetPrefix = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int entryCount = 0;
        try
        {
            using var stream = new MemoryStream(zip.Array, zip.Offset, zip.Count, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            IReadOnlyCollection<ZipArchiveEntry> entries = archive.Entries;
            entryCount = entries.Count;

            var plan = new List<(ZipArchiveEntry Entry, string FullPath, bool IsDirectory)>(entryCount);
            var rootExes = new List<string>();
            foreach (ZipArchiveEntry entry in entries)
            {
                string name = entry.FullName ?? string.Empty;
                bool isDirectory = name.EndsWith("/", StringComparison.Ordinal) || name.EndsWith("\\", StringComparison.Ordinal);

                if (!TryResolveInside(targetPrefix, name, out string fullPath, out string? why))
                {
                    return Fail(UpdateExtractFailure.ZipSlip, target, entryCount,
                        $"zip 항목 경로가 대상 폴더를 벗어남 — '{RtmsLogText.Sanitize(name, 120)}' ({why}). 전체 취소");
                }

                // 대상 폴더 자체를 가리키는 항목("./" 등)은 건너뛴다.
                if (fullPath.Length + 1 == targetPrefix.Length)
                    continue;

                string relative = fullPath.Substring(targetPrefix.Length);
                if (!isDirectory && relative.IndexOf(Path.DirectorySeparatorChar) < 0
                    && relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    rootExes.Add(fullPath);
                }
                plan.Add((entry, fullPath, isDirectory));
            }

            if (rootExes.Count == 0)
                return Fail(UpdateExtractFailure.NoRootExe, target, entryCount, $"zip 루트에 .exe가 없음(항목 {entryCount}개)");
            if (rootExes.Count > 1)
            {
                return Fail(UpdateExtractFailure.MultipleRootExe, target, entryCount,
                    $"zip 루트에 .exe가 {rootExes.Count}개 — 정확히 1개여야 함({string.Join(", ", rootExes.ConvertAll(p => Path.GetFileName(p)))})");
            }

            // 3) 쓰기.
            Directory.CreateDirectory(target);
            var buffer = new byte[CopyBufferBytes];
            foreach ((ZipArchiveEntry entry, string fullPath, bool isDirectory) in plan)
            {
                if (isDirectory)
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }

                string? parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                using Stream source = entry.Open();
                using var destination = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    destination.Write(buffer, 0, read);
            }

            string setupPath = rootExes[0];
            FileLogger.Info(LogCategory.Update,
                $"[압축 해제] 완료 — 목표 {targetVerCode}, 항목 {entryCount}개, 설치 파일 '{Path.GetFileName(setupPath)}'");
            return UpdateExtractResult.Succeeded(setupPath, target, entryCount);
        }
        catch (InvalidDataException ex)
        {
            return Fail(UpdateExtractFailure.ZipCorrupt, target, entryCount, $"zip 손상: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            // CP1 L-5 — 지원하지 않는 압축 방식·zip 기능(디스크 문제가 아니라 zip을 읽을 수 없는 것). 항목 경로는 위에서 이미 검사했으므로
            // 여기 오는 NotSupportedException은 zip 내용에서 나온 것이다.
            return Fail(UpdateExtractFailure.ZipCorrupt, target, entryCount, $"지원하지 않는 zip 형식: {ex.Message}");
        }
        catch (Exception ex) when (IsDiskException(ex))
        {
            return Fail(UpdateExtractFailure.DiskError, target, entryCount, $"파일 쓰기 실패: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 기준 폴더의 하위 항목을 모두 지운다(④ 종료 뒤 정리, PRD §8). 실패한 항목은 건너뛰고 <paramref name="errors"/>에 담는다.
    /// 기준 폴더가 없으면 true.
    /// </summary>
    internal bool TryCleanAll(out IReadOnlyList<string> errors) => TryDeleteChildren(BaseDirectory, out errors);

    /// <summary>지정 폴더의 하위 파일·폴더를 모두 지운다(폴더 자체는 남김). 하나라도 실패하면 false.</summary>
    internal static bool TryDeleteChildren(string directory, out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        errors = list;
        try
        {
            if (!Directory.Exists(directory))
                return true;
            foreach (string sub in Directory.GetDirectories(directory))
            {
                try { Directory.Delete(sub, recursive: true); }
                catch (Exception ex) when (IsDiskException(ex)) { list.Add($"{sub}: {ex.GetType().Name}: {ex.Message}"); }
            }
            foreach (string file in Directory.GetFiles(directory))
            {
                try { File.Delete(file); }
                catch (Exception ex) when (IsDiskException(ex)) { list.Add($"{file}: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (IsDiskException(ex))
        {
            list.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
        }
        return list.Count == 0;
    }

    /// <summary>대상 폴더 하나를 지운다(엔진의 대기 기록·핸드오프 실패 뒤 정리). 실패는 WARN만.</summary>
    internal void TryDeleteTarget(string targetVerCode)
    {
        string target = GetTargetDirectory(targetVerCode);
        try
        {
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
        catch (Exception ex) when (IsDiskException(ex))
        {
            FileLogger.Warn(LogCategory.Update, $"[압축 해제] 폴더 정리 실패(무시): {target} — {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// zip 항목 이름을 대상 폴더 기준 전체 경로로 바꾸고 대상 폴더 안인지 확인한다. <c>/</c>·<c>\</c> 둘 다 구분자로 본다.
    /// </summary>
    private static bool TryResolveInside(string targetPrefix, string entryName, out string fullPath, out string? why)
    {
        fullPath = string.Empty;
        why = null;
        if (entryName.Length == 0)
        {
            why = "빈 이름";
            return false;
        }
        if (entryName.IndexOf('\0') >= 0)
        {
            why = "NUL 문자";
            return false;
        }

        string normalized = entryName.Replace('/', Path.DirectorySeparatorChar);
        string combined;
        try
        {
            // Combine은 두 번째 인자가 루트 경로(\abs, C:\x)면 그것을 그대로 돌려준다 → 아래 접두사 검사에서 걸린다.
            combined = Path.GetFullPath(Path.Combine(targetPrefix, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException
                                   || ex is System.Security.SecurityException)
        {
            why = $"경로로 쓸 수 없는 이름({ex.GetType().Name})";
            return false;
        }

        // 디렉터리 항목은 끝 구분자가 붙어 나온다 — 비교를 위해 정리.
        string trimmed = combined.TrimEnd(Path.DirectorySeparatorChar);
        string targetWithoutSeparator = targetPrefix.Substring(0, targetPrefix.Length - 1);
        if (string.Equals(trimmed, targetWithoutSeparator, StringComparison.OrdinalIgnoreCase))
        {
            fullPath = trimmed;
            return true;
        }
        if (!trimmed.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
        {
            why = "대상 폴더 밖";
            return false;
        }
        fullPath = trimmed;
        return true;
    }

    private UpdateExtractResult Fail(UpdateExtractFailure failure, string target, int entryCount, string message, bool deleteTarget = true)
    {
        FileLogger.Error(LogCategory.Update, $"[압축 해제] 실패({failure}) — {message}");
        if (deleteTarget)
        {
            try
            {
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
            }
            catch (Exception ex) when (IsDiskException(ex))
            {
                FileLogger.Warn(LogCategory.Update, $"[압축 해제] 실패 뒤 폴더 정리 실패: {target} — {ex.GetType().Name}: {ex.Message}");
            }
        }
        return UpdateExtractResult.Failed(failure, target, entryCount, message);
    }

    private static bool IsDiskException(Exception ex) =>
        ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException
        || ex is ArgumentException || ex is System.Security.SecurityException;
}
