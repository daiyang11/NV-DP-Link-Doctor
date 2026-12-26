using System;
using System.Drawing;
using System.Windows.Forms;

namespace NvDpLinkDoctor
{
    internal sealed class ConfirmRollbackDialog : Form
    {
        private int _remain;
        private readonly string _summaryText;
        private readonly Label _lbl;
        private readonly System.Windows.Forms.Timer _timer;
        private float _dpiScale = 1.0f;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public ConfirmRollbackDialog(string summaryText, int seconds)
        {
            _summaryText = summaryText ?? "";
            _remain = seconds > 0 ? seconds : 10;

            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = CreateGraphics())
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);

            Text = I18n.T("rollback_title");
            ClientSize = new Size(S(460), S(186));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            BackColor = Color.FromArgb(15, 23, 42);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            _lbl = new Label
            {
                Location = new Point(S(20), S(16)),
                Size = new Size(S(420), S(98)),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248)
            };
            UpdateLabel();

            Button btnKeep = new Button
            {
                Text = I18n.T("rollback_keep"),
                DialogResult = DialogResult.OK,
                Size = new Size(S(156), S(38)),
                Location = new Point(S(64), S(128)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnKeep.FlatAppearance.BorderSize = 0;

            Button btnRevert = new Button
            {
                Text = I18n.T("rollback_revert"),
                DialogResult = DialogResult.Cancel,
                Size = new Size(S(156), S(38)),
                Location = new Point(S(240), S(128)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(185, 28, 28),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnRevert.FlatAppearance.BorderSize = 0;

            Controls.Add(_lbl);
            Controls.Add(btnKeep);
            Controls.Add(btnRevert);
            DisableMnemonicsRecursive(this);
            AcceptButton = btnKeep;
            CancelButton = btnRevert;

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += delegate
            {
                _remain--;
                if (_remain <= 0)
                {
                    _timer.Stop();
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                else
                {
                    UpdateLabel();
                }
            };
            _timer.Start();
        }

        private static void DisableMnemonicsRecursive(Control root)
        {
            if (root is Label) ((Label)root).UseMnemonic = false;
            else if (root is ButtonBase) ((ButtonBase)root).UseMnemonic = false;
            foreach (Control child in root.Controls)
                DisableMnemonicsRecursive(child);
        }

        private void UpdateLabel()
        {
            if (I18n.IsChinese)
                _lbl.Text = _summaryText + "\n\n是否保留当前设置？(" + _remain + " 秒后自动回滚至操作前基线)";
            else
                _lbl.Text = _summaryText + "\n\nKeep these settings? (Auto-rollback to baseline in " + _remain + "s)";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null)
                _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
