using System;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// RTMS API 프로그램 버전 변환(docs/app_update/PRD.md §2). API는 숫자 4자리(<c>"0101"</c>), 앱·화면은 주.부.수정
/// 세 자리(<c>1.0.1</c>)다. 앱 → API는 <c>주×100 + 부×10 + 수정</c>을 4자리로 0 채움, API → 화면은 앞 2자리 = 주,
/// 3번째 = 부, 4번째 = 수정. 주 0~99, 부·수정 0~9 밖의 버전은 만들지 않는다(§2 제약).
///
/// <para>버전 변환은 이 타입 한 곳에만 둔다(PRD §8). 이 폴더는 Services를 참조하지 않으므로 앱 버전 문자열
/// (<c>AppVersionInfo.AppVersion</c>)은 호출자가 넘겨 <see cref="TryFromAppVersion"/>로 바꾼다.</para>
/// </summary>
internal readonly struct RtmsVersion : IEquatable<RtmsVersion>, IComparable<RtmsVersion>
{
    internal const int MaxMajor = 99;
    internal const int MaxMinor = 9;
    internal const int MaxPatch = 9;

    internal RtmsVersion(int major, int minor, int patch)
    {
        if (!IsInRange(major, minor, patch))
            throw new ArgumentOutOfRangeException(nameof(major),
                $"RTMS 버전 범위 밖: {major}.{minor}.{patch} (주 0~{MaxMajor}, 부·수정 0~9)");
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    internal int Major { get; }
    internal int Minor { get; }
    internal int Patch { get; }

    /// <summary>API 4자리 코드(예: <c>"0101"</c>).</summary>
    internal string ToCode() => ToCode(Major, Minor, Patch);

    /// <summary>화면 표기 <c>x.y.z</c>(예: <c>1.0.1</c>).</summary>
    internal string ToDisplay() => $"{Major}.{Minor}.{Patch}";

    public override string ToString() => ToDisplay();

    /// <summary>주·부·수정 → 4자리 코드. 범위 밖이면 <see cref="ArgumentOutOfRangeException"/>.</summary>
    internal static string ToCode(int major, int minor, int patch)
    {
        if (!IsInRange(major, minor, patch))
            throw new ArgumentOutOfRangeException(nameof(major),
                $"RTMS 버전 범위 밖: {major}.{minor}.{patch} (주 0~{MaxMajor}, 부·수정 0~9)");
        return (major * 100 + minor * 10 + patch).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>4자리 코드 → 버전. 정확히 ASCII 숫자 4자리만 받는다(공백·부호·전각 숫자 거부).</summary>
    internal static bool TryParseCode(string? code, out RtmsVersion version)
    {
        version = default;
        if (code is null || code.Length != 4)
            return false;
        for (int i = 0; i < 4; i++)
        {
            if (!IsAsciiDigit(code[i]))
                return false;
        }

        int major = (code[0] - '0') * 10 + (code[1] - '0');
        version = new RtmsVersion(major, code[2] - '0', code[3] - '0');
        return true;
    }

    /// <summary>
    /// 화면 표기 <c>x.y.z</c> → 버전. 앞뒤 공백은 허용, 주는 ASCII 숫자 1~2자리(0~99), 부·수정은 1자리(0~9).
    /// 그 밖(<c>1.10.0</c>, <c>1.0</c>, <c>100.0.0</c>, <c>a.b.c</c>, 가운데 공백 등)은 거부한다.
    /// </summary>
    internal static bool TryParseDisplay(string? text, out RtmsVersion version)
    {
        version = default;
        if (text is null)
            return false;

        string[] pieces = text.Trim().Split('.');
        if (pieces.Length != 3)
            return false;
        if (!TryParseDigits(pieces[0], 2, out int major)
            || !TryParseDigits(pieces[1], 1, out int minor)
            || !TryParseDigits(pieces[2], 1, out int patch))
            return false;

        version = new RtmsVersion(major, minor, patch);
        return true;
    }

    /// <summary>
    /// 앱 버전 문자열(<c>AppVersionInfo.AppVersion</c>, 예: <c>1.0.1</c>) → 버전. 앱 → API 변환의 유일한 진입점이다
    /// (호출자는 <c>version.ToCode()</c>로 <c>prog_ver_code</c>를 얻는다). 범위 밖이면 false — 빌드 시 검증은 PRD §9 #1.
    /// </summary>
    internal static bool TryFromAppVersion(string? appVersion, out RtmsVersion version) =>
        TryParseDisplay(appVersion, out version);

    public bool Equals(RtmsVersion other) => Major == other.Major && Minor == other.Minor && Patch == other.Patch;

    public override bool Equals(object? obj) => obj is RtmsVersion other && Equals(other);

    public override int GetHashCode() => Major * 100 + Minor * 10 + Patch;

    public int CompareTo(RtmsVersion other) => GetHashCode().CompareTo(other.GetHashCode());

    public static bool operator ==(RtmsVersion left, RtmsVersion right) => left.Equals(right);
    public static bool operator !=(RtmsVersion left, RtmsVersion right) => !left.Equals(right);
    public static bool operator <(RtmsVersion left, RtmsVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(RtmsVersion left, RtmsVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(RtmsVersion left, RtmsVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(RtmsVersion left, RtmsVersion right) => left.CompareTo(right) >= 0;

    private static bool IsInRange(int major, int minor, int patch) =>
        major >= 0 && major <= MaxMajor && minor >= 0 && minor <= MaxMinor && patch >= 0 && patch <= MaxPatch;

    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    private static bool TryParseDigits(string piece, int maxDigits, out int value)
    {
        value = 0;
        if (piece.Length == 0 || piece.Length > maxDigits)
            return false;
        foreach (char c in piece)
        {
            if (!IsAsciiDigit(c))
                return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }
}
