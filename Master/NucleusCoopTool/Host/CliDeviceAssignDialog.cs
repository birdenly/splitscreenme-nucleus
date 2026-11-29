using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>
    /// Lightweight device-reassignment dialog shown during CLI/shortcut launches only when
    /// one or more devices expected by the loaded profile are disconnected.
    /// </summary>
    internal sealed class CliDeviceAssignDialog : Form
    {
        private readonly NucleusServiceSet services;
        private readonly Panel rowsPanel;
        private readonly Button refreshBtn;
        private readonly Button playBtn;
        private readonly Button cancelBtn;
        private readonly Label hintLabel;
        private readonly Timer pollTimer;
        private readonly Font rowFont;

        private SetupSnapshot snapshot;
        private bool updatingUi;

        public CliDeviceAssignDialog(NucleusServiceSet services, SetupSnapshot initialSnapshot)
        {
            this.services = services;
            this.snapshot = initialSnapshot;
            this.rowFont = new Font("Segoe UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(18, 21, 27);
            ForeColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ClientSize = new Size(520, 340);
            Text = $"{initialSnapshot.GameName} — Assign Devices";

            Label brand = new Label
            {
                Location = new Point(20, 14),
                Size = new Size(480, 22),
                ForeColor = Color.FromArgb(255, 107, 53),
                Font = new Font("Segoe UI", 10.5F, FontStyle.Bold, GraphicsUnit.Point),
                Text = "NUCLEUS CO-OP",
            };

            Label title = new Label
            {
                Location = new Point(20, 38),
                Size = new Size(480, 26),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 12.5F, FontStyle.Bold, GraphicsUnit.Point),
                Text = initialSnapshot.GameName,
            };

            hintLabel = new Label
            {
                Location = new Point(20, 68),
                Size = new Size(480, 38),
                ForeColor = Color.Silver,
                Font = rowFont,
                Text = "Some profile devices are disconnected. Select a device for each slot (press a button/key on a device if it is not listed yet):",
            };

            rowsPanel = new Panel
            {
                Location = new Point(20, 110),
                Size = new Size(480, 165),
                AutoScroll = true,
                BackColor = Color.FromArgb(24, 28, 36),
            };

            refreshBtn = new Button
            {
                Location = new Point(20, 290),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 43, 54),
                ForeColor = Color.White,
                Text = "Refresh",
                Cursor = Cursors.Hand,
            };
            refreshBtn.FlatAppearance.BorderSize = 0;
            refreshBtn.Click += (s, e) => RefreshSnapshot();

            cancelBtn = new Button
            {
                Location = new Point(290, 290),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 43, 54),
                ForeColor = Color.White,
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Cursor = Cursors.Hand,
            };
            cancelBtn.FlatAppearance.BorderSize = 0;

            playBtn = new Button
            {
                Location = new Point(400, 290),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 107, 53),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point),
                Text = "Play",
                DialogResult = DialogResult.OK,
                Cursor = Cursors.Hand,
            };
            playBtn.FlatAppearance.BorderSize = 0;

            Controls.Add(brand);
            Controls.Add(title);
            Controls.Add(hintLabel);
            Controls.Add(rowsPanel);
            Controls.Add(refreshBtn);
            Controls.Add(cancelBtn);
            Controls.Add(playBtn);

            AcceptButton = playBtn;
            CancelButton = cancelBtn;

            pollTimer = new Timer { Interval = 750 };
            pollTimer.Tick += (s, e) => RefreshSnapshot();
            pollTimer.Start();

            ResumeLayout(false);
            RebuildRows();
        }

        private void RefreshSnapshot()
        {
            if (IsDisposed)
            {
                return;
            }

            SetupSnapshot latest = services.Setup.Get();
            if (latest == null)
            {
                return;
            }

            bool changed = latest.Revision != snapshot.Revision;
            snapshot = latest;
            playBtn.Enabled = snapshot.Flow.CanPlay || !CliLaunchController.NeedsDeviceAssignment(snapshot);

            if (changed)
            {
                RebuildRows();
            }
        }

        private void ClearRows()
        {
            while (rowsPanel.Controls.Count > 0)
            {
                Control ctrl = rowsPanel.Controls[0];
                rowsPanel.Controls.RemoveAt(0);
                ctrl.Dispose();
            }
        }

        private void RebuildRows()
        {
            updatingUi = true;
            try
            {
                ClearRows();

                List<(SetupScreen Screen, SetupSlot Slot)> slots = new List<(SetupScreen, SetupSlot)>();
                foreach (SetupScreen screen in snapshot.Screens)
                {
                    foreach (SetupSlot slot in screen.Slots)
                    {
                        if (slot.Expected || !string.IsNullOrEmpty(slot.PlayerId))
                        {
                            slots.Add((screen, slot));
                        }
                    }
                }

                if (slots.Count == 0 && snapshot.Screens.Count > 0)
                {
                    foreach (SetupSlot slot in snapshot.Screens[0].Slots)
                    {
                        slots.Add((snapshot.Screens[0], slot));
                    }
                }

                List<SetupDevice> selectableDevices = snapshot.Devices
                    .Where(d => !d.IsVirtual && (d.Revealed || !string.IsNullOrEmpty(d.PlayerId)))
                    .ToList();

                int y = 10;
                int playerNum = 1;
                foreach ((SetupScreen screen, SetupSlot slot) in slots)
                {
                    Label lbl = new Label
                    {
                        Location = new Point(12, y + 4),
                        Size = new Size(165, 24),
                        ForeColor = Color.Gainsboro,
                        Font = rowFont,
                        Text = $"Player {playerNum} (Screen {screen.Index + 1})",
                    };

                    ComboBox combo = new ComboBox
                    {
                        Location = new Point(185, y),
                        Size = new Size(280, 26),
                        DropDownStyle = ComboBoxStyle.DropDownList,
                        BackColor = Color.FromArgb(32, 37, 48),
                        ForeColor = Color.White,
                    };

                    combo.Items.Add(new DeviceChoice(null, "(Unassigned — missing device)"));
                    int selectedIndex = 0;

                    foreach (SetupDevice dev in selectableDevices)
                    {
                        string kindLabel = FormatKind(dev.Kind);
                        string label = string.IsNullOrEmpty(dev.Name) ? kindLabel : $"{dev.Name} [{kindLabel}]";
                        int idx = combo.Items.Add(new DeviceChoice(dev.Id, label));
                        if (!string.IsNullOrEmpty(slot.PlayerId) && string.Equals(dev.PlayerId, slot.PlayerId, StringComparison.OrdinalIgnoreCase))
                        {
                            selectedIndex = idx;
                        }
                    }

                    combo.SelectedIndex = selectedIndex;
                    int screenIndex = screen.Index;
                    int slotIndex = slot.Index;
                    string currentPlayerId = slot.PlayerId;

                    combo.SelectedIndexChanged += (s, e) =>
                    {
                        if (updatingUi)
                        {
                            return;
                        }

                        if (!(combo.SelectedItem is DeviceChoice choice))
                        {
                            return;
                        }

                        try
                        {
                            if (!string.IsNullOrEmpty(currentPlayerId))
                            {
                                SetupDevice oldDev = snapshot.Devices.FirstOrDefault(d =>
                                    string.Equals(d.PlayerId, currentPlayerId, StringComparison.OrdinalIgnoreCase));
                                if (oldDev != null)
                                {
                                    snapshot = services.Setup.Unassign(new DeviceRequest { DeviceId = oldDev.Id });
                                }
                            }

                            if (!string.IsNullOrEmpty(choice.DeviceId))
                            {
                                snapshot = services.Setup.AssignToSlot(new AssignToSlotRequest
                                {
                                    DeviceId = choice.DeviceId,
                                    ScreenIndex = screenIndex,
                                    SlotIndex = slotIndex,
                                });
                            }

                            RebuildRows();
                        }
                        catch (Exception ex)
                        {
                            hintLabel.Text = ex.Message;
                        }
                    };

                    rowsPanel.Controls.Add(lbl);
                    rowsPanel.Controls.Add(combo);
                    y += 36;
                    playerNum++;
                }

                playBtn.Enabled = snapshot.Flow.CanPlay || !CliLaunchController.NeedsDeviceAssignment(snapshot);
            }
            finally
            {
                updatingUi = false;
            }
        }

        private static string FormatKind(DeviceKind kind)
        {
            switch (kind)
            {
                case DeviceKind.XInput:
                case DeviceKind.DInput:
                case DeviceKind.Sdl:
                    return "Gamepad";
                case DeviceKind.Keyboard:
                case DeviceKind.RawKeyboard:
                case DeviceKind.KeyboardMouse:
                    return "Keyboard/Mouse";
                case DeviceKind.RawMouse:
                    return "Mouse";
                default:
                    return kind.ToString();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                pollTimer?.Stop();
                pollTimer?.Dispose();
                ClearRows();
                rowFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class DeviceChoice
        {
            public string DeviceId { get; }
            private readonly string label;

            public DeviceChoice(string deviceId, string label)
            {
                DeviceId = deviceId;
                this.label = label;
            }

            public override string ToString() => label;
        }
    }
}
