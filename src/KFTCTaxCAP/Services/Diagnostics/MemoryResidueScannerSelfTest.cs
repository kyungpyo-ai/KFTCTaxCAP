using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KFTCTaxCAP.Security;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 51 P51-1 자가검사(<c>--memscan-test scanner</c>) — 검사기 자체가 맞게 찾는지 확인한다. 리더기·소켓 불필요.
///
/// ① 양성: unmanaged 버퍼·managed <c>byte[]</c>·<c>char[]</c>에 무작위 표식을 심고 원문/UTF-16LE/HEX/HEX(공백)로
///    정확한 주소에서 찾아지는지 ② 음성: 지운 뒤 0건 ③ 덩어리 경계(1MB)·영역 시작·영역 끝에 걸친 표식을 정확히
///    1건씩 찾는지 ④ 작업 버퍼 제외: 작업 버퍼에 심은 표식이 기본 검사에서는 0건, 제외를 끈 대조군에서는 찾아지는지
///    ⑤ 관측 장치 단위: 정상 0x3B·#51에서 PRD §4.8.3 구분대로 패턴이 나오고 찾아지는지, 깨진 레이아웃은 예외 없이
///    "패턴 없음"인지, 응답코드 00이 아니거나 명령이 0x3B가 아니면 무시하는지, 거래 묶음이 나뉘는지.
///
/// <b>표식은 가린 상태로만 만든다</b> — 무작위 가린 바이트를 먼저 만들고, 심을 위치에 <c>가린 값 ^ 키</c>를 바로
/// 쓴다. 평문 표식은 심은 자리 말고는 어디에도 생기지 않는다. 심은 managed 배열은 GC가 옮기지 못하게 고정해
/// 음성 검사가 GC 사본 때문에 흔들리지 않게 한다(이 검사는 검사기를 보는 것이지 GC를 보는 것이 아니다).
///
/// Release 빌드 결과만 완료 조건 증적으로 삼는다.
/// </summary>
internal static class MemoryResidueScannerSelfTest
{
    private const string Tag = "[memscan-test scanner]";
    private const string Alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string HexAlphabet = "0123456789ABCDEF";
    private const string HexDigits = "0123456789ABCDEF";
    private const int MarkerLength = 24;

    public static void RunAll()
    {
        try
        {
            FileLogger.Info(LogCategory.App,
                $"{Tag} 시작 — MemoryResidueProbe.Observer={(MemoryResidueProbe.Observer == null ? "null(꺼짐)" : "설정됨")}, " +
                $"덩어리 {MemoryResidueScanner.DefaultChunkSize}B, 프로세스 {(IntPtr.Size == 4 ? "x86" : "x64")}");

            bool c12 = RunPositiveAndNegative(out bool c1, out bool c2);
            bool c3 = RunChunkBoundary();
            bool c4 = RunWorkingBufferExclusion();
            bool c5 = RunObserverUnit();
            bool c6 = RunHitRecordLimitPerCategory();
            bool c7 = RunJudgeReadFailure();

            bool all = c12 && c3 && c4 && c5 && c6 && c7;
            FileLogger.Info(LogCategory.App,
                $"{Tag} 완료 — ①양성={Mark(c1)}, ②음성={Mark(c2)}, ③경계={Mark(c3)}, ④작업버퍼제외={Mark(c4)}, ⑤관측장치={Mark(c5)}, ⑥구분별기록한도={Mark(c6)}, ⑦읽기실패판정={Mark(c7)}, 종합={Mark(all)}");
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} 예외로 중단 — {ex.GetType().Name}");
        }
    }

    private static string Mark(bool ok) => ok ? "통과" : "실패";

    // ================================================================ ①② 양성·음성

    private static bool RunPositiveAndNegative(out bool positiveOk, out bool negativeOk)
    {
        byte[] mA = NewMaskedMarker(MarkerLength, Alphanumeric); // unmanaged ASCII
        byte[] mB = NewMaskedMarker(MarkerLength, Alphanumeric); // byte[] ASCII
        byte[] mC = NewMaskedMarker(MarkerLength, Alphanumeric); // char[] UTF-16LE
        byte[] mD = NewMaskedMarker(MarkerLength, Alphanumeric); // unmanaged HEX + HEX(공백)

        IntPtr hA = Marshal.AllocHGlobal(256);
        IntPtr hD = Marshal.AllocHGlobal(512);
        byte[] arrB = new byte[64];
        char[] arrC = new char[64];
        GCHandle pinB = GCHandle.Alloc(arrB, GCHandleType.Pinned);
        GCHandle pinC = GCHandle.Alloc(arrC, GCHandleType.Pinned);
        MaskedPatternSet? set = null;
        try
        {
            ZeroUnmanaged(hA, 256);
            ZeroUnmanaged(hD, 512);

            const int offA = 7, offB = 5, offC = 3, offDHex = 0, offDSpaced = 100;
            for (int i = 0; i < MarkerLength; i++)
            {
                Marshal.WriteByte(hA, offA + i, Unmask(mA[i]));
                arrB[offB + i] = Unmask(mB[i]);
                arrC[offC + i] = (char)Unmask(mC[i]);

                byte d = Unmask(mD[i]);
                Marshal.WriteByte(hD, offDHex + i * 2, (byte)HexDigits[d >> 4]);
                Marshal.WriteByte(hD, offDHex + i * 2 + 1, (byte)HexDigits[d & 0x0F]);
                Marshal.WriteByte(hD, offDSpaced + i * 3, (byte)HexDigits[d >> 4]);
                Marshal.WriteByte(hD, offDSpaced + i * 3 + 1, (byte)HexDigits[d & 0x0F]);
                if (i < MarkerLength - 1)
                    Marshal.WriteByte(hD, offDSpaced + i * 3 + 2, (byte)' ');
            }

            set = MaskedPatternSet.Create(new[]
            {
                MaskedPatternSource.FromMasked("표식A(unmanaged)", ResidueCategory.CardData, PatternEncodings.All, mA),
                MaskedPatternSource.FromMasked("표식B(byte[])", ResidueCategory.CardData, PatternEncodings.All, mB),
                MaskedPatternSource.FromMasked("표식C(char[])", ResidueCategory.CardData, PatternEncodings.All, mC),
                MaskedPatternSource.FromMasked("표식D(HEX)", ResidueCategory.CardData, PatternEncodings.All, mD),
            });

            ulong addrA = MemoryResidueScanner.ToAddress(hA) + offA;
            ulong addrB = MemoryResidueScanner.ToAddress(pinB.AddrOfPinnedObject()) + offB;
            ulong addrC = MemoryResidueScanner.ToAddress(pinC.AddrOfPinnedObject()) + offC * 2;
            ulong addrDHex = MemoryResidueScanner.ToAddress(hD) + offDHex;
            ulong addrDSpaced = MemoryResidueScanner.ToAddress(hD) + offDSpaced;

            MemoryScanResult r1 = MemoryResidueScanner.Scan(set);
            r1.WriteToLog($"{Tag} ① 양성");
            positiveOk = r1.Completed
                         & Expect(r1, "표식A(unmanaged)", PatternEncodings.Ascii, addrA, "①")
                         & Expect(r1, "표식B(byte[])", PatternEncodings.Ascii, addrB, "①")
                         & Expect(r1, "표식C(char[])", PatternEncodings.Utf16Le, addrC, "①")
                         & Expect(r1, "표식D(HEX)", PatternEncodings.Hex, addrDHex, "①")
                         & Expect(r1, "표식D(HEX)", PatternEncodings.HexSpaced, addrDSpaced, "①");

            // ② 지운 뒤 0건
            ZeroUnmanaged(hA, 256);
            ZeroUnmanaged(hD, 512);
            SecureClear.Clear(arrB);
            SecureClear.Clear(arrC);

            MemoryScanResult r2 = MemoryResidueScanner.Scan(set);
            r2.WriteToLog($"{Tag} ② 음성");
            int total2 = r2.CountFor(_ => true).Total;
            negativeOk = r2.Completed && total2 == 0;
            FileLogger.Info(LogCategory.App, $"{Tag} ② 음성 — 지운 뒤 일치 {total2}건(기대 0) → {Mark(negativeOk)}");
            FileLogger.Info(LogCategory.App, $"{Tag} ① 양성 → {Mark(positiveOk)}");
            return positiveOk && negativeOk;
        }
        finally
        {
            ZeroUnmanaged(hA, 256);
            ZeroUnmanaged(hD, 512);
            Marshal.FreeHGlobal(hA);
            Marshal.FreeHGlobal(hD);
            SecureClear.Clear(arrB);
            SecureClear.Clear(arrC);
            pinB.Free();
            pinC.Free();
            set?.Clear();
        }
    }

    // ================================================================ ③ 덩어리 경계·영역 끝

    private static bool RunChunkBoundary()
    {
        int chunk = MemoryResidueScanner.DefaultChunkSize;
        int size = chunk * 2 + 64 * 1024;
        IntPtr region = VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)size), 0x3000 /*MEM_COMMIT|MEM_RESERVE*/, 0x04 /*PAGE_READWRITE*/);
        if (region == IntPtr.Zero)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} ③ 시험 영역 할당 실패");
            return false;
        }

        byte[] mE = NewMaskedMarker(MarkerLength, Alphanumeric); // 첫 경계 걸침(원문)
        byte[] mF = NewMaskedMarker(MarkerLength, Alphanumeric); // 둘째 경계 걸침(UTF-16LE)
        byte[] mG = NewMaskedMarker(MarkerLength, Alphanumeric); // 영역 맨 끝(원문)
        byte[] mH = NewMaskedMarker(MarkerLength, Alphanumeric); // 영역 맨 앞(원문)
        MaskedPatternSet? set = null;
        try
        {
            int offE = chunk - MarkerLength / 2;          // 경계 앞 12 + 뒤 12
            int offF = chunk * 2 - MarkerLength + 1;      // UTF-16LE 48바이트가 둘째 경계를 걸침(앞 23 + 뒤 25)
            int offG = size - MarkerLength;               // 마지막 바이트까지
            const int offH = 0;
            for (int i = 0; i < MarkerLength; i++)
            {
                Marshal.WriteByte(region, offE + i, Unmask(mE[i]));
                Marshal.WriteByte(region, offF + i * 2, Unmask(mF[i]));
                Marshal.WriteByte(region, offF + i * 2 + 1, 0);
                Marshal.WriteByte(region, offG + i, Unmask(mG[i]));
                Marshal.WriteByte(region, offH + i, Unmask(mH[i]));
            }

            set = MaskedPatternSet.Create(new[]
            {
                MaskedPatternSource.FromMasked("표식E(경계1)", ResidueCategory.CardData, PatternEncodings.All, mE),
                MaskedPatternSource.FromMasked("표식F(경계2 UTF-16LE)", ResidueCategory.CardData, PatternEncodings.All, mF),
                MaskedPatternSource.FromMasked("표식G(영역 끝)", ResidueCategory.CardData, PatternEncodings.All, mG),
                MaskedPatternSource.FromMasked("표식H(영역 시작)", ResidueCategory.CardData, PatternEncodings.All, mH),
            });

            ulong b = MemoryResidueScanner.ToAddress(region);
            MemoryScanResult r = MemoryResidueScanner.Scan(set);
            r.WriteToLog($"{Tag} ③ 경계");
            bool ok = r.Completed
                      & ExpectExactlyOne(r, "표식E(경계1)", PatternEncodings.Ascii, b + (ulong)offE)
                      & ExpectExactlyOne(r, "표식F(경계2 UTF-16LE)", PatternEncodings.Utf16Le, b + (ulong)offF)
                      & ExpectExactlyOne(r, "표식G(영역 끝)", PatternEncodings.Ascii, b + (ulong)offG)
                      & ExpectExactlyOne(r, "표식H(영역 시작)", PatternEncodings.Ascii, b + (ulong)offH);
            FileLogger.Info(LogCategory.App, $"{Tag} ③ 경계 → {Mark(ok)}");
            return ok;
        }
        finally
        {
            ZeroUnmanaged(region, size);
            VirtualFree(region, UIntPtr.Zero, 0x8000 /*MEM_RELEASE*/);
            set?.Clear();
        }
    }

    // ================================================================ ④ 작업 버퍼 제외

    private static bool RunWorkingBufferExclusion()
    {
        byte[] mW = NewMaskedMarker(MarkerLength, Alphanumeric);
        MaskedPatternSet set = MaskedPatternSet.Create(new[]
        {
            MaskedPatternSource.FromMasked("표식W(작업 버퍼)", ResidueCategory.CardData, PatternEncodings.All, mW),
        });

        try
        {
            ulong plantedAt = 0;
            void Plant(IntPtr buffer, int size)
            {
                // 버퍼 끝 여유 페이지(읽기에 쓰지 않는 부분)에 심는다.
                int off = size - 64;
                for (int i = 0; i < MarkerLength; i++)
                    Marshal.WriteByte(buffer, off + i, Unmask(mW[i]));
                plantedAt = MemoryResidueScanner.ToAddress(buffer) + (ulong)off;
            }

            MemoryScanResult excluded = MemoryResidueScanner.Scan(set, new MemoryScanOptions { TestOnlyWorkingBufferAllocated = Plant });
            excluded.WriteToLog($"{Tag} ④ 제외(기본)");
            int hitsExcluded = excluded.CountFor(_ => true).Total;
            bool okExcluded = excluded.Completed && hitsExcluded == 0 && excluded.ExcludedBytes >= excluded.WorkingBufferSize;

            MemoryScanResult included = MemoryResidueScanner.Scan(set,
                new MemoryScanOptions { TestOnlyWorkingBufferAllocated = Plant, TestOnlyIncludeWorkingBuffer = true });
            included.WriteToLog($"{Tag} ④ 대조군(제외 끔)");
            int hitsIncluded = included.CountFor(_ => true).Total;
            bool atPlanted = included.Hits.Any(h => h.Address == plantedAt);
            bool okIncluded = included.Completed && hitsIncluded >= 1 && atPlanted && included.ExcludedBytes == 0;

            bool ok = okExcluded && okIncluded;
            FileLogger.Info(LogCategory.App,
                $"{Tag} ④ 작업 버퍼 제외 — 기본: 일치 {hitsExcluded}건(기대 0), 제외 {excluded.ExcludedBytes}B / 버퍼 {excluded.WorkingBufferSize}B; " +
                $"대조군: 일치 {hitsIncluded}건(기대 1 이상), 심은 주소 일치={atPlanted} → {Mark(ok)}");
            return ok;
        }
        finally
        {
            set.Clear();
            SecureClear.Clear(mW);
        }
    }

    // ================================================================ ⑦ 판정 — 읽기 실패(2026-11-17 P51-5 전 최종 점검)

    /// <summary>①② 검사 중 읽지 못한 덩어리가 있으면 카드데이터 일치가 0건이어도 "통과"가 아니라 "무효"인지, 일치가 있으면
    /// 읽기 실패와 무관하게 "실패"인지 본다(<see cref="MemoryResidueRoundRunner.Judge"/>). 예전 판정은 읽기 실패를 보지 않았다.</summary>
    private static bool RunJudgeReadFailure()
    {
        ResidueRoundReport Make(int immediateReadFailures, int delayedReadFailures, int writableHits)
        {
            var report = new ResidueRoundReport(1, "902614", "000", ResidueRoundPath.Normal, TimeSpan.FromSeconds(30))
            {
                PositiveControl = new PositiveControlOutcome(1, "⑦ 판정 시험") { Ran = true, Valid = true },
            };
            foreach (ResidueScanStage stage in new[] { report.Immediate, report.Delayed })
            {
                stage.Ran = true;
                stage.Completed = true;
            }

            report.Immediate.ReadFailures = immediateReadFailures;
            report.Delayed.ReadFailures = delayedReadFailures;
            report.Immediate.CardData = new HitCounts(writableHits, 0, 0);
            MemoryResidueRoundRunner.Judge(report);
            return report;
        }

        ResidueRoundReport clean = Make(0, 0, 0);
        ResidueRoundReport unread = Make(0, 3, 0);
        ResidueRoundReport hitAndUnread = Make(2, 0, 1);
        return Check($"⑦ 읽기 실패 0건·일치 0건 → 통과(실제 {clean.Verdict})", clean.Verdict == ResidueRoundVerdict.Pass)
               & Check($"⑦ ② 읽기 실패 3건·일치 0건 → 무효(실제 {unread.Verdict}, 사유 \"{unread.VerdictReason}\")", unread.Verdict == ResidueRoundVerdict.Invalid)
               & Check($"⑦ 읽기 실패 있어도 일치 1건 → 실패(실제 {hitAndUnread.Verdict})", hitAndUnread.Verdict == ResidueRoundVerdict.Fail);
    }

    // ================================================================ ⑥ 일치 위치 기록 한도 — 구분별(CP2 M-1)

    /// <summary>
    /// 정상 보관 패턴 일치를 기록 한도(정상 보관 64, 예전 공용 한도 256)보다 많이(300건) 낮은 주소에 심고, 카드데이터 표식 1건을
    /// 높은 주소(<c>MEM_TOP_DOWN</c>)에 심는다. 일치는 주소 순으로 기록되므로 한도를 같이 쓰던 예전 방식이면 카드데이터 위치가
    /// 빠졌다. 이제는 카드데이터 위치가 기록되고, 정상 보관 값은 한도까지만 기록되며 건수(300)는 그대로 세는지 본다.
    /// </summary>
    private static bool RunHitRecordLimitPerCategory()
    {
        const int retainedCopies = 300;
        const int stride = 32;
        int lowSize = 64 * 1024;
        IntPtr low = VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)lowSize), 0x3000 /*MEM_COMMIT|MEM_RESERVE*/, 0x04 /*PAGE_READWRITE*/);
        IntPtr high = VirtualAlloc(IntPtr.Zero, new UIntPtr(4096u), 0x3000 | 0x100000 /*MEM_TOP_DOWN*/, 0x04);
        if (low == IntPtr.Zero || high == IntPtr.Zero)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} ⑥ 시험 영역 할당 실패");
            if (low != IntPtr.Zero) VirtualFree(low, UIntPtr.Zero, 0x8000);
            if (high != IntPtr.Zero) VirtualFree(high, UIntPtr.Zero, 0x8000);
            return false;
        }

        byte[] mR = NewMaskedMarker(MarkerLength, Alphanumeric); // 정상 보관 값 표식(300번 반복)
        byte[] mK = NewMaskedMarker(MarkerLength, Alphanumeric); // 카드데이터 표식(높은 주소 1건)
        MaskedPatternSet? set = null;
        try
        {
            for (int c = 0; c < retainedCopies; c++)
            {
                for (int i = 0; i < MarkerLength; i++)
                    Marshal.WriteByte(low, c * stride + i, Unmask(mR[i]));
            }

            const int offK = 100;
            for (int i = 0; i < MarkerLength; i++)
                Marshal.WriteByte(high, offK + i, Unmask(mK[i]));

            ulong lowAddr = MemoryResidueScanner.ToAddress(low);
            ulong cardAddr = MemoryResidueScanner.ToAddress(high) + offK;

            set = MaskedPatternSet.Create(new[]
            {
                MaskedPatternSource.FromMasked("표식R(정상 보관 300건)", ResidueCategory.NormallyRetained, PatternEncodings.Ascii, mR),
                MaskedPatternSource.FromMasked("표식K(카드데이터 높은 주소)", ResidueCategory.CardData, PatternEncodings.Ascii, mK),
            });

            var options = new MemoryScanOptions();
            MemoryScanResult r = MemoryResidueScanner.Scan(set, options);
            r.WriteToLog($"{Tag} ⑥ 구분별 기록 한도", maxHitLines: 3);

            int retainedCount = r.CountFor(p => p.Category == ResidueCategory.NormallyRetained).Writable;
            int retainedRecorded = r.Hits.Count(h => h.Pattern.Category == ResidueCategory.NormallyRetained);
            bool cardRecorded = r.Hits.Any(h => h.Pattern.Category == ResidueCategory.CardData && h.Address == cardAddr);
            bool ok = r.Completed
                      & Check("⑥ 전제: 정상 보관 표식 주소 < 카드데이터 표식 주소", lowAddr < cardAddr)
                      & Check($"⑥ 정상 보관 일치 건수 {retainedCount}(기대 {retainedCopies}) — 한도와 무관하게 집계", retainedCount == retainedCopies)
                      & Check($"⑥ 정상 보관 위치 기록 {retainedRecorded}건 = 한도 {options.MaxNormallyRetainedHitRecords}, 초과 {r.NormallyRetainedHitsNotRecorded}건",
                          retainedRecorded == options.MaxNormallyRetainedHitRecords
                          && r.NormallyRetainedHitsNotRecorded == retainedCopies - options.MaxNormallyRetainedHitRecords)
                      & Check($"⑥ 높은 주소 카드데이터 위치 0x{cardAddr:X8} 기록됨, 카드데이터 한도 초과 {r.CardDataHitsNotRecorded}건(기대 0)",
                          cardRecorded && r.CardDataHitsNotRecorded == 0 && r.CardData.Writable == 1);
            FileLogger.Info(LogCategory.App, $"{Tag} ⑥ 구분별 기록 한도 → {Mark(ok)}");
            return ok;
        }
        finally
        {
            ZeroUnmanaged(low, lowSize);
            ZeroUnmanaged(high, 4096);
            VirtualFree(low, UIntPtr.Zero, 0x8000);
            VirtualFree(high, UIntPtr.Zero, 0x8000);
            set?.Clear();
            SecureClear.Clear(mR);
            SecureClear.Clear(mK);
        }
    }

    // ================================================================ ⑤ 관측 장치 단위

    private static bool RunObserverUnit()
    {
        bool ok = true;
        var observer = new MemoryResidueObserver();
        TransactionPatternGroupInfo? finishedInfo = null;
        observer.TransactionFinished += info => finishedInfo = info;

        // 0x3B 정상 레이아웃(무작위 값) — 카드번호는 리더기 형태 "BIN8 + **** + 3 + * + = + 뒤 구간".
        byte[] data = BuildCardRead(out int cardNumberLength, out GCHandle pinData);
        char[] pin = new char[100];
        GCHandle pinPin = GCHandle.Alloc(pin, GCHandleType.Pinned);
        MaskedPatternSet? set = null;
        try
        {
            FillRandom(pin, 0, 96, HexAlphabet);
            pin[96] = '0';
            pin[97] = '2';
            pin[98] = ' ';
            pin[99] = ' ';

            // 무시돼야 하는 입력 — 명령 코드가 다름 / 응답코드 07.
            observer.OnReaderResponse(0x3A, data);
            byte saved0 = data[0], saved1 = data[1];
            data[0] = (byte)'0';
            data[1] = (byte)'7';
            observer.OnReaderResponse(0x3B, data);
            data[0] = saved0;
            data[1] = saved1;
            bool ignored = observer.GetTransactionGroups().Count == 0;
            ok &= Check("⑤ 0x3A·응답코드 07 무시", ignored);

            observer.OnReaderResponse(0x3B, data);
            observer.OnPinField(pin);

            TransactionPatternGroupInfo g1 = observer.GetTransactionGroups().Single();
            ResidueObservation read = g1.Observations[0];
            ok &= Check("⑤ 0x3B 레이아웃 정상", read.LayoutValid);

            var byName = read.Fields.ToDictionary(f => f.FieldName);
            string[] unsearchable =
            {
                "응답코드", "거래구분", "키 버전", "FALLBACK 코드", "거래 금액", "카드번호 길이", "암호화 구분자", "WCC",
                "암호화데이터 길이", "EMV 인코딩 방식", "EMV 데이터 길이", "리더기 고유번호 암호화 구분자", "리더기 고유번호 길이",
            };
            string[] cardData =
            {
                "카드번호(전체 원문)", "카드번호(9번째 자리부터)", "암호화데이터", "리더기 암호화 정보", "TC3", "Pay-On 인증코드",
            };
            // 2026-11-13 P51-2b — TC·EMV 인코딩 데이터는 902614 #45·#53으로 전문 로그에 원문으로 남아 정상 보관 값.
            string[] retained = { "TC", "모듈 ID", "카드번호(앞 8자리)", "EMV 인코딩 데이터", "리더기 인증 식별번호", "리더기 고유번호" };
            ok &= Check("⑤ 필드 수(검색 불가 13 + 카드데이터 6 + 정상 보관 6 = 25)", read.Fields.Count == 25);
            ok &= Check("⑤ TC·EMV 정상 보관 사유 문구(#45·#53)",
                byName.TryGetValue("TC", out var tcField) && tcField.Note != null && tcField.Note.Contains("#45")
                && byName.TryGetValue("EMV 인코딩 데이터", out var emvField) && emvField.Note != null && emvField.Note.Contains("#53"));
            ok &= Check("⑤ 검색 불가 구분", unsearchable.All(n => byName.TryGetValue(n, out var f) && f.Category == ResidueCategory.Unsearchable && f.PatternCount == 0));
            ok &= Check("⑤ 카드데이터 구분·패턴 생성", cardData.All(n => byName.TryGetValue(n, out var f) && f.Category == ResidueCategory.CardData && f.PatternCount >= 1));
            ok &= Check("⑤ 정상 보관 구분·패턴 생성", retained.All(n => byName.TryGetValue(n, out var f) && f.Category == ResidueCategory.NormallyRetained && f.PatternCount >= 1));
            ok &= Check("⑤ 카드번호 앞 8자리 구간 길이 8", byName["카드번호(앞 8자리)"].FieldLength == 8);
            ok &= Check("⑤ 카드번호 9번째 자리부터 길이", byName["카드번호(9번째 자리부터)"].FieldLength == cardNumberLength - 8);
            ok &= Check("⑤ #51 관측", g1.Observations.Count == 2 && g1.Observations[1].LayoutValid
                                     && g1.Patterns.Count(p => p.Kind.StartsWith("902614 #51", StringComparison.Ordinal)) >= 1);

            // 2026-11-13 — 구간 선택이 필드 전체를 덮는 방식으로 바뀜(PRD §4.8.3). 필드마다 "만든 패턴 + 기준 미달로 건너뛴
            // 구간" = 덮는 구간 수(16자 이하 1, 그보다 길면 ceil(길이/16)) 인지, #51(96자)은 6개인지 확인한다.
            static int Coverage(int length) => length < MemoryResidueObserver.MinPatternLength ? 0
                : length <= MemoryResidueObserver.WindowLength ? 1
                : (length + MemoryResidueObserver.WindowLength - 1) / MemoryResidueObserver.WindowLength;
            string[] windowed = { "TC", "모듈 ID", "카드번호(9번째 자리부터)", "암호화데이터", "EMV 인코딩 데이터", "리더기 인증 식별번호",
                                  "리더기 고유번호", "리더기 암호화 정보", "TC3", "Pay-On 인증코드" };
            bool coverageOk = true;
            foreach (string n in windowed)
            {
                FieldObservation f = byName[n];
                int expected = Coverage(f.FieldLength);
                bool fieldOk = f.PatternCount + f.LowEntropySkipped == expected;
                coverageOk &= fieldOk;
                if (!fieldOk)
                    FileLogger.Error(LogCategory.App, $"{Tag} ★ ⑤ 덮는 구간 수 불일치: {n} 길이 {f.FieldLength} 패턴 {f.PatternCount}+제외 {f.LowEntropySkipped}, 기대 {expected}");
            }

            FieldObservation pinObs = g1.Observations[1].Fields[0];
            coverageOk &= pinObs.PatternCount + pinObs.LowEntropySkipped == 6;
            ok &= Check("⑤ 필드 전체 덮기(암호화데이터 120→8, EMV 300→19, 리더기 암호화 정보 20→2, Pay-On 32→2, 9번째 자리부터 29→2, #51 96→6 등)", coverageOk);
            FileLogger.Info(LogCategory.App,
                $"{Tag} ⑤ 패턴 원본 수 — 카드데이터 {g1.CardDataPatternCount}, 정상 보관 {g1.NormallyRetainedPatternCount}(인코딩 펼치기 전)");

            foreach (FieldObservation f in read.Fields)
            {
                FileLogger.Info(LogCategory.App,
                    $"{Tag} ⑤   {f.FieldName}: {CategoryName(f.Category)} · 길이 {f.FieldLength} · 패턴 {f.PatternCount} · 저엔트로피 제외 {f.LowEntropySkipped}" +
                    (f.Note != null ? " · " + f.Note : string.Empty));
            }

            set = observer.BuildScanSet();
            MemoryScanResult rPos = MemoryResidueScanner.Scan(set);
            rPos.WriteToLog($"{Tag} ⑤ 관측 양성");
            HitCounts cardAscii = rPos.CountFor(p => p.Category == ResidueCategory.CardData && p.Encoding == PatternEncodings.Ascii);
            HitCounts pinUtf16 = rPos.CountFor(p => p.Kind.StartsWith("902614 #51", StringComparison.Ordinal) && p.Encoding == PatternEncodings.Utf16Le);
            HitCounts retainedAscii = rPos.CountFor(p => p.Category == ResidueCategory.NormallyRetained && p.Encoding == PatternEncodings.Ascii);
            ok &= Check("⑤ 0x3B 카드데이터 원문 일치 ≥1", cardAscii.Writable >= 1);
            ok &= Check("⑤ #51 UTF-16LE 일치 ≥1", pinUtf16.Writable >= 1);
            ok &= Check("⑤ 정상 보관 원문 일치 ≥1", retainedAscii.Writable >= 1);

            SecureClear.Clear(data);
            SecureClear.Clear(pin);
            MemoryScanResult rNeg = MemoryResidueScanner.Scan(set);
            rNeg.WriteToLog($"{Tag} ⑤ 관측 음성");
            ok &= Check("⑤ 지운 뒤 카드데이터 0건", rNeg.CardData.Total == 0);
            ok &= Check("⑤ 지운 뒤 정상 보관 0건", rNeg.NormallyRetained.Total == 0);

            // 거래 묶음 — 종료 알림 후 다음 관측은 새 묶음.
            observer.OnTransactionFinished("902614");
            ok &= Check("⑤ 거래 종료 알림", finishedInfo != null && finishedInfo.Number == g1.Number && finishedInfo.Finished
                                         && finishedInfo.TelegramType == "902614" && finishedInfo.CardDataPatternCount == g1.CardDataPatternCount);

            // 깨진 레이아웃 ① 카드번호 길이가 남은 데이터보다 김 ② 길이 필드가 숫자가 아님 ③ 끝이 잘림 — 예외 없이 "패턴 없음".
            byte[] broken1 = BuildCardRead(out _, out GCHandle h1);
            broken1[2 + 1 + 2 + 6 + 10 + 1 + 18] = (byte)'9';
            broken1[2 + 1 + 2 + 6 + 10 + 1 + 18 + 1] = (byte)'9';
            byte[] broken2 = BuildCardRead(out _, out GCHandle h2);
            broken2[2 + 1 + 2 + 6 + 10 + 1 + 18] = (byte)'X';
            byte[] full = BuildCardRead(out _, out GCHandle h3);
            byte[] broken3 = new byte[full.Length - 1];
            Array.Copy(full, broken3, broken3.Length);
            SecureClear.Clear(full);
            int errorsBefore = observer.InternalErrorCount;
            observer.OnReaderResponse(0x3B, broken1);
            observer.OnReaderResponse(0x3B, broken2);
            observer.OnReaderResponse(0x3B, broken3);
            observer.OnReaderResponse(0x3B, new byte[] { (byte)'0', (byte)'0' });
            observer.OnPinField(new char[10]);
            SecureClear.Clear(broken1);
            SecureClear.Clear(broken2);
            SecureClear.Clear(broken3);
            h1.Free();
            h2.Free();
            h3.Free();

            TransactionPatternGroupInfo g2 = observer.GetTransactionGroups().Last();
            ok &= Check("⑤ 새 거래 묶음", g2.Number == g1.Number + 1 && observer.CurrentTransactionNumber == g2.Number);
            ok &= Check("⑤ 깨진 레이아웃 → 패턴 없음(예외 없음)",
                g2.Patterns.Count == 0 && g2.LayoutBrokenCount == 5 && g2.Observations.All(o => !o.LayoutValid)
                && observer.InternalErrorCount == errorsBefore);

            MaskedPatternSet setAfter = observer.BuildScanSet();
            ok &= Check("⑤ 이전 거래 패턴 유지(거래 번호 1)", setAfter.Count == set.Count && setAfter.Patterns.All(p => p.TransactionNumber == g1.Number));
            setAfter.Clear();

            observer.Reset();
            ok &= Check("⑤ Reset 후 묶음 0", observer.GetTransactionGroups().Count == 0);
            ok &= Check("⑤ MemoryResidueProbe.Observer 여전히 null", MemoryResidueProbe.Observer == null);
            FileLogger.Info(LogCategory.App, $"{Tag} ⑤ 관측 장치 → {Mark(ok)}");
            return ok;
        }
        finally
        {
            SecureClear.Clear(data);
            SecureClear.Clear(pin);
            pinData.Free();
            pinPin.Free();
            set?.Clear();
            observer.Reset();
        }
    }

    /// <summary>
    /// 무작위 0x3B(응답코드 00) 원본을 만든다 — <c>CardReadResponseParser</c> 순서·길이. 값은 RNG에서 바로 배열 자리에 쓴다.
    /// 배열은 값을 쓰기 전에 고정하며 해제는 호출자가 한다.
    /// 카드번호: 숫자 8 + <c>****</c> + 숫자 3 + <c>*</c> + <c>=</c> + 뒤 구간(무작위 20) = 37자.
    /// </summary>
    private static byte[] BuildCardRead(out int cardNumberLength, out GCHandle pinned)
    {
        const int encLen = 120, emvLen = 300, serialLen = 12;
        cardNumberLength = 16 + 1 + 20;
        int total = 2 + 1 + 2 + 6 + 10 + 1 + 18 + 2 + cardNumberLength + 3 + 1 + 3 + encLen + 1 + 4 + emvLen + 16 + 3 + 3 + serialLen + 20 + 6 + 32;
        byte[] d = new byte[total];
        pinned = GCHandle.Alloc(d, GCHandleType.Pinned); // 값을 쓰기 전에 고정(GC 사본이 음성 검사를 흔들지 않게)
        int p = 0;

        void Text(string s)
        {
            foreach (char c in s)
                d[p++] = (byte)c;
        }

        void Rand(int n, string alphabet)
        {
            FillRandom(d, p, n, alphabet);
            p += n;
        }

        void Num(int value, int digits)
        {
            for (int i = digits - 1; i >= 0; i--)
            {
                d[p + i] = (byte)('0' + value % 10);
                value /= 10;
            }

            p += digits;
        }

        Text("00");
        Text("I");
        Text("01");
        Rand(6, HexAlphabet);                 // TC
        Rand(10, Alphanumeric);               // 모듈 ID
        Text("0");                            // FALLBACK
        Text("000000000000001004");           // 금액
        Num(cardNumberLength, 2);
        Rand(8, "0123456789");                // BIN
        Text("****");
        Rand(3, "0123456789");
        Text("*");
        Text("=");
        Rand(20, Alphanumeric);               // 구분자 뒤
        Text("ENC");
        Text("1");                            // WCC
        Num(encLen, 3);
        Rand(encLen, HexAlphabet);
        Text("B");
        Num(emvLen, 4);
        Rand(emvLen, Alphanumeric);
        Rand(16, Alphanumeric);               // 리더기 인증 식별번호
        Text("NOE");
        Num(serialLen, 3);
        Rand(serialLen, Alphanumeric);
        Rand(20, Alphanumeric);               // 리더기 암호화 정보
        Rand(6, HexAlphabet);                 // TC3
        Rand(32, Alphanumeric);               // Pay-On
        if (p != total)
            throw new InvalidOperationException("시험 0x3B 길이 계산 오류");
        return d;
    }

    // ================================================================ 도우미

    private static bool Check(string name, bool ok)
    {
        if (ok)
            FileLogger.Info(LogCategory.App, $"{Tag} {name} — 통과");
        else
            FileLogger.Error(LogCategory.App, $"{Tag} ★ {name} — 실패");
        return ok;
    }

    private static string CategoryName(ResidueCategory c) => c switch
    {
        ResidueCategory.CardData => "카드데이터",
        ResidueCategory.NormallyRetained => "정상 보관",
        _ => "검색 불가",
    };

    /// <summary>패턴(종류+인코딩)의 쓰기 가능 영역 일치가 1건 이상이고, 기대 주소가 일치 목록에 있는지.</summary>
    private static bool Expect(MemoryScanResult r, string kind, PatternEncodings encoding, ulong expectedAddress, string caseName)
    {
        HitCounts c = r.CountFor(p => p.Kind == kind && p.Encoding == encoding);
        bool atAddress = r.Hits.Any(h => h.Pattern.Kind == kind && h.Pattern.Encoding == encoding && h.Address == expectedAddress);
        bool ok = c.Writable >= 1 && atAddress;
        FileLogger.Info(LogCategory.App,
            $"{Tag} {caseName}   {kind} {PatternInfo.EncodingName(encoding)}: [{c}] 기대 주소 0x{expectedAddress:X8} 일치={atAddress} → {Mark(ok)}");
        return ok;
    }

    /// <summary>패턴(종류+인코딩)이 정확히 1건, 기대 주소에서, 같은 표식의 다른 인코딩은 0건인지.</summary>
    private static bool ExpectExactlyOne(MemoryScanResult r, string kind, PatternEncodings encoding, ulong expectedAddress)
    {
        HitCounts c = r.CountFor(p => p.Kind == kind && p.Encoding == encoding);
        HitCounts others = r.CountFor(p => p.Kind == kind && p.Encoding != encoding);
        bool atAddress = r.Hits.Any(h => h.Pattern.Kind == kind && h.Pattern.Encoding == encoding && h.Address == expectedAddress);
        bool ok = c.Total == 1 && c.Writable == 1 && others.Total == 0 && atAddress;
        FileLogger.Info(LogCategory.App,
            $"{Tag} ③   {kind} {PatternInfo.EncodingName(encoding)}: [{c}] 다른 인코딩 {others.Total}건, 기대 주소 0x{expectedAddress:X8} 일치={atAddress} → {Mark(ok)}");
        return ok;
    }

    /// <summary>무작위 가린 표식 — 원문은 만들지 않는다(무작위 색인 → 글자 → 바로 가림).</summary>
    private static byte[] NewMaskedMarker(int length, string alphabet)
    {
        byte[] rnd = new byte[length];
        byte[] masked = new byte[length];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(rnd);
        for (int i = 0; i < length; i++)
            masked[i] = MemoryResidueMask.Mask((byte)alphabet[rnd[i] % alphabet.Length]);
        SecureClear.Clear(rnd);
        return masked;
    }

    private static void FillRandom(byte[] dst, int offset, int length, string alphabet)
    {
        byte[] rnd = new byte[length];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(rnd);
        for (int i = 0; i < length; i++)
            dst[offset + i] = (byte)alphabet[rnd[i] % alphabet.Length];
        SecureClear.Clear(rnd);
    }

    private static void FillRandom(char[] dst, int offset, int length, string alphabet)
    {
        byte[] rnd = new byte[length];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(rnd);
        for (int i = 0; i < length; i++)
            dst[offset + i] = alphabet[rnd[i] % alphabet.Length];
        SecureClear.Clear(rnd);
    }

    private static byte Unmask(byte masked) => (byte)(masked ^ MemoryResidueMask.Key);

    private static void ZeroUnmanaged(IntPtr p, int length)
    {
        for (int i = 0; i < length; i++)
            Marshal.WriteByte(p, i, 0);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);
}
