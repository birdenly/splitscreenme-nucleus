using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>
    /// Compact prompt displayed while Nucleus is started from the command line or a desktop shortcut.
    /// Keeps a clean dark Nucleus look while the main WebUI window stays hidden.
    /// </summary>
    internal sealed class CliLaunchPrompt : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const string PatreonUrl = "https://www.patreon.com/nucleus_coop";

        private readonly Label brandLabel;
        private readonly Label messageLabel;
        private readonly Label statusLabel;
        private readonly LinkLabel patreonLink;
        private readonly Button closeBtn;

        private string gameName;
        private bool closingByController;

        public event EventHandler CancelRequested;

        public CliLaunchPrompt(string gameName = null)
        {
            this.gameName = string.IsNullOrWhiteSpace(gameName) ? null : gameName;

            SuspendLayout();

            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(20, 23, 30);
            ClientSize = new Size(470, 180);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            KeyPreview = true;
            Text = "Nucleus Co-op";
            KeyDown += Prompt_KeyDown;

            brandLabel = new Label
            {
                Location = new Point(20, 16),
                Size = new Size(340, 22),
                BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(107, 115, 131),
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold, GraphicsUnit.Point),
                Text = "NUCLEUS CO-OP",
                TextAlign = ContentAlignment.MiddleLeft,
            };
            brandLabel.MouseDown += DragWindow;

            closeBtn = new Button
            {
                Size = new Size(26, 26),
                Location = new Point(ClientSize.Width - 36, 12),
                BackColor = Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.LightGray,
                Font = new Font("Segoe UI", 11F, FontStyle.Bold, GraphicsUnit.Point),
                Text = "×",
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                TabStop = false,
            };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.FlatAppearance.MouseOverBackColor = Color.FromArgb(40, 255, 255, 255);
            closeBtn.Click += (s, e) => CloseByUser();

            messageLabel = new Label
            {
                Location = new Point(20, 54),
                Size = new Size(ClientSize.Width - 40, 28),
                BackColor = Color.Transparent,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 13F, FontStyle.Bold, GraphicsUnit.Point),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            messageLabel.MouseDown += DragWindow;

            statusLabel = new Label
            {
                Location = new Point(20, 88),
                Size = new Size(ClientSize.Width - 40, 46),
                BackColor = Color.Transparent,
                ForeColor = Color.Silver,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point),
                TextAlign = ContentAlignment.TopLeft,
            };
            statusLabel.MouseDown += DragWindow;

            patreonLink = new LinkLabel
            {
                Text = "Support Nucleus Co-op on Patreon",
                Location = new Point(20, 148),
                AutoSize = true,
                BackColor = Color.Transparent,
                LinkColor = Color.FromArgb(163, 171, 186),
                ActiveLinkColor = Color.FromArgb(243, 244, 246),
                VisitedLinkColor = Color.FromArgb(163, 171, 186),
                Font = new Font("Segoe UI", 9F, FontStyle.Underline, GraphicsUnit.Point),
                Cursor = Cursors.Hand,
            };
            patreonLink.LinkClicked += (s, e) =>
            {
                try { Process.Start(PatreonUrl); } catch { }
            };

            Controls.Add(brandLabel);
            Controls.Add(closeBtn);
            Controls.Add(messageLabel);
            Controls.Add(statusLabel);
            Controls.Add(patreonLink);

            UpdateMessage();
            SetStatus("Loading Nucleus Co-op...");

            MouseDown += DragWindow;
            Paint += OnPromptPaint;

            ResumeLayout(false);

            ApplyRoundedCorners(16);
        }

        public void SetHeadline(string text)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke((MethodInvoker)(() => SetHeadline(text)));
                }
                catch
                {
                }
                return;
            }

            messageLabel.Text = text ?? string.Empty;
        }

        public void SetCleaningUp()
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke((MethodInvoker)SetCleaningUp);
                }
                catch
                {
                }
                return;
            }

            closeBtn.Enabled = false;
            messageLabel.Text = "Cleaning up...";
            statusLabel.Text = "Ending game instances and restoring files...";
        }

        public void SetGameName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == gameName)
            {
                return;
            }

            gameName = name;
            UpdateMessage();
        }

        public void SetStatus(string text)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke((MethodInvoker)(() => SetStatus(text)));
                }
                catch
                {
                }
                return;
            }

            statusLabel.Text = text ?? string.Empty;
        }

        public void AllowBackgroundSession()
        {
            if (IsDisposed)
            {
                return;
            }

            TopMost = false;
        }

        private void UpdateMessage()
        {
            messageLabel.Text = string.IsNullOrWhiteSpace(gameName)
                ? "Nucleus Co-op is starting..."
                : $"Starting {gameName}...";
        }

        private void ApplyRoundedCorners(int radius)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                int d = radius * 2;
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(Width - d, 0, d, d, 270, 90);
                path.AddArc(Width - d, Height - d, d, d, 0, 90);
                path.AddArc(0, Height - d, d, d, 90, 90);
                path.CloseFigure();
                Region = new Region(path);
            }
        }

        private void OnPromptPaint(object sender, PaintEventArgs e)
        {
            using (Pen border = new Pen(Color.FromArgb(60, 255, 255, 255), 1))
            {
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
        }

        private void Prompt_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Q)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                CloseByUser();
            }
            else if (e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        public void AllowCloseNow()
        {
            closingByController = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closingByController && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                CloseByUser();
                return;
            }

            base.OnFormClosing(e);
        }

        private void CloseByUser()
        {
            if (closingByController)
            {
                Close();
                return;
            }

            CancelRequested?.Invoke(this, EventArgs.Empty);
        }

        private void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HT_CAPTION, (IntPtr)0);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}
