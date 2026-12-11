using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Windows.Forms;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 가짜 서버 창. 사람은 여기서 시나리오·파일·버전 표를 고르고, 하네스는 제어 주소(/__mock/...)로 바꾼다.
    /// 서버 쪽 이벤트는 연결 스레드에서 오므로 화면 갱신은 전부 BeginInvoke로 넘긴다.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const string ApiDefault = "(시나리오 기본)";

        private readonly StartupOptions _options;
        private readonly MockState _state = new MockState();
        private readonly MockHttpServer _server;

        private readonly NumericUpDown _port = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = 80 };
        private readonly Button _start = new Button { Text = "시작", AutoSize = true };
        private readonly Button _stop = new Button { Text = "정지", AutoSize = true };
        private readonly Label _status = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 3) };

        private readonly ComboBox _scenario = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
        private readonly NumericUpDown _n = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 55 };
        private readonly NumericUpDown _delay = new NumericUpDown { Minimum = 0, Maximum = 600, Width = 60 };
        private readonly ComboBox _api = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
        private readonly Button _apply = new Button { Text = "적용", AutoSize = true };
        private readonly Label _scenarioDesc = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 3), ForeColor = Color.DimGray };

        private readonly TextBox _filePath = new TextBox { ReadOnly = true, Width = 420 };
        private readonly Button _browse = new Button { Text = "파일 선택...", AutoSize = true };
        private readonly Button _defaultFile = new Button { Text = "기본 테스트 zip", AutoSize = true };
        private readonly TextBox _fileInfo = new TextBox { ReadOnly = true, Width = 640, BorderStyle = BorderStyle.None };

        private readonly DataGridView _versions = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = true,
            AllowUserToDeleteRows = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersWidth = 28,
        };

        private readonly ListView _requests = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
        };

        private readonly TextBox _log = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9F),
        };

        /// <summary>요청 객체(참조) → 목록 줄. Seq로 찾지 않는다 — /__mock/reset이 Seq를 1부터 다시 매기므로, 리셋 전에
        /// 시작해 늦게 끝난 요청(delay·stall)이 같은 Seq의 새 줄을 덮어쓸 수 있다(CP2 L-6).</summary>
        private readonly Dictionary<RecordedRequest, ListViewItem> _requestItems = new Dictionary<RecordedRequest, ListViewItem>();
        private bool _loadingVersions;

        public MainForm(StartupOptions options)
        {
            _options = options;
            _server = new MockHttpServer(_state);

            Text = "KFTCTaxCAP RTMS 가짜 서버(테스트 도구) — 실서버 아님";
            Width = 1180;
            Height = 860;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("맑은 고딕", 9F);

            BuildLayout();
            WireEvents();

            _port.Value = options.Port;
            foreach (string name in Scenarios.Names) _scenario.Items.Add(name);
            _scenario.SelectedItem = "normal";
            _api.Items.AddRange(new object[] { ApiDefault, "all", "token", "version", "download", "confirm" });
            _api.SelectedIndex = 0;
            // --versions: 기본 버전 표 중 지정한 버전만 남긴다(P47-7 E2E — 올린 업데이트 zip의 버전을 최신으로 만들기 위함).
            if (options.Versions is { Count: > 0 })
                _state.SetVersions(MockState.DefaultVersions().Where(v => options.Versions.Contains(v.VerCode)));
            LoadVersionGrid(_state.Versions);

            if (!string.IsNullOrEmpty(options.FilePath)) LoadFile(options.FilePath!);
            ShowFileInfo();
            ShowScenario();
            UpdateRunningUi();
        }

        // ---------------------------------------------------------------- 화면 구성

        private void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Padding = new Padding(6) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 경고 띠
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 서버
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 시나리오
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 파일
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 파일 정보
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 리더기 펌웨어 카탈로그(8차 C16)
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 24)); // 버전 표
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 46)); // 요청 기록
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 30)); // 로그

            var banner = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = 30,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(255, 243, 205),
                ForeColor = Color.FromArgb(133, 77, 14),
                Font = new Font("맑은 고딕", 9.5F, FontStyle.Bold),
                Padding = new Padding(8, 0, 0, 0),
                Text = "가짜 서버(테스트 도구) — RTMS ①~④를 흉내 낸다. 127.0.0.1에서만 듣는다. 제어 주소: /__mock/ping · scenario · requests · reset · info · file · versions · expire-tokens",
            };
            root.Controls.Add(banner, 0, 0);

            root.Controls.Add(Row(Caption("서버"), Caption("포트"), _port, _start, _stop, _status), 0, 1);
            root.Controls.Add(Row(Caption("시나리오"), _scenario, Caption("n"), _n, Caption("지연(초, 0=기본)"), _delay,
                Caption("대상 API"), _api, _apply, _scenarioDesc), 0, 2);
            root.Controls.Add(Row(Caption("업데이트 파일"), _filePath, _browse, _defaultFile), 0, 3);
            root.Controls.Add(Row(Caption(""), _fileInfo), 0, 4);
            // 리더기 펌웨어(model_code ≠ P92) — 카탈로그는 코드 고정(ReaderCatalog). ③은 펌웨어 원본 파일(.bin, 계약 C24).
            root.Controls.Add(Row(Caption("리더기 펌웨어"), new Label
            {
                AutoSize = true,
                Margin = new Padding(3, 8, 3, 3),
                ForeColor = Color.DimGray,
                Text = "model_code ≠ " + ReaderCatalog.AppModelCode + " → " + ReaderCatalog.Summary() +
                        " · 그 밖 모델 320 · ③ 메모리 생성 펌웨어 원본 파일(.bin, zip 아님 — 위 파일·표와 무관) · 이상 파일: " +
                       ReaderCatalog.ScenarioFileEmpty + " / " + ReaderCatalog.ScenarioFileLarge + " / " + ReaderCatalog.ScenarioFileZip,
            }), 0, 5);

            _versions.Columns.Add(new DataGridViewTextBoxColumn { Name = "ver", HeaderText = "버전(4자리)", FillWeight = 12 });
            _versions.Columns.Add(new DataGridViewTextBoxColumn { Name = "summary", HeaderText = "progSummary", FillWeight = 33 });
            _versions.Columns.Add(new DataGridViewTextBoxColumn { Name = "detail", HeaderText = "progDetail (줄 구분은 | — 응답에서는 \\r\\n)", FillWeight = 55 });
            root.Controls.Add(Group("버전 표 (앱 P92 — ② updateList · ③ 받을 수 있는 버전 — 편집 즉시 반영)", _versions), 0, 6);

            _requests.Columns.Add("번호", 50);
            _requests.Columns.Add("시각", 95);
            _requests.Columns.Add("API", 75);
            _requests.Columns.Add("요청", 330);
            _requests.Columns.Add("시나리오", 130);
            _requests.Columns.Add("결과", 440);
            root.Controls.Add(Group("요청 기록 (①~④만, 제어 주소 제외)", _requests), 0, 7);
            root.Controls.Add(Group("로그", _log), 0, 8);

            Controls.Add(root);
        }

        private static Label Caption(string text) =>
            new Label { Text = text, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = new Font("맑은 고딕", 9F, FontStyle.Bold) };

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            p.Controls.AddRange(controls);
            return p;
        }

        private static GroupBox Group(string title, Control inner)
        {
            var g = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(6) };
            g.Controls.Add(inner);
            return g;
        }

        // ---------------------------------------------------------------- 이벤트

        private void WireEvents()
        {
            _start.Click += (s, e) => StartServer();
            _stop.Click += (s, e) => _server.Stop();
            _apply.Click += (s, e) => ApplyScenarioFromUi();
            _scenario.SelectedIndexChanged += (s, e) => _scenarioDesc.Text = Scenarios.Describe(_scenario.SelectedItem as string ?? "");
            _browse.Click += (s, e) => BrowseFile();
            _defaultFile.Click += (s, e) => { _state.UseDefaultFile(); ShowFileInfo(); AppendLog("업데이트 파일: 기본 테스트 zip으로 되돌림"); };

            _versions.CellValueChanged += (s, e) => ApplyVersionGrid();
            _versions.RowsRemoved += (s, e) => ApplyVersionGrid();
            _versions.UserDeletedRow += (s, e) => ApplyVersionGrid();

            _server.Log += msg => Ui(() => AppendLog(msg));
            _server.RunningChanged += () => Ui(UpdateRunningUi);
            _state.ScenarioChanged += () => Ui(ShowScenario);
            _state.FileChanged += () => Ui(ShowFileInfo);
            _state.VersionsChanged += () => Ui(() => LoadVersionGrid(_state.Versions));
            _state.RequestStarted += r => Ui(() => AddRequest(r));
            _state.RequestCompleted += r => Ui(() => UpdateRequest(r));
            _state.RequestsCleared += () => Ui(() => { _requests.Items.Clear(); _requestItems.Clear(); });

            Shown += (s, e) => { if (_options.AutoStart) StartServer(); };
            FormClosing += (s, e) => _server.Stop();
        }

        private void Ui(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); }
            catch (InvalidOperationException) { }
        }

        private void StartServer()
        {
            try
            {
                _server.Start((int)_port.Value);
            }
            catch (SocketException ex)
            {
                AppendLog("시작 실패 — 포트 " + _port.Value + ": " + ex.Message);
                _status.Text = "시작 실패";
                _status.ForeColor = Color.Firebrick;
            }
        }

        private void UpdateRunningUi()
        {
            bool running = _server.IsRunning;
            _start.Enabled = !running;
            _stop.Enabled = running;
            _port.Enabled = !running;
            _status.Text = running ? "실행 중 — http://127.0.0.1:" + _server.Port : "정지됨";
            _status.ForeColor = running ? Color.ForestGreen : Color.DimGray;
        }

        private void ApplyScenarioFromUi()
        {
            string name = _scenario.SelectedItem as string ?? "normal";
            int? n = _n.Value > 0 ? (int)_n.Value : (int?)null;
            int? delay = _delay.Value > 0 ? (int)_delay.Value : (int?)null;
            string? api = _api.SelectedItem as string;
            if (api == ApiDefault) api = null;
            var s = Scenarios.Create(name, n, delay, api, out string? err);
            if (err != null) { AppendLog("시나리오 변경 실패: " + err); return; }
            _state.SetScenario(s);
            AppendLog("시나리오 변경(창): " + s.Name + " 대상=" + string.Join(",", s.Targets) +
                      (s.N > 0 ? " n=" + s.N : "") + (Scenarios.EffectiveDelay(s) > 0 ? " delay=" + Scenarios.EffectiveDelay(s) + "초" : ""));
        }

        private void ShowScenario()
        {
            ScenarioSetting s = _state.Scenario;
            if (!Equals(_scenario.SelectedItem, s.Name)) _scenario.SelectedItem = s.Name;
            _scenarioDesc.Text = "현재: " + s.Name + " [" + string.Join(",", s.Targets) + "]" +
                                 (s.N > 0 ? " n=" + s.N : "") +
                                 (Scenarios.EffectiveDelay(s) > 0 ? " delay=" + Scenarios.EffectiveDelay(s) + "초" : "") +
                                 " — " + Scenarios.Describe(s.Name);
        }

        // ---------------------------------------------------------------- 파일

        private void BrowseFile()
        {
            using (var dlg = new OpenFileDialog { Title = "③에 실어 보낼 업데이트 파일", Filter = "zip 파일 (*.zip)|*.zip|모든 파일 (*.*)|*.*" })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) LoadFile(dlg.FileName);
            }
        }

        private void LoadFile(string path)
        {
            try
            {
                var f = _state.LoadFile(path);
                AppendLog("업데이트 파일: " + f.Source + " (" + f.Bytes.Length + "바이트, SHA-256 " + f.Sha256 + ")");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                AppendLog("파일 읽기 실패 — 기본 테스트 zip을 쓴다: " + path + " — " + ex.Message);
                _state.UseDefaultFile();
            }
            ShowFileInfo();
        }

        private void ShowFileInfo()
        {
            UpdateFile f = _state.File;
            _filePath.Text = f.Source;
            _fileInfo.Text = "크기 " + f.Bytes.Length.ToString("N0") + "바이트   SHA-256 " + f.Sha256;
        }

        // ---------------------------------------------------------------- 버전 표

        private void LoadVersionGrid(IEnumerable<VersionEntry> entries)
        {
            _loadingVersions = true;
            try
            {
                _versions.Rows.Clear();
                foreach (var v in entries)
                    _versions.Rows.Add(v.VerCode, v.Summary, v.Detail.Replace("\r\n", "|"));
            }
            finally
            {
                _loadingVersions = false;
            }
        }

        private void ApplyVersionGrid()
        {
            if (_loadingVersions) return;
            var list = new List<VersionEntry>();
            var invalid = new List<string>();
            foreach (DataGridViewRow row in _versions.Rows)
            {
                if (row.IsNewRow) continue;
                string ver = Convert.ToString(row.Cells[0].Value)?.Trim() ?? "";
                string summary = Convert.ToString(row.Cells[1].Value) ?? "";
                string detail = (Convert.ToString(row.Cells[2].Value) ?? "").Replace("|", "\r\n");
                if (ver.Length == 0 && summary.Length == 0 && detail.Length == 0) continue;
                if (!VersionEntry.IsValidCode(ver)) { invalid.Add(ver.Length == 0 ? "(빈 값)" : ver); continue; }
                list.Add(new VersionEntry(ver, summary, detail));
            }
            _state.SetVersions(list);
            var applied = _state.Versions;
            AppendLog("버전 표 반영: " + (applied.Count == 0 ? "(없음)" : string.Join(", ", applied.Select(v => v.VerCode))) +
                      (invalid.Count > 0 ? " — 4자리 숫자가 아니라 빠진 줄: " + string.Join(", ", invalid) : ""));
        }

        // ---------------------------------------------------------------- 요청 기록 · 로그

        private void AddRequest(RecordedRequest r)
        {
            var item = new ListViewItem(new[]
            {
                r.Seq.ToString(),
                r.Time.ToString("HH:mm:ss.fff"),
                r.Api ?? "(없음)",
                r.Method + " " + r.Target,
                r.Scenario,
                r.Outcome,
            });
            _requestItems[r] = item;
            _requests.Items.Add(item);
            item.EnsureVisible();
        }

        private void UpdateRequest(RecordedRequest r)
        {
            bool shown = _requestItems.TryGetValue(r, out var item);
            if (shown) item!.SubItems[5].Text = r.Outcome;
            AppendLog("#" + r.Seq + (shown ? "" : "(리셋 전 요청)") + " " + r.Method + " " + r.Path + ModelCodeNote(r) + " → " + r.Outcome);
        }

        /// <summary>②③④ 로그 줄에 model_code를 보인다(8차 C16 — 앱 P92 / 리더기 구분).</summary>
        private static string ModelCodeNote(RecordedRequest r)
        {
            if (r.Api == null || r.Api == MockConstants.ApiToken) return "";
            foreach (string pair in r.Query.Split('&'))
            {
                if (pair.StartsWith(MockConstants.FModelCode + "=", StringComparison.Ordinal))
                    return " [model_code=" + Uri.UnescapeDataString(pair.Substring(MockConstants.FModelCode.Length + 1).Replace('+', ' ')) + "]";
            }
            return " [model_code 없음]";
        }

        private void AppendLog(string message)
        {
            if (_log.TextLength > 200000) _log.Clear();
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine);
        }
    }
}
