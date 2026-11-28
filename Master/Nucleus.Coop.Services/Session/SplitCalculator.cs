using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Nucleus.Bridge.Contracts;

namespace Nucleus.Coop.Services.Session;

/// <summary>
/// Live SplitCalculator: captures idle physical and virtual memory before launch, samples the first running
/// instance's RAM usage, and projects safe instance limits (with 1.7x spike headroom and virtual-memory fallback).
/// </summary>
public static class SplitCalculator
{
    public const double SpikeMultiplier = 1.7;

    /// <summary>Memory baseline captured before launching instances.</summary>
    public readonly struct IdleBaseline
    {
        public IdleBaseline(long totalRamMb, long availableRamMb, long availableVirtualMb)
        {
            TotalRamMb = totalRamMb;
            AvailableRamMb = availableRamMb;
            AvailableVirtualMb = availableVirtualMb;
        }

        public long TotalRamMb { get; }
        public long AvailableRamMb { get; }
        public long AvailableVirtualMb { get; }
    }

    public static IdleBaseline CaptureIdleBaseline()
    {
        MEMORYSTATUSEX mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        if (!GlobalMemoryStatusEx(ref mem))
        {
            return new IdleBaseline(0, 0, 0);
        }

        const long Mb = 1024L * 1024L;
        return new IdleBaseline(
            (long)(mem.ullTotalPhys / Mb),
            (long)(mem.ullAvailPhys / Mb),
            (long)(mem.ullAvailPageFile / Mb));
    }

    /// <summary>Samples the first running process and projects physical and virtual instance limits.</summary>
    public static SplitCapacity? Evaluate(IdleBaseline baseline, IReadOnlyList<int> pids, int plannedInstances)
    {
        if (baseline.TotalRamMb <= 0 || pids == null || pids.Count == 0)
        {
            return null;
        }

        long instanceRamMb = 0;
        for (int i = 0; i < pids.Count; i++)
        {
            try
            {
                using Process proc = Process.GetProcessById(pids[i]);
                if (!proc.HasExited)
                {
                    proc.Refresh();
                    long wsMb = proc.WorkingSet64 / (1024L * 1024L);
                    long privMb = proc.PrivateMemorySize64 / (1024L * 1024L);
                    instanceRamMb = Math.Max(wsMb, privMb);
                    if (instanceRamMb > 0)
                    {
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        if (instanceRamMb <= 0)
        {
            return null;
        }

        return ComputeCapacity(baseline, instanceRamMb, plannedInstances);
    }

    /// <summary>Pure calculation from baseline and sampled instance RAM (unit-testable).</summary>
    public static SplitCapacity ComputeCapacity(IdleBaseline baseline, long instanceRamMb, int plannedInstances)
    {
        long safeInstanceMb = Math.Max(1, instanceRamMb);
        long headroomMb = (long)Math.Ceiling(safeInstanceMb * SpikeMultiplier);

        int maxPhysical = Math.Max(1, (int)(baseline.AvailableRamMb / safeInstanceMb));
        int maxVirtual = Math.Max(maxPhysical, (int)(baseline.AvailableVirtualMb / safeInstanceMb));
        bool exceedsPhysical = plannedInstances > maxPhysical;

        return new SplitCapacity
        {
            TotalRamMb = baseline.TotalRamMb,
            IdleAvailableRamMb = baseline.AvailableRamMb,
            IdleAvailableVirtualMb = baseline.AvailableVirtualMb,
            InstanceRamMb = safeInstanceMb,
            ProjectedHeadroomMb = headroomMb,
            MaxPhysicalInstances = maxPhysical,
            MaxVirtualInstances = maxVirtual,
            PlannedInstances = plannedInstances,
            ExceedsPhysicalRam = exceedsPhysical,
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
