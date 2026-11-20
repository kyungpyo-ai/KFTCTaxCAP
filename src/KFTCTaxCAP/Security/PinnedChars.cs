using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KFTCTaxCAP.Security;

/// <summary>
/// 카드정보를 담는 <c>char[]</c>를 만들자마자 GC 힙에 고정(pinned)해 두는 도우미(2026-11-19 P51 후속 B-1).
///
/// <b>왜 필요한가</b>: .NET GC는 압축(compaction) 때 살아 있는 배열을 다른 주소로 <b>복사</b>해 옮기고, 옛 주소의
/// 내용은 지우지 않는다(새 할당으로 덮일 때까지 그대로 남는다). 그래서 거래 중에 GC가 한 번 돌면
/// <see cref="SecureClear.Clear(char[])"/>는 옮겨진 새 배열만 지우고 옛 자리의 카드번호·암호화 데이터는 남는다.
/// 2026-11-19 실거래 메모리 검사(800000 회차 #3)에서 거래 종료 직후 UTF-16LE 카드데이터 15건이 남았다가
/// 30초 뒤 사라진 것이 이 경우로 보였다. 고정된 배열은 GC가 옮기지 않으므로 지운 자리가 유일한 사본이다.
///
/// <b>근거</b>: .NET 5+의 <c>GC.AllocateArray(pinned: true)</c>(POH)가 같은 목적의 정석이지만 net48에는 없다 —
/// net48에서는 만든 직후 <see cref="GCHandleType.Pinned"/> 핸들로 고정하는 것이 같은 효과를 내는 방법이다.
/// 데이터를 쓰기 전에 고정하므로, 고정 전 이동이 있어도 그때 배열은 0뿐이다.
///
/// <b>수명 규칙</b>: 반드시 <see cref="Dispose"/>(내용을 지운 뒤 고정 해제)로 끝낸다. 고정 객체가 오래 남으면
/// GC 압축을 방해하므로 거래 1건 수명보다 길게 두지 않는다.
/// </summary>
internal sealed class PinnedChars : IDisposable
{
    private readonly List<GCHandle> _handles = new List<GCHandle>(24);
    private readonly List<char[]> _arrays = new List<char[]>(24);
    private bool _disposed;

    /// <summary>고정된 새 배열을 만든다. 길이 0이면 고정 없이 빈 배열을 돌려준다.</summary>
    internal char[] Allocate(int length)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(PinnedChars));
        if (length == 0)
            return Array.Empty<char>();

        var chars = new char[length];
        _handles.Add(GCHandle.Alloc(chars, GCHandleType.Pinned));
        _arrays.Add(chars);
        return chars;
    }

    /// <summary>이 묶음이 만든 배열을 전부 덮어쓴 뒤 고정을 푼다. 여러 번 불러도 무해하다.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (char[] chars in _arrays)
            SecureClear.Clear(chars);
        foreach (GCHandle handle in _handles)
        {
            if (handle.IsAllocated)
                handle.Free();
        }
        _arrays.Clear();
        _handles.Clear();
    }
}
