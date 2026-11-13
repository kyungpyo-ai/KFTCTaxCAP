using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using KFTCTaxCAP.Services.Payment;

namespace KFTCTaxCAP.Services.Diagnostics;

// =====================================================================================================
// Phase 51 P51-2 — 관측 장치(docs/operations/PRD.md §4.8.3, development_plan.md P51-2).
//
// 결제 흐름의 두 지점(리더기 콜백 0x3B 원본, 902614 #51 암호문)에서 카드데이터가 지나가는 순간 그 자리에서
// XOR로 가린 패턴만 만들어 보관한다. 원본 배열 참조·평문 문자열은 보관하지 않는다.
//
// <b>운영 경로에서는 꺼져 있다</b> — <see cref="MemoryResidueProbe.Observer"/>는 기본 null이고
// <c>--memscan-test</c> 분기에서만 설정한다. 호출부는 <c>MemoryResidueProbe.Observer?.X(...)</c> 한 번만 지난다.
// =====================================================================================================

/// <summary>결제 흐름 관측 지점. 구현은 예외를 밖으로 던지지 않아야 한다(결제 흐름 안에서 불린다).</summary>
internal interface IMemoryResidueObserver
{
    /// <summary>리더기 콜백(<c>ReaderService.OnReaderCallback</c>)에서 <c>Marshal.Copy</c> 직후. 리더기 수신 스레드에서
    /// 동기로 불린다 — 가리는 일만 한다. <paramref name="data"/> 참조를 보관하지 않는다.</summary>
    void OnReaderResponse(byte commandCode, byte[] data);

    /// <summary>902614 <c>#51</c> 값(<c>PinFieldEncoder.ToTelegramValue</c> 결과, 100자) 직후. 참조를 보관하지 않는다.</summary>
    void OnPinField(char[] pinField);

    /// <summary>거래 1건 처리 종료(POS 응답 송신·요청 본문 클리어 뒤). 호출부는 P51-3이 <c>TransactionQueue</c>에 붙인다.</summary>
    void OnTransactionFinished(string? telegramType);
}

/// <summary>관측 장치 전역 진입점. <see cref="Observer"/>는 기본 null — <c>--memscan-test</c> 분기에서만 설정한다.</summary>
internal static class MemoryResidueProbe
{
    private static volatile IMemoryResidueObserver? _observer;

    /// <summary>기본 null. 운영 경로(인자 없음·배포 빌드)에서는 절대 설정하지 않는다.</summary>
    internal static IMemoryResidueObserver? Observer
    {
        get => _observer;
        set => _observer = value;
    }
}

/// <summary>0x3B 필드 1개(또는 카드번호의 구간 1개)를 어떻게 처리했는지 — 내용 없음.</summary>
internal sealed class FieldObservation
{
    internal string FieldName { get; }
    internal ResidueCategory Category { get; }

    /// <summary>필드(구간) 글자 수.</summary>
    internal int FieldLength { get; }

    /// <summary>만든 패턴 원본 수(인코딩 펼치기 전).</summary>
    internal int PatternCount { get; }

    /// <summary>서로 다른 문자 수 기준에 못 미쳐 버린 구간 수.</summary>
    internal int LowEntropySkipped { get; }

    /// <summary>패턴을 만들지 않은 사유(검색 불가 필드, 짧음 등). 없으면 null.</summary>
    internal string? Note { get; }

    internal FieldObservation(string fieldName, ResidueCategory category, int fieldLength, int patternCount, int lowEntropySkipped, string? note)
    {
        FieldName = fieldName;
        Category = category;
        FieldLength = fieldLength;
        PatternCount = patternCount;
        LowEntropySkipped = lowEntropySkipped;
        Note = note;
    }
}

/// <summary>관측 1건(0x3B 응답 1개 또는 #51 1개)의 결과.</summary>
internal sealed class ResidueObservation
{
    /// <summary><c>0x3B</c> 또는 <c>902614 #51</c>.</summary>
    internal string Source { get; }

    /// <summary>레이아웃이 맞아 패턴을 만들었는가. false면 패턴 0개("패턴 없음").</summary>
    internal bool LayoutValid { get; }

    internal IReadOnlyList<FieldObservation> Fields { get; }

    internal ResidueObservation(string source, bool layoutValid, IReadOnlyList<FieldObservation> fields)
    {
        Source = source;
        LayoutValid = layoutValid;
        Fields = fields;
    }
}

/// <summary>패턴 원본 1개의 공개 정보(내용 없음) — S2 독립 대조용.</summary>
internal sealed class PatternSourceInfo
{
    internal string Kind { get; }
    internal ResidueCategory Category { get; }
    internal int Length { get; }
    internal PatternEncodings Encodings { get; }

    internal PatternSourceInfo(string kind, ResidueCategory category, int length, PatternEncodings encodings)
    {
        Kind = kind;
        Category = category;
        Length = length;
        Encodings = encodings;
    }
}

/// <summary>거래 1건 묶음의 스냅샷(내용 없음).</summary>
internal sealed class TransactionPatternGroupInfo
{
    internal int Number { get; }

    /// <summary><see cref="IMemoryResidueObserver.OnTransactionFinished"/>로 받은 전문 종류. 끝나지 않았으면 null.</summary>
    internal string? TelegramType { get; }

    internal bool Finished { get; }
    internal IReadOnlyList<ResidueObservation> Observations { get; }
    internal IReadOnlyList<PatternSourceInfo> Patterns { get; }

    /// <summary>레이아웃이 깨져 패턴을 만들지 못한 관측 수.</summary>
    internal int LayoutBrokenCount { get; }

    internal int CardDataPatternCount { get; }
    internal int NormallyRetainedPatternCount { get; }

    internal TransactionPatternGroupInfo(int number, string? telegramType, bool finished,
        IReadOnlyList<ResidueObservation> observations, IReadOnlyList<PatternSourceInfo> patterns, int layoutBrokenCount)
    {
        Number = number;
        TelegramType = telegramType;
        Finished = finished;
        Observations = observations;
        Patterns = patterns;
        LayoutBrokenCount = layoutBrokenCount;
        foreach (PatternSourceInfo p in patterns)
        {
            if (p.Category == ResidueCategory.CardData) CardDataPatternCount++;
            else NormallyRetainedPatternCount++;
        }
    }
}

/// <summary>
/// 관측 장치 구현. 패턴을 거래 단위로 묶는다 — <see cref="OnTransactionFinished"/>가 현재 묶음을 닫고, 그 뒤
/// 첫 관측(또는 <see cref="StartNewTransaction"/>)이 새 묶음을 연다. 지난 묶음도 <see cref="BuildScanSet"/>에
/// 계속 포함돼(거래 번호로 구분) 거래가 쌓여도 남는지 볼 수 있다.
///
/// <b>보관하는 것</b>: 가린 바이트열(<see cref="MaskedPatternSource"/>)과 필드 이름·길이·건수뿐이다.
/// 0x3B 원본·#51 원본 배열 참조나 평문 문자열은 필드로 두지 않는다.
/// </summary>
internal sealed class MemoryResidueObserver : IMemoryResidueObserver
{
    /// <summary>카드리딩 응답 명령 코드.</summary>
    internal const byte CardReadResponseCommand = 0x3B;

    /// <summary>긴 필드에서 뽑는 구간 길이.</summary>
    internal const int WindowLength = 16;

    /// <summary>필드 하나에서 뽑는 최대 구간 수.</summary>
    internal const int MaxWindowsPerField = 8;

    /// <summary>엔트로피가 낮은 구간을 만나면 오른쪽으로 밀어 보는 최대 칸 수.</summary>
    internal const int MaxSlide = 8;

    /// <summary>필드 전체를 패턴으로 쓰는 최소 길이(PRD §4.8.3 "6자 이상").</summary>
    internal const int MinPatternLength = 6;

    /// <summary>12자 이상 구간의 서로 다른 문자 최소 수.</summary>
    internal const int MinDistinctLong = 6;

    /// <summary>#51의 HEX 구간 길이(난수1 32 + 난수2 32 + 암호문 32).</summary>
    internal const int PinFieldHexLength = 96;

    /// <summary>보관하는 거래 묶음 최대 수(넘으면 가장 오래된 묶음을 지운다).</summary>
    internal const int MaxRetainedTransactions = 32;

    private const PatternEncodings CardReadEncodings = PatternEncodings.All;
    private const PatternEncodings PinFieldEncodings = PatternEncodings.Ascii | PatternEncodings.Utf16Le;

    private readonly object _gate = new object();
    private readonly List<Group> _groups = new List<Group>();
    private Group? _current;
    private int _nextNumber = 1;

    /// <summary>거래 종료 알림(<see cref="OnTransactionFinished"/>를 부른 스레드에서). 구독자 예외는 삼킨다.</summary>
    internal event Action<TransactionPatternGroupInfo>? TransactionFinished;

    private int _internalErrorCount;

    /// <summary>관측 장치 내부 예외 건수(결제 흐름으로 던지지 않고 센다). 리더기 수신 스레드·결제 스레드에서 함께 늘어나므로 원자적으로 센다.</summary>
    internal int InternalErrorCount => Volatile.Read(ref _internalErrorCount);

    // ------------------------------------------------------------------ 관측 지점

    public void OnReaderResponse(byte commandCode, byte[] data)
    {
        try
        {
            if (commandCode != CardReadResponseCommand || data == null || data.Length < 2)
                return;
            if (data[0] != (byte)'0' || data[1] != (byte)'0')
                return; // 응답코드 00일 때만(07/12 등은 카드데이터가 없다)

            lock (_gate)
            {
                Group g = EnsureCurrent();
                var sources = new List<MaskedPatternSource>();
                ResidueObservation obs = CardReadExtractor.Extract(data, g.Number, sources);
                g.Observations.Add(obs);
                if (obs.LayoutValid)
                    g.Sources.AddRange(sources);
                else
                    g.LayoutBroken++;
            }
        }
        catch
        {
            Interlocked.Increment(ref _internalErrorCount);
        }
    }

    public void OnPinField(char[] pinField)
    {
        try
        {
            lock (_gate)
            {
                Group g = EnsureCurrent();
                if (pinField == null || pinField.Length < PinFieldHexLength)
                {
                    g.LayoutBroken++;
                    g.Observations.Add(new ResidueObservation("902614 #51", false, new[]
                    {
                        new FieldObservation("#51 SEED 암호문(HEX 96)", ResidueCategory.CardData, pinField?.Length ?? 0, 0, 0, "길이 부족 — 패턴 없음"),
                    }));
                    return;
                }

                var sources = new List<MaskedPatternSource>();
                var w = Windows.Select(PinFieldHexLength, (off, len) => DistinctChars(pinField, off, len));
                foreach (int off in w.Offsets)
                {
                    sources.Add(MaskedPatternSource.FromPlain(
                        "902614 #51 SEED 암호문 @" + off.ToString(CultureInfo.InvariantCulture),
                        ResidueCategory.CardData, PinFieldEncodings, pinField, off, w.Length, g.Number));
                }

                g.Sources.AddRange(sources);
                g.Observations.Add(new ResidueObservation("902614 #51", true, new[]
                {
                    new FieldObservation("#51 SEED 암호문(HEX 96)", ResidueCategory.CardData, PinFieldHexLength, sources.Count, w.LowEntropySkipped, null),
                    new FieldObservation("#51 키버전·공백(4)", ResidueCategory.Unsearchable, pinField.Length - PinFieldHexLength, 0, 0, "4자리 고정 꼬리"),
                }));
            }
        }
        catch
        {
            Interlocked.Increment(ref _internalErrorCount);
        }
    }

    public void OnTransactionFinished(string? telegramType)
    {
        TransactionPatternGroupInfo? info = null;
        try
        {
            lock (_gate)
            {
                Group g = EnsureCurrent();
                g.Finished = true;
                g.TelegramType = telegramType;
                info = g.Snapshot();
                _current = null;
            }
        }
        catch
        {
            Interlocked.Increment(ref _internalErrorCount);
        }

        if (info == null)
            return;
        try
        {
            TransactionFinished?.Invoke(info);
        }
        catch
        {
            Interlocked.Increment(ref _internalErrorCount);
        }
    }

    // ------------------------------------------------------------------ 하네스용

    /// <summary>현재 묶음을 닫고(끝나지 않은 채) 다음 관측부터 새 묶음을 연다.</summary>
    internal void StartNewTransaction()
    {
        lock (_gate)
            _current = null;
    }

    /// <summary>현재 열려 있는 묶음 번호(없으면 0).</summary>
    internal int CurrentTransactionNumber
    {
        get { lock (_gate) return _current?.Number ?? 0; }
    }

    /// <summary>보관 중인 모든 묶음의 스냅샷(오래된 것부터).</summary>
    internal IReadOnlyList<TransactionPatternGroupInfo> GetTransactionGroups()
    {
        lock (_gate)
        {
            var list = new List<TransactionPatternGroupInfo>(_groups.Count);
            foreach (Group g in _groups)
                list.Add(g.Snapshot());
            return list;
        }
    }

    /// <summary>번호로 묶음 스냅샷을 찾는다(없으면 null — 오래돼 지워졌거나 아직 없음).</summary>
    internal TransactionPatternGroupInfo? GetTransactionGroup(int number)
    {
        lock (_gate)
        {
            foreach (Group g in _groups)
            {
                if (g.Number == number)
                    return g.Snapshot();
            }

            return null;
        }
    }

    /// <summary>
    /// 보관 중인 모든 묶음의 패턴으로 검사 묶음을 만든다. 각 패턴은 <see cref="PatternInfo.TransactionNumber"/>로
    /// 어느 거래 것인지 구분된다(대상 거래 / 이전 거래 판정은 호출자가 번호로 한다).
    /// </summary>
    internal MaskedPatternSet BuildScanSet()
    {
        lock (_gate)
        {
            var all = new List<MaskedPatternSource>();
            foreach (Group g in _groups)
                all.AddRange(g.Sources);
            return MaskedPatternSet.Create(all);
        }
    }

    /// <summary>모든 묶음을 지운다(가린 사본도 덮어쓴다). 번호는 이어서 매긴다.</summary>
    internal void Reset()
    {
        lock (_gate)
        {
            foreach (Group g in _groups)
                g.ClearSources();
            _groups.Clear();
            _current = null;
        }
    }

    private Group EnsureCurrent()
    {
        if (_current != null)
            return _current;

        _current = new Group(_nextNumber++);
        _groups.Add(_current);
        while (_groups.Count > MaxRetainedTransactions)
        {
            _groups[0].ClearSources();
            _groups.RemoveAt(0);
        }

        return _current;
    }

    private sealed class Group
    {
        internal readonly int Number;
        internal readonly List<MaskedPatternSource> Sources = new List<MaskedPatternSource>();
        internal readonly List<ResidueObservation> Observations = new List<ResidueObservation>();
        internal string? TelegramType;
        internal bool Finished;
        internal int LayoutBroken;

        internal Group(int number) => Number = number;

        internal void ClearSources()
        {
            foreach (MaskedPatternSource s in Sources)
                s.Clear();
            Sources.Clear();
        }

        internal TransactionPatternGroupInfo Snapshot()
        {
            var patterns = new List<PatternSourceInfo>(Sources.Count);
            foreach (MaskedPatternSource s in Sources)
                patterns.Add(new PatternSourceInfo(s.Kind, s.Category, s.Length, s.Encodings));
            return new TransactionPatternGroupInfo(Number, TelegramType, Finished, Observations.ToArray(), patterns, LayoutBroken);
        }
    }

    // ------------------------------------------------------------------ 구간 선택(공용)

    /// <summary>서로 다른 문자 수 최소 기준. 12자 이상 6, 그보다 짧으면 길이의 절반(최소 3).</summary>
    internal static int MinDistinctFor(int length) => length >= 12 ? MinDistinctLong : Math.Max(3, length / 2);

    private static int DistinctChars(byte[] d, int off, int len)
    {
        // 관리 힙 할당 없이 지역 변수 4개(256비트)로 본 글자를 표시한다(L-4 — 콜백 스레드에서 구간마다 배열을 만들지 않는다).
        ulong s0 = 0, s1 = 0, s2 = 0, s3 = 0;
        int n = 0;
        for (int i = 0; i < len; i++)
        {
            int v = d[off + i];
            ulong bit = 1UL << (v & 63);
            bool seen;
            switch (v >> 6)
            {
                case 0: seen = (s0 & bit) != 0; s0 |= bit; break;
                case 1: seen = (s1 & bit) != 0; s1 |= bit; break;
                case 2: seen = (s2 & bit) != 0; s2 |= bit; break;
                default: seen = (s3 & bit) != 0; s3 |= bit; break;
            }

            if (!seen)
                n++;
        }

        return n;
    }

    private static int DistinctChars(char[] d, int off, int len)
    {
        // 관리 힙 할당 없이 지역 변수 4개(256비트)로 본 글자를 표시한다(L-4 — 콜백 스레드에서 구간마다 배열을 만들지 않는다).
        ulong s0 = 0, s1 = 0, s2 = 0, s3 = 0;
        int n = 0;
        for (int i = 0; i < len; i++)
        {
            int v = d[off + i] & 0xFF;
            ulong bit = 1UL << (v & 63);
            bool seen;
            switch (v >> 6)
            {
                case 0: seen = (s0 & bit) != 0; s0 |= bit; break;
                case 1: seen = (s1 & bit) != 0; s1 |= bit; break;
                case 2: seen = (s2 & bit) != 0; s2 |= bit; break;
                default: seen = (s3 & bit) != 0; s3 |= bit; break;
            }

            if (!seen)
                n++;
        }

        return n;
    }

    /// <summary>필드 안에서 패턴으로 쓸 구간 위치를 고른다(내용은 거리 함수로만 본다).</summary>
    private static class Windows
    {
        internal readonly struct Selection
        {
            internal readonly List<int> Offsets;
            internal readonly int Length;
            internal readonly int LowEntropySkipped;

            internal Selection(List<int> offsets, int length, int lowEntropySkipped)
            {
                Offsets = offsets;
                Length = length;
                LowEntropySkipped = lowEntropySkipped;
            }
        }

        /// <summary>
        /// 길이 <paramref name="fieldLength"/> 필드에서 구간을 고른다. 6자 미만이면 없음, 16자 이하이면 필드 전체 1개,
        /// 그보다 길면 16자 구간을 고르게 최대 8개(C++ DLL 검사와 같은 방식). 서로 다른 문자 수가 기준에 못 미치면
        /// 오른쪽으로 최대 8칸 밀어 보고, 그래도 안 되면 버린다.
        /// </summary>
        internal static Selection Select(int fieldLength, Func<int, int, int> distinctOf)
        {
            var offsets = new List<int>();
            if (fieldLength < MinPatternLength)
                return new Selection(offsets, 0, 0);

            int window = fieldLength <= WindowLength ? fieldLength : WindowLength;
            int minDistinct = MinDistinctFor(window);
            int span = fieldLength - window;
            int k = Math.Min(MaxWindowsPerField, 1 + span / WindowLength);
            int skipped = 0;
            for (int j = 0; j < k; j++)
            {
                int off = k == 1 ? 0 : (int)((long)j * span / (k - 1));
                bool found = false;
                for (int slide = 0; slide <= MaxSlide && off + slide <= span; slide++)
                {
                    if (distinctOf(off + slide, window) >= minDistinct)
                    {
                        off += slide;
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    skipped++;
                    continue;
                }

                if (offsets.Count == 0 || offsets[offsets.Count - 1] != off)
                    offsets.Add(off);
            }

            return new Selection(offsets, window, skipped);
        }
    }

    // ------------------------------------------------------------------ 0x3B 레이아웃

    /// <summary>
    /// 0x3B(응답코드 00) 레이아웃을 <c>CardReadResponseParser.Parse</c>와 같은 순서·길이로 걷는다. 1단계에서 위치만
    /// 계산해 레이아웃 전체가 맞는지 확인하고, 맞을 때만 2단계에서 PRD §4.8.3 구분대로 구간을 가려 패턴을 만든다.
    /// 길이 필드는 자릿수 값만 정수로 읽는다.
    /// </summary>
    private static class CardReadExtractor
    {
        private enum F
        {
            ResponseCode, TransactionType, KeyVersion, Tc, ModuleId, FallbackCode, Amount,
            CardNumberLength, CardNumber, EncryptionMarker, Wcc, EncryptedDataLength, EncryptedData,
            EmvEncodingMethod, EmvDataLength, EmvEncodedData, ReaderAuthId, ReaderSerialEncryptionMarker,
            ReaderSerialLength, ReaderSerial, ReaderEncryptionInfo, Tc3, PayOnCertifyCode,
            Count,
        }

        private const string Src = "0x3B";

        /// <summary>2026-11-13 사용자 결정(CP1 M-1, operations PRD §1.4·§4.8.3) — 전문 원문 로그가 902614 <c>#45</c>·<c>#53</c>을
        /// 원문 그대로 남기므로 이 두 값은 거래 뒤에도 로그 문자열·파일에 정상적으로 남는다. 그래서 정상 보관 값으로 센다.</summary>
        private const string LoggedAsIsReason45 = "902614 #45(키버전+TC+모듈 ID)로 전문 로그에 원문으로 남는 값";

        private const string LoggedAsIsReason53 = "902614 #53(EMV DATA)으로 전문 로그에 원문으로 남는 값";

        internal static ResidueObservation Extract(byte[] d, int tx, List<MaskedPatternSource> sources)
        {
            var off = new int[(int)F.Count];
            var len = new int[(int)F.Count];
            if (!Walk(d, off, len))
            {
                return new ResidueObservation(Src, false, new[]
                {
                    new FieldObservation("0x3B 전체", ResidueCategory.CardData, d.Length, 0, 0, "레이아웃 불일치 — 패턴 없음"),
                });
            }

            var fields = new List<FieldObservation>(26);

            Unsearchable(fields, "응답코드", len[(int)F.ResponseCode], "2자리 고정값(00)");
            Unsearchable(fields, "거래구분", len[(int)F.TransactionType], "1자리");
            Unsearchable(fields, "키 버전", len[(int)F.KeyVersion], "2자리");
            Field(fields, sources, d, tx, "TC", ResidueCategory.NormallyRetained, off[(int)F.Tc], len[(int)F.Tc], LoggedAsIsReason45);
            Field(fields, sources, d, tx, "모듈 ID", ResidueCategory.NormallyRetained, off[(int)F.ModuleId], len[(int)F.ModuleId]);
            Unsearchable(fields, "FALLBACK 코드", len[(int)F.FallbackCode], "1자리");
            Unsearchable(fields, "거래 금액", len[(int)F.Amount], "POS 요청에 원래 있는 값");
            Unsearchable(fields, "카드번호 길이", len[(int)F.CardNumberLength], "길이 값(자릿수)");
            CardNumber(fields, sources, d, tx, off[(int)F.CardNumber], len[(int)F.CardNumber]);
            Unsearchable(fields, "암호화 구분자", len[(int)F.EncryptionMarker], "3자리 마커(ENC/PON)");
            Unsearchable(fields, "WCC", len[(int)F.Wcc], "1자리");
            Unsearchable(fields, "암호화데이터 길이", len[(int)F.EncryptedDataLength], "길이 값(자릿수)");
            Field(fields, sources, d, tx, "암호화데이터", ResidueCategory.CardData, off[(int)F.EncryptedData], len[(int)F.EncryptedData]);
            Unsearchable(fields, "EMV 인코딩 방식", len[(int)F.EmvEncodingMethod], "1자리");
            Unsearchable(fields, "EMV 데이터 길이", len[(int)F.EmvDataLength], "길이 값(자릿수)");
            Field(fields, sources, d, tx, "EMV 인코딩 데이터", ResidueCategory.NormallyRetained, off[(int)F.EmvEncodedData], len[(int)F.EmvEncodedData], LoggedAsIsReason53);
            Field(fields, sources, d, tx, "리더기 인증 식별번호", ResidueCategory.NormallyRetained, off[(int)F.ReaderAuthId], len[(int)F.ReaderAuthId]);
            Unsearchable(fields, "리더기 고유번호 암호화 구분자", len[(int)F.ReaderSerialEncryptionMarker], "3자리 마커(NOE/ENC)");
            Unsearchable(fields, "리더기 고유번호 길이", len[(int)F.ReaderSerialLength], "길이 값(자릿수)");
            Field(fields, sources, d, tx, "리더기 고유번호", ResidueCategory.NormallyRetained, off[(int)F.ReaderSerial], len[(int)F.ReaderSerial]);
            Field(fields, sources, d, tx, "리더기 암호화 정보", ResidueCategory.CardData, off[(int)F.ReaderEncryptionInfo], len[(int)F.ReaderEncryptionInfo]);
            Field(fields, sources, d, tx, "TC3", ResidueCategory.CardData, off[(int)F.Tc3], len[(int)F.Tc3]);
            Field(fields, sources, d, tx, "Pay-On 인증코드", ResidueCategory.CardData, off[(int)F.PayOnCertifyCode], len[(int)F.PayOnCertifyCode]);

            return new ResidueObservation(Src, true, fields);
        }

        /// <summary>1단계 — 위치만 계산한다. 하나라도 범위를 벗어나거나 길이 필드가 숫자가 아니면 false.</summary>
        private static bool Walk(byte[] d, int[] off, int[] len)
        {
            int pos = 0;

            bool Fixed(F f, int n)
            {
                if (n < 0 || pos > d.Length - n)
                    return false;
                off[(int)f] = pos;
                len[(int)f] = n;
                pos += n;
                return true;
            }

            bool Var(F lengthField, F payload, int digits)
            {
                if (!Fixed(lengthField, digits))
                    return false;
                int v = 0;
                for (int i = 0; i < digits; i++)
                {
                    int c = d[off[(int)lengthField] + i];
                    if (c < '0' || c > '9')
                        return false;
                    v = v * 10 + (c - '0');
                }

                return Fixed(payload, v);
            }

            return Fixed(F.ResponseCode, 2)
                   && Fixed(F.TransactionType, 1)
                   && Fixed(F.KeyVersion, 2)
                   && Fixed(F.Tc, 6)
                   && Fixed(F.ModuleId, 10)
                   && Fixed(F.FallbackCode, 1)
                   && Fixed(F.Amount, 18)
                   && Var(F.CardNumberLength, F.CardNumber, 2)
                   && Fixed(F.EncryptionMarker, 3)
                   && Fixed(F.Wcc, 1)
                   && Var(F.EncryptedDataLength, F.EncryptedData, 3)
                   && Fixed(F.EmvEncodingMethod, 1)
                   && Var(F.EmvDataLength, F.EmvEncodedData, 4)
                   && Fixed(F.ReaderAuthId, 16)
                   && Fixed(F.ReaderSerialEncryptionMarker, 3)
                   && Var(F.ReaderSerialLength, F.ReaderSerial, 3)
                   && Fixed(F.ReaderEncryptionInfo, 20)
                   && Fixed(F.Tc3, 6)
                   && Fixed(F.PayOnCertifyCode, 32);
        }

        private static void Unsearchable(List<FieldObservation> fields, string name, int length, string reason) =>
            fields.Add(new FieldObservation(name, ResidueCategory.Unsearchable, length, 0, 0, reason));

        /// <summary>일반 필드 — 16자 이하는 전체, 그보다 길면 고른 구간들.</summary>
        private static void Field(List<FieldObservation> fields, List<MaskedPatternSource> sources, byte[] d, int tx,
            string name, ResidueCategory category, int fieldOffset, int fieldLength, string? reason = null)
        {
            if (fieldLength < MinPatternLength)
            {
                fields.Add(new FieldObservation(name, category, fieldLength, 0, 0,
                    Join(reason, fieldLength == 0 ? "빈 필드" : "6자 미만 — 패턴 없음")));
                return;
            }

            var w = Windows.Select(fieldLength, (o, n) => DistinctChars(d, fieldOffset + o, n));
            bool whole = w.Length == fieldLength;
            foreach (int o in w.Offsets)
            {
                string kind = whole ? Src + " " + name : Src + " " + name + " @" + o.ToString(CultureInfo.InvariantCulture);
                sources.Add(MaskedPatternSource.FromPlain(kind, category, CardReadEncodings, d, fieldOffset + o, w.Length, tx));
            }

            fields.Add(new FieldObservation(name, category, fieldLength, w.Offsets.Count, w.LowEntropySkipped,
                Join(reason, w.Offsets.Count == 0 ? "서로 다른 문자 수 부족 — 패턴 없음" : null)));
        }

        private static string? Join(string? a, string? b) =>
            a == null ? b : b == null ? a : a + " · " + b;

        /// <summary>
        /// 카드번호 — PRD §4.8.3. 선두 숫자·<c>*</c> 구간(최대 19자 — 800000 <c>#14</c>로 정상 출력되는 부분,
        /// <see cref="MaskedCardNumberExtractor"/>와 같은 규칙)은 정상 보관 값, 그 뒤(구분자부터 끝까지)는 카드데이터,
        /// 필드 전체 원문도 카드데이터(구분자를 포함하므로 정상 출력 값과 겹치지 않는다).
        /// </summary>
        private static void CardNumber(List<FieldObservation> fields, List<MaskedPatternSource> sources, byte[] d, int tx,
            int fieldOffset, int fieldLength)
        {
            int lead = 0;
            while (lead < fieldLength && IsCardNumberChar(d[fieldOffset + lead]))
                lead++;
            int retained = Math.Min(lead, MaskedCardNumberExtractor.FieldLength);
            int tail = fieldLength - retained;

            // ① 전체 원문(카드데이터) — 필드 전체 1개. 구분자가 없으면 정상 보관 구간과 같아지므로 만들지 않는다.
            if (tail == 0)
            {
                fields.Add(new FieldObservation("카드번호(전체 원문)", ResidueCategory.CardData, fieldLength, 0, 0,
                    "구분자 없음 — 전체가 선두 숫자·* 구간(정상 보관 값과 같음)"));
            }
            else if (fieldLength < MinPatternLength)
            {
                fields.Add(new FieldObservation("카드번호(전체 원문)", ResidueCategory.CardData, fieldLength, 0, 0, "6자 미만 — 패턴 없음"));
            }
            else if (DistinctChars(d, fieldOffset, fieldLength) < MinDistinctFor(fieldLength))
            {
                fields.Add(new FieldObservation("카드번호(전체 원문)", ResidueCategory.CardData, fieldLength, 0, 1, "서로 다른 문자 수 부족 — 패턴 없음"));
            }
            else
            {
                sources.Add(MaskedPatternSource.FromPlain(Src + " 카드번호 전체 원문", ResidueCategory.CardData, CardReadEncodings,
                    d, fieldOffset, fieldLength, tx));
                fields.Add(new FieldObservation("카드번호(전체 원문)", ResidueCategory.CardData, fieldLength, 1, 0, null));
            }

            // ② 구분자 뒤(카드데이터) — 구분자부터 끝까지, 일반 필드 규칙으로 구간 선택.
            Field(fields, sources, d, tx, "카드번호(구분자 뒤)", ResidueCategory.CardData, fieldOffset + retained, tail);

            // ③ 선두 숫자·*(정상 보관 값) — 전체 1개.
            if (retained < MinPatternLength)
            {
                fields.Add(new FieldObservation("카드번호(선두 숫자·*)", ResidueCategory.NormallyRetained, retained, 0, 0,
                    retained == 0 ? "빈 구간" : "6자 미만 — 패턴 없음"));
            }
            else if (DistinctChars(d, fieldOffset, retained) < MinDistinctFor(retained))
            {
                fields.Add(new FieldObservation("카드번호(선두 숫자·*)", ResidueCategory.NormallyRetained, retained, 0, 1, "서로 다른 문자 수 부족 — 패턴 없음"));
            }
            else
            {
                sources.Add(MaskedPatternSource.FromPlain(Src + " 카드번호 선두 숫자·*", ResidueCategory.NormallyRetained, CardReadEncodings,
                    d, fieldOffset, retained, tx));
                fields.Add(new FieldObservation("카드번호(선두 숫자·*)", ResidueCategory.NormallyRetained, retained, 1, 0, null));
            }
        }

        private static bool IsCardNumberChar(byte c) => (c >= '0' && c <= '9') || c == '*';
    }
}
