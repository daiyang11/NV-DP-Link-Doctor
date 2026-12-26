using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NvDpLinkDoctor
{
    internal sealed class MainForm : Form
    {
        private static readonly Color BgDark = Color.FromArgb(15, 23, 42);
        private static readonly Color CardBg = Color.FromArgb(30, 41, 59);
        private static readonly Color CardAlt = Color.FromArgb(24, 34, 52);
        private static readonly Color TextMain = Color.FromArgb(241, 245, 249);
        private static readonly Color TextSub = Color.FromArgb(148, 163, 184);
        private static readonly Color AccentBlue = Color.FromArgb(56, 189, 248);
        private static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);
        private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color AccentRed = Color.FromArgb(239, 68, 68);

        private readonly AppConfig _cfg;
        private readonly bool _isAdmin;
        private readonly EventWaitHandle _showEvent;
        private readonly NvApiInterop _nvApi = new NvApiInterop();
        private readonly AntiBsodFuse _fuse = new AntiBsodFuse();
        private readonly SystemGuard _guard;
        private readonly NotifyIcon _tray;
        private readonly System.Windows.Forms.Timer _uiTimer;

        private List<MonitorInfo> _monitors = new List<MonitorInfo>();
        private MonitorInfo _selectedMonitor;
        private NvDisplayBinding _binding;
        private DiagnosticReport _lastReport;
        private EdidRedlineAnalysis _lastEdidAnalysis;

        private bool _allowExit;
        private bool _balloonShown;
        private bool _suppressSliderSync;
        private bool _suppressMonitorChange;
        private bool _suppressAutoStartEvent;
        private float _dpiScale = 1.0f;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        // Top bar controls
        private ComboBox _cboMonitors;
        private Label _lblAdminBadge;
        private Button _btnElevate;
        private Button _btnLang;
        private Button _btnRefresh;

        private TabControl _tabs;
        private Label _lblStatus;

        // Tab 1: Diagnostics
        private Label _lblModeSummary;
        private Label _lblLinkSummary;
        private Label _lblCapSummary;
        private Label _lblHealthSummary;
        private Label _lblErrorsSummary;
        private Label _lblNonCleanBanner;
        private DataGridView _gridVbios;
        private Button _btnClearErr;

        // Tab 2: Tuner
        private Label _lblFuseBanner;
        private Button _btnTunerElevate;
        private Label _lblPeakBudget;
        private TrackBar _trkDc;
        private NumericUpDown _numDc;
        private TrackBar _trkPe;
        private NumericUpDown _numPe;
        private TrackBar _trkTxPu;
        private NumericUpDown _numTxPu;
        private CheckBox _chkSlot21;
        private CheckBox _chkSlot20;
        private CheckBox _chkSlot12;
        private CheckBox _chkSlot30;
        private Button _btnApplySignal;
        private Button _btnWizard;
        private Button _btnRestoreRm;

        // Tab 3: EDID
        private Label _lblEdidDiagnosis;
        private DataGridView _gridEdid;
        private Button _btnEdidApply;
        private Button _btnEdidRestore;
        private CheckBox _chkSsc;

        // Tab 4: Guard
        private CheckBox _chkAutoStart;
        private Button _btnCompleteReset;
        private TextBox _txtGuardLog;

        public MainForm(bool startInTray, EventWaitHandle showEvent)
        {
            _cfg = AppConfig.Load();
            I18n.ApplyConfiguredLanguage(_cfg.Language);
            _isAdmin = NativeDisplayApi.IsRunningAsAdmin();
            _showEvent = showEvent;

            _guard = new SystemGuard(AppendGuardLog, OnGuardEventTriggered);

            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = CreateGraphics())
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);

            Text = I18n.T("app_title");
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int targetW = Math.Min(S(1020), (int)(wa.Width * 0.92));
            int targetH = Math.Min(S(750), (int)(wa.Height * 0.92));
            ClientSize = new Size(targetW, targetH);
            MinimumSize = new Size(Math.Min(S(960), targetW), Math.Min(S(680), targetH));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextMain;
            Font = new Font("Microsoft YaHei UI", 9.0f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildLayout();

            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add(I18n.T("tray_open"), null, delegate { ShowFromTray(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(I18n.T("tray_exit"), null, delegate { _allowExit = true; Close(); });

            _tray = new NotifyIcon
            {
                Icon = Icon ?? SystemIcons.Application,
                Text = "NV-DP-Link-Doctor",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            _tray.DoubleClick += delegate { ShowFromTray(); };

            // Event-driven guard (zero AUX polling)
            if (_cfg.GuardEnabled && _isAdmin)
                _guard.Attach();

            // UI telemetry timer: only updates when window is visible AND on Diagnostics tab
            _uiTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _uiTimer.Tick += delegate
            {
                if (Visible && WindowState != FormWindowState.Minimized && _tabs.SelectedIndex == 0)
                    RefreshDiagnostics(false);
            };
            _uiTimer.Start();

            if (_showEvent != null)
            {
                Thread waiter = new Thread(WaitForShowSignal) { IsBackground = true };
                waiter.Start();
            }

            Load += delegate
            {
                ReloadMonitorsAndRefresh();
                if (startInTray)
                {
                    ShowInTaskbar = false;
                    WindowState = FormWindowState.Minimized;
                    Hide();
                }
            };
        }

        private void RebuildForLanguageToggle()
        {
            _cfg.Language = I18n.IsChinese ? "en" : "zh";
            I18n.ApplyConfiguredLanguage(_cfg.Language);
            _cfg.Save();

            Controls.Clear();
            Text = I18n.T("app_title");
            BuildLayout();
            ReloadMonitorsAndRefresh();
        }

        private void BuildLayout()
        {
            Panel topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(60),
                BackColor = CardAlt,
                Padding = new Padding(S(12), S(10), S(12), S(10))
            };

            Label lblMon = new Label
            {
                Text = I18n.T("lbl_monitor"),
                Location = new Point(S(12), S(18)),
                Size = new Size(S(100), S(24)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = TextMain
            };

            _cboMonitors = new ComboBox
            {
                Location = new Point(S(114), S(16)),
                Size = new Size(S(430), S(28)),
                DropDownWidth = S(520),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = CardBg,
                ForeColor = TextMain
            };
            _cboMonitors.SelectedIndexChanged += delegate
            {
                if (_suppressMonitorChange) return;
                if (_cboMonitors.SelectedIndex >= 0 && _cboMonitors.SelectedIndex < _monitors.Count)
                {
                    _selectedMonitor = _monitors[_cboMonitors.SelectedIndex];
                    _cfg.TargetDisplayKey = _selectedMonitor.DisplayKey;
                    _cfg.Save();
                    RefreshDiagnostics(true);
                    RefreshEdidTab();
                }
            };

            _btnRefresh = MakeButton(I18n.T("btn_refresh"), S(552), S(15), S(72), S(30), Color.FromArgb(51, 65, 85));
            _btnRefresh.Click += delegate { ReloadMonitorsAndRefresh(); };

            _lblAdminBadge = new Label
            {
                Location = new Point(S(632), S(16)),
                Size = new Size(S(160), S(28)),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Bold),
                BackColor = _isAdmin ? Color.FromArgb(6, 78, 59) : Color.FromArgb(120, 53, 15),
                ForeColor = _isAdmin ? Color.FromArgb(110, 231, 183) : Color.FromArgb(253, 230, 138),
                Text = _isAdmin ? I18n.T("admin_yes") : I18n.T("admin_no")
            };

            _btnElevate = MakeButton(I18n.T("btn_elevate"), S(798), S(15), S(136), S(30), Color.FromArgb(217, 119, 6));
            _btnElevate.Visible = !_isAdmin;
            _btnElevate.Click += delegate { RequestElevation(); };

            _btnLang = MakeButton(I18n.T("lang_toggle"), S(940), S(15), S(68), S(30), Color.FromArgb(51, 65, 85));
            _btnLang.Click += delegate { RebuildForLanguageToggle(); };

            topBar.Controls.AddRange(new Control[] { lblMon, _cboMonitors, _btnRefresh, _lblAdminBadge, _btnElevate, _btnLang });

            Panel statusBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(30),
                BackColor = CardAlt
            };
            _lblStatus = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(S(12), S(5), S(12), 0),
                ForeColor = AccentGreen,
                Text = I18n.T("status_ready")
            };
            statusBar.Controls.Add(_lblStatus);

            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 9.2f)
            };

            TabPage tabDiag = CreateTabPage(I18n.T("tab_diag"));
            TabPage tabTuner = CreateTabPage(I18n.T("tab_tuner"));
            TabPage tabEdid = CreateTabPage(I18n.T("tab_edid"));
            TabPage tabGuard = CreateTabPage(I18n.T("tab_guard"));

            BuildDiagnosticsTab(tabDiag);
            BuildTunerTab(tabTuner);
            BuildEdidTab(tabEdid);
            BuildGuardTab(tabGuard);

            _tabs.TabPages.AddRange(new TabPage[] { tabDiag, tabTuner, tabEdid, tabGuard });
            _tabs.SelectedIndexChanged += delegate
            {
                if (_tabs.SelectedIndex == 0) RefreshDiagnostics(false);
                else if (_tabs.SelectedIndex == 2) RefreshEdidTab();
            };

            Controls.Add(_tabs);
            Controls.Add(topBar);
            Controls.Add(statusBar);
            DisableMnemonicsRecursive(this);
        }

        private static void DisableMnemonicsRecursive(Control root)
        {
            if (root is Label) ((Label)root).UseMnemonic = false;
            else if (root is ButtonBase) ((ButtonBase)root).UseMnemonic = false;
            foreach (Control child in root.Controls)
                DisableMnemonicsRecursive(child);
        }

        private TabPage CreateTabPage(string title)
        {
            TabPage tp = new TabPage(title)
            {
                BackColor = BgDark,
                ForeColor = TextMain,
                Padding = new Padding(S(10)),
                AutoScroll = true
            };
            return tp;
        }

        private Panel CreateCard(Control parent, int x, int y, int w, int h, string title)
        {
            Panel p = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = CardBg
            };
            if (!string.IsNullOrEmpty(title))
            {
                Label lbl = new Label
                {
                    Text = title,
                    Location = new Point(S(14), S(10)),
                    Size = new Size(w - S(28), S(24)),
                    Font = new Font("Microsoft YaHei UI", 9.6f, FontStyle.Bold),
                    ForeColor = AccentBlue
                };
                p.Controls.Add(lbl);
            }
            parent.Controls.Add(p);
            return p;
        }

        private Button MakeButton(string text, int x, int y, int w, int h, Color bg)
        {
            Button b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold)
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void BuildDiagnosticsTab(TabPage tab)
        {
            Panel c1 = CreateCard(tab, S(12), S(8), S(970), S(86), I18n.T("diag_mode_card"));
            _lblModeSummary = new Label { Location = new Point(S(14), S(35)), Size = new Size(S(942), S(22)), ForeColor = TextMain, Text = "-" };
            _lblLinkSummary = new Label { Location = new Point(S(14), S(58)), Size = new Size(S(942), S(22)), ForeColor = TextSub, Text = "-" };
            c1.Controls.AddRange(new Control[] { _lblModeSummary, _lblLinkSummary });

            Panel c2 = CreateCard(tab, S(12), S(102), S(970), S(90), I18n.T("diag_cap_card"));
            _lblCapSummary = new Label { Location = new Point(S(14), S(35)), Size = new Size(S(942), S(48)), ForeColor = TextMain, Text = "-" };
            c2.Controls.Add(_lblCapSummary);

            Panel c3 = CreateCard(tab, S(12), S(200), S(970), S(88), I18n.T("diag_health_card"));
            _lblHealthSummary = new Label { Location = new Point(S(14), S(35)), Size = new Size(S(768), S(22)), ForeColor = TextMain, Text = "-" };
            _lblErrorsSummary = new Label
            {
                Location = new Point(S(14), S(59)),
                Size = new Size(S(768), S(22)),
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 9.4f, FontStyle.Bold),
                Text = "-"
            };
            _btnClearErr = MakeButton(I18n.T("btn_clear_err"), S(800), S(40), S(154), S(36), Color.FromArgb(51, 65, 85));
            _btnClearErr.Click += delegate
            {
                if (DpcdDiagnostics.ClearSymbolErrors(_nvApi, _binding))
                {
                    SetStatus(I18n.IsChinese ? "已清零 DPCD 0x0210 误码计数。" : "Cleared DPCD 0x0210 symbol errors.", AccentGreen);
                    RefreshDiagnostics(false);
                }
            };
            c3.Controls.AddRange(new Control[] { _lblHealthSummary, _lblErrorsSummary, _btnClearErr });

            Panel c4 = CreateCard(tab, S(12), S(296), S(970), S(212), I18n.T("diag_table_card"));
            _lblNonCleanBanner = new Label
            {
                Location = new Point(S(14), S(32)),
                Size = new Size(S(942), S(28)),
                ForeColor = AccentAmber,
                Font = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold),
                Visible = false
            };

            _gridVbios = new DataGridView
            {
                Location = new Point(S(14), S(62)),
                Size = new Size(S(942), S(140)),
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                MultiSelect = false,
                RowHeadersVisible = true,
                RowHeadersWidth = S(84),
                ColumnHeadersHeight = S(26),
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = CardAlt,
                GridColor = Color.FromArgb(51, 65, 85),
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = CardAlt,
                    ForeColor = TextMain,
                    SelectionBackColor = CardAlt,
                    SelectionForeColor = TextMain,
                    Alignment = DataGridViewContentAlignment.MiddleCenter
                },
                ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = Color.FromArgb(30, 41, 59),
                    ForeColor = AccentBlue,
                    SelectionBackColor = Color.FromArgb(30, 41, 59),
                    SelectionForeColor = AccentBlue,
                    Alignment = DataGridViewContentAlignment.MiddleCenter
                },
                RowHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = Color.FromArgb(30, 41, 59),
                    ForeColor = AccentBlue,
                    SelectionBackColor = Color.FromArgb(30, 41, 59),
                    SelectionForeColor = AccentBlue
                },
                EnableHeadersVisualStyles = false
            };
            for (int pe = 0; pe < 4; pe++)
                _gridVbios.Columns.Add("PE" + pe, "PE=" + pe);
            for (int vs = 0; vs < 4; vs++)
            {
                int rIdx = _gridVbios.Rows.Add("-", "-", "-", "-");
                _gridVbios.Rows[rIdx].HeaderCell.Value = "VS=" + vs;
                _gridVbios.Rows[rIdx].Height = S(27);
            }
            _gridVbios.ClearSelection();
            c4.Controls.AddRange(new Control[] { _lblNonCleanBanner, _gridVbios });

            Button btnCopy = MakeButton(I18n.T("btn_copy_md"), S(12), S(520), S(210), S(38), Color.FromArgb(2, 132, 199));
            btnCopy.Click += delegate
            {
                if (_lastReport == null) return;
                Clipboard.SetText(DpcdDiagnostics.GenerateSanitizedMarkdownReport(_lastReport));
                SetStatus(I18n.T("msg_copied_report"), AccentGreen);
            };

            Button btnExport = MakeButton(I18n.T("btn_export_md"), S(234), S(520), S(230), S(38), Color.FromArgb(14, 116, 144));
            btnExport.Click += delegate
            {
                if (_lastReport == null) return;
                using (SaveFileDialog sfd = new SaveFileDialog())
                {
                    sfd.Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt";
                    sfd.FileName = "dp_link_diagnostic_report.md";
                    if (sfd.ShowDialog(this) == DialogResult.OK)
                    {
                        string md = DpcdDiagnostics.GenerateSanitizedMarkdownReport(_lastReport);
                        File.WriteAllText(sfd.FileName, md, Encoding.UTF8);
                        SetStatus(I18n.T("msg_saved_report") + sfd.FileName, AccentGreen);
                    }
                }
            };

            tab.Controls.AddRange(new Control[] { btnCopy, btnExport });
        }

        private void BuildTunerTab(TabPage tab)
        {
            Panel bannerCard = CreateCard(tab, S(12), S(10), S(970), S(88), "");
            _lblFuseBanner = new Label
            {
                Location = new Point(S(14), S(12)),
                Size = new Size(S(770), S(64)),
                ForeColor = AccentAmber,
                Font = new Font("Microsoft YaHei UI", 9.3f, FontStyle.Bold),
                Text = I18n.T("fuse_na")
            };
            _btnTunerElevate = MakeButton(I18n.T("btn_elevate"), S(796), S(24), S(158), S(40), Color.FromArgb(217, 119, 6));
            _btnTunerElevate.Visible = !_isAdmin;
            _btnTunerElevate.Click += delegate { RequestElevation(); };
            bannerCard.Controls.AddRange(new Control[] { _lblFuseBanner, _btnTunerElevate });

            Panel cParams = CreateCard(tab, S(12), S(110), S(970), S(210), I18n.T("tuner_params_card"));
            _lblPeakBudget = new Label
            {
                Location = new Point(S(14), S(38)),
                Size = new Size(S(940), S(26)),
                ForeColor = AccentGreen,
                Font = new Font("Microsoft YaHei UI", 9.4f, FontStyle.Bold),
                Text = I18n.T("lbl_peak_budget") + "-"
            };

            Label lDc = new Label { Text = "DriveCurrent (DC)", Location = new Point(S(14), S(80)), Size = new Size(S(160), S(24)), ForeColor = TextMain };
            _trkDc = new TrackBar { Location = new Point(S(180), S(74)), Size = new Size(S(640), S(34)), Minimum = 1, Maximum = 60, Value = 50, TickStyle = TickStyle.None };
            _numDc = new NumericUpDown { Location = new Point(S(836), S(78)), Size = new Size(S(88), S(28)), Minimum = 1, Maximum = 60, Value = 50 };

            Label lPe = new Label { Text = "PreEmphasis (PE)", Location = new Point(S(14), S(124)), Size = new Size(S(160), S(24)), ForeColor = TextMain };
            _trkPe = new TrackBar { Location = new Point(S(180), S(118)), Size = new Size(S(640), S(34)), Minimum = 0, Maximum = 33, Value = 0, TickStyle = TickStyle.None };
            _numPe = new NumericUpDown { Location = new Point(S(836), S(122)), Size = new Size(S(88), S(28)), Minimum = 0, Maximum = 33, Value = 0 };

            Label lTx = new Label { Text = "TxPu", Location = new Point(S(14), S(168)), Size = new Size(S(160), S(24)), ForeColor = TextMain };
            _trkTxPu = new TrackBar { Location = new Point(S(180), S(162)), Size = new Size(S(640), S(34)), Minimum = 0, Maximum = 5, Value = 4, TickStyle = TickStyle.None };
            _numTxPu = new NumericUpDown { Location = new Point(S(836), S(166)), Size = new Size(S(88), S(28)), Minimum = 0, Maximum = 5, Value = 4 };

            BindJointSlider(_trkDc, _numDc, true);
            BindJointSlider(_trkPe, _numPe, false);
            BindSimpleSlider(_trkTxPu, _numTxPu);

            cParams.Controls.AddRange(new Control[] { _lblPeakBudget, lDc, _trkDc, _numDc, lPe, _trkPe, _numPe, lTx, _trkTxPu, _numTxPu });

            Panel cSlots = CreateCard(tab, S(12), S(332), S(970), S(86), I18n.T("tuner_slots_card"));
            _chkSlot21 = new CheckBox { Text = "[2][1]", Location = new Point(S(18), S(44)), Size = new Size(S(110), S(26)), Checked = _cfg.ReinforceSlot21, ForeColor = TextMain };
            _chkSlot20 = new CheckBox { Text = "[2][0]", Location = new Point(S(140), S(44)), Size = new Size(S(110), S(26)), Checked = _cfg.ReinforceSlot20, ForeColor = TextMain };
            _chkSlot12 = new CheckBox { Text = "[1][2]", Location = new Point(S(262), S(44)), Size = new Size(S(110), S(26)), Checked = _cfg.ReinforceSlot12, ForeColor = TextMain };
            _chkSlot30 = new CheckBox { Text = "[3][0]", Location = new Point(S(384), S(44)), Size = new Size(S(110), S(26)), Checked = _cfg.ReinforceSlot30, ForeColor = TextMain };
            EventHandler slotSave = delegate
            {
                _cfg.ReinforceSlot21 = _chkSlot21.Checked;
                _cfg.ReinforceSlot20 = _chkSlot20.Checked;
                _cfg.ReinforceSlot12 = _chkSlot12.Checked;
                _cfg.ReinforceSlot30 = _chkSlot30.Checked;
                _cfg.Save();
            };
            _chkSlot21.CheckedChanged += slotSave;
            _chkSlot20.CheckedChanged += slotSave;
            _chkSlot12.CheckedChanged += slotSave;
            _chkSlot30.CheckedChanged += slotSave;
            cSlots.Controls.AddRange(new Control[] { _chkSlot21, _chkSlot20, _chkSlot12, _chkSlot30 });

            _btnApplySignal = MakeButton(I18n.T("btn_apply_signal"), S(12), S(432), S(300), S(44), Color.FromArgb(2, 132, 199));
            _btnApplySignal.Click += delegate { ApplyCustomSignalWithRollback(); };

            _btnWizard = MakeButton(I18n.T("btn_wizard"), S(326), S(432), S(280), S(44), Color.FromArgb(16, 185, 129));
            _btnWizard.Click += delegate { OpenOptimizerWizard(); };

            _btnRestoreRm = MakeButton(I18n.T("btn_restore_rm"), S(620), S(432), S(362), S(44), Color.FromArgb(100, 116, 139));
            _btnRestoreRm.Click += delegate { RestoreRmSnapshotInteractive(); };

            tab.Controls.AddRange(new Control[] { _btnApplySignal, _btnWizard, _btnRestoreRm });
        }

        private void BuildEdidTab(TabPage tab)
        {
            Panel warnCard = CreateCard(tab, S(12), S(10), S(970), S(82), "");
            Label lblWarn = new Label
            {
                Location = new Point(S(14), S(12)),
                Size = new Size(S(942), S(58)),
                ForeColor = AccentAmber,
                Font = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold),
                Text = I18n.T("edid_warn_banner")
            };
            warnCard.Controls.Add(lblWarn);

            Panel cTimings = CreateCard(tab, S(12), S(102), S(970), S(278), I18n.T("edid_timings_card"));
            _gridEdid = new DataGridView
            {
                Location = new Point(S(14), S(40)),
                Size = new Size(S(942), S(224)),
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                MultiSelect = false,
                RowHeadersVisible = false,
                ColumnHeadersHeight = S(28),
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = CardAlt,
                GridColor = Color.FromArgb(51, 65, 85),
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = CardAlt,
                    ForeColor = TextMain,
                    SelectionBackColor = Color.FromArgb(45, 60, 84),
                    SelectionForeColor = TextMain
                },
                ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = CardBg,
                    ForeColor = AccentBlue,
                    SelectionBackColor = CardBg,
                    SelectionForeColor = AccentBlue
                },
                EnableHeadersVisualStyles = false
            };
            _gridEdid.RowTemplate.Height = S(26);
            _gridEdid.Columns.Add("Src", "Source");
            _gridEdid.Columns.Add("Res", "Resolution");
            _gridEdid.Columns.Add("Hz", "Refresh");
            _gridEdid.Columns.Add("Pclk", "Pixel Clock (MHz)");
            _gridEdid.Columns.Add("Totals", "HT x VT");
            cTimings.Controls.Add(_gridEdid);

            Panel cAct = CreateCard(tab, S(12), S(392), S(970), S(182), I18n.T("edid_action_card"));
            _lblEdidDiagnosis = new Label
            {
                Location = new Point(S(14), S(38)),
                Size = new Size(S(942), S(48)),
                ForeColor = TextMain,
                Text = "-"
            };

            _btnEdidApply = MakeButton(I18n.T("btn_edid_apply"), S(14), S(96), S(280), S(38), Color.FromArgb(14, 116, 144));
            _btnEdidApply.Click += delegate { ApplyEdidPatchInteractive(); };

            _btnEdidRestore = MakeButton(I18n.T("btn_edid_restore"), S(308), S(96), S(260), S(38), Color.FromArgb(100, 116, 139));
            _btnEdidRestore.Click += delegate { RestoreEdidInteractive(); };

            _chkSsc = new CheckBox
            {
                Text = I18n.T("chk_ssc"),
                Location = new Point(S(14), S(144)),
                Size = new Size(S(940), S(28)),
                Checked = _cfg.SscPatchedByTool,
                Enabled = _isAdmin,
                ForeColor = TextMain
            };
            _chkSsc.Click += delegate
            {
                bool target = _chkSsc.Checked;
                string msg;
                bool ok = SystemGuard.SetDisableDownspread(_selectedMonitor != null ? _selectedMonitor.GpuPnpInstanceId : "", target, _cfg, out msg);
                SetStatus(msg, ok ? AccentGreen : AccentRed);
                if (ok && MessageBox.Show(I18n.T("edid_restart_prompt"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    RestartGpuAndRebind();
            };
            cAct.Controls.AddRange(new Control[] { _lblEdidDiagnosis, _btnEdidApply, _btnEdidRestore, _chkSsc });
        }

        private void BuildGuardTab(TabPage tab)
        {
            Panel cGuard = CreateCard(tab, S(12), S(10), S(970), S(204), I18n.T("guard_card"));
            Label lblDesc = new Label
            {
                Location = new Point(S(14), S(40)),
                Size = new Size(S(942), S(54)),
                ForeColor = TextSub,
                Text = I18n.T("guard_desc")
            };

            _chkAutoStart = new CheckBox
            {
                Text = I18n.T("chk_autostart"),
                Location = new Point(S(16), S(102)),
                Size = new Size(S(860), S(28)),
                Checked = _isAdmin && SystemGuard.IsAutoStartEnabled(),
                Enabled = _isAdmin,
                ForeColor = TextMain
            };
            _chkAutoStart.Click += delegate
            {
                if (_suppressAutoStartEvent) return;
                bool want = _chkAutoStart.Checked;
                if (want)
                {
                    if (MessageBox.Show(I18n.T("cold_boot_warn"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    {
                        _suppressAutoStartEvent = true;
                        _chkAutoStart.Checked = false;
                        _suppressAutoStartEvent = false;
                        return;
                    }
                }
                bool ok = SystemGuard.SetAutoStart(want);
                _suppressAutoStartEvent = true;
                _chkAutoStart.Checked = SystemGuard.IsAutoStartEnabled();
                _suppressAutoStartEvent = false;
                if (ok && want) _guard.Attach();
                AppendGuardLog("Auto-start scheduled task " + (want ? "enabled" : "disabled") + " (" + (ok ? "OK" : "FAILED") + ").");
            };

            _btnCompleteReset = MakeButton(I18n.T("btn_complete_reset"), S(16), S(142), S(440), S(42), Color.FromArgb(185, 28, 28));
            _btnCompleteReset.Enabled = _isAdmin;
            _btnCompleteReset.Click += delegate { RunCompleteFactoryReset(); };

            cGuard.Controls.AddRange(new Control[] { lblDesc, _chkAutoStart, _btnCompleteReset });

            Panel cLog = CreateCard(tab, S(12), S(226), S(970), S(332), I18n.T("guard_log_card"));
            _txtGuardLog = new TextBox
            {
                Location = new Point(S(14), S(40)),
                Size = new Size(S(942), S(278)),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = CardAlt,
                ForeColor = TextMain,
                Font = new Font("Consolas", 9.0f)
            };
            cLog.Controls.Add(_txtGuardLog);
        }

        private void BindSimpleSlider(TrackBar tb, NumericUpDown nud)
        {
            tb.ValueChanged += delegate
            {
                if (_suppressSliderSync) return;
                _suppressSliderSync = true;
                nud.Value = Math.Max(nud.Minimum, Math.Min(nud.Maximum, tb.Value));
                _suppressSliderSync = false;
            };
            nud.ValueChanged += delegate
            {
                if (_suppressSliderSync) return;
                _suppressSliderSync = true;
                tb.Value = Math.Max(tb.Minimum, Math.Min(tb.Maximum, (int)nud.Value));
                _suppressSliderSync = false;
            };
        }

        private void BindJointSlider(TrackBar tb, NumericUpDown nud, bool prioritizeDc)
        {
            EventHandler onChanged = delegate (object sender, EventArgs e)
            {
                if (_suppressSliderSync) return;
                int dc = (sender == _trkDc) ? _trkDc.Value : (int)_numDc.Value;
                int pe = (sender == _trkPe) ? _trkPe.Value : (int)_numPe.Value;
                int tx = (int)_numTxPu.Value;
                if (_fuse.Envelope != null)
                    SerdesTuner.ClampToEnvelope(_fuse.Envelope, ref dc, ref pe, ref tx, prioritizeDc);

                _suppressSliderSync = true;
                SetSafeTrackNum(_trkDc, _numDc, dc);
                SetSafeTrackNum(_trkPe, _numPe, pe);
                _suppressSliderSync = false;
                UpdatePeakLabel();
            };
            tb.ValueChanged += onChanged;
            nud.ValueChanged += onChanged;
        }

        private static void SetSafeTrackNum(TrackBar tb, NumericUpDown nud, int val)
        {
            int t = Math.Max(tb.Minimum, Math.Min(tb.Maximum, val));
            int n = Math.Max((int)nud.Minimum, Math.Min((int)nud.Maximum, val));
            tb.Value = t;
            nud.Value = n;
        }

        private void UpdatePeakLabel()
        {
            if (_fuse.Envelope == null)
            {
                _lblPeakBudget.Text = I18n.T("lbl_peak_budget") + "-";
                return;
            }
            double peak = (double)_numDc.Value + ((double)_numPe.Value / 2.0);
            _lblPeakBudget.Text = string.Format(CultureInfo.InvariantCulture,
                "{0}{1:F1} / {2:F1}  (2*DC+PE = {3} <= {4})",
                I18n.T("lbl_peak_budget"), peak, _fuse.Envelope.MaxFactoryPeak,
                2 * (int)_numDc.Value + (int)_numPe.Value, _fuse.Envelope.MaxFactoryPeak2x);
            _lblPeakBudget.ForeColor = (peak <= _fuse.Envelope.MaxFactoryPeak) ? AccentGreen : AccentRed;
        }

        private void ReloadMonitorsAndRefresh()
        {
            _suppressMonitorChange = true;
            _monitors = NativeDisplayApi.EnumerateMonitors();
            _cboMonitors.Items.Clear();

            int selectIdx = 0;
            for (int i = 0; i < _monitors.Count; i++)
            {
                _cboMonitors.Items.Add(_monitors[i]);
                if (!string.IsNullOrEmpty(_cfg.TargetDisplayKey) &&
                    string.Equals(_monitors[i].DisplayKey, _cfg.TargetDisplayKey, StringComparison.OrdinalIgnoreCase))
                    selectIdx = i;
            }

            if (_monitors.Count > 0)
            {
                _cboMonitors.SelectedIndex = selectIdx;
                _selectedMonitor = _monitors[selectIdx];
            }
            else
            {
                _cboMonitors.Items.Add(I18n.T("no_monitor"));
                _cboMonitors.SelectedIndex = 0;
                _selectedMonitor = null;
            }
            _suppressMonitorChange = false;

            RefreshDiagnostics(true);
            RefreshEdidTab();
        }

        private void RefreshDiagnostics(bool syncSliders)
        {
            if (_selectedMonitor == null) return;

            _binding = (_selectedMonitor.GpuVendor == GpuVendor.Nvidia)
                ? _nvApi.BindMonitor(_selectedMonitor.GdiDeviceName)
                : new NvDisplayBinding { Error = "Non-NVIDIA GPU" };

            DiagnosticReport r = DpcdDiagnostics.Collect(_selectedMonitor, _nvApi, _binding, _fuse, _isAdmin);
            _lastReport = r;

            _lblModeSummary.Text = string.Format(CultureInfo.InvariantCulture,
                "{0} | {1}x{2} @ {3:F3} Hz ({4} Hz) | PClk: {5:F3} MHz | EDID_OVERRIDE: {6}",
                _selectedMonitor.OutputTechnologyName,
                _selectedMonitor.Width, _selectedMonitor.Height,
                _selectedMonitor.RefreshRateExact, _selectedMonitor.RefreshRateRounded,
                _selectedMonitor.PixelClockHz / 1000000.0,
                _selectedMonitor.HasEdidOverride ? "Yes" : "No");

            string colorPart = "Color: -";
            if (r.DpInfo != null && r.DpInfo.Ok)
            {
                string fmt = r.DpInfo.ColorFormat == 0 ? "RGB" : (r.DpInfo.ColorFormat == 1 ? "YCbCr 4:2:2" : "fmt=" + r.DpInfo.ColorFormat);
                string bpc = r.DpInfo.Bpc == 2 ? "8-bit" : (r.DpInfo.Bpc == 3 ? "10-bit" : "bpc=" + r.DpInfo.Bpc);
                string rng = r.DpInfo.DynamicRange == 0 ? "Full (0-255)" : (r.DpInfo.DynamicRange == 1 ? "Limited (16-235)" : "-");
                colorPart = "Color: " + fmt + " " + bpc + " (" + rng + ")";
            }
            string gpuLabel = (_binding != null && _binding.IsBound && !string.IsNullOrEmpty(_binding.GpuName))
                ? (_binding.GpuName + " | Driver " + (_binding.DriverVersion / 100.0).ToString("F2", CultureInfo.InvariantCulture))
                : _selectedMonitor.GpuVendor.ToString();
            _lblLinkSummary.Text = gpuLabel + "  |  " + colorPart;

            if (r.DpcdOk)
            {
                string dpcdLabel = r.HasExtendedDpcd
                    ? string.Format(CultureInfo.InvariantCulture, "DPCD {0}.{1} (Ext; Base {2}.{3})",
                        r.ExtDpcdRevisionMajor, r.ExtDpcdRevisionMinor, r.BaseDpcdRevisionMajor, r.BaseDpcdRevisionMinor)
                    : string.Format(CultureInfo.InvariantCulture, "DPCD {0}.{1}", r.BaseDpcdRevisionMajor, r.BaseDpcdRevisionMinor);
                string dscStr = r.DscSupported ? ("Yes (v" + r.DscMajor + "." + r.DscMinor + ")") : "No";
                string lttprStr = r.LttprProbed ? (r.LttprPresent ? ("Yes (" + r.LttprRepeaterCount + ", " + r.LttprMode + ")") : "No") : "n/a";
                _lblCapSummary.Text = string.Format(CultureInfo.InvariantCulture,
                    "{0} | Max: {1} x {2} | Active: {3} x {4} | SSC: {5}\nDSC (0x0060): {6} | LTTPR Retimer (0xF0000): {7}",
                    dpcdLabel,
                    NvApiInterop.LinkRateName(r.MaxLinkRateBw), r.MaxLaneCount,
                    NvApiInterop.LinkRateName(r.CurrentBw), r.CurrentLaneCount,
                    r.SscEnabled ? "ON" : "OFF", dscStr, lttprStr);

                string lockStr = r.LaneStatus[0] + "/" + r.LaneStatus[1] + "/" + r.LaneStatus[2] + "/" + r.LaneStatus[3];
                _lblHealthSummary.Text = string.Format(CultureInfo.InvariantCulture,
                    "VS/PE: ({0},{1}) ({2},{3}) ({4},{5}) ({6},{7})  |  Lock: {8}  |  Align: {9}  |  Sink: 0x{10:X2}",
                    r.Vs[0], r.Pe[0], r.Vs[1], r.Pe[1], r.Vs[2], r.Pe[2], r.Vs[3], r.Pe[3],
                    lockStr, r.InterlaneAligned ? "1" : "0", r.SinkStatus);
                _lblHealthSummary.ForeColor = r.AllLanesLocked ? AccentGreen : AccentRed;

                int totalErr = r.TotalSymbolErrors;
                _lblErrorsSummary.Text = string.Format(CultureInfo.InvariantCulture,
                    "Symbol Errors (L0/L1/L2/L3): {0} / {1} / {2} / {3}  (Total={4})",
                    r.SymbolErrors[0], r.SymbolErrors[1], r.SymbolErrors[2], r.SymbolErrors[3], totalErr);
                _lblErrorsSummary.ForeColor = totalErr == 0 ? AccentGreen : (totalErr < 20 ? AccentAmber : AccentRed);
                _btnClearErr.Enabled = true;
            }
            else
            {
                _lblCapSummary.Text = r.DpcdNote;
                _lblHealthSummary.Text = "-";
                _lblHealthSummary.ForeColor = TextSub;
                _lblErrorsSummary.Text = "-";
                _lblErrorsSummary.ForeColor = TextSub;
                _btnClearErr.Enabled = false;
            }

            // Populate 4x4 VBIOS grid
            if (r.Envelope != null)
            {
                _lblNonCleanBanner.Visible = !r.Envelope.IsCleanFactoryBaseline;
                if (!r.Envelope.IsCleanFactoryBaseline)
                    _lblNonCleanBanner.Text = I18n.T("diag_non_clean_banner") + " [" + string.Join(", ", r.Envelope.SuspiciousSlots.ToArray()) + "]";

                int parkedVs = r.DpcdOk ? r.Vs[0] : -1;
                int parkedPe = r.DpcdOk ? r.Pe[0] : -1;
                for (int vs = 0; vs < 4; vs++)
                {
                    for (int pe = 0; pe < 4; pe++)
                    {
                        DataGridViewCell cell = _gridVbios.Rows[vs].Cells[pe];
                        if (vs + pe > 3)
                        {
                            cell.Value = "-";
                            cell.Style.BackColor = BgDark;
                            cell.Style.SelectionBackColor = BgDark;
                            cell.Style.SelectionForeColor = TextSub;
                        }
                        else
                        {
                            LevelEntry e = r.Envelope.LiveTable[vs * 4 + pe];
                            cell.Value = "DC=" + e.driveCurrent + " PE=" + e.preEmphasis + " Tx=" + e.txPu;
                            string label = "[" + vs + "][" + pe + "]";
                            Color cellBg = CardAlt;
                            if (vs == parkedVs && pe == parkedPe)
                                cellBg = Color.FromArgb(6, 78, 59);
                            else if (r.Envelope.SuspiciousSlots.Contains(label))
                                cellBg = Color.FromArgb(120, 53, 15);
                            cell.Style.BackColor = cellBg;
                            cell.Style.SelectionBackColor = cellBg;
                            cell.Style.SelectionForeColor = TextMain;
                        }
                    }
                }
                _gridVbios.ClearSelection();
            }
            else
            {
                _lblNonCleanBanner.Visible = (r.FuseState == FuseState.ElevationRequired);
                if (r.FuseState == FuseState.ElevationRequired)
                    _lblNonCleanBanner.Text = I18n.T("diag_elev_needed");
                for (int vs = 0; vs < 4; vs++)
                    for (int pe = 0; pe < 4; pe++)
                    {
                        DataGridViewCell cell = _gridVbios.Rows[vs].Cells[pe];
                        cell.Value = "-";
                        cell.Style.BackColor = CardAlt;
                        cell.Style.SelectionBackColor = CardAlt;
                        cell.Style.SelectionForeColor = TextMain;
                    }
                _gridVbios.ClearSelection();
            }

            UpdateTunerControls(r, syncSliders);
        }

        private void UpdateTunerControls(DiagnosticReport r, bool syncSliders)
        {
            bool writable = _fuse.CanWrite;
            switch (r.FuseState)
            {
                case FuseState.NotApplicable:
                    _lblFuseBanner.Text = I18n.T("fuse_na") + "\n" + r.FuseReason;
                    _lblFuseBanner.ForeColor = TextSub;
                    break;
                case FuseState.ElevationRequired:
                    _lblFuseBanner.Text = I18n.T("fuse_elev") + "\n" + r.FuseReason;
                    _lblFuseBanner.ForeColor = AccentAmber;
                    break;
                case FuseState.FuseTripped:
                    _lblFuseBanner.Text = I18n.T("fuse_tripped") + "\n" + r.FuseReason;
                    _lblFuseBanner.ForeColor = AccentRed;
                    break;
                case FuseState.ArmedReadOnly:
                    _lblFuseBanner.Text = I18n.T("fuse_armed_ro");
                    _lblFuseBanner.ForeColor = AccentAmber;
                    break;
                case FuseState.Armed:
                    _lblFuseBanner.Text = I18n.T("fuse_armed");
                    _lblFuseBanner.ForeColor = AccentGreen;
                    break;
            }

            _btnTunerElevate.Visible = (!_isAdmin && (r.FuseState == FuseState.ElevationRequired || r.FuseState == FuseState.ArmedReadOnly));

            _trkDc.Enabled = writable; _numDc.Enabled = writable;
            _trkPe.Enabled = writable; _numPe.Enabled = writable;
            _trkTxPu.Enabled = writable; _numTxPu.Enabled = writable;
            _chkSlot21.Enabled = writable; _chkSlot20.Enabled = writable;
            _chkSlot12.Enabled = writable; _chkSlot30.Enabled = writable;
            _btnApplySignal.Enabled = writable;
            _btnWizard.Enabled = writable;
            _btnRestoreRm.Enabled = writable;

            if (r.Envelope != null && syncSliders)
            {
                _suppressSliderSync = true;
                int minDc = (int)r.Envelope.MinFactoryDc;
                int maxDc = Math.Max(minDc, (int)r.Envelope.MaxFactoryDc);
                int maxPe = Math.Max(0, (int)r.Envelope.MaxFactoryPe);
                int minTx = (int)r.Envelope.MinFactoryTxPu;
                int maxTx = Math.Max(minTx, (int)r.Envelope.MaxFactoryTxPu);

                _trkDc.Minimum = minDc; _trkDc.Maximum = maxDc;
                _numDc.Minimum = minDc; _numDc.Maximum = maxDc;
                _trkPe.Minimum = 0; _trkPe.Maximum = maxPe;
                _numPe.Minimum = 0; _numPe.Maximum = maxPe;
                _trkTxPu.Minimum = minTx; _trkTxPu.Maximum = maxTx;
                _numTxPu.Minimum = minTx; _numTxPu.Maximum = maxTx;

                LevelEntry seed = r.Envelope.LiveTable[2 * 4 + 1];
                int dc = _cfg.CustomDc >= 0 ? _cfg.CustomDc : (int)seed.driveCurrent;
                int pe = _cfg.CustomPe >= 0 ? _cfg.CustomPe : (int)seed.preEmphasis;
                int tx = _cfg.CustomTxPu >= 0 ? _cfg.CustomTxPu : (int)seed.txPu;
                SerdesTuner.ClampToEnvelope(r.Envelope, ref dc, ref pe, ref tx, true);

                SetSafeTrackNum(_trkDc, _numDc, dc);
                SetSafeTrackNum(_trkPe, _numPe, pe);
                SetSafeTrackNum(_trkTxPu, _numTxPu, tx);
                _suppressSliderSync = false;
            }
            UpdatePeakLabel();
        }

        private void ApplyCustomSignalWithRollback()
        {
            if (!_fuse.CanWrite || _selectedMonitor == null || _binding == null) return;
            uint dc = (uint)_numDc.Value;
            uint pe = (uint)_numPe.Value;
            uint tx = (uint)_numTxPu.Value;
            List<int> slots = SerdesTuner.GetTargetSlotIndices(_cfg);

            KnownGoodBaseline baseline = SerdesTuner.CaptureKnownGoodBaseline(_selectedMonitor, _nvApi, _binding, _fuse);
            bool didWrite;
            if (!SerdesTuner.ApplyReinforcedSlots(_fuse, baseline.LinkRateCode, slots, dc, pe, tx, true, out didWrite))
            {
                SetStatus(I18n.T("fuse_tripped") + " " + _fuse.StatusReason, AccentRed);
                RefreshDiagnostics(false);
                return;
            }

            SerdesTuner.RetrainLink(_selectedMonitor, _nvApi, _binding, baseline.Hz);
            string summary = string.Format(CultureInfo.InvariantCulture, "DC={0}, PE={1}, TxPu={2} (Peak={3:F1})", dc, pe, tx, dc + pe / 2.0);
            using (ConfirmRollbackDialog dlg = new ConfirmRollbackDialog(summary, 10))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _cfg.CustomDc = (int)dc;
                    _cfg.CustomPe = (int)pe;
                    _cfg.CustomTxPu = (int)tx;
                    _cfg.Save();
                    DpcdDiagnostics.ClearSymbolErrors(_nvApi, _binding);
                    AppendGuardLog("Applied and confirmed " + summary);
                    SetStatus(I18n.IsChinese ? "已应用并锁定信号参数，误码已清零。" : "Applied and saved signal settings. Errors cleared.", AccentGreen);
                }
                else
                {
                    SerdesTuner.RollbackToKnownGoodBaseline(baseline, _nvApi, _fuse);
                    AppendGuardLog("User/timeout rollback executed to known-good baseline.");
                    SetStatus(I18n.IsChinese ? "已回滚至操作前基线并触发链路恢复。" : "Rolled back to known-good baseline with link recovery.", AccentAmber);
                }
            }
            RefreshDiagnostics(false);
        }

        private void OpenOptimizerWizard()
        {
            if (!_fuse.CanWrite || _selectedMonitor == null || _binding == null) return;
            KnownGoodBaseline baseline = SerdesTuner.CaptureKnownGoodBaseline(_selectedMonitor, _nvApi, _binding, _fuse);
            List<int> slots = SerdesTuner.GetTargetSlotIndices(_cfg);
            using (OptimizerWizardForm wiz = new OptimizerWizardForm(_selectedMonitor, _nvApi, _binding, _fuse, slots, baseline))
            {
                if (wiz.ShowDialog(this) == DialogResult.OK && wiz.SelectedBest != null)
                {
                    TuningCandidate best = wiz.SelectedBest;
                    bool didWrite;
                    if (SerdesTuner.ApplyReinforcedSlots(_fuse, baseline.LinkRateCode, slots, best.Dc, best.Pe, best.TxPu, true, out didWrite))
                    {
                        _cfg.CustomDc = (int)best.Dc;
                        _cfg.CustomPe = (int)best.Pe;
                        _cfg.CustomTxPu = (int)best.TxPu;
                        _cfg.Save();
                        SerdesTuner.RetrainLink(_selectedMonitor, _nvApi, _binding, baseline.Hz);
                        DpcdDiagnostics.ClearSymbolErrors(_nvApi, _binding);
                        AppendGuardLog("Optimizer applied " + best.Name + " DC=" + best.Dc + " PE=" + best.Pe);
                        SetStatus(I18n.IsChinese ? "已应用寻优推荐档位。" : "Applied optimizer recommended profile.", AccentGreen);
                    }
                    RefreshDiagnostics(true);
                }
            }
        }

        private void RestoreRmSnapshotInteractive()
        {
            if (!_fuse.CanWrite || _selectedMonitor == null || _binding == null || _fuse.Envelope == null) return;
            string msg;
            bool ok = SerdesTuner.RestoreFactorySnapshot(_selectedMonitor, _binding, _fuse, _fuse.Envelope.LinkRateCode, out msg);
            if (ok) SerdesTuner.RetrainLink(_selectedMonitor, _nvApi, _binding, _selectedMonitor.RefreshRateRounded);
            AppendGuardLog(msg);
            SetStatus(msg, ok ? AccentGreen : AccentAmber);
            RefreshDiagnostics(true);
        }

        private void RefreshEdidTab()
        {
            _gridEdid.Rows.Clear();
            if (_selectedMonitor == null) return;
            _lastEdidAnalysis = EdidPatcher.Analyze(_selectedMonitor, _lastReport);
            foreach (EdidTimingEntry t in _lastEdidAnalysis.Timings)
            {
                _gridEdid.Rows.Add(
                    t.Source,
                    t.ActiveWidth + "x" + t.ActiveHeight,
                    t.RefreshHz.ToString("F3", CultureInfo.InvariantCulture) + " Hz",
                    (t.PixelClockHz / 1000000.0).ToString("F3", CultureInfo.InvariantCulture),
                    t.HTotal + " x " + t.VTotal);
            }
            _lblEdidDiagnosis.Text = _lastEdidAnalysis.Reason;
            _lblEdidDiagnosis.ForeColor = _lastEdidAnalysis.ShouldSuggestPatch ? AccentAmber : TextMain;
            _btnEdidApply.Enabled = _isAdmin && _lastEdidAnalysis.HasEdid && _lastEdidAnalysis.TargetTiming != null && _lastEdidAnalysis.ShouldSuggestPatch;
            _btnEdidRestore.Enabled = _isAdmin && _selectedMonitor.HasEdidOverride;
            _gridEdid.ClearSelection();
        }

        private void ApplyEdidPatchInteractive()
        {
            if (!_isAdmin || _selectedMonitor == null || _lastEdidAnalysis == null) return;
            string msg;
            bool ok = EdidPatcher.ApplyMinimalPclkPatch(_selectedMonitor, _lastEdidAnalysis, _cfg, out msg);
            AppendGuardLog(msg);
            SetStatus(msg, ok ? AccentGreen : AccentRed);
            if (ok && MessageBox.Show(I18n.T("edid_restart_prompt"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                RestartGpuAndRebind();
            ReloadMonitorsAndRefresh();
        }

        private void RestoreEdidInteractive()
        {
            if (!_isAdmin || _selectedMonitor == null) return;
            string msg;
            bool ok = EdidPatcher.RestoreFactoryEdid(_selectedMonitor.MonitorRegistryEnumPath, _cfg, out msg);
            AppendGuardLog(msg);
            SetStatus(msg, ok ? AccentGreen : AccentRed);
            if (ok && MessageBox.Show(I18n.T("edid_restart_prompt"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                RestartGpuAndRebind();
            ReloadMonitorsAndRefresh();
        }

        private void RestartGpuAndRebind()
        {
            if (_selectedMonitor == null) return;
            string msg;
            SystemGuard.RestartNvidiaGpu(_selectedMonitor.GpuPnpInstanceId, out msg);
            _nvApi.Reset();
            Thread.Sleep(3500);
        }

        private void RunCompleteFactoryReset()
        {
            if (MessageBox.Show(I18n.T("reset_confirm"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            uint rateCode = (_fuse.Envelope != null) ? _fuse.Envelope.LinkRateCode : 0x32Au;
            List<string> summary = SystemGuard.PerformCompleteFactoryReset(_selectedMonitor, _binding, _fuse, rateCode, _cfg);
            foreach (string line in summary) AppendGuardLog(line);
            _suppressAutoStartEvent = true;
            _chkAutoStart.Checked = false;
            _suppressAutoStartEvent = false;
            MessageBox.Show(string.Join("\n", summary.ToArray()) + "\n\nNote: If EDID or SSC registry keys were reverted, restart your GPU driver or reboot PC to take effect.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnGuardEventTriggered(string reason)
        {
            if (!_isAdmin || !_fuse.CanWrite || _cfg.CustomDc < 0 || _cfg.CustomPe < 0 || _cfg.CustomTxPu < 0)
                return;
            if (_fuse.Envelope == null) return;
            List<int> slots = SerdesTuner.GetTargetSlotIndices(_cfg);
            bool didWrite;
            bool ok = SerdesTuner.ApplyReinforcedSlots(_fuse, _fuse.Envelope.LinkRateCode, slots, (uint)_cfg.CustomDc, (uint)_cfg.CustomPe, (uint)_cfg.CustomTxPu, false, out didWrite);
            AppendGuardLog("Guard [" + reason + "]: " + (didWrite ? "re-applied RM slots" : (ok ? "already matched (no write)" : "skipped/failed")));
        }

        private void RequestElevation()
        {
            if (NativeDisplayApi.RestartElevated("--elevate"))
            {
                _allowExit = true;
                Close();
            }
        }

        private void AppendGuardLog(string msg)
        {
            if (_txtGuardLog == null || _txtGuardLog.IsDisposed) return;
            string line = "[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + msg + Environment.NewLine;
            if (InvokeRequired)
            {
                try { BeginInvoke((MethodInvoker)delegate { _txtGuardLog.AppendText(line); }); } catch { }
            }
            else
            {
                _txtGuardLog.AppendText(line);
            }
        }

        private void SetStatus(string msg, Color color)
        {
            if (_lblStatus == null) return;
            _lblStatus.Text = msg;
            _lblStatus.ForeColor = color;
        }

        private void WaitForShowSignal()
        {
            while (!_allowExit)
            {
                try
                {
                    if (_showEvent.WaitOne(1000))
                    {
                        if (!IsDisposed)
                            BeginInvoke((MethodInvoker)ShowFromTray);
                    }
                }
                catch { break; }
            }
        }

        private void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            RefreshDiagnostics(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing && _cfg.GuardEnabled && _isAdmin && SystemGuard.IsAutoStartEnabled())
            {
                e.Cancel = true;
                Hide();
                if (!_balloonShown)
                {
                    _balloonShown = true;
                    _tray.ShowBalloonTip(2000, "NV-DP-Link-Doctor", I18n.T("tray_balloon"), ToolTipIcon.Info);
                }
                return;
            }
            _tray.Visible = false;
            _tray.Dispose();
            _uiTimer.Stop();
            _uiTimer.Dispose();
            _guard.Dispose();
            base.OnFormClosing(e);
        }
    }
}
