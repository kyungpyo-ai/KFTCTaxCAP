using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe 실행 인자(실행계획서 Phase 47 계약 C2).
/// <code>
/// KFTCTaxCAP.Updater.exe --setup "&lt;설치 파일 전체 경로&gt;" --app "&lt;{app}\KFTCTaxCAP.exe 전체 경로&gt;" --pid &lt;앱 PID&gt;
///                        --mode normal|tray --target &lt;4자리&gt; --ready &lt;이벤트 이름&gt;
/// </code>
/// 여섯 인자 모두 필수다. 하나라도 틀리면 아무것도 설치·실행하지 않는다(계약 C2·C3 — 재실행할 앱 경로를 믿을 수 없음).
/// <para>Phase 49 선택 인자(계약 C12 — 없으면 Phase 47 동작 그대로): <c>--current &lt;4자리&gt;</c>(현재(옛) 버전 — 부제 "Ver 1.0.3 → Ver 1.0.4"용,
/// 없으면 부제에서 현재 쪽 생략), <c>--compact</c>(값 없는 플래그 — 앱이 컴팩트 리소스로 떠 있었음, 맑은 고딕 + 컴팩트 수치).
/// 선택 인자도 값이 틀리면(4자리가 아님·두 번 옴) 다른 인자와 같이 인자 오류로 본다 — 같은 버전의 앱만 이 exe를 띄우므로(앱 자기 설치 폴더 사본)
/// 틀린 값은 앱 쪽 결함이고, 앱은 준비됨을 받지 못해 업데이트를 취소한다(D5).</para>
/// <para>새 앱 준비됨 이벤트 이름은 인자로 받지 않는다 — 이 exe가 자기 PID로 정해(<c>Local\KFTCTaxCAP_AppReady_&lt;이 exe PID&gt;</c>) 새 앱에 환경 변수로 넘긴다(계약 C13, <see cref="UpdaterFlow"/>).</para>
/// </summary>
internal sealed class UpdaterArguments
{
    public string SetupPath { get; private set; } = "";
    public string AppPath { get; private set; } = "";
    public int AppPid { get; private set; }
    /// <summary>true면 앱을 <c>--tray</c>로 다시 띄운다(<c>--mode tray</c>).</summary>
    public bool TrayMode { get; private set; }
    /// <summary>목표 버전 4자리(예: <c>0102</c>). <c>INSTALL_RESULT</c>·설치 로그 파일 이름에 쓴다.</summary>
    public string Target { get; private set; } = "";
    public string ReadyEventName { get; private set; } = "";
    /// <summary>현재(옛) 버전 4자리(<c>--current</c>). 없으면 null(계약 C12).</summary>
    public string? Current { get; private set; }
    /// <summary>앱이 컴팩트 리소스로 떠 있었음(<c>--compact</c>, D25).</summary>
    public bool Compact { get; private set; }

    private static readonly Regex TargetPattern = new Regex(@"^[0-9]{4}$", RegexOptions.CultureInvariant);

    private static readonly string[] RequiredNames = { "--setup", "--app", "--pid", "--mode", "--target", "--ready" };

    /// <summary>값을 받는 선택 인자(계약 C12).</summary>
    private const string CurrentName = "--current";

    /// <summary>값 없는 선택 플래그(계약 C12).</summary>
    private const string CompactName = "--compact";

    /// <summary>인자를 검사한다. 실패하면 <paramref name="error"/>에 사유(로그용)를 담고 null.</summary>
    public static UpdaterArguments? TryParse(string[] args, out string error)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        bool compact = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name == CompactName)
            {
                if (compact)
                {
                    error = $"인자가 두 번 왔습니다: {name}";
                    return null;
                }
                compact = true;
                continue;
            }
            if (Array.IndexOf(RequiredNames, name) < 0 && name != CurrentName)
            {
                error = $"알 수 없는 인자: {name}";
                return null;
            }
            if (values.ContainsKey(name))
            {
                error = $"인자가 두 번 왔습니다: {name}";
                return null;
            }
            if (i + 1 >= args.Length)
            {
                error = $"인자 값이 없습니다: {name}";
                return null;
            }
            values[name] = args[++i];
        }

        foreach (string name in RequiredNames)
        {
            if (!values.TryGetValue(name, out string? v) || string.IsNullOrWhiteSpace(v))
            {
                error = $"필수 인자가 없습니다: {name}";
                return null;
            }
        }

        var result = new UpdaterArguments();

        // 설치 파일 — 전체 경로여야 한다. 파일이 실제로 있는지는 여기서 보지 않는다(없으면 3단계 START_FAILED로 기록하고
        // 앱은 그대로 다시 띄운다 — 앱 경로가 멀쩡한 이상 재실행은 해야 하므로).
        if (!IsFullPath(values["--setup"]))
        {
            error = $"--setup이 전체 경로가 아닙니다: {values["--setup"]}";
            return null;
        }
        result.SetupPath = values["--setup"];

        // 재실행할 앱 — 전체 경로이고 지금 파일이 있어야 한다(설치 전이므로 이전 버전 exe가 있어야 정상).
        if (!IsFullPath(values["--app"]))
        {
            error = $"--app이 전체 경로가 아닙니다: {values["--app"]}";
            return null;
        }
        if (!File.Exists(values["--app"]))
        {
            error = $"--app 파일이 없습니다: {values["--app"]}";
            return null;
        }
        result.AppPath = values["--app"];

        if (!int.TryParse(values["--pid"], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int pid) || pid <= 0)
        {
            error = $"--pid가 양의 정수가 아닙니다: {values["--pid"]}";
            return null;
        }
        result.AppPid = pid;

        switch (values["--mode"])
        {
            case "normal": result.TrayMode = false; break;
            case "tray": result.TrayMode = true; break;
            default:
                error = $"--mode는 normal 또는 tray여야 합니다: {values["--mode"]}";
                return null;
        }

        if (!TargetPattern.IsMatch(values["--target"]))
        {
            error = $"--target이 숫자 4자리가 아닙니다: {values["--target"]}";
            return null;
        }
        result.Target = values["--target"];

        result.ReadyEventName = values["--ready"];

        if (values.TryGetValue(CurrentName, out string? current))
        {
            if (!TargetPattern.IsMatch(current))
            {
                error = $"--current가 숫자 4자리가 아닙니다: {current}";
                return null;
            }
            result.Current = current;
        }
        result.Compact = compact;

        error = "";
        return result;
    }

    /// <summary>드라이브 문자 또는 UNC로 시작하는 전체 경로인지. <c>Path.IsPathRooted</c>는 <c>\x</c>도 참이라 따로 본다.</summary>
    private static bool IsFullPath(string path)
    {
        try
        {
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            if (!Path.IsPathRooted(path)) return false;
            string root = Path.GetPathRoot(path) ?? "";
            return root.Length >= 3 || root.StartsWith(@"\\", StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>로그용 한 줄 요약.</summary>
    public override string ToString() =>
        $"setup=\"{SetupPath}\" app=\"{AppPath}\" pid={AppPid} mode={(TrayMode ? "tray" : "normal")} target={Target} ready={ReadyEventName}"
        + $" current={Current ?? "(없음)"} compact={(Compact ? "예" : "아니요")}";
}
