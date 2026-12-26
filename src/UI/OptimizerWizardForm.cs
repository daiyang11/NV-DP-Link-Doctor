using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace NvDpLinkDoctor
{
    internal sealed class OptimizerWizardForm : Form
    {
        private readonly MonitorInfo _monitor;
        private readonly NvApiInterop _nvApi;
        private readonly NvDisplayBinding _binding;
        private readonly AntiBsodFuse _fuse;
        private readonly List<int> _slotIndices;
        private readonly KnownGoodBaseline _baseline;
        private readonly List<TuningCandidate> _candidates;
        private readonly List<CandidateTestResult> _results = new List<CandidateTestResult>();

        private readonly ListView _listView;
        private readonly Label _lblProgress;
        private readonly Button _btnStart;
        private readonly Button _btnApplyBest;
        private readonly Button _btnClose;

        public TuningCandidate SelectedBest { get; private set; }
        private float _dpiScale = 1.0f;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public OptimizerWizardForm(MonitorInfo monitor, NvApiInterop nvApi, NvDisplayBinding binding, AntiBsodFuse fuse, List<int> slotIndices, KnownGoodBaseline baseline)
        {
            _monitor = monitor;
            _nvApi = nvApi;
            _binding = binding;
            _fuse = fuse;
            _slotIndices = slotIndices;
            _baseline = baseline;
            _candidates = SerdesTuner.BuildSafeOptimizerCandidates(fuse.Envelope.LiveTable, fuse.Envelope);

            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = CreateGraphics())
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);

            Text = I18n.T("wiz_title");
            ClientSize = new Size(S(680), S(416));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(15, 23, 42);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Microsoft YaHei UI", 9.2f);

            Label lblDesc = new Label
            {
                Text = I18n.T("wiz_desc"),
                Location = new Point(S(18), S(14)),
                Size = new Size(S(644), S(56)),
                ForeColor = Color.FromArgb(148, 163, 184)
            };

            _listView = new ListView
            {
                Location = new Point(S(18), S(78)),
                Size = new Size(S(644), S(232)),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.FromArgb(241, 245, 249)
            };
            _listView.Columns.Add(I18n.IsChinese ? "候选档位" : "Candidate", S(204));
            _listView.Columns.Add("DC", S(58));
            _listView.Columns.Add("PE", S(58));
            _listView.Columns.Add("TxPu", S(58));
            _listView.Columns.Add("Peak", S(68));
            _listView.Columns.Add(I18n.IsChinese ? "锁定" : "Lock", S(64));
            _listView.Columns.Add(I18n.IsChinese ? "误码/状态" : "Errors / Status", S(124));

            foreach (TuningCandidate c in _candidates)
            {
                ListViewItem item = new ListViewItem(c.Name);
                item.SubItems.Add(c.Dc.ToString(CultureInfo.InvariantCulture));
                item.SubItems.Add(c.Pe.ToString(CultureInfo.InvariantCulture));
                item.SubItems.Add(c.TxPu.ToString(CultureInfo.InvariantCulture));
                item.SubItems.Add(c.Peak.ToString("F1", CultureInfo.InvariantCulture));
                item.SubItems.Add("-");
                item.SubItems.Add(I18n.IsChinese ? "待测" : "Pending");
                _listView.Items.Add(item);
            }

            _lblProgress = new Label
            {
                Location = new Point(S(18), S(320)),
                Size = new Size(S(644), S(28)),
                ForeColor = Color.FromArgb(56, 189, 248),
                Text = I18n.IsChinese
                    ? ("已生成 " + _candidates.Count + " 个合法候选档位（联合峰值上限 " + _fuse.Envelope.MaxFactoryPeak.ToString("F1", CultureInfo.InvariantCulture) + "）。")
                    : ("Prepared " + _candidates.Count + " legal candidates (joint peak cap " + _fuse.Envelope.MaxFactoryPeak.ToString("F1", CultureInfo.InvariantCulture) + ").")
            };

            _btnStart = MakeBtn(I18n.T("wiz_start"), S(18), S(358), S(176), S(38), Color.FromArgb(2, 132, 199));
            _btnStart.Click += delegate { RunProbeSequence(); };

            _btnApplyBest = MakeBtn(I18n.T("wiz_apply_best"), S(208), S(358), S(216), S(38), Color.FromArgb(16, 185, 129));
            _btnApplyBest.Enabled = false;
            _btnApplyBest.Click += delegate
            {
                if (SelectedBest != null)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };

            _btnClose = MakeBtn(I18n.T("wiz_close"), S(536), S(358), S(126), S(38), Color.FromArgb(51, 65, 85));
            _btnClose.DialogResult = DialogResult.Cancel;

            Controls.AddRange(new Control[] { lblDesc, _listView, _lblProgress, _btnStart, _btnApplyBest, _btnClose });
            DisableMnemonicsRecursive(this);
        }

        private static void DisableMnemonicsRecursive(Control root)
        {
            if (root is Label) ((Label)root).UseMnemonic = false;
            else if (root is ButtonBase) ((ButtonBase)root).UseMnemonic = false;
            foreach (Control child in root.Controls)
                DisableMnemonicsRecursive(child);
        }

        private Button MakeBtn(string text, int x, int y, int w, int h, Color bg)
        {
            Button b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void RunProbeSequence()
        {
            _btnStart.Enabled = false;
            _btnApplyBest.Enabled = false;
            _results.Clear();
            SelectedBest = null;

            for (int i = 0; i < _candidates.Count; i++)
            {
                if (!_fuse.CanWrite)
                {
                    _lblProgress.Text = I18n.T("fuse_tripped");
                    _lblProgress.ForeColor = Color.FromArgb(239, 68, 68);
                    break;
                }

                TuningCandidate c = _candidates[i];
                _lblProgress.Text = (I18n.IsChinese ? "正在试探：" : "Probing: ") + c.Name + " (DC=" + c.Dc + ", PE=" + c.Pe + ")";
                _listView.Items[i].SubItems[6].Text = I18n.IsChinese ? "测试中..." : "Testing...";
                Application.DoEvents();

                bool didWrite;
                if (!SerdesTuner.ApplyReinforcedSlots(_fuse, _baseline.LinkRateCode, _slotIndices, c.Dc, c.Pe, c.TxPu, true, out didWrite))
                {
                    _listView.Items[i].SubItems[6].Text = I18n.IsChinese ? "写入拒绝/熔断" : "Write blocked";
                    break;
                }

                SerdesTuner.RetrainLink(_monitor, _nvApi, _binding, _baseline.Hz);

                string summary = string.Format(CultureInfo.InvariantCulture,
                    "{0}\nDC={1}, PE={2}, TxPu={3} (Peak={4:F1})",
                    c.Name, c.Dc, c.Pe, c.TxPu, c.Peak);

                CandidateTestResult res = new CandidateTestResult { Candidate = c };
                using (ConfirmRollbackDialog dlg = new ConfirmRollbackDialog(summary, 10))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK)
                    {
                        res.ConfirmedByUser = false;
                        res.Status = I18n.IsChinese ? "已回滚(跳过)" : "Rolled back";
                        SerdesTuner.RollbackToKnownGoodBaseline(_baseline, _nvApi, _fuse);
                        _listView.Items[i].SubItems[5].Text = "-";
                        _listView.Items[i].SubItems[6].Text = res.Status;
                        _results.Add(res);
                        continue;
                    }
                }

                res.ConfirmedByUser = true;
                DpcdDiagnostics.ClearSymbolErrors(_nvApi, _binding);
                _lblProgress.Text = I18n.IsChinese
                    ? ("画面确认正常，正在采样 " + c.Name + " 的误码（4 秒）...")
                    : ("Display confirmed. Sampling DPCD errors for " + c.Name + " (4s)...");
                for (int s = 0; s < 16; s++)
                {
                    Thread.Sleep(250);
                    Application.DoEvents();
                }

                DiagnosticReport snap = DpcdDiagnostics.Collect(_monitor, _nvApi, _binding, null, true);
                res.AllLocked = snap.AllLanesLocked;
                res.TotalErrors = snap.DpcdOk ? snap.TotalSymbolErrors : -1;
                res.LaneErrors = snap.SymbolErrors;
                res.Status = snap.DpcdOk ? (res.TotalErrors + " err") : "AUX n/a";

                _listView.Items[i].SubItems[5].Text = res.AllLocked ? "OK" : "FAIL";
                _listView.Items[i].SubItems[6].Text = res.Status;
                _results.Add(res);
            }

            // Always restore baseline until user clicks Apply Best
            if (_fuse.CanWrite)
                SerdesTuner.RollbackToKnownGoodBaseline(_baseline, _nvApi, _fuse);

            CandidateTestResult best = null;
            foreach (CandidateTestResult r in _results)
            {
                if (!r.ConfirmedByUser) continue;
                if (best == null) { best = r; continue; }
                if (r.AllLocked && !best.AllLocked) { best = r; continue; }
                if (r.AllLocked == best.AllLocked && r.TotalErrors >= 0 && (best.TotalErrors < 0 || r.TotalErrors < best.TotalErrors))
                    best = r;
            }

            if (best != null)
            {
                SelectedBest = best.Candidate;
                _btnApplyBest.Enabled = _fuse.CanWrite;
                _lblProgress.ForeColor = Color.FromArgb(16, 185, 129);
                _lblProgress.Text = (I18n.IsChinese ? "推荐最优档位：" : "Recommended best: ") +
                    best.Candidate.Name + " (DC=" + best.Candidate.Dc + ", PE=" + best.Candidate.Pe + ", " + best.Status + ")";
            }
            else
            {
                _lblProgress.ForeColor = Color.FromArgb(245, 158, 11);
                _lblProgress.Text = I18n.IsChinese ? "没有确认可用的档位，已安全回滚至基线。" : "No candidate confirmed. Rolled back to baseline.";
            }
            _btnStart.Enabled = _fuse.CanWrite;
        }
    }
}
