using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>
    /// Couch-friendly, Bezel-styled device assignment dialog shown during CLI/shortcut launches
    /// only when one or more devices expected by the loaded profile are disconnected.
    /// Supports full XInput gamepad navigation (D-Pad / Left Stick, A / B / Y / Start) as well as keyboard and mouse.
    /// </summary>
    internal sealed class CliDeviceAssignDialog : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;

        // Nucleus v3 "Bezel" palette (Master/Nucleus.WebUI/src/styles/index.css)
        private static readonly Color ColBezel = Color.FromArgb(0, 0, 0);
        private static readonly Color ColPane = Color.FromArgb(20, 23, 30);       // #14171e
        private static readonly Color ColPane2 = Color.FromArgb(27, 31, 40);      // #1b1f28
        private static readonly Color ColPane3 = Color.FromArgb(36, 41, 53);      // #242935
        private static readonly Color ColLine = Color.FromArgb(44, 50, 64);       // #2c3240
        private static readonly Color ColLineStrong = Color.FromArgb(61, 68, 84); // #3d4454
        private static readonly Color ColInk = Color.FromArgb(243, 244, 246);     // #f3f4f6
        private static readonly Color ColInk2 = Color.FromArgb(163, 171, 186);    // #a3abba
        private static readonly Color ColInk3 = Color.FromArgb(107, 115, 131);    // #6b7383
        private static readonly Color ColOnLight = Color.FromArgb(7, 8, 10);      // #07080a
        private static readonly Color ColWarn = Color.FromArgb(245, 185, 113);    // #f5b971

        private static readonly Color[] PlayerColors =
        {
            Color.FromArgb(255, 107, 53),  // P1 ember
            Color.FromArgb(59, 139, 255),  // P2 azure
            Color.FromArgb(255, 207, 58),  // P3 sun
            Color.FromArgb(61, 219, 134),  // P4 mint
            Color.FromArgb(255, 93, 177),  // P5 pink
            Color.FromArgb(155, 124, 255), // P6 violet
            Color.FromArgb(35, 211, 211),  // P7 teal
            Color.FromArgb(196, 235, 69),  // P8 lime
        };

        private readonly NucleusServiceSet services;
        private readonly Timer snapshotTimer;
        private readonly Timer gamepadTimer;

        private readonly Font fontKicker = new Font("Segoe UI", 8.5F, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font fontTitle = new Font("Segoe UI", 16F, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font fontSub = new Font("Segoe UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font fontSlotBadge = new Font("Segoe UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font fontSlotDevice = new Font("Segoe UI", 10F, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font fontBtn = new Font("Segoe UI", 10F, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font fontHint = new Font("Segoe UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font fontHintKey = new Font("Segoe UI", 8F, FontStyle.Bold, GraphicsUnit.Point);

        private readonly List<SlotEntry> slots = new List<SlotEntry>();
        private readonly List<DeviceChoice> choices = new List<DeviceChoice>();
        private readonly ushort[] prevButtons = new ushort[4];
        private readonly int[] prevStickY = new int[4];
        private readonly int[] prevStickX = new int[4];

        private SetupSnapshot snapshot;
        private string errorBanner;
        private int focusIndex; // 0..slots.Count-1 = slots, slots.Count = Play, slots.Count+1 = Cancel
        private Rectangle playRect;
        private Rectangle cancelRect;
        private readonly List<Rectangle> slotRects = new List<Rectangle>();
        private readonly List<Rectangle> slotPrevRects = new List<Rectangle>();
        private readonly List<Rectangle> slotNextRects = new List<Rectangle>();

        public CliDeviceAssignDialog(NucleusServiceSet services, SetupSnapshot initialSnapshot)
        {
            this.services = services;
            this.snapshot = initialSnapshot;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = ColBezel;
            ForeColor = ColInk;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            KeyPreview = true;
            Text = $"{initialSnapshot.GameName} — Assign Devices";

            RebuildModel();
            UpdateWindowSize();

            snapshotTimer = new Timer { Interval = 600 };
            snapshotTimer.Tick += (s, e) => RefreshSnapshot();
            snapshotTimer.Start();

            gamepadTimer = new Timer { Interval = 50 };
            gamepadTimer.Tick += (s, e) => PollGamepads();
            gamepadTimer.Start();
        }

        private bool CanPlayNow => snapshot.Flow.CanPlay || !CliLaunchController.NeedsDeviceAssignment(snapshot);
        private int PlayFocusIndex => slots.Count;
        private int CancelFocusIndex => slots.Count + 1;

        private void UpdateWindowSize()
        {
            int visibleSlots = Math.Max(1, Math.Min(slots.Count, 6));
            int h = 156 + visibleSlots * 62 + 104;
            ClientSize = new Size(640, h);
        }

        private void RefreshSnapshot()
        {
            if (IsDisposed)
            {
                return;
            }

            SetupSnapshot latest = services.Setup.Get();
            if (latest == null || latest.Revision == snapshot.Revision)
            {
                return;
            }

            snapshot = latest;
            RebuildModel();
            Invalidate();
        }

        private void RebuildModel()
        {
            slots.Clear();
            foreach (SetupScreen screen in snapshot.Screens)
            {
                foreach (SetupSlot slot in screen.Slots)
                {
                    if (slot.Expected || !string.IsNullOrEmpty(slot.PlayerId))
                    {
                        slots.Add(new SlotEntry(screen.Index, slot.Index, slot.PlayerId));
                    }
                }
            }

            if (slots.Count == 0 && snapshot.Screens.Count > 0)
            {
                foreach (SetupSlot slot in snapshot.Screens[0].Slots)
                {
                    slots.Add(new SlotEntry(snapshot.Screens[0].Index, slot.Index, slot.PlayerId));
                }
            }

            choices.Clear();
            choices.Add(new DeviceChoice(null, "Disconnected — press ◀ ▶ or A to assign"));
            foreach (SetupDevice dev in snapshot.Devices.Where(d => !d.IsVirtual && (d.Revealed || !string.IsNullOrEmpty(d.PlayerId))))
            {
                string kind = FormatKind(dev.Kind);
                string label = string.IsNullOrEmpty(dev.Name) ? kind : $"{dev.Name} ({kind})";
                choices.Add(new DeviceChoice(dev.Id, label));
            }

            for (int i = 0; i < slots.Count; i++)
            {
                SlotEntry entry = slots[i];
                entry.SelectedChoiceIndex = 0;
                if (!string.IsNullOrEmpty(entry.PlayerId))
                {
                    SetupDevice assigned = snapshot.Devices.FirstOrDefault(d =>
                        string.Equals(d.PlayerId, entry.PlayerId, StringComparison.OrdinalIgnoreCase));
                    if (assigned != null)
                    {
                        int idx = choices.FindIndex(c => string.Equals(c.DeviceId, assigned.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0)
                        {
                            entry.SelectedChoiceIndex = idx;
                        }
                    }
                }
            }

            if (focusIndex > CancelFocusIndex)
            {
                focusIndex = 0;
            }
        }

        private void CycleSlotDevice(int slotPos, int delta)
        {
            if (slotPos < 0 || slotPos >= slots.Count || choices.Count <= 1)
            {
                return;
            }

            SlotEntry entry = slots[slotPos];
            int nextIndex = (entry.SelectedChoiceIndex + delta + choices.Count) % choices.Count;
            DeviceChoice choice = choices[nextIndex];
            errorBanner = null;

            try
            {
                if (!string.IsNullOrEmpty(entry.PlayerId))
                {
                    SetupDevice oldDev = snapshot.Devices.FirstOrDefault(d =>
                        string.Equals(d.PlayerId, entry.PlayerId, StringComparison.OrdinalIgnoreCase));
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
                        ScreenIndex = entry.ScreenIndex,
                        SlotIndex = entry.SlotIndex,
                    });
                }

                RebuildModel();
                if (CanPlayNow)
                {
                    focusIndex = PlayFocusIndex;
                }
            }
            catch (Exception ex)
            {
                errorBanner = ex.Message;
            }

            Invalidate();
        }

        private void ConfirmPlay()
        {
            if (!CanPlayNow)
            {
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        private void CancelDialog()
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        // ---------------------------------------------------------------- Keyboard & Mouse

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            switch (e.KeyCode)
            {
                case Keys.Up:
                    MoveFocusVertical(-1);
                    e.Handled = true;
                    break;
                case Keys.Down:
                    MoveFocusVertical(1);
                    e.Handled = true;
                    break;
                case Keys.Left:
                    MoveFocusHorizontal(-1);
                    e.Handled = true;
                    break;
                case Keys.Right:
                    MoveFocusHorizontal(1);
                    e.Handled = true;
                    break;
                case Keys.Enter:
                case Keys.Space:
                    ActivateFocused();
                    e.Handled = true;
                    break;
                case Keys.Escape:
                    CancelDialog();
                    e.Handled = true;
                    break;
                case Keys.F5:
                    RefreshSnapshot();
                    e.Handled = true;
                    break;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            if (playRect.Contains(e.Location))
            {
                focusIndex = PlayFocusIndex;
                Invalidate();
                ConfirmPlay();
                return;
            }

            if (cancelRect.Contains(e.Location))
            {
                focusIndex = CancelFocusIndex;
                Invalidate();
                CancelDialog();
                return;
            }

            for (int i = 0; i < slotRects.Count; i++)
            {
                if (slotPrevRects[i].Contains(e.Location))
                {
                    focusIndex = i;
                    CycleSlotDevice(i, -1);
                    return;
                }

                if (slotNextRects[i].Contains(e.Location))
                {
                    focusIndex = i;
                    CycleSlotDevice(i, 1);
                    return;
                }

                if (slotRects[i].Contains(e.Location))
                {
                    focusIndex = i;
                    CycleSlotDevice(i, 1);
                    return;
                }
            }

            // Drag window from header/empty pane area.
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HT_CAPTION, IntPtr.Zero);
        }

        // ---------------------------------------------------------------- Navigation

        private void MoveFocusVertical(int delta)
        {
            if (focusIndex >= PlayFocusIndex)
            {
                focusIndex = delta < 0 ? Math.Max(0, slots.Count - 1) : 0;
            }
            else
            {
                int next = focusIndex + delta;
                if (next < 0)
                {
                    focusIndex = CanPlayNow ? PlayFocusIndex : CancelFocusIndex;
                }
                else if (next >= slots.Count)
                {
                    focusIndex = CanPlayNow ? PlayFocusIndex : CancelFocusIndex;
                }
                else
                {
                    focusIndex = next;
                }
            }

            Invalidate();
        }

        private void MoveFocusHorizontal(int delta)
        {
            if (focusIndex < slots.Count)
            {
                CycleSlotDevice(focusIndex, delta);
                return;
            }

            focusIndex = focusIndex == PlayFocusIndex ? CancelFocusIndex : PlayFocusIndex;
            Invalidate();
        }

        private void ActivateFocused()
        {
            if (focusIndex < slots.Count)
            {
                CycleSlotDevice(focusIndex, 1);
            }
            else if (focusIndex == PlayFocusIndex)
            {
                ConfirmPlay();
            }
            else
            {
                CancelDialog();
            }
        }

        // ---------------------------------------------------------------- XInput Gamepad Polling

        private void PollGamepads()
        {
            if (IsDisposed)
            {
                return;
            }

            for (int i = 0; i < 4; i++)
            {
                if (!TryGetXInputState((uint)i, out XInputState state))
                {
                    prevButtons[i] = 0;
                    prevStickY[i] = 0;
                    prevStickX[i] = 0;
                    continue;
                }

                ushort btns = state.Gamepad.wButtons;
                ushort pressed = (ushort)(btns & ~prevButtons[i]);
                prevButtons[i] = btns;

                int stickY = state.Gamepad.sThumbLY > 16000 ? -1 : (state.Gamepad.sThumbLY < -16000 ? 1 : 0);
                int stickX = state.Gamepad.sThumbLX > 16000 ? 1 : (state.Gamepad.sThumbLX < -16000 ? -1 : 0);
                bool stickYEdge = stickY != 0 && stickY != prevStickY[i];
                bool stickXEdge = stickX != 0 && stickX != prevStickX[i];
                prevStickY[i] = stickY;
                prevStickX[i] = stickX;

                if ((pressed & XINPUT_GAMEPAD_DPAD_UP) != 0 || (stickYEdge && stickY < 0))
                {
                    MoveFocusVertical(-1);
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_DPAD_DOWN) != 0 || (stickYEdge && stickY > 0))
                {
                    MoveFocusVertical(1);
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_DPAD_LEFT) != 0 || (stickXEdge && stickX < 0))
                {
                    MoveFocusHorizontal(-1);
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_DPAD_RIGHT) != 0 || (stickXEdge && stickX > 0))
                {
                    MoveFocusHorizontal(1);
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_A) != 0)
                {
                    ActivateFocused();
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_START) != 0 && CanPlayNow)
                {
                    ConfirmPlay();
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_B) != 0)
                {
                    CancelDialog();
                    return;
                }

                if ((pressed & XINPUT_GAMEPAD_Y) != 0)
                {
                    RefreshSnapshot();
                    return;
                }
            }
        }

        // ---------------------------------------------------------------- Painting ("Bezel" UI)

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Black bezel around the main lit pane.
            Rectangle pane = new Rectangle(6, 6, ClientSize.Width - 12, ClientSize.Height - 12);
            using (GraphicsPath panePath = RoundedRect(pane, 14))
            using (SolidBrush paneBrush = new SolidBrush(ColPane))
            using (Pen borderPen = new Pen(ColLine, 1))
            {
                g.FillPath(paneBrush, panePath);
                g.DrawPath(borderPen, panePath);
            }

            int x = pane.X + 24;
            int w = pane.Width - 48;
            int y = pane.Y + 20;

            TextRenderer.DrawText(g, "NUCLEUS CO-OP", fontKicker, new Point(x, y), ColInk3);
            y += 22;

            TextRenderer.DrawText(g, snapshot.GameName ?? "Launch Profile", fontTitle, new Rectangle(x, y, w, 32), ColInk, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            y += 34;

            string sub = !string.IsNullOrEmpty(errorBanner)
                ? errorBanner
                : "Some profile devices are disconnected. Choose a device for each player:";
            Color subColor = !string.IsNullOrEmpty(errorBanner) ? ColWarn : ColInk2;
            TextRenderer.DrawText(g, sub, fontSub, new Rectangle(x, y, w, 36), subColor, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            y += 44;

            // Player slot cards
            slotRects.Clear();
            slotPrevRects.Clear();
            slotNextRects.Clear();

            for (int i = 0; i < slots.Count; i++)
            {
                SlotEntry slot = slots[i];
                bool focused = focusIndex == i;
                Color pColor = PlayerColors[i % PlayerColors.Length];
                Rectangle card = new Rectangle(x, y, w, 52);
                slotRects.Add(card);

                using (GraphicsPath cardPath = RoundedRect(card, 10))
                using (SolidBrush cardBrush = new SolidBrush(focused ? ColPane3 : ColPane2))
                using (Pen cardPen = new Pen(focused ? ColInk : ColLine, focused ? 2f : 1f))
                {
                    g.FillPath(cardBrush, cardPath);
                    g.DrawPath(cardPen, cardPath);
                }

                // Player-color left accent bar
                using (SolidBrush accent = new SolidBrush(pColor))
                using (GraphicsPath accentPath = RoundedRect(new Rectangle(card.X + 6, card.Y + 8, 5, card.Height - 16), 2))
                {
                    g.FillPath(accent, accentPath);
                }

                // Player badge + screen label
                TextRenderer.DrawText(g, $"P{i + 1}", fontSlotBadge, new Point(card.X + 20, card.Y + 8), pColor);
                TextRenderer.DrawText(g, $"Screen {slot.ScreenIndex + 1}", fontHint, new Point(card.X + 20, card.Y + 28), ColInk3);

                // Device selector arrows & label
                Rectangle prevBtn = new Rectangle(card.X + 118, card.Y + 11, 28, 30);
                Rectangle nextBtn = new Rectangle(card.Right - 38, card.Y + 11, 28, 30);
                slotPrevRects.Add(prevBtn);
                slotNextRects.Add(nextBtn);

                TextRenderer.DrawText(g, "◀", fontSlotBadge, prevBtn, focused ? ColInk : ColInk3, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, "▶", fontSlotBadge, nextBtn, focused ? ColInk : ColInk3, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                DeviceChoice activeChoice = choices[Math.Min(slot.SelectedChoiceIndex, choices.Count - 1)];
                bool assigned = !string.IsNullOrEmpty(activeChoice.DeviceId);
                Rectangle devRect = new Rectangle(prevBtn.Right + 4, card.Y + 12, nextBtn.Left - prevBtn.Right - 8, 28);
                TextRenderer.DrawText(
                    g,
                    activeChoice.Label,
                    fontSlotDevice,
                    devRect,
                    assigned ? ColInk : ColWarn,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                y += 62;
            }

            // Bottom action buttons
            int btnY = pane.Bottom - 84;
            playRect = new Rectangle(x + w - 136, btnY, 136, 40);
            cancelRect = new Rectangle(playRect.X - 118, btnY, 106, 40);

            DrawButton(g, cancelRect, "Cancel", isPrimary: false, enabled: true, focused: focusIndex == CancelFocusIndex);
            DrawButton(g, playRect, "Play", isPrimary: true, enabled: CanPlayNow, focused: focusIndex == PlayFocusIndex);

            // Bottom gamepad hint bar (matching main WebUI chrome)
            int hintY = pane.Bottom - 30;
            using (Pen sep = new Pen(ColLine, 1))
            {
                g.DrawLine(sep, pane.X + 16, hintY - 8, pane.Right - 16, hintY - 8);
            }

            int hx = x;
            hx = DrawHint(g, hx, hintY, "↕", "Slot");
            hx = DrawHint(g, hx, hintY, "◀▶", "Device");
            hx = DrawHint(g, hx, hintY, "A", "Select");
            hx = DrawHint(g, hx, hintY, "Y", "Refresh");
            DrawHint(g, hx, hintY, "B", "Cancel");
        }

        private void DrawButton(Graphics g, Rectangle rect, string text, bool isPrimary, bool enabled, bool focused)
        {
            Color bg = isPrimary
                ? (enabled ? ColInk : ColPane3)
                : (focused ? ColPane3 : ColPane2);
            Color fg = isPrimary
                ? (enabled ? ColOnLight : ColInk3)
                : ColInk;

            using (GraphicsPath path = RoundedRect(rect, 9))
            using (SolidBrush brush = new SolidBrush(bg))
            {
                g.FillPath(brush, path);
                if (focused)
                {
                    using (Pen ring = new Pen(ColInk, 2f))
                    {
                        Rectangle outer = Rectangle.Inflate(rect, 2, 2);
                        using (GraphicsPath outerPath = RoundedRect(outer, 11))
                        {
                            g.DrawPath(ring, outerPath);
                        }
                    }
                }
                else if (!isPrimary)
                {
                    using (Pen border = new Pen(ColLineStrong, 1f))
                    {
                        g.DrawPath(border, path);
                    }
                }
            }

            TextRenderer.DrawText(g, text, fontBtn, rect, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private int DrawHint(Graphics g, int x, int y, string key, string label)
        {
            Size keySize = TextRenderer.MeasureText(key, fontHintKey);
            int pillW = Math.Max(22, keySize.Width + 6);
            Rectangle pill = new Rectangle(x, y, pillW, 18);

            using (GraphicsPath p = RoundedRect(pill, 4))
            using (SolidBrush b = new SolidBrush(ColPane3))
            using (Pen pen = new Pen(ColLineStrong, 1))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }

            TextRenderer.DrawText(g, key, fontHintKey, pill, ColInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            Size labelSize = TextRenderer.MeasureText(label, fontHint);
            TextRenderer.DrawText(g, label, fontHint, new Point(pill.Right + 5, y + 1), ColInk2);
            return pill.Right + labelSize.Width + 18;
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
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
                snapshotTimer?.Stop();
                snapshotTimer?.Dispose();
                gamepadTimer?.Stop();
                gamepadTimer?.Dispose();
                fontKicker.Dispose();
                fontTitle.Dispose();
                fontSub.Dispose();
                fontSlotBadge.Dispose();
                fontSlotDevice.Dispose();
                fontBtn.Dispose();
                fontHint.Dispose();
                fontHintKey.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- Native XInput + Drag

        private const ushort XINPUT_GAMEPAD_DPAD_UP = 0x0001;
        private const ushort XINPUT_GAMEPAD_DPAD_DOWN = 0x0002;
        private const ushort XINPUT_GAMEPAD_DPAD_LEFT = 0x0004;
        private const ushort XINPUT_GAMEPAD_DPAD_RIGHT = 0x0008;
        private const ushort XINPUT_GAMEPAD_START = 0x0010;
        private const ushort XINPUT_GAMEPAD_A = 0x1000;
        private const ushort XINPUT_GAMEPAD_B = 0x2000;
        private const ushort XINPUT_GAMEPAD_Y = 0x8000;

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputGamepad
        {
            public ushort wButtons;
            public byte bLeftTrigger;
            public byte bRightTrigger;
            public short sThumbLX;
            public short sThumbLY;
            public short sThumbRX;
            public short sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint dwPacketNumber;
            public XInputGamepad Gamepad;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

        [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState13(uint dwUserIndex, out XInputState pState);

        private static bool useXInput13Fallback;

        private static bool TryGetXInputState(uint index, out XInputState state)
        {
            if (!useXInput13Fallback)
            {
                try
                {
                    return XInputGetState14(index, out state) == 0;
                }
                catch (DllNotFoundException)
                {
                    useXInput13Fallback = true;
                }
            }

            try
            {
                return XInputGetState13(index, out state) == 0;
            }
            catch
            {
                state = default;
                return false;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private sealed class SlotEntry
        {
            public int ScreenIndex { get; }
            public int SlotIndex { get; }
            public string PlayerId { get; }
            public int SelectedChoiceIndex { get; set; }

            public SlotEntry(int screenIndex, int slotIndex, string playerId)
            {
                ScreenIndex = screenIndex;
                SlotIndex = slotIndex;
                PlayerId = playerId;
            }
        }

        private sealed class DeviceChoice
        {
            public string DeviceId { get; }
            public string Label { get; }

            public DeviceChoice(string deviceId, string label)
            {
                DeviceId = deviceId;
                Label = label;
            }
        }
    }
}
