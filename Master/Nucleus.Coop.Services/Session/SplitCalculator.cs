using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Nucleus.Bridge.Contracts;

namespace Nucleus.Coop.Services.Session;

/// <summary>
/// Interactive SplitCalculator benchmark coordinator: samples live CPU, RAM, and GPU usage across
/// user-gated instance launches, warns at >= 95% load, and summarizes per-instance cost and safe cap.
/// </summary>
public sealed class SplitCalculatorCoordinator
{
    public const double WarningThreshold = 85.0;
    public const double HighLoadThreshold = 95.0;
    private const int MaxRollingSamples = 20;

    private readonly object sync = new object();
    private readonly SystemLoadSampler sampler = new SystemLoadSampler();
    private ManualResetEventSlim? gate;
    private bool continueRequested;
    private bool active;
    private SplitTestPhase phase;
    private ScreenLayout layout;
    private int maxSlots;
    private int currentInstance;
    private SplitTestSample? baseline;
    private readonly List<SplitTestSample> history = new List<SplitTestSample>();
    private readonly Queue<double> rollingCpu = new Queue<double>();
    private readonly Queue<double> rollingRam = new Queue<double>();
    private readonly Queue<double> rollingGpu = new Queue<double>();
    private SplitTestSummary? summary;

    public bool IsActive
    {
        get { lock (sync) return active; }
    }

    public bool IsFinished
    {
        get { lock (sync) return active && phase == SplitTestPhase.Finished; }
    }

    public void Begin(ScreenLayout targetLayout, int slots)
    {
        lock (sync)
        {
            gate?.Set();
            gate?.Dispose();
            gate = new ManualResetEventSlim(false);
            continueRequested = false;
            active = true;
            phase = SplitTestPhase.Launching;
            layout = targetLayout;
            maxSlots = Math.Max(1, slots);
            currentInstance = 0;
            history.Clear();
            ClearRollingLocked();
            summary = null;
            sampler.Reset();
            var (cpu, ram, gpu) = SampleAveragedBaselineLocked();
            baseline = new SplitTestSample
            {
                InstanceCount = 0,
                CpuPercent = cpu,
                RamPercent = ram,
                GpuPercent = gpu,
            };
            history.Add(new SplitTestSample
            {
                InstanceCount = 0,
                CpuPercent = cpu,
                RamPercent = ram,
                GpuPercent = gpu,
            });
        }
    }

    /// <summary>Called on the handler background thread after instance <paramref name="launchedCount"/> starts.</summary>
    public bool WaitForNextOrFinish(int launchedCount)
    {
        ManualResetEventSlim? currentGate;
        lock (sync)
        {
            if (!active || gate == null)
            {
                return false;
            }

            currentInstance = launchedCount;
            phase = SplitTestPhase.WaitingForNext;
            continueRequested = false;
            ClearRollingLocked();
            gate.Reset();
            currentGate = gate;
        }

        currentGate.Wait();

        lock (sync)
        {
            return active && continueRequested;
        }
    }

    public void Continue()
    {
        lock (sync)
        {
            if (!active || phase != SplitTestPhase.WaitingForNext)
            {
                return;
            }

            RecordCurrentSampleLocked();
            ClearRollingLocked();
            phase = SplitTestPhase.Launching;
            continueRequested = true;
            gate?.Set();
        }
    }

    public void Finish()
    {
        lock (sync)
        {
            if (!active)
            {
                return;
            }

            if (phase == SplitTestPhase.WaitingForNext && currentInstance > 0)
            {
                RecordCurrentSampleLocked();
            }

            summary = ComputeSummary(history, baseline);
            phase = SplitTestPhase.Finished;
            continueRequested = false;
            gate?.Set();
        }
    }

    /// <summary>Marks the last launched instance as ready to inspect when the launch loop finishes naturally.</summary>
    public void OnAllLaunched(int totalLaunched)
    {
        lock (sync)
        {
            if (!active || phase == SplitTestPhase.Finished)
            {
                return;
            }

            currentInstance = totalLaunched;
            if (totalLaunched > 0 && history.All(h => h.InstanceCount != totalLaunched))
            {
                RecordCurrentSampleLocked();
            }

            summary = ComputeSummary(history, baseline);
            phase = SplitTestPhase.Finished;
        }
    }

    public void Abort()
    {
        lock (sync)
        {
            active = false;
            phase = SplitTestPhase.Idle;
            continueRequested = false;
            gate?.Set();
            gate?.Dispose();
            gate = null;
            sampler.Dispose();
        }
    }

    public SplitTestSnapshot? BuildSnapshot()
    {
        lock (sync)
        {
            if (!active)
            {
                return null;
            }

            var (cpu, ram, gpu) = SampleRollingAverageLocked();
            SplitTestSample? previous = history.Count > 0 ? history[history.Count - 1] : baseline;

            double? cpuDelta = previous != null ? Math.Round(cpu - previous.CpuPercent, 1) : (double?)null;
            double? ramDelta = previous != null ? Math.Round(ram - previous.RamPercent, 1) : (double?)null;
            double? gpuDelta = previous?.GpuPercent != null && gpu.HasValue
                ? Math.Round(gpu.Value - previous.GpuPercent.Value, 1)
                : (double?)null;

            double peakAvg = Math.Max(cpu, Math.Max(ram, gpu ?? 0.0));
            SplitLoadLevel loadLevel = peakAvg >= HighLoadThreshold
                ? SplitLoadLevel.Danger
                : peakAvg >= WarningThreshold
                    ? SplitLoadLevel.Warning
                    : SplitLoadLevel.Normal;
            bool highLoad = loadLevel == SplitLoadLevel.Danger;

            return new SplitTestSnapshot
            {
                Phase = phase,
                Layout = layout,
                MaxSlots = maxSlots,
                CurrentInstance = currentInstance,
                LiveCpuPercent = cpu,
                LiveRamPercent = ram,
                LiveGpuPercent = gpu,
                LiveCpuDelta = cpuDelta,
                LiveRamDelta = ramDelta,
                LiveGpuDelta = gpuDelta,
                HighLoadWarning = highLoad,
                LoadLevel = loadLevel,
                History = history.Select(h => new SplitTestSample
                {
                    InstanceCount = h.InstanceCount,
                    CpuPercent = h.CpuPercent,
                    RamPercent = h.RamPercent,
                    GpuPercent = h.GpuPercent,
                    CpuDelta = h.CpuDelta,
                    RamDelta = h.RamDelta,
                    GpuDelta = h.GpuDelta,
                }).ToList(),
                Summary = summary == null ? null : new SplitTestSummary
                {
                    SafeInstances = summary.SafeInstances,
                    TestedInstances = summary.TestedInstances,
                    AvgCpuDelta = summary.AvgCpuDelta,
                    AvgRamDelta = summary.AvgRamDelta,
                    AvgGpuDelta = summary.AvgGpuDelta,
                },
            };
        }
    }

    private void ClearRollingLocked()
    {
        rollingCpu.Clear();
        rollingRam.Clear();
        rollingGpu.Clear();
    }

    private (double Cpu, double Ram, double? Gpu) SampleAveragedBaselineLocked()
    {
        // Average 3 quick readings (~600ms total) for a stable "No instances running" baseline.
        List<double> cpus = new List<double>();
        List<double> rams = new List<double>();
        List<double> gpus = new List<double>();
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(210);
            var (c, r, g) = sampler.Sample();
            cpus.Add(c);
            rams.Add(r);
            if (g.HasValue) gpus.Add(g.Value);
        }

        return (
            Math.Round(cpus.Average(), 1),
            Math.Round(rams.Average(), 1),
            gpus.Count > 0 ? Math.Round(gpus.Average(), 1) : (double?)null
        );
    }

    private (double Cpu, double Ram, double? Gpu) SampleRollingAverageLocked()
    {
        var (cpu, ram, gpu) = sampler.Sample();
        EnqueueBounded(rollingCpu, cpu);
        EnqueueBounded(rollingRam, ram);
        if (gpu.HasValue)
        {
            EnqueueBounded(rollingGpu, gpu.Value);
        }

        return (
            Math.Round(rollingCpu.Average(), 1),
            Math.Round(rollingRam.Average(), 1),
            rollingGpu.Count > 0 ? Math.Round(rollingGpu.Average(), 1) : (double?)null
        );
    }

    private static void EnqueueBounded(Queue<double> queue, double value)
    {
        queue.Enqueue(value);
        while (queue.Count > MaxRollingSamples)
        {
            queue.Dequeue();
        }
    }

    private void RecordCurrentSampleLocked()
    {
        var (cpu, ram, gpu) = SampleRollingAverageLocked();
        SplitTestSample? previous = history.Count > 0 ? history[history.Count - 1] : baseline;

        history.Add(new SplitTestSample
        {
            InstanceCount = currentInstance,
            CpuPercent = cpu,
            RamPercent = ram,
            GpuPercent = gpu,
            CpuDelta = previous != null ? Math.Round(cpu - previous.CpuPercent, 1) : (double?)null,
            RamDelta = previous != null ? Math.Round(ram - previous.RamPercent, 1) : (double?)null,
            GpuDelta = previous?.GpuPercent != null && gpu.HasValue
                ? Math.Round(gpu.Value - previous.GpuPercent.Value, 1)
                : (double?)null,
        });
    }

    /// <summary>Computes safe instance cap (&lt; 95% load) and average per-instance deltas (unit-testable).</summary>
    public static SplitTestSummary ComputeSummary(IReadOnlyList<SplitTestSample> samples, SplitTestSample? baselineSample)
    {
        List<SplitTestSample> running = samples?.Where(s => s.InstanceCount > 0).ToList() ?? new List<SplitTestSample>();
        if (running.Count == 0)
        {
            return new SplitTestSummary();
        }

        SplitTestSample? effectiveBaseline = baselineSample ?? samples?.FirstOrDefault(s => s.InstanceCount == 0);

        int safe = 0;
        bool hitThreshold = false;
        for (int i = 0; i < running.Count; i++)
        {
            SplitTestSample s = running[i];
            bool overloaded = s.CpuPercent >= HighLoadThreshold || s.RamPercent >= HighLoadThreshold || (s.GpuPercent ?? 0.0) >= HighLoadThreshold;
            if (overloaded)
            {
                hitThreshold = true;
                break;
            }
            safe = s.InstanceCount;
        }

        List<double> cpuDeltas = new List<double>();
        List<double> ramDeltas = new List<double>();
        List<double> gpuDeltas = new List<double>();

        for (int i = 0; i < running.Count; i++)
        {
            SplitTestSample s = running[i];
            SplitTestSample? prev = i > 0 ? running[i - 1] : effectiveBaseline;
            if (prev == null)
            {
                continue;
            }

            cpuDeltas.Add(s.CpuDelta ?? Math.Round(s.CpuPercent - prev.CpuPercent, 1));
            ramDeltas.Add(s.RamDelta ?? Math.Round(s.RamPercent - prev.RamPercent, 1));
            if (s.GpuDelta.HasValue)
            {
                gpuDeltas.Add(s.GpuDelta.Value);
            }
            else if (s.GpuPercent.HasValue && prev.GpuPercent.HasValue)
            {
                gpuDeltas.Add(Math.Round(s.GpuPercent.Value - prev.GpuPercent.Value, 1));
            }
        }

        double avgCpu = cpuDeltas.Count > 0 ? Math.Round(cpuDeltas.Average(), 1) : 0.0;
        double avgRam = ramDeltas.Count > 0 ? Math.Round(ramDeltas.Average(), 1) : 0.0;
        double? avgGpu = gpuDeltas.Count > 0 ? Math.Round(gpuDeltas.Average(), 1) : (double?)null;

        if (!hitThreshold)
        {
            SplitTestSample last = running[running.Count - 1];
            List<int> extraLimits = new List<int>();
            if (avgCpu > 0.5)
            {
                extraLimits.Add((int)Math.Floor(Math.Max(0.0, HighLoadThreshold - last.CpuPercent) / avgCpu));
            }
            if (avgRam > 0.5)
            {
                extraLimits.Add((int)Math.Floor(Math.Max(0.0, HighLoadThreshold - last.RamPercent) / avgRam));
            }
            if (avgGpu.HasValue && avgGpu.Value > 0.5 && last.GpuPercent.HasValue)
            {
                extraLimits.Add((int)Math.Floor(Math.Max(0.0, HighLoadThreshold - last.GpuPercent.Value) / avgGpu.Value));
            }

            if (extraLimits.Count > 0)
            {
                int extra = Math.Min(32, extraLimits.Min());
                safe = last.InstanceCount + Math.Max(0, extra);
            }
        }

        return new SplitTestSummary
        {
            SafeInstances = safe,
            TestedInstances = running.Count,
            AvgCpuDelta = avgCpu,
            AvgRamDelta = avgRam,
            AvgGpuDelta = avgGpu,
        };
    }
}

internal sealed class SystemLoadSampler
{
    private ulong prevIdle;
    private ulong prevKernel;
    private ulong prevUser;
    private bool hasPrevCpu;
    private double lastCpu;
    private double? lastGpu;
    private DateTime lastSampleUtc = DateTime.MinValue;
    private bool gpuUnavailable;
    private PerformanceCounter[]? gpuCounters;
    private DateTime lastGpuRefresh = DateTime.MinValue;

    public void Reset()
    {
        ResetNoSleep();
        Thread.Sleep(250);
    }

    public void ResetNoSleep()
    {
        hasPrevCpu = false;
        lastCpu = 0.0;
        lastGpu = null;
        lastSampleUtc = DateTime.MinValue;
        SampleCpu();
        _ = SampleGpu();
    }

    public (double Cpu, double Ram, double? Gpu) Sample()
    {
        DateTime now = DateTime.UtcNow;
        if (lastSampleUtc != DateTime.MinValue && (now - lastSampleUtc).TotalMilliseconds < 200)
        {
            return (lastCpu, SampleRam(), lastGpu);
        }

        double cpu = SampleCpu();
        double ram = SampleRam();
        double? gpu = SampleGpu();
        lastCpu = cpu;
        lastGpu = gpu;
        lastSampleUtc = now;
        return (cpu, ram, gpu);
    }

    private double SampleCpu()
    {
        if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
        {
            return 0.0;
        }

        ulong idleVal = ToUInt64(idle);
        ulong kernelVal = ToUInt64(kernel);
        ulong userVal = ToUInt64(user);

        if (!hasPrevCpu)
        {
            prevIdle = idleVal;
            prevKernel = kernelVal;
            prevUser = userVal;
            hasPrevCpu = true;
            return 0.0;
        }

        ulong idleDiff = idleVal >= prevIdle ? idleVal - prevIdle : 0;
        ulong kernelDiff = kernelVal >= prevKernel ? kernelVal - prevKernel : 0;
        ulong userDiff = userVal >= prevUser ? userVal - prevUser : 0;

        prevIdle = idleVal;
        prevKernel = kernelVal;
        prevUser = userVal;

        ulong total = kernelDiff + userDiff;
        if (total == 0)
        {
            return lastCpu;
        }

        double pct = (1.0 - (double)idleDiff / total) * 100.0;
        return Math.Round(Math.Max(0.0, Math.Min(100.0, pct)), 1);
    }

    private static double SampleRam()
    {
        MEMORYSTATUSEX mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return 0.0;
        }

        double usedPct = (1.0 - (double)mem.ullAvailPhys / mem.ullTotalPhys) * 100.0;
        return Math.Round(Math.Max(0.0, Math.Min(100.0, usedPct)), 1);
    }

    private double? SampleGpu()
    {
        if (gpuUnavailable)
        {
            return null;
        }

        try
        {
            if (gpuCounters == null || (DateTime.UtcNow - lastGpuRefresh).TotalSeconds >= 15)
            {
                PerformanceCounter[]? old = gpuCounters;
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                string[] names = cat.GetInstanceNames()
                    .Where(n => n.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToArray();

                gpuCounters = names.Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, readOnly: true)).ToArray();
                foreach (PerformanceCounter c in gpuCounters)
                {
                    try { _ = c.NextValue(); } catch { }
                }
                if (old != null)
                {
                    foreach (PerformanceCounter c in old)
                    {
                        try { c.Dispose(); } catch { }
                    }
                }
                lastGpuRefresh = DateTime.UtcNow;
            }

            if (gpuCounters.Length == 0)
            {
                return null;
            }

            double sum = 0.0;
            for (int i = 0; i < gpuCounters.Length; i++)
            {
                try { sum += gpuCounters[i].NextValue(); } catch { }
            }

            return Math.Round(Math.Max(0.0, Math.Min(100.0, sum)), 1);
        }
        catch
        {
            gpuUnavailable = true;
            return null;
        }
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    public void Dispose()
    {
        if (gpuCounters != null)
        {
            for (int i = 0; i < gpuCounters.Length; i++)
            {
                try { gpuCounters[i].Dispose(); } catch { }
            }
            gpuCounters = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}

/// <summary>
/// Lightweight session-wide CPU/RAM/GPU tracker that records overall averages and a rolling 30-second window
/// so every handler session logs its hardware profile on exit or crash.
/// </summary>
public sealed class SessionMetricsTracker
{
    private readonly object sync = new object();
    private readonly SystemLoadSampler sampler = new SystemLoadSampler();
    private readonly Queue<(DateTime Utc, double Cpu, double Ram, double? Gpu)> recent = new Queue<(DateTime, double, double, double?)>();
    private bool active;
    private DateTime lastSampleUtc = DateTime.MinValue;
    private int totalSamples;
    private double totalCpu;
    private double totalRam;
    private int totalGpuSamples;
    private double totalGpu;
    private double lastCpu;
    private double lastRam;
    private double? lastGpu;

    public void Start()
    {
        lock (sync)
        {
            active = true;
            lastSampleUtc = DateTime.MinValue;
            totalSamples = 0;
            totalCpu = 0;
            totalRam = 0;
            totalGpuSamples = 0;
            totalGpu = 0;
            recent.Clear();
            sampler.ResetNoSleep();
        }
    }

    /// <summary>Samples at most once every <paramref name="intervalSeconds"/> seconds.</summary>
    public void Tick(double intervalSeconds = 2.0)
    {
        lock (sync)
        {
            if (!active)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (lastSampleUtc != DateTime.MinValue && (now - lastSampleUtc).TotalSeconds < intervalSeconds)
            {
                return;
            }

            var (cpu, ram, gpu) = sampler.Sample();
            RecordSampleLocked(now, cpu, ram, gpu);
        }
    }

    /// <summary>Returns the most recent CPU/RAM/GPU telemetry snapshot, or null before the first sample.</summary>
    public SessionTelemetry? GetLatestTelemetry()
    {
        lock (sync)
        {
            if (!active || totalSamples == 0)
            {
                return null;
            }

            return new SessionTelemetry
            {
                CpuPercent = (int)Math.Round(Math.Max(0, Math.Min(100, lastCpu))),
                RamPercent = (int)Math.Round(Math.Max(0, Math.Min(100, lastRam))),
                GpuPercent = lastGpu.HasValue ? (int?)Math.Round(Math.Max(0, Math.Min(100, lastGpu.Value))) : null,
            };
        }
    }

    internal void RecordSampleForTest(DateTime utc, double cpu, double ram, double? gpu)
    {
        lock (sync)
        {
            active = true;
            RecordSampleLocked(utc, cpu, ram, gpu);
        }
    }

    private void RecordSampleLocked(DateTime now, double cpu, double ram, double? gpu)
    {
        lastSampleUtc = now;
        lastCpu = cpu;
        lastRam = ram;
        lastGpu = gpu;
        totalSamples++;
        totalCpu += cpu;
        totalRam += ram;
        if (gpu.HasValue)
        {
            totalGpuSamples++;
            totalGpu += gpu.Value;
        }

        recent.Enqueue((now, cpu, ram, gpu));
        DateTime cutoff = now.AddSeconds(-30);
        while (recent.Count > 0 && recent.Peek().Utc < cutoff)
        {
            recent.Dequeue();
        }
    }

    /// <summary>Stops tracking and returns formatted log lines (session average + last 30s average).</summary>
    public List<string> StopAndFormatLines(DateTime? nowUtc = null)
    {
        lock (sync)
        {
            List<string> lines = new List<string>();
            if (!active)
            {
                return lines;
            }

            active = false;
            if (totalSamples == 0)
            {
                return lines;
            }

            DateTime now = nowUtc ?? DateTime.UtcNow;
            DateTime cutoff = now.AddSeconds(-30);
            var last30 = recent.Where(r => r.Utc >= cutoff).ToList();

            double avgCpu = Math.Round(totalCpu / totalSamples, 1);
            double avgRam = Math.Round(totalRam / totalSamples, 1);
            string avgGpuStr = totalGpuSamples > 0 ? $"{Math.Round(totalGpu / totalGpuSamples, 1):0.0}%" : "N/A";
            lines.Add($"[METRICS] Session average ({totalSamples} samples): CPU {avgCpu:0.0}% | RAM {avgRam:0.0}% | GPU {avgGpuStr}");

            if (last30.Count > 0)
            {
                double rCpu = Math.Round(last30.Average(x => x.Cpu), 1);
                double rRam = Math.Round(last30.Average(x => x.Ram), 1);
                var rGpuVals = last30.Where(x => x.Gpu.HasValue).Select(x => x.Gpu!.Value).ToList();
                string rGpuStr = rGpuVals.Count > 0 ? $"{Math.Round(rGpuVals.Average(), 1):0.0}%" : "N/A";
                lines.Add($"[METRICS] Last 30s before end/crash ({last30.Count} samples): CPU {rCpu:0.0}% | RAM {rRam:0.0}% | GPU {rGpuStr}");
            }

            recent.Clear();
            sampler.Dispose();
            return lines;
        }
    }
}
