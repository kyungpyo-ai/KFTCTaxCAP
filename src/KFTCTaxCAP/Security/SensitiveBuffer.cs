using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Security;

/// <summary>
/// 카드정보·PIN·키 자재가 지나가는 배열을 <b>만들 때부터 고정</b>하고, <see cref="SecureClear"/>로 지울 때 고정을 푸는
/// 도우미(2026-11-20 P51 후속 독립 검증 L-3 — B-1 <see cref="PinnedChars"/>를 거래 경로의 나머지 버퍼로 넓힌 것).
///
/// <b>왜</b>: GC 압축은 살아 있는 배열을 새 주소로 복사하고 옛 주소를 지우지 않는다(<see cref="PinnedChars"/> 참고). 그래서
/// 지우기 전에 GC가 한 번 돌면 <see cref="SecureClear"/>는 새 사본만 지운다. 고정된 배열은 옮겨지지 않으므로 지운 자리가
/// 유일한 사본이다. net48에는 POH(<c>GC.AllocateArray(pinned: true)</c>)가 없어 만든 직후 <see cref="GCHandleType.Pinned"/>로 고정한다.
///
/// <b>수명 규칙</b>: 이 클래스로 만든 배열(또는 <see cref="Pin"/>한 배열)은 <see cref="SecureClear"/>의 <c>Clear</c>가 덮어쓴 뒤
/// <see cref="Release"/>로 고정을 푼다 — 호출부는 지금까지처럼 지우기만 하면 된다. 지운 뒤 다시 쓰는 배열(키패드 버퍼처럼
/// 재사용하는 것)에는 쓰지 않는다. 지우지 않고 버리는 경로가 있으면 고정이 남으므로, 거래 끝에 <see cref="OutstandingCount"/>를
/// 로그로 확인한다(<c>TransactionQueue</c>). 고정이 <see cref="MaxOutstanding"/>개를 넘으면 더 고정하지 않고 일반 배열로 만든다
/// (잘못된 경로 하나가 힙 단편화로 번지지 않게 — 경고는 한 번만 남긴다).
/// </summary>
internal static class SensitiveBuffer
{
    /// <summary>동시에 유지할 고정 배열 상한. 거래 1건은 수십 개 수준이라 이 값에 닿으면 지우지 않고 버린 경로가 있다는 뜻이다.</summary>
    internal const int MaxOutstanding = 512;

    private static readonly object Gate = new object();
    private static readonly Dictionary<object, GCHandle> Pins = new Dictionary<object, GCHandle>(64, ReferenceComparer.Instance);
    private static int _limitWarned;

    /// <summary>지금 고정돼 있는(아직 지워지지 않은) 배열 수 — 거래 끝 점검·하네스용.</summary>
    internal static int OutstandingCount
    {
        get
        {
            lock (Gate)
                return Pins.Count;
        }
    }

    /// <summary>상한에 닿아 고정하지 못한 적이 있으면 true(한 번 세워지면 유지 — 진단용).</summary>
    internal static bool LimitReached => Volatile.Read(ref _limitWarned) != 0;

    /// <summary>고정된 새 <c>byte[]</c>. 길이 0이면 고정 없이 빈 배열.</summary>
    internal static byte[] NewBytes(int length)
    {
        if (length == 0)
            return Array.Empty<byte>();
        var bytes = new byte[length];
        Pin(bytes);
        return bytes;
    }

    /// <summary>고정된 새 <c>char[]</c>. 길이 0이면 고정 없이 빈 배열.</summary>
    internal static char[] NewChars(int length)
    {
        if (length == 0)
            return Array.Empty<char>();
        var chars = new char[length];
        Pin(chars);
        return chars;
    }

    /// <summary>
    /// 이미 있는 배열을 고정한다 — 민감한 값을 <b>쓰기 직전</b>에 부른다(그 전에 옮겨진 사본에는 민감한 값이 없다).
    /// 이미 고정돼 있으면 아무것도 하지 않는다.
    /// </summary>
    internal static void Pin(Array array)
    {
        if (array is null || array.Length == 0)
            return;
        bool firstLimitHit = false;
        lock (Gate)
        {
            if (Pins.ContainsKey(array))
                return;
            if (Pins.Count >= MaxOutstanding)
                firstLimitHit = Interlocked.Exchange(ref _limitWarned, 1) == 0;
            else
                Pins.Add(array, GCHandle.Alloc(array, GCHandleType.Pinned));
        }

        if (firstLimitHit)
        {
            FileLogger.Warn(
                $"[SensitiveBuffer] 고정 배열이 {MaxOutstanding}개에 닿음 — 지우지 않고 버린 경로가 있다. 이후 민감 버퍼는 고정 없이 만든다");
        }
    }

    /// <summary>이 배열이 이 클래스로 고정돼 있는지.</summary>
    internal static bool IsPinned(Array? array)
    {
        if (array is null || array.Length == 0)
            return false;
        lock (Gate)
            return Pins.ContainsKey(array);
    }

    /// <summary>고정을 푼다. 고정되지 않은 배열이면 아무것도 하지 않는다. <see cref="SecureClear"/>가 덮어쓴 뒤 부른다.</summary>
    internal static void Release(Array? array)
    {
        if (array is null || array.Length == 0)
            return;
        lock (Gate)
        {
            if (Pins.TryGetValue(array, out GCHandle handle))
            {
                Pins.Remove(array);
                if (handle.IsAllocated)
                    handle.Free();
            }
        }
    }

    /// <summary>배열 내용과 무관하게 참조로만 비교한다(배열은 값 비교를 하지 않지만 의도를 분명히 한다).</summary>
    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        internal static readonly ReferenceComparer Instance = new ReferenceComparer();

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
