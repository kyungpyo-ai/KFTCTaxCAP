using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Services.Payment;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// 2026-11-17 P51-5 전 누수 측정(개발/진단용, 최종 산출물 아님) — <c>--leak-test &lt;501008|800000|902614&gt; [횟수]</c>.
/// 실제 앱과 같은 배선(실제 리더기·실제 결제 알림창·실제 VAN)으로 자기 8002 포트에 같은 전문을 반복해 보내고, 5회마다
/// 강제 GC 뒤 관리 힙·전용 메모리·핸들·GDI/USER 객체·스레드 수를 기록해 거래마다 계속 늘어나는지 본다.
/// <list type="bullet">
/// <item>요청은 결제창과 같은 테스트값 생성기(<see cref="RealisticTestValueGenerator"/>)로 채우고, 902614 <c>#42</c>/<c>#36</c>은
///   가맹점 설정값, <c>#8</c>/<c>#9</c>는 매번 새 값(VAN은 같은 <c>#9</c>를 중복으로 본다).</item>
/// <item>카드 리딩 전문(800000·902614)은 사용자가 IC 카드를 꽂아 둔 상태를 전제로 한다.</item>
/// <item>902614는 <see cref="WrapForAutoPin"/>이 알림창을 감싸 PIN 화면 진입 1초 뒤 알림창의 실제 숫자 버튼 4개를 UI 자동화 피어로
///   누른다(사람 클릭과 같은 Click·Command — 키패드·PIN 버퍼·4자리 완성 경로 포함). 테스트 카드·테스트 서버 전제(2026-11-17 사용자 확인).</item>
/// </list>
/// 배포 빌드(<c>KFTC_DISTRIBUTION</c>)는 실행 인자를 버리므로 이 경로를 타지 않는다.
/// </summary>
internal static class LeakTestHarness
{
    internal const string Tag = "[leak-test]";

    private const int Port = 8002;
    private const int WarmupIterations = 2;
    private const int SnapshotEvery = 5;
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(330);
    private static readonly TimeSpan SettleAfterResponse = TimeSpan.FromSeconds(2);

    /// <summary>장기 실행에서 세트 안 전문 사이 텀(2026-11-17 사용자 확정 5초 — 세트 사이는 60초).</summary>
    private static readonly TimeSpan SoakGapInSet = TimeSpan.FromSeconds(5);

    /// <summary>902614 반복용 — PIN 화면 진입 시 키패드 버튼을 자동으로 눌러 테스트 PIN을 넣는 알림창 데코레이터.</summary>
    internal static IPaymentNoticePresenter WrapForAutoPin(IPaymentNoticePresenter inner) => new AutoPinPresenter(inner);

    /// <summary>
    /// 장기 실행(soak, 2026-11-17 사용자 요청) — <c>--leak-test soak &lt;세트 간격초&gt; [시간]</c>. 실제 키오스크 흐름처럼 501008 → 800000 →
    /// 902614(키패드 자동 PIN)를 한 세트로 보내고(전문 사이 5초 텀), 세트 시작 기준 간격마다 다음 세트를 보낸다(사용자 확정:
    /// 세트 사이 60초). 자정 넘김 시 무결성 재검사·로그 파일 교체·90일 정리도 실제로 돈다. 30분마다·20세트마다 강제 GC 뒤 측정을 남기고,
    /// 끝나면 첫 측정 대비 변화를 한 줄로 남긴다.
    /// </summary>
    internal static void RunSoak(TimeSpan interval, TimeSpan duration)
    {
        try
        {
            Thread.Sleep(1500);
            string[] cycle = { "501008", "800000", "902614" };
            var schemas = new Dictionary<string, PosTelegramSchema>();
            foreach (string t in cycle)
            {
                if (!PosSchemaRegistry.TryResolve(t, out PosTelegramSchema? s) || s is null)
                {
                    FileLogger.Error($"{Tag}[soak] 스키마 없음: {t}");
                    return;
                }
                schemas[t] = s;
            }

            string kioskId = new ShopSettingsService().Load().KioskId;
            DateTime startedAt = DateTime.Now;
            DateTime endAt = startedAt + duration;
            FileLogger.Info($"{Tag}[soak] 시작 — 세트({string.Join("→", cycle)}, 전문 사이 {SoakGapInSet.TotalSeconds:F0}초), 세트 간격 {interval.TotalSeconds:F0}초, {duration.TotalHours:F1}시간(종료 예정 {endAt:yyyy-MM-dd HH:mm}), 30분·20세트마다 측정");

            var random = new Random();
            long serialBase = (DateTime.Now.Ticks / TimeSpan.TicksPerSecond) % 90_000_000;
            var codes = new Dictionary<string, int>();
            int sent = 0, sets = 0, failures = 0;
            Snapshot? first = null;
            Snapshot last = default;
            DateTime nextTimedSnapshot = startedAt.AddMinutes(30);

            while (DateTime.Now < endAt)
            {
                DateTime setStart = DateTime.Now;
                sets++;
                foreach (string type in cycle)
                {
                    string code = SendOne(schemas[type], type, kioskId, random, serialBase + sent, out long elapsedMs);
                    sent++;
                    if (code.Length == 0)
                        failures++;
                    string key = type + ":" + (code.Length == 0 ? "(무응답)" : code);
                    codes[key] = (codes.TryGetValue(key, out int c) ? c : 0) + 1;
                    FileLogger.Info($"{Tag}[soak] 세트 {sets} #{sent} {type} 응답코드={(code.Length == 0 ? "(무응답)" : code)}, {elapsedMs}ms");
                    Thread.Sleep(SoakGapInSet); // 세트 안 전문 사이 텀(사용자 확정 5초 — 알림창 닫힘·정리 0x60 대기 포함)
                }

                bool timed = DateTime.Now >= nextTimedSnapshot;
                if (sets == 1 || sets % 20 == 0 || timed)
                {
                    last = Snapshot.Take();
                    first ??= last;
                    if (timed)
                        nextTimedSnapshot = nextTimedSnapshot.AddMinutes(30);
                    FileLogger.Info($"{Tag}[soak][측정] {sets}세트·{sent}건 후(경과 {(DateTime.Now - startedAt).TotalHours:F2}시간) — {last}");
                }

                TimeSpan wait = interval - (DateTime.Now - setStart);
                if (wait > TimeSpan.Zero)
                    Thread.Sleep(wait);
            }

            last = Snapshot.Take();
            Snapshot f = first ?? last;
            FileLogger.Info(
                $"{Tag}[soak] 완료 — {sets}세트·{sent}건, 무응답 {failures}건, 응답 분포 [{string.Join(", ", FormatCodes(codes))}] | 첫 측정→끝 변화: " +
                $"관리 힙 {Signed((last.ManagedBytes - f.ManagedBytes) / 1024)}KB, 전용 메모리 {Signed((last.PrivateBytes - f.PrivateBytes) / 1024)}KB, " +
                $"핸들 {Signed(last.Handles - f.Handles)}, GDI {Signed(last.Gdi - f.Gdi)}, USER {Signed(last.User - f.User)}, 스레드 {Signed(last.Threads - f.Threads)} — 끝 {last}");
        }
        catch (Exception ex)
        {
            FileLogger.Error($"{Tag}[soak] 하네스 예외로 중단: {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static void Run(string transactionType, int count)
    {
        try
        {
            Thread.Sleep(1500); // 소켓 서버 리스닝 시작 대기
            if (!PosSchemaRegistry.TryResolve(transactionType, out PosTelegramSchema? schema) || schema is null
                || !RealisticTestValueGenerator.IsSupported(transactionType))
            {
                FileLogger.Error($"{Tag} 지원하지 않는 거래구분: {transactionType} — 501008|800000|902614");
                return;
            }

            string kioskId = new ShopSettingsService().Load().KioskId;
            FileLogger.Info($"{Tag} 시작 — {transactionType} {count}회(예열 {WarmupIterations}회 별도), {SnapshotEvery}회마다 강제 GC 뒤 측정");

            var random = new Random();
            long serialBase = (DateTime.Now.Ticks / TimeSpan.TicksPerSecond) % 90_000_000;
            var snapshots = new List<(int Iteration, Snapshot Value)>();
            var codes = new Dictionary<string, int>();
            int failures = 0;

            for (int i = -WarmupIterations + 1; i <= count; i++)
            {
                string code = SendOne(schema, transactionType, kioskId, random, serialBase + i + WarmupIterations, out long elapsedMs);
                if (code.Length == 0)
                    failures++;
                codes[code.Length == 0 ? "(무응답)" : code] = (codes.TryGetValue(code.Length == 0 ? "(무응답)" : code, out int c) ? c : 0) + 1;
                FileLogger.Info($"{Tag} {(i <= 0 ? "예열" : "회차")} {(i <= 0 ? i + WarmupIterations : i)}/{(i <= 0 ? WarmupIterations : count)} — 응답코드={(code.Length == 0 ? "(무응답)" : code)}, {elapsedMs}ms");
                Thread.Sleep(SettleAfterResponse); // 알림창 닫힘·정리 0x60 대기

                if (i == 0 || (i > 0 && i % SnapshotEvery == 0))
                {
                    Snapshot s = Snapshot.Take();
                    snapshots.Add((i, s));
                    FileLogger.Info($"{Tag}[측정] {i}회 후 — {s}");
                }
            }

            if (snapshots.Count >= 2)
            {
                Snapshot first = snapshots[0].Value;
                Snapshot last = snapshots[snapshots.Count - 1].Value;
                FileLogger.Info(
                    $"{Tag} 완료 — {transactionType} {count}회, 무응답 {failures}건, 응답코드 분포 [{string.Join(", ", FormatCodes(codes))}] | " +
                    $"0회→{snapshots[snapshots.Count - 1].Iteration}회 변화: 관리 힙 {Signed((last.ManagedBytes - first.ManagedBytes) / 1024)}KB, " +
                    $"전용 메모리 {Signed((last.PrivateBytes - first.PrivateBytes) / 1024)}KB, 핸들 {Signed(last.Handles - first.Handles)}, " +
                    $"GDI {Signed(last.Gdi - first.Gdi)}, USER {Signed(last.User - first.User)}, 스레드 {Signed(last.Threads - first.Threads)} " +
                    "(판정은 [측정] 줄 추이가 계속 늘어나는지로 사람이 한다 — GC·풀 변동은 정상)");
            }
            else
            {
                FileLogger.Info($"{Tag} 완료 — 측정 지점 부족(횟수 {count})");
            }
        }
        catch (Exception ex)
        {
            FileLogger.Error($"{Tag} 하네스 예외로 중단: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static IEnumerable<string> FormatCodes(Dictionary<string, int> codes)
    {
        foreach (KeyValuePair<string, int> kv in codes)
            yield return $"{kv.Key}={kv.Value}";
    }

    private static string Signed(long v) => v >= 0 ? "+" + v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);

    private static string SendOne(PosTelegramSchema schema, string transactionType, string kioskId, Random random, long serial, out long elapsedMs)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            DateTime now = DateTime.Now;
            PosTelegram telegram = RealisticTestValueGenerator.GenerateRequest(schema, random, now);
            telegram.Write(4, transactionType);
            telegram.Write(8, now.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture));
            telegram.Write(9, "0EC0" + (serial % 100_000_000).ToString("D8", CultureInfo.InvariantCulture));
            if (transactionType == "902614" && !string.IsNullOrEmpty(kioskId))
            {
                telegram.Write(42, kioskId);
                telegram.Write(36, ShopSettings.KioskTaxOfficeBusinessNumber(kioskId));
            }

            byte[] frame = PosMessageFramer.BuildFrame(telegram.ToBody());
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, Port);
            using NetworkStream stream = client.GetStream();
            stream.Write(frame, 0, frame.Length);
            stream.ReadTimeout = (int)ResponseTimeout.TotalMilliseconds;

            var framer = new PosMessageFramer();
            var buffer = new byte[4096];
            while (true)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    return string.Empty;
                var chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                IReadOnlyList<byte[]> frames = framer.Append(chunk);
                if (frames.Count > 0)
                {
                    byte[] body = frames[0];
                    // 공통부 #7 응답코드(AN3) — 3전문 공통 POSITION. 전문 길이가 스키마와 달라도(E4x 등) 앞부분은 공통부라 읽을 수 있다.
                    return PosTelegram.FromBytes(schema, body.Length == schema.TotalLength ? body : Pad(body, schema.TotalLength)).Read(7);
                }
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"{Tag} 요청 실패: {ex.GetType().Name}: {ex.Message}");
            return string.Empty;
        }
        finally
        {
            elapsedMs = stopwatch.ElapsedMilliseconds;
        }
    }

    private static byte[] Pad(byte[] body, int length)
    {
        var padded = new byte[length];
        for (int i = 0; i < length; i++)
            padded[i] = i < body.Length ? body[i] : (byte)' ';
        return padded;
    }

    private readonly struct Snapshot
    {
        internal long ManagedBytes { get; }
        internal long PrivateBytes { get; }
        internal int Handles { get; }
        internal int Gdi { get; }
        internal int User { get; }
        internal int Threads { get; }

        private Snapshot(long managed, long priv, int handles, int gdi, int user, int threads)
        {
            ManagedBytes = managed;
            PrivateBytes = priv;
            Handles = handles;
            Gdi = gdi;
            User = user;
            Threads = threads;
        }

        internal static Snapshot Take()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long managed = GC.GetTotalMemory(false);
            using Process p = Process.GetCurrentProcess();
            p.Refresh();
            return new Snapshot(managed, p.PrivateMemorySize64, p.HandleCount,
                (int)GetGuiResources(p.Handle, 0), (int)GetGuiResources(p.Handle, 1), p.Threads.Count);
        }

        public override string ToString() =>
            $"관리 힙 {ManagedBytes / 1024}KB, 전용 메모리 {PrivateBytes / 1024}KB, 핸들 {Handles}, GDI {Gdi}, USER {User}, 스레드 {Threads}";
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    /// <summary>PIN 화면 진입 1초 뒤 키패드 숫자 버튼을 눌러 테스트 PIN을 넣는다. 나머지는 운영 알림창에 그대로 위임.</summary>
    private sealed class AutoPinPresenter : IPaymentNoticePresenter
    {
        private readonly IPaymentNoticePresenter _inner;

        internal AutoPinPresenter(IPaymentNoticePresenter inner)
        {
            _inner = inner;
            _inner.Canceled += (s, e) => Canceled?.Invoke(this, e);
            _inner.PinEntered += (s, e) => PinEntered?.Invoke(this, e);
        }

        public event EventHandler? Canceled;

        public event EventHandler<PinEnteredEventArgs>? PinEntered;

        public void Show(PaymentNoticeState state) => _inner.Show(state);

        public void Close() => _inner.Close();

        public void ChangeState(PaymentNoticeState state)
        {
            _inner.ChangeState(state);
            if (state != PaymentNoticeState.PinEntry)
                return;

            // 2026-11-17 사용자 지적 — PIN 입력 이벤트를 바로 넣으면 키패드 경로(버튼 명령·알림창 ViewModel PIN 버퍼·4자리 완성 지연)를
            // 건너뛴다. 알림창의 실제 숫자 버튼을 UI 자동화 피어로 눌러(사람 클릭과 같은 Click·Command 실행) 키패드부터 거치게 한다.
            // 테스트 카드·테스트 서버 전용 임의 PIN(실제 PIN 아님) — 실제 카드를 꽂고 돌리면 PIN 오류가 쌓일 수 있다.
            // 2026-11-18 독립 재검증 L-3: 한 거래에서 PinEntry가 두 번 와도 누르는 작업은 하나만 돌게 하고(8자리 방지),
            // 버튼을 못 찾았을 때 로그에는 PIN 자리 값 대신 몇 번째 자리인지만 남긴다.
            if (Interlocked.CompareExchange(ref _pressing, 1, 0) != 0)
                return;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    string[] digits = { "1", "2", "3", "4" };
                    for (int i = 0; i < digits.Length; i++)
                    {
                        bool pressed = false;
                        string digit = digits[i];
                        System.Windows.Application.Current?.Dispatcher.Invoke(() => pressed = PressKeypadButton(digit));
                        if (!pressed)
                        {
                            FileLogger.Warn($"{Tag} 알림창 키패드 {i + 1}번째 자리 버튼을 찾지 못함 — 이 거래는 PIN 시간 초과로 끝난다");
                            return;
                        }
                        await Task.Delay(300).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    // 종료 중 Dispatcher 취소 등 — 하네스 로그에 바로 남긴다(예외 내용에 PIN 값은 없다).
                    FileLogger.Warn($"{Tag} 키패드 자동 입력 중 예외 — {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _pressing, 0);
                }
            });
        }

        /// <summary>키패드 누르기 작업이 도는 중이면 1(한 번에 하나만).</summary>
        private int _pressing;

        /// <summary>UI 스레드에서 호출. 열린 결제 알림창에서 내용이 <paramref name="digit"/>인 버튼을 찾아 자동화 피어로 누른다.</summary>
        private static bool PressKeypadButton(string digit)
        {
            foreach (System.Windows.Window window in System.Windows.Application.Current.Windows)
            {
                if (window is not Views.PaymentNoticeWindow || !window.IsVisible)
                    continue;
                System.Windows.Controls.Button? button = FindButton(window, digit);
                if (button is null || !button.IsEnabled)
                    continue;
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
                return true;
            }
            return false;
        }

        private static System.Windows.Controls.Button? FindButton(System.Windows.DependencyObject root, string digit)
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                System.Windows.DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is System.Windows.Controls.Button b
                    && (Equals(b.CommandParameter as string, digit) || Equals(b.Content as string, digit)))
                    return b;
                System.Windows.Controls.Button? found = FindButton(child, digit);
                if (found is not null)
                    return found;
            }
            return null;
        }
    }
}
