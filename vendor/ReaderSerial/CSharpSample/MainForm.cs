// MainForm.cs — ReaderSerial.dll C# P/Invoke 연동 최소 예제 (P10-2)
//
// 리더기 1대 연동 수준으로 만든다(2026-08-03 사용자 확정 — 2대 페일오버
// 시나리오는 이 예제 범위 밖). src/ReaderSerialTestUI(MFC)의 기능(19개 SPEC
// 명령 필드 입력, CALLBACK 로그, POS 연동 권장 패턴)을 C# WinForms로 재현한다.
//
// 디자이너(.resx/Designer.cs) 없이 코드로 컨트롤을 직접 만든다 — SDK 스타일
// csproj에서 굳이 리소스 파일을 곁들이지 않아도 예제로서 충분하고, 유지보수
// 시 diff가 더 명확하다.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ReaderSerialCSharpSample
{
    public sealed class MainForm : Form
    {
        // CALLBACK 델리게이트는 여기서 인스턴스 필드로 참조를 계속 유지한다.
        // .NET P/Invoke의 흔한 함정: 델리게이트를 임시 객체로 DllImport 호출에
        // 바로 넘기면, 그 델리게이트를 참조하는 관리 코드 쪽 루트가 없어 GC가
        // 회수할 수 있다 — 이후 네이티브 코드(리더기 수신 스레드)가 이미 해제된
        // 함수 포인터를 호출하게 되어 크래시로 이어진다. Reader_ClosePort까지
        // 살아있어야 하므로 필드로 계속 붙잡아 둔다.
        private readonly ReaderCallback _nativeCallback;

        // P17-2: PinpadCallback도 ReaderCallback과 동일한 이유로 인스턴스
        // 필드로 계속 참조를 유지한다(GC에 의한 콜백 델리게이트 조기 회수 방지).
        private readonly PinpadCallback _nativePinpadCallback;

        // P25-4: SignpadCallback도 동일한 이유로 인스턴스 필드로 계속
        // 참조를 유지한다(GC에 의한 콜백 델리게이트 조기 회수 방지).
        // OnSignpadCallback(P25-5)은 캔버스(_signatureCanvas, SignatureCanvas.cs)를
        // 실제로 구동한다 - 로그만 남기는 스텁이 아니다.
        private readonly SignpadCallback _nativeSignpadCallback;

        private int _readerId = -1;
        private bool _connected;
        // RECEIVE_ERROR CALLBACK을 받으면 true. 포트 상태 표시는 DLL에 묻지 않고 이 앱이 기록한 값으로 한다(2026-11-16 Reader_IsPortOpen 제거).
        private bool _portError;

        private TextBox _portBox;
        private TextBox _baudBox;
        private Button _btnOpen;
        private Button _btnClose;
        private Label _statusLabel;
        private Button _btnStatus;
        private Button _btnInit;
        private ComboBox _commandCombo;
        private Panel _fieldPanel;
        private Button _btnSend;
        private ComboBox _pinpadCommandCombo;
        private Panel _pinpadFieldPanel;
        private Button _btnPinpadSend;
        private ComboBox _signpadCommandCombo;
        private Panel _signpadFieldPanel;
        private Button _btnSignpadSend;
        private CheckBox _signpadPointsOnlyCheckBox;
        private SignatureCanvas _signatureCanvas;
        private TextBox _logBox;

        private List<byte> _commandCodes;
        private List<FieldSpec> _currentFieldSpecs = new List<FieldSpec>();
        private byte _currentCommandCode;
        private readonly List<Label> _fieldLabels = new List<Label>();
        private readonly List<TextBox> _fieldEdits = new List<TextBox>();

        private List<PinpadCommandCode> _pinpadCommandCodes;
        private List<PinpadFieldSpec> _currentPinpadFieldSpecs = new List<PinpadFieldSpec>();
        private PinpadCommandCode _currentPinpadCommandCode;
        private readonly List<Label> _pinpadFieldLabels = new List<Label>();
        private readonly List<TextBox> _pinpadFieldEdits = new List<TextBox>();

        private List<SignpadCommandCode> _signpadCommandCodes;
        private List<SignpadFieldSpec> _currentSignpadFieldSpecs = new List<SignpadFieldSpec>();
        private SignpadCommandCode _currentSignpadCommandCode;
        private readonly List<Label> _signpadFieldLabels = new List<Label>();
        private readonly List<TextBox> _signpadFieldEdits = new List<TextBox>();

        public MainForm()
        {
            _nativeCallback = OnReaderCallback;
            _nativePinpadCallback = OnPinpadCallback;
            _nativeSignpadCallback = OnSignpadCallback;
            BuildUi();
        }

        private void BuildUi()
        {
            Text = "ReaderSerial C# 연동 예제 (P10-2/P17-2/P25-5)";
            // 2026-09-09: 작은 화면(1920x1080 작업영역 1032px보다도 작은 모니터까지 고려)에서
            // 창이 잘리는 문제가 실사용 중 보고되어 세로 크기를 크게 줄였다(1140 -> 780,
            // 실측 창 전체 높이 약 820px) - MFC ReaderSerialTestUI.rc를 실측 기반으로 줄인
            // 것과 동일한 이유(P25-3 2026-09-08 절 참조). 필드 패널들은 AutoScroll이라
            // 세로를 줄여도 필드 접근성은 그대로 유지된다.
            ClientSize = new Size(760, 780);
            MinimumSize = new Size(640, 560);
            StartPosition = FormStartPosition.CenterScreen;

            // --- 연결 영역 ---
            var connGroup = new GroupBox { Text = "연결", Left = 10, Top = 10, Width = 730, Height = 80, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            var portLabel = new Label { Text = "COM 포트:", Left = 10, Top = 25, Width = 60 };
            _portBox = new TextBox { Left = 75, Top = 22, Width = 50, Text = "3" };
            var baudLabel = new Label { Text = "Baud Rate:", Left = 140, Top = 25, Width = 65 };
            _baudBox = new TextBox { Left = 210, Top = 22, Width = 70, Text = "115200" };

            _btnOpen = new Button { Text = "열기", Left = 300, Top = 20, Width = 70 };
            _btnOpen.Click += (s, e) => OpenReader();

            _btnClose = new Button { Text = "닫기", Left = 380, Top = 20, Width = 70 };
            _btnClose.Click += (s, e) => CloseReader();

            _statusLabel = new Label { Text = "미연결", Left = 10, Top = 55, Width = 700, Height = 20 };

            connGroup.Controls.AddRange(new Control[] { portLabel, _portBox, baudLabel, _baudBox, _btnOpen, _btnClose, _statusLabel });

            // --- 빠른 명령 영역 ---
            _btnStatus = new Button { Text = "상태 확인", Left = 10, Top = 98, Width = 220 };
            _btnStatus.Click += (s, e) => CheckStatus();

            _btnInit = new Button { Text = "초기화 요청 전송 (0x60)", Left = 240, Top = 98, Width = 200 };
            _btnInit.Click += (s, e) => SendInitRequest();

            // --- 명령 전송 영역 ---
            var sendGroup = new GroupBox { Text = "명령 전송", Left = 10, Top = 127, Width = 730, Height = 175, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            var comboLabel = new Label { Text = "명령:", Left = 10, Top = 25, Width = 40 };
            _commandCombo = new ComboBox { Left = 55, Top = 22, Width = 400, DropDownStyle = ComboBoxStyle.DropDownList };
            _commandCombo.SelectedIndexChanged += (s, e) => OnCommandSelectionChanged();

            _btnSend = new Button { Text = "전송", Left = 465, Top = 20, Width = 90 };
            _btnSend.Click += (s, e) => SendSelectedCommand();

            // 필드가 많은 명령(0x2B 거래정보=13개)은 세로로 넘치므로 AutoScroll
            // 패널에 담는다 — MFC 버전은 CScrollBar를 직접 다뤄야 했지만
            // WinForms Panel.AutoScroll이 이를 대신해 줘서 훨씬 단순하다.
            _fieldPanel = new Panel
            {
                Left = 10,
                Top = 55,
                Width = 705,
                Height = 110,
                AutoScroll = true,
                BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            };

            sendGroup.Controls.AddRange(new Control[] { comboLabel, _commandCombo, _btnSend, _fieldPanel });

            // --- 핀패드 명령 전송 영역 (P17-2) ---
            var pinpadGroup = new GroupBox { Text = "핀패드 명령 전송", Left = 10, Top = 308, Width = 730, Height = 135, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            var pinpadComboLabel = new Label { Text = "명령:", Left = 10, Top = 25, Width = 40 };
            _pinpadCommandCombo = new ComboBox { Left = 55, Top = 22, Width = 400, DropDownStyle = ComboBoxStyle.DropDownList };
            _pinpadCommandCombo.SelectedIndexChanged += (s, e) => OnPinpadCommandSelectionChanged();

            _btnPinpadSend = new Button { Text = "전송", Left = 465, Top = 20, Width = 90 };
            _btnPinpadSend.Click += (s, e) => SendSelectedPinpadCommand();

            _pinpadFieldPanel = new Panel
            {
                Left = 10,
                Top = 55,
                Width = 705,
                Height = 70,
                AutoScroll = true,
                BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };

            pinpadGroup.Controls.AddRange(new Control[] { pinpadComboLabel, _pinpadCommandCombo, _btnPinpadSend, _pinpadFieldPanel });

            // --- 사인패드 명령 전송 및 실시간 서명 캔버스 영역 (P25-5) ---
            var signpadGroup = new GroupBox { Text = "사인패드 명령 전송 및 서명 캔버스", Left = 10, Top = 449, Width = 730, Height = 215, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            var signpadComboLabel = new Label { Text = "명령:", Left = 10, Top = 25, Width = 40 };
            _signpadCommandCombo = new ComboBox { Left = 55, Top = 22, Width = 290, DropDownStyle = ComboBoxStyle.DropDownList };
            _signpadCommandCombo.SelectedIndexChanged += (s, e) => OnSignpadCommandSelectionChanged();

            _btnSignpadSend = new Button { Text = "전송", Left = 355, Top = 20, Width = 90 };
            _btnSignpadSend.Click += (s, e) => SendSelectedSignpadCommand();

            // 2026-09-09 실사용 중 발견 - 선으로 잇는 렌더링(기본값이었던 시절)은
            // 획 경계 판정(kStrokeGapMs)에 의존하는데, 실측 결과 사람이 실제로
            // 짧게(150ms 미만) 펜을 뗐다 다시 찍는 경우 서로 다른 글자가 선으로
            // 이어져 보이는 문제가 실장비로 확인됐다. 점만 찍는 방식은 이 판정
            // 자체가 필요 없어 그 버그 부류가 구조적으로 발생하지 않는다 -
            // 사용자가 실측 비교 후 "이게 더 낫다"고 확정해 기본값을 바꿨다.
            // 선 연결 모드 자체는 옵션으로 남겨둔다(체크 해제 시 계속 사용 가능).
            _signpadPointsOnlyCheckBox = new CheckBox { Text = "점만 표시", Left = 455, Top = 23, Width = 90, Checked = true };
            _signpadPointsOnlyCheckBox.CheckedChanged += (s, e) =>
            {
                _signatureCanvas.PointsOnly = _signpadPointsOnlyCheckBox.Checked;
                _signatureCanvas.Invalidate();
            };

            _signpadFieldPanel = new Panel
            {
                Left = 10,
                Top = 55,
                Width = 350,
                Height = 150,
                AutoScroll = true,
                BorderStyle = BorderStyle.FixedSingle,
            };

            _signatureCanvas = new SignatureCanvas
            {
                Left = 370,
                Top = 55,
                Width = 350,
                Height = 150,
                PointsOnly = true,
            };

            signpadGroup.Controls.AddRange(new Control[] { signpadComboLabel, _signpadCommandCombo, _btnSignpadSend, _signpadPointsOnlyCheckBox, _signpadFieldPanel, _signatureCanvas });

            // --- 로그 영역 ---
            var logLabel = new Label { Text = "로그:", Left = 10, Top = 670, Width = 60, Anchor = AnchorStyles.Top | AnchorStyles.Left };
            _logBox = new TextBox
            {
                Left = 10,
                Top = 690,
                Width = 730,
                Height = 80,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };

            Controls.AddRange(new Control[] { connGroup, _btnStatus, _btnInit, sendGroup, pinpadGroup, signpadGroup, logLabel, _logBox });

            _commandCodes = CommandFieldSpecs.GetAllFieldCommandCodes();
            foreach (byte code in _commandCodes)
            {
                _commandCombo.Items.Add(CommandNames.DisplayName(code));
            }
            if (_commandCombo.Items.Count > 0)
            {
                _commandCombo.SelectedIndex = 0;
            }

            _pinpadCommandCodes = PinpadFieldSpecs.GetAllPinpadCommandCodes();
            foreach (PinpadCommandCode code in _pinpadCommandCodes)
            {
                _pinpadCommandCombo.Items.Add(PinpadCommandNames.DisplayName(code));
            }
            if (_pinpadCommandCombo.Items.Count > 0)
            {
                _pinpadCommandCombo.SelectedIndex = 0;
            }

            _signpadCommandCodes = SignpadFieldSpecs.GetAllSignpadCommandCodes();
            foreach (SignpadCommandCode code in _signpadCommandCodes)
            {
                _signpadCommandCombo.Items.Add(SignpadCommandNames.DisplayName(code));
            }
            if (_signpadCommandCombo.Items.Count > 0)
            {
                _signpadCommandCombo.SelectedIndex = 0;
            }

            FormClosing += (s, e) => ClosePortIfOpen();
        }

        // ================= 로그 =================

        private void AppendLog(string text)
        {
            _logBox.AppendText(text + Environment.NewLine);
        }

        // ================= 연결 관리 =================

        private void OpenReader()
        {
            if (_connected)
            {
                AppendLog("이미 연결되어 있습니다. 먼저 닫기를 눌러주세요");
                return;
            }

            int portNumber = ParseIntOrZero(_portBox.Text);
            int baudRate = ParseIntOrZero(_baudBox.Text);

            int result = ReaderSerialNative.Reader_OpenPort(portNumber, baudRate, _nativeCallback, _nativePinpadCallback, _nativeSignpadCallback, IntPtr.Zero, out int newReaderId);
            if (result == (int)ReaderResult.READER_OK)
            {
                _readerId = newReaderId;
                _connected = true;
                _portError = false;
                AppendLog($"[열기] COM{portNumber}, {baudRate} bps -> READER_OK, readerId={newReaderId}");
            }
            else
            {
                AppendLog($"[열기] COM{portNumber}, {baudRate} bps -> 실패 (result={ReaderNames.FormatResult(result)})");
            }
            UpdateStatusLabel();
        }

        private void CloseReader()
        {
            if (!_connected)
            {
                AppendLog("열려 있는 리더기가 없습니다");
                return;
            }

            int result = ReaderSerialNative.Reader_ClosePort(_readerId);
            AppendLog($"[닫기] readerId={_readerId} -> result={ReaderNames.FormatResult(result)}");
            if (result == (int)ReaderResult.READER_OK)
            {
                _readerId = -1;
                _connected = false;
            }
            UpdateStatusLabel();
        }

        private void ClosePortIfOpen()
        {
            if (_connected)
            {
                ReaderSerialNative.Reader_ClosePort(_readerId);
                _readerId = -1;
                _connected = false;
            }
        }

        private void CheckStatus()
        {
            if (!_connected)
            {
                AppendLog("[상태 확인] 열려 있는 리더기가 없습니다");
                return;
            }

            AppendLog($"[상태 확인] readerId={_readerId} -> {(_portError ? "포트 오류(RECEIVE_ERROR 수신) - 닫고 다시 여십시오" : "열림")}");
        }

        private void UpdateStatusLabel()
        {
            if (!_connected)
            {
                _statusLabel.Text = "미연결";
            }
            else
            {
                _statusLabel.Text = _portError ? $"readerId={_readerId}, 포트 오류" : $"readerId={_readerId}, 연결됨";
            }
        }

        private static int ParseIntOrZero(string text)
        {
            return int.TryParse(text, out int value) ? value : 0;
        }

        // ================= P10-1b POS 연동 권장 패턴 =================
        //
        // Reader_SendCommand를 직접 부르지 않고 이 래퍼로만 호출한다.
        // readerId가 없으면 먼저 Open을 시도하고, 이미 연결된 상태에서 보낸
        // 명령이 포트 계열 에러(READER_ERR_PORT_NOT_OPEN)
        // 로 실패하면 Close -> Open -> 재시도를 한 번만 수행한다.
        // READER_ERR_BUSY 등 포트와 무관한 에러는 복구 대상에서 제외한다 —
        // 이미 다른 명령이 진행 중이라는 뜻이므로 여기서 Close하면 그 명령을
        // 강제로 죽이게 된다. 포트 상태를 미리 확인하지 않고 Send를
        // 먼저 시도하는 이유도 동일하다(체크와 Send 사이에도 레이스가 있어
        // 신뢰할 수 없고, Reader_SendCommand가 이미 포트 상태를 원자적으로
        // 검증하므로 중복 호출이 된다). 재오픈 성공 시 새로 발급된 readerId로
        // 반드시 덮어쓴다 — 옛 id를 재사용하면 무조건 실패한다.
        // (DOC/개발문서/실행계획서.md P10-1b, CLAUDE.md "Recommended POS-side recovery pattern")
        private int SendCommandSafe(byte commandCode, byte[] data, int dataLength)
        {
            const string autoPrefix = "[자동복구] ";

            if (_readerId < 0)
            {
                int openResult = TryAutoOpenReader(autoPrefix);
                if (openResult != (int)ReaderResult.READER_OK)
                {
                    return openResult;
                }
            }

            int result = ReaderSerialNative.Reader_SendCommand(_readerId, commandCode, data, dataLength);

            if (result == (int)ReaderResult.READER_ERR_PORT_NOT_OPEN)
            {
                AppendLog($"{autoPrefix}전송 중 포트 계열 에러 감지(result={ReaderNames.FormatResult(result)}) -> Close 후 재연결 시도");

                ReaderSerialNative.Reader_ClosePort(_readerId);
                _readerId = -1;
                _connected = false;

                int reopenResult = TryAutoOpenReader(autoPrefix);
                if (reopenResult != (int)ReaderResult.READER_OK)
                {
                    AppendLog(autoPrefix + "재연결 실패 - readerId를 초기화합니다(다음 명령에서 다시 Open부터 시도)");
                    return reopenResult;
                }

                result = ReaderSerialNative.Reader_SendCommand(_readerId, commandCode, data, dataLength);
                if (result == (int)ReaderResult.READER_OK)
                {
                    AppendLog($"{autoPrefix}재연결 성공(readerId={_readerId}) -> 재전송 성공");
                }
                else
                {
                    AppendLog($"{autoPrefix}재연결 성공(readerId={_readerId}) -> 재전송도 실패(result={ReaderNames.FormatResult(result)})");
                }
            }
            else if (result == (int)ReaderResult.READER_ERR_SEND_FAIL)
            {
                // DLL이 이미 operationState를 즉시 IDLE로 복귀시켰으므로(2026-08-03)
                // 이 0x60 재전송은 필수가 아니다 — 리더기 쪽이 여전히 깨진 프레임을
                // 붙잡고 있을 잔여 가능성에 대비한 방어적 권장 조치일 뿐이다. 결과를
                // 기다리지 않고 로그만 남기며, 원래의 SEND_FAIL은 그대로 호출자에게
                // 반환한다.
                AppendLog($"{autoPrefix}전송 실패(result={ReaderNames.FormatResult(result)}) 감지 -> 프레임 재동기화용 초기화 요청(0x60) 방어적 전송");
                ReaderSerialNative.Reader_SendCommand(_readerId, 0x60, null, 0);
            }

            return result;
        }

        // SendCommandSafe가 "readerId 없음" 또는 포트 계열 에러로 Close한
        // 직후에만 호출된다 — 항상 닫힌/없는 상태에서 불리므로, 수동 "열기"
        // 버튼(OpenReader)과 달리 이미 연결되어 있는지 확인하지 않는다.
        private int TryAutoOpenReader(string logPrefix)
        {
            int portNumber = ParseIntOrZero(_portBox.Text);
            int baudRate = ParseIntOrZero(_baudBox.Text);

            int result = ReaderSerialNative.Reader_OpenPort(portNumber, baudRate, _nativeCallback, _nativePinpadCallback, _nativeSignpadCallback, IntPtr.Zero, out int newReaderId);
            if (result == (int)ReaderResult.READER_OK)
            {
                // 새로 발급된 readerId로 반드시 상태를 덮어쓴다 — 옛 id로
                // 계속 Send하면 무조건 실패한다.
                _readerId = newReaderId;
                _connected = true;
                _portError = false;
                AppendLog($"{logPrefix}COM{portNumber}, {baudRate} bps -> READER_OK, readerId={newReaderId}");
            }
            else
            {
                AppendLog($"{logPrefix}COM{portNumber}, {baudRate} bps -> 실패 (result={ReaderNames.FormatResult(result)})");
            }
            UpdateStatusLabel();
            return result;
        }

        // 최소 시나리오: 포트 열기 -> 초기화 요청(0x60) 전송 -> CALLBACK에서
        // 응답 로그 출력 -> 포트 닫기(닫기는 별도 버튼/폼 종료 시 수행).
        private void SendInitRequest()
        {
            int result = SendCommandSafe(CommandCodes.INIT_REQUEST, null, 0);
            AppendLog($"[초기화 요청(0x60)] readerId={_readerId} -> result={ReaderNames.FormatResult(result)}");
        }

        // ================= 명령 필드 패널 =================

        private void OnCommandSelectionChanged()
        {
            int sel = _commandCombo.SelectedIndex;
            if (sel < 0 || sel >= _commandCodes.Count)
            {
                return;
            }
            RebuildFieldPanel(_commandCodes[sel]);
        }

        private void RebuildFieldPanel(byte commandCode)
        {
            _fieldPanel.SuspendLayout();
            _fieldPanel.Controls.Clear();
            _fieldLabels.Clear();
            _fieldEdits.Clear();

            _currentCommandCode = commandCode;
            _currentFieldSpecs = CommandFieldSpecs.GetCommandFieldSpecs(commandCode);

            if (_currentFieldSpecs.Count == 0)
            {
                var notice = new Label { Text = "이 명령은 Data 필드가 없습니다.", Left = 8, Top = 8, Width = 600, AutoSize = true };
                _fieldPanel.Controls.Add(notice);
                _fieldPanel.ResumeLayout();
                return;
            }

            const int rowHeight = 26;
            const int labelWidth = 420;
            const int editLeft = 430;
            const int editWidth = 240;

            int top = 8;
            for (int i = 0; i < _currentFieldSpecs.Count; ++i)
            {
                FieldSpec spec = _currentFieldSpecs[i];

                var label = new Label { Text = spec.Label, Left = 8, Top = top + 3, Width = labelWidth, Height = rowHeight - 4 };
                _fieldPanel.Controls.Add(label);
                _fieldLabels.Add(label);

                var edit = new TextBox { Left = editLeft, Top = top, Width = editWidth, Text = spec.DefaultValue };
                _fieldPanel.Controls.Add(edit);
                _fieldEdits.Add(edit);

                top += rowHeight;
            }

            _fieldPanel.ResumeLayout();
        }

        // 필드 패널의 TextBox 값을 SPEC 필드 순서대로 구분자 없이 이어붙여
        // Data를 만들고, 전송 미리보기를 로그에 남긴다.
        private byte[] BuildSendBuffer(out string label)
        {
            label = CommandNames.DisplayName(_currentCommandCode);

            var buffer = new List<byte>();
            for (int i = 0; i < _currentFieldSpecs.Count && i < _fieldEdits.Count; ++i)
            {
                FieldSpec spec = _currentFieldSpecs[i];
                string editText = _fieldEdits[i].Text;

                if (spec.Kind == FieldKind.FIXED)
                {
                    buffer.AddRange(FieldEncoding.PadFixedFieldBytes(editText, spec.Width, spec.Pad));
                }
                else // LENGTH_PREFIXED
                {
                    buffer.AddRange(FieldEncoding.BuildLengthPrefixedFieldBytes(editText, spec.Width, out _));
                }
            }

            byte[] data = buffer.ToArray();
            AppendLog($"[{label} 전송Data] len={data.Length} data={FieldEncoding.BytesToDisplayAscii(data)}");
            return data;
        }

        private void SendSelectedCommand()
        {
            byte[] data = BuildSendBuffer(out string label);
            int result = SendCommandSafe(_currentCommandCode, data.Length > 0 ? data : null, data.Length);
            AppendLog($"[{label}] readerId={_readerId} -> result={ReaderNames.FormatResult(result)}");
        }

        // ================= 핀패드 명령 필드 패널 (P17-2) =================

        private void OnPinpadCommandSelectionChanged()
        {
            int sel = _pinpadCommandCombo.SelectedIndex;
            if (sel < 0 || sel >= _pinpadCommandCodes.Count)
            {
                return;
            }
            RebuildPinpadFieldPanel(_pinpadCommandCodes[sel]);
        }

        private void RebuildPinpadFieldPanel(PinpadCommandCode commandCode)
        {
            _pinpadFieldPanel.SuspendLayout();
            _pinpadFieldPanel.Controls.Clear();
            _pinpadFieldLabels.Clear();
            _pinpadFieldEdits.Clear();

            _currentPinpadCommandCode = commandCode;
            _currentPinpadFieldSpecs = PinpadFieldSpecs.GetPinpadCommandFieldSpecs(commandCode);

            if (_currentPinpadFieldSpecs.Count == 0)
            {
                var notice = new Label { Text = "이 명령은 Data 필드가 없습니다.", Left = 8, Top = 8, Width = 600, AutoSize = true };
                _pinpadFieldPanel.Controls.Add(notice);
                _pinpadFieldPanel.ResumeLayout();
                return;
            }

            const int rowHeight = 26;
            const int labelWidth = 420;
            const int editLeft = 430;
            const int editWidth = 240;

            int top = 8;
            for (int i = 0; i < _currentPinpadFieldSpecs.Count; ++i)
            {
                PinpadFieldSpec spec = _currentPinpadFieldSpecs[i];

                var label = new Label { Text = spec.Label, Left = 8, Top = top + 3, Width = labelWidth, Height = rowHeight - 4 };
                _pinpadFieldPanel.Controls.Add(label);
                _pinpadFieldLabels.Add(label);

                var edit = new TextBox { Left = editLeft, Top = top, Width = editWidth, Text = spec.DefaultValue };
                _pinpadFieldPanel.Controls.Add(edit);
                _pinpadFieldEdits.Add(edit);

                top += rowHeight;
            }

            _pinpadFieldPanel.ResumeLayout();
        }

        // 필드 패널의 TextBox 값을 PinpadFieldSpecs 순서 그대로 구분자 없이
        // 이어붙여 Data를 만든다. HEX_BINARY 필드는 유효하지 않은 hex 문자를
        // 조용히 0x00으로 치환하지 않는다 — 파싱 실패 시 null을 반환하고
        // 전송 자체를 중단한다(MFC HexStringToBytes 수정과 동일한 이유,
        // WorkingKey/ACN/RNUM처럼 암호화 키 관련 필드에서 특히 위험하다).
        private byte[] BuildPinpadSendBuffer(out string label)
        {
            label = PinpadCommandNames.DisplayName(_currentPinpadCommandCode);

            var buffer = new List<byte>();
            for (int i = 0; i < _currentPinpadFieldSpecs.Count && i < _pinpadFieldEdits.Count; ++i)
            {
                PinpadFieldSpec spec = _currentPinpadFieldSpecs[i];
                string editText = _pinpadFieldEdits[i].Text;

                switch (spec.Kind)
                {
                    case PinpadFieldKind.DECIMAL_BYTE:
                        {
                            int value = int.TryParse(editText, out int parsed) ? parsed : 0;
                            value = Math.Max(0, Math.Min(255, value));
                            buffer.Add((byte)value);
                            break;
                        }

                    case PinpadFieldKind.HEX_BYTE:
                        {
                            if (!FieldEncoding.TryParseHexString(editText, 1, out byte[] hexBytes, out string failReason))
                            {
                                AppendLog($"[핀패드][{label} 전송 중단] 필드 \"{spec.Label}\" 값 \"{editText}\" 파싱 실패: {failReason}");
                                return null;
                            }
                            buffer.AddRange(hexBytes);
                            break;
                        }

                    case PinpadFieldKind.HEX_BINARY:
                        {
                            if (!FieldEncoding.TryParseHexString(editText, spec.Width, out byte[] hexBytes, out string failReason))
                            {
                                AppendLog($"[핀패드][{label} 전송 중단] 필드 \"{spec.Label}\" 값 \"{editText}\" 파싱 실패: {failReason}");
                                return null;
                            }
                            buffer.AddRange(hexBytes);
                            break;
                        }
                }
            }

            byte[] data = buffer.ToArray();
            AppendLog($"[핀패드][{label} 전송Data] len={data.Length} data={FieldEncoding.BytesToDisplayAscii(data)}");
            return data;
        }

        // Pinpad_SendCommand는 SendCommandSafe(리더기용)와 달리 자동 재연결을
        // 하지 않는다 — 핀패드 명령 실패는 대개 조합 시퀀스 자체의 실패
        // (NAK/타임아웃/Tamper 등)이지 포트가 끊긴 것이 아니며, 포트가 열려
        // 있지 않으면 즉시 READER_ERR_PORT_NOT_OPEN을 반환할 뿐 자동으로
        // 복구되지 않는다(PRD §19-18, 명시적 재오픈 필요 — MFC SendToPinpad와 동일 근거).
        private void SendSelectedPinpadCommand()
        {
            if (!_connected)
            {
                AppendLog("[핀패드] 열려 있는 포트가 없습니다 - 먼저 \"열기\"로 포트를 여세요");
                return;
            }

            byte[] data = BuildPinpadSendBuffer(out string label);
            if (data == null)
            {
                return;
            }

            int result = ReaderSerialNative.Pinpad_SendCommand(_readerId, (byte)_currentPinpadCommandCode, data.Length > 0 ? data : null, data.Length);
            AppendLog($"[핀패드][{label}] readerId={_readerId} -> result={ReaderNames.FormatResult(result)}");
        }

        // ================= 사인패드 명령 필드 패널 (P25-5) =================

        private void OnSignpadCommandSelectionChanged()
        {
            int sel = _signpadCommandCombo.SelectedIndex;
            if (sel < 0 || sel >= _signpadCommandCodes.Count)
            {
                return;
            }
            RebuildSignpadFieldPanel(_signpadCommandCodes[sel]);
        }

        private void RebuildSignpadFieldPanel(SignpadCommandCode commandCode)
        {
            _signpadFieldPanel.SuspendLayout();
            _signpadFieldPanel.Controls.Clear();
            _signpadFieldLabels.Clear();
            _signpadFieldEdits.Clear();

            _currentSignpadCommandCode = commandCode;
            _currentSignpadFieldSpecs = SignpadFieldSpecs.GetSignpadCommandFieldSpecs(commandCode);

            if (_currentSignpadFieldSpecs.Count == 0)
            {
                // 0xA2/0xAC(찌르기 명령)가 여기 해당한다 - 필드가 없으므로
                // BuildSignpadSendBuffer가 자연히 길이 0 배열을 만든다.
                var notice = new Label { Text = "이 명령은 Data 필드가 없습니다.", Left = 8, Top = 8, Width = 320, AutoSize = true };
                _signpadFieldPanel.Controls.Add(notice);
                _signpadFieldPanel.ResumeLayout();
                return;
            }

            const int rowHeight = 26;
            const int labelWidth = 210;
            const int editLeft = 215;
            const int editWidth = 110;

            int top = 8;
            foreach (SignpadFieldSpec spec in _currentSignpadFieldSpecs)
            {
                // LITERAL_BYTE(FS 구분자 등)는 입력란을 두지 않는다 - 매번
                // 타이핑하게 하면 오입력만 부르므로 SignpadFieldSpecs가 자동으로
                // 채운다(SignpadFieldSpecs.cs 주석 참조). 필드 스펙 순서 자체는
                // BuildSignpadSendBuffer가 그대로 다시 순회하므로 여기서 건너뛰어도
                // 최종 Data 순서에는 영향이 없다.
                if (spec.Kind == SignpadFieldKind.LITERAL_BYTE)
                {
                    continue;
                }

                var label = new Label { Text = spec.Label, Left = 8, Top = top + 3, Width = labelWidth, Height = rowHeight - 4 };
                _signpadFieldPanel.Controls.Add(label);
                _signpadFieldLabels.Add(label);

                var edit = new TextBox { Left = editLeft, Top = top, Width = editWidth, Text = spec.DefaultValue };
                _signpadFieldPanel.Controls.Add(edit);
                _signpadFieldEdits.Add(edit);

                top += rowHeight;
            }

            _signpadFieldPanel.ResumeLayout();
        }

        // _signpadFieldEdits는 LITERAL_BYTE를 건너뛰고 만들어졌으므로
        // SignpadFieldSpecs.TryBuildDataBytes가 기대하는 "CHAR_FIXED/HEX_BINARY
        // 필드만 순서대로 담긴 values 목록"과 이미 정확히 대응한다.
        private byte[] BuildSignpadSendBuffer(out string label)
        {
            label = SignpadCommandNames.DisplayName(_currentSignpadCommandCode);

            var values = new List<string>();
            foreach (TextBox edit in _signpadFieldEdits)
            {
                values.Add(edit.Text);
            }

            if (!SignpadFieldSpecs.TryBuildDataBytes(_currentSignpadFieldSpecs, values, out byte[] data, out string failReason))
            {
                AppendLog($"[사인패드][{label} 전송 중단] {failReason}");
                return null;
            }

            AppendLog($"[사인패드][{label} 전송Data] len={data.Length} data={FieldEncoding.BytesToDisplayAscii(data)}");
            return data;
        }

        // Signpad_SendCommand는 Pinpad_SendCommand와 동일한 이유로
        // SendCommandSafe(리더기 전용 자동 재연결)의 대상이 아니다 - 포트가
        // 열려 있지 않으면 즉시 READER_ERR_PORT_NOT_OPEN을 반환할 뿐 자동으로
        // 복구되지 않는다(PRD §19-18).
        private void SendSelectedSignpadCommand()
        {
            if (!_connected)
            {
                AppendLog("[사인패드] 열려 있는 포트가 없습니다 - 먼저 \"열기\"로 포트를 여세요");
                return;
            }

            byte[] data = BuildSignpadSendBuffer(out string label);
            if (data == null)
            {
                return;
            }

            // 0xA1(서명 입력)/0xA6(현금카드 난수) 전송 시 캔버스를 새 세션으로
            // 초기화한다(P25-5 세션 경계 규칙 - 실행계획서_사인패드.md P25-5).
            if (_currentSignpadCommandCode == SignpadCommandCode.SIGNPAD_CMD_SIGN_INPUT ||
                _currentSignpadCommandCode == SignpadCommandCode.SIGNPAD_CMD_CASH_RANDOM)
            {
                _signatureCanvas.BeginSigningSession();
            }

            int result = ReaderSerialNative.Signpad_SendCommand(_readerId, (byte)_currentSignpadCommandCode, data.Length > 0 ? data : null, data.Length);
            AppendLog($"[사인패드][{label}] readerId={_readerId} -> result={ReaderNames.FormatResult(result)}");
        }

        // ================= CALLBACK =================

        // 리더기 수신 스레드에서 직접 호출된다. 여기서 UI 컨트롤을 절대
        // 건드리지 않는다 — data를 즉시 배열로 복사한 뒤 Control.BeginInvoke로
        // UI 스레드에 위임한다(MFC 버전이 PostMessage로 위임하는 것과 동일한
        // 원리, CLAUDE.md/PRD SS7.6).
        //
        // data는 이 함수가 실행되는 동안에만 유효하다 — 함수가 반환된 직후
        // DLL이 내부 임시 버퍼를 0으로 지우고 정리하므로, 반드시 이 안에서
        // Marshal.Copy로 즉시 복사해야 한다(CLAUDE.md "CALLBACK data lifetime").
        private void OnReaderCallback(
            int readerId,
            int eventType,
            byte commandCode,
            IntPtr data,
            int dataLength,
            IntPtr userContext)
        {
            byte[] copy = Array.Empty<byte>();
            if (dataLength > 0 && data != IntPtr.Zero)
            {
                copy = new byte[dataLength];
                Marshal.Copy(data, copy, 0, dataLength);
            }

            try
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() => HandleReaderEventOnUiThread(readerId, eventType, commandCode, copy)));
                }
            }
            catch (ObjectDisposedException)
            {
                // 폼이 닫히는 도중 마지막 CALLBACK이 도착한 경우 — 무시한다.
            }
            catch (InvalidOperationException)
            {
                // 핸들이 아직 파괴 중인 경우도 동일하게 무시한다.
            }
        }

        // 반드시 UI 스레드에서만 실행된다(위 BeginInvoke를 통해서만 호출됨).
        private void HandleReaderEventOnUiThread(int readerId, int eventType, byte commandCode, byte[] data)
        {
            string ascii = FieldEncoding.BytesToDisplayAscii(data);
            string line = $"readerId={readerId} eventType={ReaderNames.FormatEventType(eventType)} " +
                          $"commandCode=0x{commandCode:X2} " +
                          $"dataLength={data.Length} data={ascii}";
            AppendLog(line);

            if (eventType == (int)ReaderEventType.READER_EVENT_RECEIVE_ERROR && readerId == _readerId)
            {
                _portError = true;
                UpdateStatusLabel();
            }
        }

        // 핀패드 수신 스레드에서 직접 호출된다. OnReaderCallback과 동일한
        // 이유로 여기서 UI를 건드리지 않고 즉시 Marshal.Copy로 복사한 뒤
        // BeginInvoke로 UI 스레드에 위임한다(CLAUDE.md CALLBACK 데이터 수명 규칙).
        private void OnPinpadCallback(
            int readerId,
            int eventType,
            byte commandCode,
            IntPtr data,
            int dataLength,
            IntPtr userContext)
        {
            byte[] copy = Array.Empty<byte>();
            if (dataLength > 0 && data != IntPtr.Zero)
            {
                copy = new byte[dataLength];
                Marshal.Copy(data, copy, 0, dataLength);
            }

            try
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() => HandlePinpadEventOnUiThread(readerId, eventType, commandCode, copy)));
                }
            }
            catch (ObjectDisposedException)
            {
                // 폼이 닫히는 도중 마지막 CALLBACK이 도착한 경우 — 무시한다.
            }
            catch (InvalidOperationException)
            {
                // 핸들이 아직 파괴 중인 경우도 동일하게 무시한다.
            }
        }

        // 반드시 UI 스레드에서만 실행된다. MFC OnPinpadEvent와 동일한 로그
        // 형식. 2026-08-12 PINPAD_CALLBACK 전면 재설계로 failInfo(3byte) payload
        // 개념이 완전히 제거됐다 - eventType 자체가 실패 원인을 표현하므로
        // data[2]를 파싱할 필요가 없다. data는 PINPAD_EVENT_RESPONSE일 때만
        // 실제 응답 데이터고, 그 외 모든 이벤트는 항상 비어 있다(리더기와 동일한
        // 패턴) - 그래서 항상 raw ASCII로 그대로 표시하면 된다(PINPAD_EVENT_RESPONSE가
        // 아니면 자연히 "(none)" 형태가 된다).
        private void HandlePinpadEventOnUiThread(int readerId, int eventType, byte commandCode, byte[] data)
        {
            string dataText = FieldEncoding.BytesToDisplayAscii(data);

            string line = $"[핀패드] readerId={readerId} eventType={ReaderNames.FormatPinpadEventType(eventType)} " +
                          $"commandCode={ReaderNames.FormatPinpadCommandCode(commandCode)} dataLength={data.Length} data={dataText}";
            AppendLog(line);
        }

        // 사인패드 수신 스레드에서 직접 호출된다(P25-5).
        //
        // 좌표 이벤트(SIGNPAD_EVENT_COORD/_COORD_CLEAR)는 BeginInvoke를 쓰지
        // 않는다 - BeginInvoke는 UI 메시지 큐에 얹히는데 서명 좌표는 초당
        // 수백 건 도착할 수 있어(PRD §11-8) 다른 UI 이벤트를 밀어내고 지연이
        // 누적된다. 대신 SignatureCanvas 전용 lock 아래에서 버퍼에 push만 하고
        // 즉시 반환한다(위 OnPinpadCallback의 BeginInvoke 패턴을 여기서
        // 그대로 복사하면 안 되는 이유가 바로 이것이다).
        //
        // 종결 이벤트(그 외 전부)는 기존과 동일하게 BeginInvoke로 UI 스레드에
        // 위임해 로그를 남긴다(빈도가 낮다) - 다만 "세션 종료" 판정
        // 자체(EndSigningSession)는 그 지연을 기다리지 않고 이 콜백 스레드에서
        // 즉시 동기 호출한다. 종결 이벤트가 BeginInvoke 큐에 걸려 있는 동안
        // 같은 콜백 스레드에서 먼저 도착하는 지연 COORD가 있을 수 있는데,
        // UI 스레드에서만 세션 종료를 판정하면 그 지연 COORD를 걸러내지
        // 못한다(PRD_사인패드.md §7.2.1 "종결 CALLBACK 이후 도착하는
        // COORD/COORD_CLEAR는 무시할 것" 지침).
        private void OnSignpadCallback(
            int readerId,
            int eventType,
            byte commandCode,
            IntPtr data,
            int dataLength,
            IntPtr userContext)
        {
            if (eventType == (int)SignpadEventType.SIGNPAD_EVENT_COORD)
            {
                if (dataLength == 2 && data != IntPtr.Zero)
                {
                    byte[] xy = new byte[2];
                    Marshal.Copy(data, xy, 0, 2);
                    _signatureCanvas.PushPoint(xy[0], xy[1]);
                }
                return;
            }

            if (eventType == (int)SignpadEventType.SIGNPAD_EVENT_COORD_CLEAR)
            {
                _signatureCanvas.ClearPointsForCorrection();
                return;
            }

            _signatureCanvas.EndSigningSession();

            byte[] copy = Array.Empty<byte>();
            if (dataLength > 0 && data != IntPtr.Zero)
            {
                copy = new byte[dataLength];
                Marshal.Copy(data, copy, 0, dataLength);
            }

            try
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() => HandleSignpadEventOnUiThread(readerId, eventType, commandCode, copy)));
                }
            }
            catch (ObjectDisposedException)
            {
                // 폼이 닫히는 도중 마지막 CALLBACK이 도착한 경우 — 무시한다.
            }
            catch (InvalidOperationException)
            {
                // 핸들이 아직 파괴 중인 경우도 동일하게 무시한다.
            }
        }

        // 0xB2(서명 전송 응답) Data 레이아웃 - signpad-spec-expert로 SPEC
        // §5.3.2 확인 완료(2026-09-08): 제품코드및버전(16Byte,Char) +
        // 서명데이터길이(2Byte,Bin,빅엔디안) + 서명데이터(가변) + FS(1Byte,0x1C)
        // + 해쉬코드결과값(32Byte,Char). 실측 샘플 전문(DOC/사인패드
        // 샘플전문.txt)의 dataLength=75(16+2+24+1+32) 사례로 오프셋까지
        // 교차 확인됨.
        private const byte SignDataResponseCode = 0xB2;
        private const int SignB2ProductCodeLen = 16;
        private const int SignB2LengthFieldLen = 2;
        private const int SignB2HashLen = 32;
        private const int SignB2FsLen = 1;

        // 서명 데이터 본문/해쉬 값 자체는 표시하지 않고 필드 구조 요약만
        // 만든다(PRD §14.3, MFC P25-2와 동일 규칙). 구조가 SPEC 실측과
        // 안 맞으면 절대 추측하지 않고 false를 반환한다(방어적 처리) -
        // 호출자가 길이만 표시하는 폴백 문구로 대체한다.
        private static bool TryFormatSignB2Summary(byte[] data, out string summary)
        {
            summary = null;
            if (data == null || data.Length < SignB2ProductCodeLen + SignB2LengthFieldLen)
            {
                return false;
            }

            int sigLen = (data[SignB2ProductCodeLen] << 8) | data[SignB2ProductCodeLen + 1];
            int expectedTotal = SignB2ProductCodeLen + SignB2LengthFieldLen + sigLen + SignB2FsLen + SignB2HashLen;
            if (sigLen < 0 || expectedTotal != data.Length)
            {
                return false;
            }

            byte[] productCodeBytes = new byte[SignB2ProductCodeLen];
            Array.Copy(data, 0, productCodeBytes, 0, SignB2ProductCodeLen);
            string productCode = FieldEncoding.BytesToDisplayAscii(productCodeBytes).Trim();

            summary = $"제품코드={productCode} 서명데이터길이={sigLen} 해쉬32Byte=존재(본문 비표시)";
            return true;
        }

        // 반드시 UI 스레드에서만 실행된다(위 BeginInvoke를 통해서만 호출됨).
        // 2026-08-12 PINPAD_CALLBACK 재설계와 동일하게 commandCode는 항상
        // "수신한 실제 응답 코드"다(사인패드는 핀패드와 달리 리더기 규약을
        // 따른다 - PRD_사인패드.md §8.4). data는 SIGNPAD_EVENT_RESPONSE일
        // 때만 실제 응답 데이터이고, 그 외 이벤트는 항상 비어 있다.
        private void HandleSignpadEventOnUiThread(int readerId, int eventType, byte commandCode, byte[] data)
        {
            string line;

            if (eventType == (int)SignpadEventType.SIGNPAD_EVENT_RESPONSE && commandCode == SignDataResponseCode)
            {
                // 0xB2 응답은 서명 데이터 본문을 로그에 남기지 않는다(PRD §14.3) -
                // 필드 구조 요약만 남긴다.
                if (TryFormatSignB2Summary(data, out string summary))
                {
                    line = $"[사인패드] readerId={readerId} eventType={ReaderNames.FormatSignpadEventType(eventType)} " +
                           $"commandCode={ReaderNames.FormatSignpadCommandCode(commandCode)} {summary}";
                }
                else
                {
                    line = $"[사인패드] readerId={readerId} eventType={ReaderNames.FormatSignpadEventType(eventType)} " +
                           $"commandCode={ReaderNames.FormatSignpadCommandCode(commandCode)} " +
                           $"구조 파싱 실패 - dataLength={data.Length}만 표시(서명 데이터 본문 비표시)";
                }
                AppendLog(line);
                return;
            }

            line = $"[사인패드] readerId={readerId} eventType={ReaderNames.FormatSignpadEventType(eventType)} " +
                          $"commandCode={ReaderNames.FormatSignpadCommandCode(commandCode)} dataLength={data.Length} " +
                          "(서명 데이터 본문은 표시하지 않음)";
            AppendLog(line);
        }
    }
}
