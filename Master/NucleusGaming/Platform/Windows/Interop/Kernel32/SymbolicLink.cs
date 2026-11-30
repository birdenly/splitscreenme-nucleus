using System;

namespace Nucleus.Gaming.Platform.Windows.Interop
{
    [Flags]
    public enum SymbolicLink
    {
        File = 0,
        Directory = 1,
        AllowUnprivilegedCreate = 2,
    }
}
