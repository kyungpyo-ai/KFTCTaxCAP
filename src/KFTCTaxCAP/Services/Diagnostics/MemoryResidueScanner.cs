using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KFTCTaxCAP.Security;

namespace KFTCTaxCAP.Services.Diagnostics;

// =====================================================================================================
// Phase 51 P51-1 — 거래 후 프로세스 메모리 잔존 검사기(docs/operations/PRD.md §4.8, development_plan.md P51-1).
//
// 자기 프로세스의 커밋된 읽기 가능 영역 전체를 훑어 "XOR로 가린 패턴"과 일치하는 바이트열을 찾는다.
//
// <b>평문을 만들지 않는다</b> — 패턴은 실행마다 새로 뽑은 키(<see cref="MemoryResidueMask.Key"/>)로 XOR한
// 사본으로만 존재하고, UTF-16LE·HEX 형태도 가린 상태에서 표 조회로 바로 만든다. 비교는
// <c>(메모리 바이트 ^ 키) == 가린 패턴 바이트</c>다. 키는 최상위 비트를 켜 두어 가린 ASCII가 다시 ASCII
// 글자처럼 보이지 않게 했고(0도 아님), 그래서 가린 사본 자체가 검색에 걸리는 일은 없다.
//
// <b>작업 버퍼</b> — 메모리를 읽어 담는 버퍼는 <c>VirtualAlloc</c>으로 한 번 잡고 그 주소 범위를 검색에서
// 뺀다. 덩어리 하나를 검사할 때마다, 그리고 검사가 끝나면 지운 뒤 <c>VirtualFree</c>한다.
//
// <b>로그</b> — 패턴 종류·인코딩·건수·영역 정보(주소·크기·종류·보호 속성)만 남긴다. 일치 주변 바이트나
// 패턴 내용은 결과 객체에도 담지 않는다.
// =====================================================================================================

/// <summary>PRD §4.8.3의 세 구분. 패턴에는 <see cref="CardData"/>·<see cref="NormallyRetained"/>만 쓰인다
/// (<see cref="Unsearchable"/>은 관측 기록용 — 검색하지 않는 필드).</summary>
internal enum ResidueCategory
{
    /// <summary>카드데이터 — 쓰기 가능 영역 일치 = 실패.</summary>
    CardData,

    /// <summary>정상 보관 값 — 건수만 기록, 판정 제외(마스킹 카드번호 앞부분·장비 식별자).</summary>
    NormallyRetained,

    /// <summary>검색 불가 — 검색하지 않고 사유만 기록.</summary>
    Unsearchable,
}

/// <summary>패턴을 어떤 형태로 찾을지(여러 개 조합 가능).</summary>
[Flags]
internal enum PatternEncodings
{
    None = 0,

    /// <summary>원문 바이트(ASCII).</summary>
    Ascii = 1,

    /// <summary>UTF-16LE — <c>char[]</c>·<c>string</c>의 실제 메모리 형태(<c>b, 0x00</c>).</summary>
    Utf16Le = 2,

    /// <summary>HEX 대문자 연속(<c>"3132"</c>).</summary>
    Hex = 4,

    /// <summary>HEX 대문자 공백 구분(<c>"31 32"</c> — 덤프 로그 형태).</summary>
    HexSpaced = 8,

    All = Ascii | Utf16Le | Hex | HexSpaced,
}

/// <summary>일치가 난 영역의 판정 분류(PRD §4.8.4).</summary>
internal enum ResidueRegionClass
{
    /// <summary>쓰기 가능 영역(힙·스택·전역 변수 등) — 카드데이터면 실패.</summary>
    Writable,

    /// <summary>읽기 전용 이미지(<c>MEM_IMAGE</c> + 쓰기 불가 — 코드·상수) — 별도 집계만.</summary>
    ReadOnlyImage,

    /// <summary>이미지가 아닌 읽기 전용 영역(<c>MEM_PRIVATE</c>/<c>MEM_MAPPED</c> + 쓰기 불가). DLL 검사
    /// (MemoryResidueHardwareTest.cpp)와 같은 기준으로 실패 쪽에 넣는다(<see cref="HitCounts.Failing"/>).</summary>
    ReadOnlyOther,
}

/// <summary>
/// 실행(프로세스) 단위 XOR 키와 가린 상태 변환표. 키는 프로세스가 처음 이 타입을 쓸 때 한 번 뽑는다 —
/// 관측 장치와 검사기가 같은 키를 써야 하나의 검사로 여러 거래의 패턴을 함께 찾을 수 있다.
/// </summary>
internal static class MemoryResidueMask
{
    private const string HexDigits = "0123456789ABCDEF";

    /// <summary>XOR 키. 최상위 비트가 켜져 있다(0이 아니고, 가린 ASCII가 ASCII 범위를 벗어난다).</summary>
    internal static readonly byte Key;

    /// <summary>가린 바이트 <c>m</c> → 그 원 바이트를 HEX로 쓴 첫 글자(가린 값). 원 바이트를 거치지 않고
    /// 가린 값을 인덱스로 바로 찾는다.</summary>
    private static readonly byte[] MaskedHexHigh = new byte[256];

    /// <summary>가린 바이트 <c>m</c> → HEX 둘째 글자(가린 값).</summary>
    private static readonly byte[] MaskedHexLow = new byte[256];

    /// <summary>가린 <c>0x00</c>(UTF-16LE 상위 바이트) = 키 자체.</summary>
    internal static byte MaskedZero => Key;

    /// <summary>가린 공백(HEX 공백 구분 형태의 구분자).</summary>
    internal static byte MaskedSpace => (byte)(' ' ^ Key);

    static MemoryResidueMask()
    {
        byte[] one = new byte[1];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(one);
        Key = (byte)(one[0] | 0x80);
        one[0] = 0;

        // 표는 0~255 전체 값에 대해 만든다 — 패턴 데이터와 무관한 고정 순열이다.
        for (int m = 0; m < 256; m++)
        {
            int original = m ^ Key;
            MaskedHexHigh[m] = (byte)(HexDigits[original >> 4] ^ Key);
            MaskedHexLow[m] = (byte)(HexDigits[original & 0x0F] ^ Key);
        }
    }

    /// <summary>원 바이트 1개를 가린다.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte Mask(byte original) => (byte)(original ^ Key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte HexHigh(byte masked) => MaskedHexHigh[masked];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte HexLow(byte masked) => MaskedHexLow[masked];
}

/// <summary>
/// 가린 패턴 원본 1개 — 가린 ASCII 바이트열 + 종류 이름 + 구분 + 찾을 인코딩. 인코딩별 형태는
/// <see cref="MaskedPatternSet.Create"/>가 가린 상태에서 만든다.
/// </summary>
internal sealed class MaskedPatternSource
{
    private readonly byte[] _masked;

    /// <summary>종류 이름(예: <c>0x3B 암호화데이터 @16</c>). 내용은 담지 않는다 — 필드 이름·구간 위치만.</summary>
    internal string Kind { get; }

    internal ResidueCategory Category { get; }

    internal PatternEncodings Encodings { get; }

    /// <summary>관측 장치가 붙인 거래 번호(1부터). 0이면 거래와 무관(자가검사 등).</summary>
    internal int TransactionNumber { get; }

    /// <summary>원문 글자 수.</summary>
    internal int Length => _masked.Length;

    internal byte[] MaskedAscii => _masked;

    private MaskedPatternSource(string kind, ResidueCategory category, PatternEncodings encodings, int transactionNumber, byte[] masked)
    {
        if (category == ResidueCategory.Unsearchable)
            throw new ArgumentException("검색 불가 구분은 패턴으로 만들 수 없다.", nameof(category));
        if ((encodings & PatternEncodings.All) == PatternEncodings.None)
            throw new ArgumentException("인코딩이 하나도 없다.", nameof(encodings));
        Kind = kind;
        Category = category;
        Encodings = encodings & PatternEncodings.All;
        TransactionNumber = transactionNumber;
        _masked = masked;
    }

    /// <summary>원문 바이트 구간을 읽는 즉시 가려 패턴을 만든다(원문 사본을 만들지 않는다).</summary>
    internal static MaskedPatternSource FromPlain(
        string kind, ResidueCategory category, PatternEncodings encodings, byte[] source, int offset, int length, int transactionNumber = 0)
    {
        CheckRange(source?.Length ?? -1, offset, length);
        byte[] masked = new byte[length];
        for (int i = 0; i < length; i++)
            masked[i] = MemoryResidueMask.Mask(source![offset + i]);
        return new MaskedPatternSource(kind, category, encodings, transactionNumber, masked);
    }

    /// <summary><see cref="FromPlain(string, ResidueCategory, PatternEncodings, byte[], int, int, int)"/>의
    /// <c>char[]</c> 버전 — 각 글자의 하위 바이트를 쓴다(대상 필드는 전부 ASCII).</summary>
    internal static MaskedPatternSource FromPlain(
        string kind, ResidueCategory category, PatternEncodings encodings, char[] source, int offset, int length, int transactionNumber = 0)
    {
        CheckRange(source?.Length ?? -1, offset, length);
        byte[] masked = new byte[length];
        for (int i = 0; i < length; i++)
            masked[i] = MemoryResidueMask.Mask(unchecked((byte)source![offset + i]));
        return new MaskedPatternSource(kind, category, encodings, transactionNumber, masked);
    }

    /// <summary>이미 가린 바이트열로 패턴을 만든다(사본을 떠서 보관). 하네스가 표식을 가린 상태로만 만들 때 쓴다.</summary>
    internal static MaskedPatternSource FromMasked(
        string kind, ResidueCategory category, PatternEncodings encodings, byte[] maskedAscii, int transactionNumber = 0)
    {
        CheckRange(maskedAscii?.Length ?? -1, 0, maskedAscii?.Length ?? 0);
        return new MaskedPatternSource(kind, category, encodings, transactionNumber, (byte[])maskedAscii!.Clone());
    }

    /// <summary>가린 사본을 지운다(더 쓰지 않을 때).</summary>
    internal void Clear() => SecureClear.Clear(_masked);

    private static void CheckRange(int sourceLength, int offset, int length)
    {
        if (sourceLength < 0)
            throw new ArgumentNullException("source");
        if (length < 1 || offset < 0 || offset > sourceLength - length)
            throw new ArgumentOutOfRangeException(nameof(length), "패턴 구간이 원본 범위를 벗어남(값은 담지 않음)");
    }
}

/// <summary>인코딩까지 펼친 패턴 1개의 공개 정보(내용 없음).</summary>
internal sealed class PatternInfo
{
    internal int Index { get; }
    internal string Kind { get; }
    internal ResidueCategory Category { get; }

    /// <summary>이 패턴의 인코딩(단일 값).</summary>
    internal PatternEncodings Encoding { get; }

    /// <summary>원문 글자 수.</summary>
    internal int SourceLength { get; }

    /// <summary>인코딩 후 바이트 수.</summary>
    internal int ByteLength { get; }

    internal int TransactionNumber { get; }

    internal PatternInfo(int index, string kind, ResidueCategory category, PatternEncodings encoding, int sourceLength, int byteLength, int transactionNumber)
    {
        Index = index;
        Kind = kind;
        Category = category;
        Encoding = encoding;
        SourceLength = sourceLength;
        ByteLength = byteLength;
        TransactionNumber = transactionNumber;
    }

    internal static string EncodingName(PatternEncodings e) => e switch
    {
        PatternEncodings.Ascii => "원문",
        PatternEncodings.Utf16Le => "UTF-16LE",
        PatternEncodings.Hex => "HEX",
        PatternEncodings.HexSpaced => "HEX(공백)",
        _ => e.ToString(),
    };

    internal string Label =>
        (TransactionNumber > 0 ? "[거래#" + TransactionNumber.ToString(CultureInfo.InvariantCulture) + "] " : string.Empty)
        + Kind + "(" + EncodingName(Encoding) + ")";
}

/// <summary>
/// 한 번의 검사에 쓰는 패턴 묶음. 원본(<see cref="MaskedPatternSource"/>)마다 요청된 인코딩을 가린 상태로
/// 펼쳐 담고, 첫 바이트(가린 값) 기준 색인을 만든다.
/// </summary>
internal sealed class MaskedPatternSet
{
    internal static readonly MaskedPatternSet Empty = new MaskedPatternSet(new List<byte[]>(), new List<PatternInfo>());

    private readonly byte[][] _masked;
    private readonly int[]?[] _byFirst = new int[]?[256];

    internal IReadOnlyList<PatternInfo> Patterns { get; }
    internal int Count => _masked.Length;

    /// <summary>가장 긴 패턴의 바이트 수(덩어리 겹침 = 이 값 - 1).</summary>
    internal int MaxByteLength { get; }

    internal int CardDataPatternCount { get; }
    internal int NormallyRetainedPatternCount { get; }

    private MaskedPatternSet(List<byte[]> masked, List<PatternInfo> infos)
    {
        _masked = masked.ToArray();
        Patterns = infos.AsReadOnly();
        var buckets = new List<int>?[256];
        int max = 0;
        for (int i = 0; i < _masked.Length; i++)
        {
            byte[] p = _masked[i];
            max = Math.Max(max, p.Length);
            (buckets[p[0]] ??= new List<int>()).Add(i);
            if (infos[i].Category == ResidueCategory.CardData)
                CardDataPatternCount++;
            else
                NormallyRetainedPatternCount++;
        }

        for (int b = 0; b < 256; b++)
            _byFirst[b] = buckets[b]?.ToArray();
        MaxByteLength = max;
    }

    internal static MaskedPatternSet Create(IEnumerable<MaskedPatternSource> sources)
    {
        var masked = new List<byte[]>();
        var infos = new List<PatternInfo>();
        foreach (MaskedPatternSource s in sources)
        {
            foreach (PatternEncodings e in new[] { PatternEncodings.Ascii, PatternEncodings.Utf16Le, PatternEncodings.Hex, PatternEncodings.HexSpaced })
            {
                if ((s.Encodings & e) == 0)
                    continue;
                byte[] encoded = Encode(s.MaskedAscii, e);
                infos.Add(new PatternInfo(masked.Count, s.Kind, s.Category, e, s.Length, encoded.Length, s.TransactionNumber));
                masked.Add(encoded);
            }
        }

        return new MaskedPatternSet(masked, infos);
    }

    /// <summary>가린 ASCII → 가린 인코딩 형태. 원 바이트를 거치지 않는다(UTF-16LE 상위 바이트는 가린 0 = 키,
    /// HEX는 가린 값을 인덱스로 하는 표 조회).</summary>
    private static byte[] Encode(byte[] m, PatternEncodings e)
    {
        int n = m.Length;
        switch (e)
        {
            case PatternEncodings.Ascii:
                return (byte[])m.Clone();
            case PatternEncodings.Utf16Le:
            {
                byte[] r = new byte[n * 2];
                for (int i = 0; i < n; i++)
                {
                    r[i * 2] = m[i];
                    r[i * 2 + 1] = MemoryResidueMask.MaskedZero;
                }

                return r;
            }
            case PatternEncodings.Hex:
            {
                byte[] r = new byte[n * 2];
                for (int i = 0; i < n; i++)
                {
                    r[i * 2] = MemoryResidueMask.HexHigh(m[i]);
                    r[i * 2 + 1] = MemoryResidueMask.HexLow(m[i]);
                }

                return r;
            }
            case PatternEncodings.HexSpaced:
            {
                byte[] r = new byte[n * 3 - 1];
                for (int i = 0; i < n; i++)
                {
                    r[i * 3] = MemoryResidueMask.HexHigh(m[i]);
                    r[i * 3 + 1] = MemoryResidueMask.HexLow(m[i]);
                    if (i * 3 + 2 < r.Length)
                        r[i * 3 + 2] = MemoryResidueMask.MaskedSpace;
                }

                return r;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(e));
        }
    }

    internal byte[] MaskedAt(int index) => _masked[index];
    internal int[]? CandidatesForMaskedFirst(int maskedFirst) => _byFirst[maskedFirst];

    /// <summary>펼친 가린 사본을 지운다(검사가 끝난 뒤 — 선택).</summary>
    internal void Clear()
    {
        foreach (byte[] p in _masked)
            SecureClear.Clear(p);
    }
}

/// <summary>영역 분류별 일치 건수.</summary>
internal readonly struct HitCounts
{
    internal int Writable { get; }
    internal int ReadOnlyImage { get; }
    internal int ReadOnlyOther { get; }

    internal HitCounts(int writable, int readOnlyImage, int readOnlyOther)
    {
        Writable = writable;
        ReadOnlyImage = readOnlyImage;
        ReadOnlyOther = readOnlyOther;
    }

    /// <summary>실패로 세는 일치(읽기 전용 이미지를 뺀 전부 — DLL 검사와 같은 판정).</summary>
    internal int Failing => Writable + ReadOnlyOther;

    internal int Total => Writable + ReadOnlyImage + ReadOnlyOther;

    public override string ToString() =>
        $"쓰기가능 {Writable} / 읽기전용이미지 {ReadOnlyImage} / 기타읽기전용 {ReadOnlyOther}";
}

/// <summary>패턴 1개의 일치 건수.</summary>
internal sealed class PatternHitCount
{
    internal PatternInfo Pattern { get; }
    internal HitCounts Counts { get; }

    internal PatternHitCount(PatternInfo pattern, HitCounts counts)
    {
        Pattern = pattern;
        Counts = counts;
    }
}

/// <summary>일치 1건의 위치 정보(내용·주변 바이트 없음).</summary>
internal sealed class MemoryScanHit
{
    internal PatternInfo Pattern { get; }
    internal ulong Address { get; }
    internal ulong RegionBase { get; }
    internal ulong RegionSize { get; }
    internal uint Type { get; }
    internal uint Protect { get; }
    internal ResidueRegionClass RegionClass { get; }

    internal MemoryScanHit(PatternInfo pattern, ulong address, ulong regionBase, ulong regionSize, uint type, uint protect, ResidueRegionClass regionClass)
    {
        Pattern = pattern;
        Address = address;
        RegionBase = regionBase;
        RegionSize = regionSize;
        Type = type;
        Protect = protect;
        RegionClass = regionClass;
    }

    internal string TypeName => MemoryResidueScanner.TypeName(Type);
    internal string ProtectName => MemoryResidueScanner.ProtectName(Protect);
}

/// <summary>검사 1회 결과. 패턴 내용·메모리 내용은 담지 않는다.</summary>
internal sealed class MemoryScanResult
{
    internal bool Completed { get; set; }

    /// <summary>검사를 못 했을 때 사유(작업 버퍼 할당 실패 등). 내용 없음.</summary>
    internal string? FailureReason { get; set; }

    /// <summary>패턴이 하나도 없어 메모리를 읽지 않았다.</summary>
    internal bool SkippedNoPatterns { get; set; }

    internal IReadOnlyList<PatternInfo> Patterns { get; set; } = Array.Empty<PatternInfo>();
    internal IReadOnlyList<PatternHitCount> PerPattern { get; set; } = Array.Empty<PatternHitCount>();

    /// <summary>일치 위치 목록(주소 순). 한도는 구분별이다 — 카드데이터 최대 <see cref="MemoryScanOptions.MaxCardDataHitRecords"/>건,
    /// 정상 보관 값 최대 <see cref="MemoryScanOptions.MaxNormallyRetainedHitRecords"/>건(CP2 M-1: 한도를 같이 쓰면 늘 있는 정상 보관 값
    /// 일치가 먼저 한도를 채워 높은 주소의 카드데이터 잔존 위치가 빠졌다). 건수 집계(<see cref="PerPattern"/>)는 잘리지 않는다.</summary>
    internal IReadOnlyList<MemoryScanHit> Hits { get; set; } = Array.Empty<MemoryScanHit>();

    /// <summary>카드데이터 일치 중 기록 한도를 넘어 <see cref="Hits"/>에 못 담은 수.</summary>
    internal int CardDataHitsNotRecorded { get; set; }

    /// <summary>정상 보관 값 일치 중 기록 한도를 넘어 <see cref="Hits"/>에 못 담은 수.</summary>
    internal int NormallyRetainedHitsNotRecorded { get; set; }

    /// <summary>두 구분 합계(참고용).</summary>
    internal int HitsNotRecorded => CardDataHitsNotRecorded + NormallyRetainedHitsNotRecorded;

    internal long BytesRead { get; set; }
    internal int RegionsScanned { get; set; }

    /// <summary><c>PAGE_NOACCESS</c>·<c>PAGE_GUARD</c> 등 읽지 않은 커밋 영역 수.</summary>
    internal int RegionsSkippedUnreadable { get; set; }

    /// <summary><c>ReadProcessMemory</c> 실패(부분 실패 포함) 건수 — 덩어리 단위.</summary>
    internal int ReadFailures { get; set; }

    /// <summary>읽기 실패가 한 번이라도 난 영역 수.</summary>
    internal int RegionsWithReadFailure { get; set; }

    /// <summary>검색에서 뺀 바이트 수(작업 버퍼).</summary>
    internal long ExcludedBytes { get; set; }

    internal ulong WorkingBufferBase { get; set; }
    internal int WorkingBufferSize { get; set; }
    internal TimeSpan Elapsed { get; set; }

    /// <summary>조건에 맞는 패턴들의 일치 건수 합.</summary>
    internal HitCounts CountFor(Func<PatternInfo, bool> filter)
    {
        int w = 0, ri = 0, ro = 0;
        foreach (PatternHitCount p in PerPattern)
        {
            if (!filter(p.Pattern))
                continue;
            w += p.Counts.Writable;
            ri += p.Counts.ReadOnlyImage;
            ro += p.Counts.ReadOnlyOther;
        }

        return new HitCounts(w, ri, ro);
    }

    internal HitCounts CardData => CountFor(p => p.Category == ResidueCategory.CardData);
    internal HitCounts NormallyRetained => CountFor(p => p.Category == ResidueCategory.NormallyRetained);

    /// <summary>요약 1줄 + 일치 위치 줄을 로그로 남긴다(내용 없음). 일치 위치는 <paramref name="maxHitLines"/>줄까지.</summary>
    internal void WriteToLog(string tag, int maxHitLines = 40)
    {
        if (!Completed)
        {
            FileLogger.Warn(LogCategory.App, $"{tag} 검사 실패 — {FailureReason}");
            return;
        }

        if (SkippedNoPatterns)
        {
            FileLogger.Info(LogCategory.App, $"{tag} 패턴 없음 — 검사 생략");
            return;
        }

        int cardPatterns = 0, retainedPatterns = 0;
        foreach (PatternInfo p in Patterns)
        {
            if (p.Category == ResidueCategory.CardData) cardPatterns++;
            else retainedPatterns++;
        }

        FileLogger.Info(LogCategory.App,
            $"{tag} 패턴 {Patterns.Count}개(카드데이터 {cardPatterns}, 정상 보관 {retainedPatterns}) · " +
            $"읽음 {BytesRead / (1024.0 * 1024.0):F1}MB({BytesRead}B) · 영역 {RegionsScanned}개 · 읽지 않은 영역 {RegionsSkippedUnreadable}개 · " +
            $"읽기 실패 {ReadFailures}건(영역 {RegionsWithReadFailure}개) · 제외 {ExcludedBytes}B · {Elapsed.TotalMilliseconds:F0}ms → " +
            $"카드데이터 [{CardData}] · 정상 보관 [{NormallyRetained}]");

        int lines = 0;
        foreach (MemoryScanHit h in Hits)
        {
            if (lines++ >= maxHitLines)
                break;
            FileLogger.Info(LogCategory.App,
                $"{tag}   일치: {h.Pattern.Label} · {RegionClassName(h.RegionClass)} · 주소 0x{h.Address:X8} · " +
                $"영역 0x{h.RegionBase:X8} 크기 0x{h.RegionSize:X} {h.TypeName} {h.ProtectName}");
        }

        int omitted = Math.Max(0, Hits.Count - maxHitLines);
        if (omitted > 0)
            FileLogger.Info(LogCategory.App, $"{tag}   (일치 위치 줄 {omitted}건 생략)");
        if (CardDataHitsNotRecorded > 0)
            FileLogger.Warn(LogCategory.App, $"{tag}   (카드데이터 일치 위치 기록 한도 초과 {CardDataHitsNotRecorded}건 — 건수는 집계됨)");
        if (NormallyRetainedHitsNotRecorded > 0)
            FileLogger.Info(LogCategory.App, $"{tag}   (정상 보관 값 일치 위치 기록 한도 초과 {NormallyRetainedHitsNotRecorded}건 — 건수는 집계됨)");
    }

    internal static string RegionClassName(ResidueRegionClass c) => c switch
    {
        ResidueRegionClass.Writable => "쓰기가능",
        ResidueRegionClass.ReadOnlyImage => "읽기전용이미지",
        _ => "기타읽기전용",
    };
}

/// <summary>검사 옵션. 운영 하네스는 기본값을 쓴다 — <c>TestOnly</c> 항목은 자가검사 전용.</summary>
internal sealed class MemoryScanOptions
{
    /// <summary>덩어리 크기(바이트).</summary>
    internal int ChunkSize { get; set; } = MemoryResidueScanner.DefaultChunkSize;

    /// <summary>카드데이터 일치 위치를 목록에 담는 최대 건수(정상 보관 값과 따로 센다).</summary>
    internal int MaxCardDataHitRecords { get; set; } = 256;

    /// <summary>정상 보관 값 일치 위치를 목록에 담는 최대 건수(0이면 기록하지 않음 — 건수는 계속 센다).</summary>
    internal int MaxNormallyRetainedHitRecords { get; set; } = 64;

    /// <summary>[자가검사 전용] 작업 버퍼를 잡은 직후, 열거 시작 전에 불린다(버퍼 주소·크기).</summary>
    internal Action<IntPtr, int>? TestOnlyWorkingBufferAllocated { get; set; }

    /// <summary>[자가검사 전용] true면 작업 버퍼를 검색에서 빼지 않는다 — 제외가 실제로 효과가 있음을 보이는 대조군.</summary>
    internal bool TestOnlyIncludeWorkingBuffer { get; set; }
}

/// <summary>자기 프로세스 메모리 전수 검사기(P51-1).</summary>
internal static class MemoryResidueScanner
{
    /// <summary>기본 덩어리 크기 1MB.</summary>
    internal const int DefaultChunkSize = 1 << 20;

    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint MEM_PRIVATE = 0x20000;
    private const uint MEM_MAPPED = 0x40000;
    private const uint MEM_IMAGE = 0x1000000;

    private const uint PAGE_NOACCESS = 0x01;
    private const uint PAGE_READONLY = 0x02;
    private const uint PAGE_READWRITE = 0x04;
    private const uint PAGE_WRITECOPY = 0x08;
    private const uint PAGE_EXECUTE = 0x10;
    private const uint PAGE_EXECUTE_READ = 0x20;
    private const uint PAGE_EXECUTE_READWRITE = 0x40;
    private const uint PAGE_EXECUTE_WRITECOPY = 0x80;
    private const uint PAGE_GUARD = 0x100;

    private const int PageSize = 4096;

    /// <summary>패턴 묶음으로 자기 프로세스 메모리 전체를 검사한다. 예외를 던지지 않는다(실패는 결과로).</summary>
    internal static MemoryScanResult Scan(MaskedPatternSet patterns, MemoryScanOptions? options = null)
    {
        options ??= new MemoryScanOptions();
        var result = new MemoryScanResult { Patterns = patterns.Patterns };
        if (patterns.Count == 0)
        {
            result.Completed = true;
            result.SkippedNoPatterns = true;
            return result;
        }

        if (options.ChunkSize < PageSize)
        {
            result.FailureReason = "덩어리 크기가 너무 작음";
            return result;
        }

        try
        {
            ScanCore(patterns, options, result);
        }
        catch (Exception ex)
        {
            // 예외 메시지에 메모리 내용이 들어갈 경로는 없지만 형식 이름만 남긴다.
            result.Completed = false;
            result.FailureReason = "검사 중 예외: " + ex.GetType().Name;
        }

        return result;
    }

    private static unsafe void ScanCore(MaskedPatternSet patterns, MemoryScanOptions options, MemoryScanResult result)
    {
        var sw = Stopwatch.StartNew();
        int chunk = options.ChunkSize;
        int overlap = patterns.MaxByteLength - 1;
        int readMax = chunk + overlap;

        // 버퍼 끝 한 페이지는 읽기에 쓰지 않는 여유분이다(자가검사 ④가 여기에 표식을 심는다).
        int bufferSize = checked(RoundUp(readMax, PageSize) + PageSize);
        IntPtr buffer = VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)bufferSize), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (buffer == IntPtr.Zero)
        {
            result.FailureReason = "작업 버퍼 할당 실패(Win32 " + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
            return;
        }

        ulong bufferStart = ToAddress(buffer);
        ulong bufferEnd = bufferStart + (ulong)bufferSize;
        result.WorkingBufferBase = bufferStart;
        result.WorkingBufferSize = bufferSize;

        var state = new ScanState(patterns, result, buffer, chunk, readMax,
            Math.Max(0, options.MaxCardDataHitRecords), Math.Max(0, options.MaxNormallyRetainedHitRecords));

        try
        {
            options.TestOnlyWorkingBufferAllocated?.Invoke(buffer, bufferSize);

            GetSystemInfo(out SYSTEM_INFO si);
            ulong address = si.lpMinimumApplicationAddress.ToUInt64();
            ulong maxAddress = si.lpMaximumApplicationAddress.ToUInt64();
            uint mbiSize = (uint)Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));

            while (address < maxAddress)
            {
                if (VirtualQuery(new UIntPtr(address), out MEMORY_BASIC_INFORMATION mbi, new UIntPtr(mbiSize)) == UIntPtr.Zero)
                    break;

                ulong regionBase = mbi.BaseAddress.ToUInt64();
                ulong regionSize = mbi.RegionSize.ToUInt64();
                ulong regionEnd = regionBase + regionSize;
                if (regionEnd <= address)
                    break; // 진전이 없으면 무한 반복 방지

                if (mbi.State == MEM_COMMIT)
                {
                    if (!IsReadable(mbi.Protect))
                    {
                        result.RegionsSkippedUnreadable++;
                    }
                    else
                    {
                        result.RegionsScanned++;
                        state.Region = new RegionContext(regionBase, regionSize, mbi.Type, mbi.Protect, Classify(mbi.Type, mbi.Protect));
                        state.RegionFailed = false;

                        // 작업 버퍼 범위를 뺀 나머지 구간(최대 2개)만 읽는다.
                        if (options.TestOnlyIncludeWorkingBuffer || regionEnd <= bufferStart || regionBase >= bufferEnd)
                        {
                            ScanRange(state, regionBase, regionEnd);
                        }
                        else
                        {
                            ulong exStart = Math.Max(regionBase, bufferStart);
                            ulong exEnd = Math.Min(regionEnd, bufferEnd);
                            result.ExcludedBytes += (long)(exEnd - exStart);
                            if (regionBase < exStart)
                                ScanRange(state, regionBase, exStart);
                            if (exEnd < regionEnd)
                                ScanRange(state, exEnd, regionEnd);
                        }

                        if (state.RegionFailed)
                            result.RegionsWithReadFailure++;
                    }
                }

                address = regionEnd;
            }

            result.Completed = true;
        }
        finally
        {
            ZeroMemory((byte*)buffer, bufferSize);
            VirtualFree(buffer, UIntPtr.Zero, MEM_RELEASE);
            sw.Stop();
            result.Elapsed = sw.Elapsed;

            var per = new List<PatternHitCount>(patterns.Count);
            for (int i = 0; i < patterns.Count; i++)
                per.Add(new PatternHitCount(patterns.Patterns[i], new HitCounts(state.Counts[i, 0], state.Counts[i, 1], state.Counts[i, 2])));
            result.PerPattern = per;
            result.Hits = state.Hits;
            result.CardDataHitsNotRecorded = state.CardDataNotRecorded;
            result.NormallyRetainedHitsNotRecorded = state.RetainedNotRecorded;
        }
    }

    /// <summary>검사 1회 동안의 가변 상태.</summary>
    private sealed class ScanState
    {
        internal readonly MaskedPatternSet Patterns;
        internal readonly MemoryScanResult Result;
        internal readonly IntPtr Buffer;
        internal readonly int Chunk;
        internal readonly int ReadMax;
        internal readonly int MaxCardDataHits;
        internal readonly int MaxRetainedHits;
        internal readonly IntPtr Process = GetCurrentProcess();
        internal readonly int[,] Counts;
        internal readonly List<MemoryScanHit> Hits = new List<MemoryScanHit>();
        internal int CardDataRecorded;
        internal int RetainedRecorded;
        internal int CardDataNotRecorded;
        internal int RetainedNotRecorded;
        internal RegionContext Region;
        internal bool RegionFailed;

        internal ScanState(MaskedPatternSet patterns, MemoryScanResult result, IntPtr buffer, int chunk, int readMax, int maxCardDataHits, int maxRetainedHits)
        {
            Patterns = patterns;
            Result = result;
            Buffer = buffer;
            Chunk = chunk;
            ReadMax = readMax;
            MaxCardDataHits = maxCardDataHits;
            MaxRetainedHits = maxRetainedHits;
            Counts = new int[patterns.Count, 3];
        }
    }

    /// <summary>
    /// [start, end) 구간을 덩어리(<see cref="ScanState.Chunk"/>)씩 읽는다. 각 덩어리는 다음 덩어리 앞부분을
    /// 패턴 최대 길이 - 1만큼 더 읽어(겹침) 경계에 걸친 패턴도 찾되, <b>그 덩어리 안에서 시작하는 위치만</b>
    /// 판정한다 — 겹친 구간에서 시작하는 일치는 다음 덩어리가 맡으므로 두 번 세지 않는다. 마지막 덩어리는
    /// 구간 끝까지 모든 시작 위치를 본다(패턴이 구간 끝을 넘으면 일치가 아니다).
    /// </summary>
    private static unsafe void ScanRange(ScanState s, ulong start, ulong end)
    {
        byte* p = (byte*)s.Buffer;
        ulong pos = start;
        while (pos < end)
        {
            ulong remain = end - pos;
            int readLen = remain < (ulong)s.ReadMax ? (int)remain : s.ReadMax;
            bool last = remain <= (ulong)s.Chunk;
            bool ok = ReadProcessMemory(s.Process, new UIntPtr(pos), s.Buffer, new UIntPtr((uint)readLen), out UIntPtr gotPtr);
            long gotLong = (long)gotPtr.ToUInt64();
            int got = gotLong < 0 || gotLong > readLen ? 0 : (int)gotLong;
            if (!ok || got != readLen)
            {
                // 검사 중 해제된 영역 등 — 읽힌 앞부분만 보고 나머지는 건너뛴다(건수만 기록).
                s.Result.ReadFailures++;
                s.RegionFailed = true;
            }

            int startLimit = last ? got : Math.Min(s.Chunk, got);
            s.Result.BytesRead += startLimit;
            if (startLimit > 0)
                SearchChunk(p, got, startLimit, pos, s);

            ZeroMemory(p, readLen);
            pos += (ulong)s.Chunk;
        }
    }

    private readonly struct RegionContext
    {
        internal readonly ulong Base;
        internal readonly ulong Size;
        internal readonly uint Type;
        internal readonly uint Protect;
        internal readonly ResidueRegionClass Class;

        internal RegionContext(ulong @base, ulong size, uint type, uint protect, ResidueRegionClass cls)
        {
            Base = @base;
            Size = size;
            Type = type;
            Protect = protect;
            Class = cls;
        }
    }

    /// <summary>덩어리 하나를 검색한다. <paramref name="available"/>은 버퍼에 유효한 바이트 수,
    /// <paramref name="startLimit"/>은 이 덩어리가 맡는 시작 위치 수.</summary>
    private static unsafe void SearchChunk(byte* p, int available, int startLimit, ulong chunkAddress, ScanState s)
    {
        MaskedPatternSet patterns = s.Patterns;
        RegionContext region = s.Region;
        int[,] counts = s.Counts;
        List<MemoryScanHit> hits = s.Hits;
        byte key = MemoryResidueMask.Key;
        int classIndex = (int)region.Class;
        for (int i = 0; i < startLimit; i++)
        {
            int[]? candidates = patterns.CandidatesForMaskedFirst(p[i] ^ key);
            if (candidates == null)
                continue;

            foreach (int idx in candidates)
            {
                byte[] pat = patterns.MaskedAt(idx);
                int len = pat.Length;
                if (i + len > available)
                    continue;

                int j = 1;
                while (j < len && (byte)(p[i + j] ^ key) == pat[j])
                    j++;
                if (j != len)
                    continue;

                counts[idx, classIndex]++;
                PatternInfo info = patterns.Patterns[idx];
                bool isCardData = info.Category == ResidueCategory.CardData;
                bool record = isCardData ? s.CardDataRecorded < s.MaxCardDataHits : s.RetainedRecorded < s.MaxRetainedHits;
                if (record)
                {
                    hits.Add(new MemoryScanHit(info, chunkAddress + (ulong)i,
                        region.Base, region.Size, region.Type, region.Protect, region.Class));
                    if (isCardData) s.CardDataRecorded++;
                    else s.RetainedRecorded++;
                }
                else if (isCardData)
                {
                    s.CardDataNotRecorded++;
                }
                else
                {
                    s.RetainedNotRecorded++;
                }
            }
        }
    }

    /// <summary>작업 버퍼 지우기. 최적화로 사라지지 않게 최적화 없이 컴파일한다(<see cref="SecureClear"/>와 같은 이유).</summary>
    [MethodImpl(MethodImplOptions.NoOptimization | MethodImplOptions.NoInlining)]
    private static unsafe void ZeroMemory(byte* p, int length)
    {
        int words = length / 8;
        ulong* q = (ulong*)p;
        for (int i = 0; i < words; i++)
            q[i] = 0;
        for (int i = words * 8; i < length; i++)
            p[i] = 0;
    }

    private static bool IsReadable(uint protect)
    {
        if ((protect & PAGE_GUARD) != 0 || (protect & PAGE_NOACCESS) != 0)
            return false;
        uint b = protect & 0xFF;
        return b == PAGE_READONLY || b == PAGE_READWRITE || b == PAGE_WRITECOPY
               || b == PAGE_EXECUTE_READ || b == PAGE_EXECUTE_READWRITE || b == PAGE_EXECUTE_WRITECOPY;
    }

    private static bool IsWritable(uint protect)
    {
        uint b = protect & 0xFF;
        return b == PAGE_READWRITE || b == PAGE_WRITECOPY || b == PAGE_EXECUTE_READWRITE || b == PAGE_EXECUTE_WRITECOPY;
    }

    private static ResidueRegionClass Classify(uint type, uint protect)
    {
        if (IsWritable(protect))
            return ResidueRegionClass.Writable;
        return type == MEM_IMAGE ? ResidueRegionClass.ReadOnlyImage : ResidueRegionClass.ReadOnlyOther;
    }

    internal static string TypeName(uint type) => type switch
    {
        MEM_PRIVATE => "MEM_PRIVATE",
        MEM_MAPPED => "MEM_MAPPED",
        MEM_IMAGE => "MEM_IMAGE",
        _ => "type 0x" + type.ToString("X", CultureInfo.InvariantCulture),
    };

    internal static string ProtectName(uint protect)
    {
        string name = (protect & 0xFF) switch
        {
            PAGE_READONLY => "PAGE_READONLY",
            PAGE_READWRITE => "PAGE_READWRITE",
            PAGE_WRITECOPY => "PAGE_WRITECOPY",
            PAGE_EXECUTE => "PAGE_EXECUTE",
            PAGE_EXECUTE_READ => "PAGE_EXECUTE_READ",
            PAGE_EXECUTE_READWRITE => "PAGE_EXECUTE_READWRITE",
            PAGE_EXECUTE_WRITECOPY => "PAGE_EXECUTE_WRITECOPY",
            PAGE_NOACCESS => "PAGE_NOACCESS",
            _ => "protect 0x" + (protect & 0xFF).ToString("X", CultureInfo.InvariantCulture),
        };
        uint modifiers = protect & ~0xFFu;
        return modifiers == 0 ? name : name + "|0x" + modifiers.ToString("X", CultureInfo.InvariantCulture);
    }

    private static int RoundUp(int value, int unit) => (value + unit - 1) / unit * unit;

    /// <summary>포인터 → 부호 없는 주소. x86에서 <c>ToInt64</c>는 2GB 위 주소를 음수로 늘리므로 쓰지 않는다.</summary>
    internal static ulong ToAddress(IntPtr pointer) =>
        IntPtr.Size == 4 ? unchecked((uint)pointer.ToInt32()) : unchecked((ulong)pointer.ToInt64());

    // ===================== Win32 =====================

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        // x86/x64 공용 배치 — x64의 PartitionId(2바이트)는 AllocationProtect 뒤 정렬 패딩 안에 들어간다.
        internal UIntPtr BaseAddress;
        internal UIntPtr AllocationBase;
        internal uint AllocationProtect;
        internal UIntPtr RegionSize;
        internal uint State;
        internal uint Protect;
        internal uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_INFO
    {
        internal ushort wProcessorArchitecture;
        internal ushort wReserved;
        internal uint dwPageSize;
        internal UIntPtr lpMinimumApplicationAddress;
        internal UIntPtr lpMaximumApplicationAddress;
        internal UIntPtr dwActiveProcessorMask;
        internal uint dwNumberOfProcessors;
        internal uint dwProcessorType;
        internal uint dwAllocationGranularity;
        internal ushort wProcessorLevel;
        internal ushort wProcessorRevision;
    }

    [DllImport("kernel32.dll")]
    private static extern void GetSystemInfo(out SYSTEM_INFO lpSystemInfo);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr VirtualQuery(UIntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, UIntPtr dwLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, UIntPtr lpBaseAddress, IntPtr lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
