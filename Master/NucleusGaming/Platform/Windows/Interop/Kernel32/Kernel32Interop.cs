using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Nucleus.Gaming.Platform.Windows.Interop
{
    public static class Kernel32Interop
    {
        private const int ErrorInvalidParameter = 87;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateSymbolicLink(string lpSymlinkFileName, string lpTargetFileName, SymbolicLink dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        /// <summary>
        /// True when Windows Developer Mode (<c>AllowDevelopmentWithoutDevLicense = 1</c>) is enabled,
        /// allowing unprivileged symlink creation when <see cref="SymbolicLink.AllowUnprivilegedCreate"/> is passed.
        /// </summary>
        public static bool IsDeveloperModeEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock"))
                {
                    object val = key?.GetValue("AllowDevelopmentWithoutDevLicense");
                    return val != null && Convert.ToInt32(val) == 1;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Creates a symlink, automatically adding <see cref="SymbolicLink.AllowUnprivilegedCreate"/> when
        /// Windows Developer Mode is enabled (with fallback on older Windows builds that reject the flag).
        /// </summary>
        public static bool CreateSymbolicLinkWithFallback(string linkPath, string targetPath, SymbolicLink baseFlags)
        {
            if (IsDeveloperModeEnabled())
            {
                if (CreateSymbolicLink(linkPath, targetPath, baseFlags | SymbolicLink.AllowUnprivilegedCreate))
                {
                    return true;
                }

                if (Marshal.GetLastWin32Error() != ErrorInvalidParameter)
                {
                    return false;
                }
            }

            return CreateSymbolicLink(linkPath, targetPath, baseFlags);
        }
    }
}
