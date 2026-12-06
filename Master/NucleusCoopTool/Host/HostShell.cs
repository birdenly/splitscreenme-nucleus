using Nucleus.Coop.Services;
using System;
using System.Threading;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>The host window as the services see it. Safe to call from any thread.</summary>
    internal sealed class HostShell : IHostShell
    {
        private readonly HostForm form;
        private IntPtr handle;

        /// <param name="form">Host window, created on the UI thread.</param>
        /// <param name="uiContext">Synchronization context of the UI thread.</param>
        public HostShell(HostForm form, SynchronizationContext uiContext)
        {
            this.form = form;
            UiContext = uiContext;

            if (form.IsHandleCreated)
            {
                handle = form.Handle;
            }

            form.HandleCreated += (s, e) => handle = form.Handle;
            form.HandleDestroyed += (s, e) => handle = IntPtr.Zero;
        }

        public IntPtr WindowHandle => handle;

        public SynchronizationContext UiContext { get; }

        public UiPageState PageState => form.PageState;

        public bool IsMaximized => form.IsHandleCreated && HostNative.IsZoomed(form.Handle);

        public void SetMaximized(bool maximized)
        {
            Post(() =>
            {
                if (HostApplication.IsExiting || form.IsHeadlessHidden || !form.Visible || !form.IsHandleCreated)
                {
                    return;
                }

                form.WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            });
        }

        public void MinimizeWindow()
        {
            Post(() => form.MinimizeWindow());
        }

        public void RestoreWindow()
        {
            Post(() =>
            {
                // While the app quits at the end of a session, or runs headless via CLI, the window stays hidden.
                if (HostApplication.IsExiting || form.IsHeadlessHidden || !form.Visible)
                {
                    return;
                }

                if (HostNative.IsIconic(form.Handle))
                {
                    HostNative.ShowWindow(form.Handle, HostNative.SW_RESTORE); // back to maximized when it was
                }

                form.BringToForeground(); // in front and focused even when a game had the last input, so pads work at once
            });
        }

        public void SetTopMost(bool topMost)
        {
            Post(() =>
            {
                if (HostApplication.IsExiting || form.IsHeadlessHidden || !form.Visible || !form.IsHandleCreated)
                {
                    return;
                }

                // Stay out of the way when the user minimizes Nucleus.
                if (topMost && (HostNative.IsIconic(form.Handle) || form.WindowState == FormWindowState.Minimized))
                {
                    if (form.TopMost)
                    {
                        form.TopMost = false;
                    }
                    return;
                }

                if (topMost)
                {
                    // Game windows are often HWND_TOPMOST too; stay in the topmost band so Nucleus can sit above them,
                    // while re-asserting only every 10s (and respecting minimize) so clicking a game still works.
                    form.TopMost = true;
                    HostNative.SetWindowPos(
                        form.Handle,
                        new IntPtr(-1), // HWND_TOPMOST
                        0, 0, 0, 0,
                        HostNative.SWP_NOMOVE | HostNative.SWP_NOSIZE | HostNative.SWP_NOACTIVATE);
                }
                else if (form.TopMost)
                {
                    form.TopMost = false;
                    HostNative.SetWindowPos(
                        form.Handle,
                        new IntPtr(-2), // HWND_NOTOPMOST
                        0, 0, 0, 0,
                        HostNative.SWP_NOMOVE | HostNative.SWP_NOSIZE | HostNative.SWP_NOACTIVATE);
                }
            });
        }

        private void Post(Action action)
        {
            UiContext.Post(_ =>
            {
                if (form.IsDisposed || !form.IsHandleCreated)
                {
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    HostLog.Error("Host shell call failed.", ex);
                }
            }, null);
        }
    }
}
