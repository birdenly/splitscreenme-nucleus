using Nucleus.Bridge.Contracts;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>Small native picker used only when --lan-check sees multiple hosts.</summary>
    internal sealed class LanSessionPickerDialog : Form
    {
        private readonly ListBox sessions = new ListBox();

        public LanSessionPickerDialog(IReadOnlyList<LanSessionInfo> values)
        {
            Text = "Nucleus Co-op — Select LAN Session";
            Width = 620;
            Height = 360;
            MinimumSize = new Size(520, 300);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 26);
            ForeColor = Color.WhiteSmoke;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            Label title = new Label
            {
                Text = "More than one LAN session was found. Choose one to check:",
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(18, 18, 18, 4),
                ForeColor = Color.WhiteSmoke,
            };

            sessions.Dock = DockStyle.Fill;
            sessions.BackColor = Color.FromArgb(38, 38, 42);
            sessions.ForeColor = Color.WhiteSmoke;
            sessions.BorderStyle = BorderStyle.FixedSingle;
            foreach (LanSessionInfo value in values)
            {
                sessions.Items.Add(value);
            }
            sessions.FormattingEnabled = true;
            sessions.Format += (sender, e) =>
            {
                if (e.ListItem is LanSessionInfo value)
                {
                    e.Value = $"{value.MachineName}  ·  {value.IpAddress}  ·  {value.GameName}";
                }
            };
            sessions.SelectedIndex = values.Count == 0 ? -1 : 0;
            sessions.DoubleClick += (sender, e) => Accept();

            Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, BackColor = Color.FromArgb(55, 55, 60), ForeColor = Color.WhiteSmoke };
            Button accept = new Button { Text = "Check session", AutoSize = true, BackColor = Color.FromArgb(225, 225, 225), ForeColor = Color.Black };
            accept.Click += (sender, e) => Accept();

            FlowLayoutPanel buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 58,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(12),
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(accept);

            Controls.Add(sessions);
            Controls.Add(buttons);
            Controls.Add(title);
            AcceptButton = accept;
            CancelButton = cancel;
        }

        public LanSessionInfo SelectedSession => sessions.SelectedItem as LanSessionInfo;

        private void Accept()
        {
            if (SelectedSession == null)
            {
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

    }
}
