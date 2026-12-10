// SignatureCanvas.cs — 사인패드 실시간 서명 렌더링 캔버스 (P25-5).
//
// MFC 쪽(src/ReaderSerialTestUI, P25-3, 별도 세션이 병렬로 작업 중)과 정확히
// 같은 설계 결정을 옮긴 것이다 - 같은 서명을 두 예제가 다르게 그리면 어느
// 쪽이 옳은지 판단할 기준이 없다(실행계획서_사인패드.md P25-5 절).
//
//   MFC                              | C#
//   ---------------------------------|--------------------------------
//   CWnd 파생 + 메모리 DC BitBlt     | Panel + DoubleBuffered + Paint
//   CRITICAL_SECTION + std::vector   | lock (_sync) + List<PointF>
//   SetTimer 50ms                    | Timer.Interval = 50
//   Invalidate 조건부 호출            | 동일
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ReaderSerialCSharpSample
{
    internal sealed class SignatureCanvas : Panel
    {
        // 논리 좌표계 X 0~128 / Y 0~64 (SPEC 고정, PRD_사인패드.md §5.3).
        private const int LogicalWidth = 128;
        private const int LogicalHeight = 64;

        // Y축 상하 반전 여부 - SPEC이 화면 좌표계(위가 0)인지 수학 좌표계
        // (아래가 0)인지 명시하지 않는다. P25-9 실장비 세션(2026-09-09)에서
        // 10회 이상 실측으로 false(반전 없음)로 확정됨(뒤집힌 적 없음).
        // MFC(P25-3)와 정확히 같은 이름·값을 써야 한다.
        private const bool kFlipY = false;

        // (P25-9 실장비 확정, 2026-09-09 — 휴리스틱 자체를 교체) 최초 시도는
        // "인접 두 점의 논리 좌표 거리"(kStrokeBreakDistance)였다. 실장비로
        // 두 차례 실측한 결과 이 방식 자체가 틀렸다 — 값 12는 한 획
        // 내부에서도 자주 넘어 획이 잘게 끊겼고, 40으로 올리자 이번엔
        // 서로 다른 획까지 하나로 이어져버렸다(사용자가 MFC 실장비로 직접
        // 확인·보고: "살짝 선들이 끊기면서...", 이어서 "여전히 끊기고
        // 계속 이어서 그린 것도 아닌데 선이 다 이어져있어") — 공간 거리만
        // 으로는 "빠른 연속 이동"과 "펜을 뗐다가 다시 찍음"을 구분할 수
        // 없다.
        //
        // 대신 **도착 시간 간격**으로 바꿨다 — 사인패드는 접촉 중에만
        // 0xB1을 보내고 뗀 동안은 아무 것도 안 보낸다. 한 배치 안의
        // 점들은 콜백 스레드가 거의 동시에 PushPoint를 호출하므로 시간
        // 간격이 항상 0에 가깝고(빠르게 움직여도 같은 획), 정말 펜을
        // 뗐다 다시 찍으면 그 사이엔 바이트가 전혀 오지 않아 다음
        // PushPoint까지 실제 공백(보통 수백 ms)이 생긴다 — 모호하지 않은
        // 신호다. MFC(P25-3)와 정확히 같은 이름·값을 써야 한다.
        private const int kStrokeGapMs = 150;

        // (P25-9 실장비 확정, 2026-09-09 — 재생 스무딩 도입 후 철회) 획
        // 분리를 고친 뒤 "뚝뚝 끊긴다"는 문제가 남아 두 가지 스무딩(비율
        // 기반 → 점당 고정 지연)을 시도했으나, 둘 다 도착 즉시 반영이
        // 아니라 인위적인 지연을 더하는 방식이라 사용자가 최종적으로 원한
        // 것과 반대 방향이었다 — 사용자가 직접 확인 후 "너무 지연돼. 그냥
        // 좌표를 실시간으로 오는 대로 점으로 찍으면 되는 거 아닌가?"로
        // 확정. **스무딩 없이 도착 즉시 반영한다** — PushPoint된 점은 바로
        // 다음 타이머 틱(50ms 이내)에 그대로 그려진다. 200ms 폴링 주기(위
        // kStrokeGapMs 주석 참고)로 인해 뭉텅이로 도착하는 것 자체는 DLL
        // 아키텍처의 특성이며 Phase 25 예제 범위에서 고치지 않는다 —
        // 예제는 "온 그대로, 지연 없이" 그리는 것으로 확정한다.

        private readonly object _sync = new object();
        private readonly List<PointF> _points = new List<PointF>();
        private readonly List<bool> _strokeStarts = new List<bool>();  // _points와 1:1 대응 - true면 새 획 시작
        // 직전 PushPoint 호출 시각(Environment.TickCount, int) - 타깃이 net48이라
        // TickCount64(.NET Framework 4.8.1+)를 쓸 수 없다. int는 약 24.9일마다
        // 오버플로하는데, unchecked 뺄셈은 오버플로를 넘어도 올바른 경과 시간을
        // 낸다(2의 보수 랩어라운드 성질) - 이 짧은 상대 비교엔 문제없다.
        private int _lastPushTickMs;
        private bool _dirty;
        private bool _signingActive;

        private readonly Timer _renderTimer;

        // 2026-09-09 실사용 중 발견 - 점만 표시 모드에서 FillEllipse(지름 3~5px의
        // 아주 작은 원)를 직접 그리면 안티앨리어싱/좌표 반올림 조합을 전부
        // 실측해봐도 가장자리가 얼룩덜룩("크레파스처럼 번지는")해지는 문제가
        // 반복 재현됐다 - 원인은 GDI+가 원을 베지어 곡선 4조각으로 근사한 뒤
        // 래스터화하는데, 이 근사 오차가 도형이 이렇게 작을 때는 상대적으로
        // 커져 이음매마다 노치가 생기기 때문이다(도형 자체의 구조적 한계라
        // SmoothingMode/좌표 정밀도로는 못 고친다 - 이미 만들어진 노치투성이
        // 도형의 가장자리만 다듬을 뿐, 근사 오차 자체는 그대로 남는다).
        // 슈퍼샘플링(이 배율 SuperSampleFactor로 확대해 그린 뒤 고품질로
        // 축소)이 표준 해법이다 - 확대된 도형에서는 같은 근사 오차가 상대적으로
        // 무시할 수준으로 작아지고, 축소 시 여러 픽셀이 평균화되며 자연스러운
        // 안티앨리어싱 효과가 생긴다. 캔버스 크기가 바뀔 때만 재할당하도록
        // 캐싱해 매 페인트마다 새로 할당하지 않는다.
        private const int SuperSampleFactor = 4;
        private Bitmap _superSampleBuffer;

        // "점만 표시" 체크박스 상태 - UI 스레드에서만 읽고 쓴다.
        internal bool PointsOnly { get; set; }

        internal SignatureCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            DoubleBuffered = true;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Color.White;

            _renderTimer = new Timer { Interval = 50 };
            _renderTimer.Tick += (s, e) => OnTimerTick();
            _renderTimer.Start();

            Disposed += (s, e) =>
            {
                _renderTimer.Dispose();
                _superSampleBuffer?.Dispose();
            };
        }

        // ================= 세션 경계 =================

        // UI 스레드(명령 전송 버튼)에서 0xA1/0xA6 전송 시 호출한다.
        internal void BeginSigningSession()
        {
            lock (_sync)
            {
                _points.Clear();
                _strokeStarts.Clear();
                _lastPushTickMs = 0;
                _signingActive = true;
                _dirty = true;
            }
        }

        // 콜백 스레드(좌표 push와 같은 스레드)에서 "종결 이벤트" 수신 시
        // BeginInvoke 없이 동기 호출한다. 종결 이벤트의 로그 표시는
        // BeginInvoke로 UI 스레드에 지연 전달되지만, 이 세션 종료 판정 자체는
        // 그 지연을 기다리지 않는다 - 그렇지 않으면 종결 이벤트가 큐에 걸려
        // 있는 동안 같은 콜백 스레드에서 먼저 도착하는 지연 COORD가 여전히
        // "세션 진행 중"으로 오인되어 캔버스에 반영되고 만다
        // (PRD_사인패드.md §7.2.1 "종결 CALLBACK 이후 도착하는 COORD/COORD_CLEAR는
        // 무시할 것" 지침).
        internal void EndSigningSession()
        {
            lock (_sync)
            {
                _signingActive = false;
            }
        }

        // ================= 좌표 push (콜백 스레드에서 직접 호출) =================
        //
        // 절대 BeginInvoke를 쓰지 않는다. BeginInvoke는 UI 메시지 큐에 얹히는데
        // 서명 좌표는 초당 수백 건 도착할 수 있어(PRD §11-8) 다른 UI 이벤트를
        // 밀어내고 지연이 누적된다. 대신 락 아래에서 버퍼에 push만 하고 즉시
        // 반환한다 - 실제 렌더링은 UI 스레드의 타이머가 50ms마다 폴링해서
        // 처리한다(아래 OnTimerTick). MFC에서 PostMessage를 쓰지 않는 것과
        // 정확히 같은 이유다.
        internal void PushPoint(int x, int y)
        {
            lock (_sync)
            {
                if (!_signingActive)
                {
                    return;
                }
                int now = Environment.TickCount;
                // 직전 PushPoint 호출 이후 kStrokeGapMs 이상 비었으면 새 획 —
                // 상단 주석 참고(공간 거리가 아니라 도착 시간 간격으로 판정).
                // 첫 점(_points가 비어 있음)은 항상 새 획으로 시작한다.
                // unchecked 뺄셈으로 TickCount 오버플로를 안전하게 처리한다.
                bool startsNewStroke = _points.Count == 0
                    || unchecked(now - _lastPushTickMs) >= kStrokeGapMs;
                _points.Add(new PointF(x, y));
                _strokeStarts.Add(startsNewStroke);
                _lastPushTickMs = now;
                _dirty = true;
            }
        }

        // SIGNPAD_EVENT_COORD_CLEAR("정정" 버튼) - 세션은 유지한 채 점 버퍼만
        // 비운다. 콜백 스레드에서 직접 호출된다(BeginInvoke 없음, 위와 동일 이유).
        internal void ClearPointsForCorrection()
        {
            lock (_sync)
            {
                if (!_signingActive)
                {
                    return;
                }
                _points.Clear();
                _strokeStarts.Clear();
                _lastPushTickMs = 0;
                _dirty = true;
            }
        }

        private void OnTimerTick()
        {
            bool needInvalidate;
            lock (_sync)
            {
                needInvalidate = _dirty;
                _dirty = false;
            }
            if (needInvalidate)
            {
                Invalidate();
            }
        }

        // ================= 렌더링 =================

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics g = e.Graphics;
            // 점만 표시 모드는 아래 PointsOnly 분기에서 별도의 슈퍼샘플링
            // Graphics(고배율 임시 버퍼)에 그리므로 여기서는 선 연결 모드
            // (DrawCurve 스플라인)에만 적용된다 - 곡선은 안티앨리어싱이 있어야
            // 매끄럽다.
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle bounds = ClientRectangle;
            if (bounds.Width <= 1 || bounds.Height <= 1)
            {
                return;
            }

            // 논리 128x64 영역을 캔버스 클라이언트 사각형에 종횡비를 유지한 채
            // 런타임에 매핑한다(고정 배율 금지 - 창 크기가 바뀔 수 있다).
            float scale = Math.Min((float)bounds.Width / LogicalWidth, (float)bounds.Height / LogicalHeight);
            float drawWidth = LogicalWidth * scale;
            float drawHeight = LogicalHeight * scale;
            float offsetX = (bounds.Width - drawWidth) / 2f;
            float offsetY = (bounds.Height - drawHeight) / 2f;

            using (var borderPen = new Pen(Color.LightGray))
            {
                g.DrawRectangle(borderPen, offsetX, offsetY, drawWidth, drawHeight);
            }

            List<PointF> snapshot;
            List<bool> strokeStarts;
            lock (_sync)
            {
                // 스무딩 없이 도착한 점을 그대로 그린다(상단 주석 참고 -
                // 재생 스무딩을 시도했다가 사용자 요청으로 철회했다).
                snapshot = new List<PointF>(_points);
                strokeStarts = new List<bool>(_strokeStarts);
            }

            if (snapshot.Count == 0)
            {
                return;
            }

            if (PointsOnly)
            {
                // 위 클래스 상단 SuperSampleFactor 주석 참고 - GDI+의 작은 원
                // 래스터화 근사 오차를 정면으로 우회한다. 캔버스 크기의
                // SuperSampleFactor배 되는 임시 버퍼에 원래 반지름의
                // SuperSampleFactor배로 원을 그린 뒤(이 확대된 크기에서는 같은
                // 근사 오차가 상대적으로 무시할 수준), 고품질 축소 필터로
                // 원래 크기에 그린다(축소 시 평균화되며 자연스러운
                // 안티앨리어싱 효과가 생긴다).
                if (_superSampleBuffer == null
                    || _superSampleBuffer.Width != bounds.Width * SuperSampleFactor
                    || _superSampleBuffer.Height != bounds.Height * SuperSampleFactor)
                {
                    _superSampleBuffer?.Dispose();
                    _superSampleBuffer = new Bitmap(
                        Math.Max(1, bounds.Width * SuperSampleFactor),
                        Math.Max(1, bounds.Height * SuperSampleFactor),
                        PixelFormat.Format32bppArgb);
                }

                using (Graphics hiG = Graphics.FromImage(_superSampleBuffer))
                using (var brush = new SolidBrush(Color.Black))
                {
                    // 투명 배경으로 지운다(불투명 흰색으로 지우면 이미 메인
                    // Graphics에 그려둔 회색 테두리를 이 버퍼를 합성할 때 덮어
                    // 지워버린다) - 점 부분만 불투명 검정으로 그려 그 위에
                    // 합성한다.
                    hiG.Clear(Color.Transparent);
                    hiG.SmoothingMode = SmoothingMode.None; // 근사 오차 자체는 여기서 안 줄여도 됨 - 아래 다운스케일이 매끄럽게 만든다
                    const float r = 2f; // 원래(비확대) 캔버스 기준 반지름
                    foreach (PointF logical in snapshot)
                    {
                        PointF sp = MapToScreen(logical, offsetX, offsetY, scale);
                        float hx = sp.X * SuperSampleFactor;
                        float hy = sp.Y * SuperSampleFactor;
                        float hr = r * SuperSampleFactor;
                        hiG.FillEllipse(brush, hx - hr, hy - hr, hr * 2, hr * 2);
                    }
                }

                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(
                    _superSampleBuffer,
                    new Rectangle(0, 0, bounds.Width, bounds.Height),
                    0, 0, _superSampleBuffer.Width, _superSampleBuffer.Height,
                    GraphicsUnit.Pixel);
                return;
            }

            using (var pen = new Pen(Color.Black, 1.5f))
            {
                // strokeStarts[i]==true(도착 시간 간격 기준, PushPoint 참고)면
                // 이 점에서 새 획을 시작한다 — 공간 거리는 더 이상 보지 않는다.
                List<PointF> currentStroke = new List<PointF> { snapshot[0] };
                for (int i = 1; i < snapshot.Count; ++i)
                {
                    bool startsNewStroke = i < strokeStarts.Count && strokeStarts[i];

                    if (startsNewStroke)
                    {
                        DrawStroke(g, pen, currentStroke, offsetX, offsetY, scale);
                        currentStroke = new List<PointF>();
                    }
                    currentStroke.Add(snapshot[i]);
                }
                DrawStroke(g, pen, currentStroke, offsetX, offsetY, scale);
            }
        }

        private static PointF MapToScreen(PointF logical, float offsetX, float offsetY, float scale)
        {
            float ly = kFlipY ? (LogicalHeight - logical.Y) : logical.Y;
            return new PointF(offsetX + logical.X * scale, offsetY + ly * scale);
        }

        // MFC(순수 GDI, LineTo 직선 폴리라인만 가능)와 달리 C#은 GDI+라
        // DrawCurve(Catmull-Rom 스플라인)를 쓸 수 있다 - 이미 도착한 점들을
        // 정확히 그대로 지나가면서(점을 옮기거나 지어내지 않음, 데이터 손실
        // 없음) 직선 꺾임 대신 부드러운 곡선으로 잇는다. 지연을 추가하는
        // 스무딩(위에서 시도 후 철회한 재생 스무딩)과는 성격이 다르다 - 그건
        // "언제 보여줄지"를 지연시켰고, 이건 "이미 보여주기로 한 점들을
        // 어떻게 이을지"만 바꾼다. tension을 낮게(0.3) 잡아 필기체 특유의
        // 급격한 방향 전환에서 스플라인이 넘치듯 휘어나가는 것을 억제한다.
        private const float SplineTension = 0.3f;

        private static void DrawStroke(Graphics g, Pen pen, List<PointF> logicalStroke, float offsetX, float offsetY, float scale)
        {
            if (logicalStroke.Count == 0)
            {
                return;
            }

            var screenPoints = new PointF[logicalStroke.Count];
            for (int i = 0; i < logicalStroke.Count; ++i)
            {
                screenPoints[i] = MapToScreen(logicalStroke[i], offsetX, offsetY, scale);
            }

            if (screenPoints.Length == 1)
            {
                // 점 하나짜리 획도 눈에 보이게 아주 짧은 선분으로 그린다.
                PointF sp = screenPoints[0];
                g.DrawLine(pen, sp.X, sp.Y, sp.X + 0.1f, sp.Y + 0.1f);
                return;
            }

            if (screenPoints.Length == 2)
            {
                // DrawCurve는 최소 3점부터 의미가 있다(2점은 직선과 동일).
                g.DrawLine(pen, screenPoints[0], screenPoints[1]);
                return;
            }

            g.DrawCurve(pen, screenPoints, SplineTension);
        }
    }
}
