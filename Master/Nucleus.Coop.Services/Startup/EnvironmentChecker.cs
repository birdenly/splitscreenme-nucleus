using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using Nucleus.Bridge.Contracts;
using Nucleus.Gaming;
using Nucleus.Gaming.Localization;

namespace Nucleus.Coop.Services.Startup;

/// <summary>
/// Environment health checks shown on first launch (install folder, write access, OneDrive Documents,
/// antivirus exclusions, and required VC++ / DirectX runtimes).
/// </summary>
public static class EnvironmentChecker
{
    private const string AntivirusFaqUrl = "https://www.splitscreen.me/docs/faq/#8--does-nucleus-co-op-have-any-malware";
    private const string InstallLocationFaqUrl = "https://www.splitscreen.me/docs/faq/#6--where-should-i-place-the-nucleus-co-op-folder";
    private const string VcRedistUrl = "https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist";
    private const string DirectXUrl = "https://www.microsoft.com/en-us/download/details.aspx?id=35";

    /// <summary>Runs all environment checks for <paramref name="installFolder"/>.</summary>
    public static List<EnvironmentCheck> RunAll(string installFolder)
    {
        return new List<EnvironmentCheck>
        {
            CheckInstallLocation(installFolder),
            CheckWriteAccess(installFolder),
            CheckOneDriveDocuments(),
            CheckAntivirusExclusion(installFolder),
            CheckVcRedist(),
            CheckDirectX(),
            CheckDeveloperMode(),
            CheckOverlaysAndHooks(),
        };
    }

    /// <summary>Runs the fast initial health checks (excluding antivirus and overlays) for session log diagnostics.</summary>
    internal static List<EnvironmentCheck> RunNonAntivirusChecks(string installFolder)
    {
        return new List<EnvironmentCheck>
        {
            CheckInstallLocation(installFolder),
            CheckWriteAccess(installFolder),
            CheckOneDriveDocuments(),
            CheckVcRedist(),
            CheckDirectX(),
            CheckDeveloperMode(),
        };
    }

    /// <summary>Checks whether <paramref name="installFolder"/> is in a protected or overly long path.</summary>
    public static EnvironmentCheck CheckInstallLocation(string installFolder)
    {
        if (IsBadInstallLocation(installFolder))
        {
            return new EnvironmentCheck
            {
                Id = "installLocation",
                Status = EnvironmentCheckStatus.Problem,
                Title = I18n.T("host.app.envChecks.installLocation.title"),
                Detail = I18n.T("host.app.envChecks.installLocation.problem", new { path = installFolder }),
                ActionUrl = InstallLocationFaqUrl,
                ActionLabel = I18n.T("host.app.envChecks.learnMore"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "installLocation",
            Status = EnvironmentCheckStatus.Ok,
            Title = I18n.T("host.app.envChecks.installLocation.title"),
            Detail = installFolder,
        };
    }

    /// <summary>Returns true if the install path is inside Program Files, Windows, OneDrive, User folders, or exceeds 90 chars.</summary>
    public static bool IsBadInstallLocation(string installFolder)
    {
        if (string.IsNullOrWhiteSpace(installFolder))
        {
            return true;
        }

        string normalized = installFolder.TrimEnd('\\', '/');
        if (normalized.Length > 90)
        {
            return true;
        }

        string[] badFragments =
        {
            @"\program files",
            @"\windows\",
            @"\onedrive",
            @"\desktop\",
            @"\documents\",
            @"\downloads\",
        };

        string lower = normalized.ToLowerInvariant() + "\\";
        foreach (string fragment in badFragments)
        {
            if (lower.Contains(fragment))
            {
                return true;
            }
        }

        return false;
    }

    private static EnvironmentCheck CheckWriteAccess(string installFolder)
    {
        try
        {
            string probe = Path.Combine(installFolder, ".nucleus-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return new EnvironmentCheck
            {
                Id = "writeAccess",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.writeAccess.title"),
                Detail = I18n.T("host.app.envChecks.writeAccess.ok"),
            };
        }
        catch
        {
            return new EnvironmentCheck
            {
                Id = "writeAccess",
                Status = EnvironmentCheckStatus.Problem,
                Title = I18n.T("host.app.envChecks.writeAccess.title"),
                Detail = I18n.T("host.app.envChecks.writeAccess.problem"),
            };
        }
    }

    /// <summary>Checks <c>HKCU\...\User Shell Folders\Personal</c> for OneDrive redirection.</summary>
    public static EnvironmentCheck CheckOneDriveDocuments()
    {
        string? rawPersonal = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            rawPersonal = key?.GetValue("Personal", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch
        {
            // Fall through to Globals.IsOneDriveEnabled.
        }

        bool isOneDrive = IsOneDriveDocumentsPath(rawPersonal) || Globals.IsOneDriveEnabled;
        if (isOneDrive)
        {
            return new EnvironmentCheck
            {
                Id = "oneDrive",
                Status = EnvironmentCheckStatus.Problem,
                Title = I18n.T("host.app.envChecks.oneDrive.title"),
                Detail = I18n.T("host.app.envChecks.oneDrive.problem"),
                ActionUrl = HubSite.DocUrl(HubSite.OneDriveHelpPage),
                ActionLabel = I18n.T("host.app.envChecks.learnMore"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "oneDrive",
            Status = EnvironmentCheckStatus.Ok,
            Title = I18n.T("host.app.envChecks.oneDrive.title"),
            Detail = I18n.T("host.app.envChecks.oneDrive.ok"),
        };
    }

    /// <summary>Returns true when the User Shell Folders <c>Personal</c> value points to OneDrive.</summary>
    public static bool IsOneDriveDocumentsPath(string? personalValue)
    {
        if (string.IsNullOrWhiteSpace(personalValue))
        {
            return false;
        }

        return personalValue!.IndexOf("OneDrive", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static EnvironmentCheck CheckAntivirusExclusion(string installFolder)
    {
        bool excluded = false;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT ExclusionPath FROM MSFT_MpPreference");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["ExclusionPath"] is string[] paths && IsPathExcluded(installFolder, paths))
                {
                    excluded = true;
                    break;
                }
            }
        }
        catch
        {
            // Non-Defender AV or restricted WMI access: fall back to warning.
        }

        if (excluded)
        {
            return new EnvironmentCheck
            {
                Id = "antivirus",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.antivirus.title"),
                Detail = I18n.T("host.app.envChecks.antivirus.ok"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "antivirus",
            Status = EnvironmentCheckStatus.Warning,
            Title = I18n.T("host.app.envChecks.antivirus.title"),
            Detail = I18n.T("host.app.envChecks.antivirus.warning"),
            ActionUrl = AntivirusFaqUrl,
            ActionLabel = I18n.T("host.app.envChecks.learnMore"),
        };
    }

    /// <summary>Returns true if <paramref name="folder"/> equals or is inside any excluded path.</summary>
    public static bool IsPathExcluded(string folder, IEnumerable<string>? exclusions)
    {
        if (string.IsNullOrWhiteSpace(folder) || exclusions == null)
        {
            return false;
        }

        string target = folder.TrimEnd('\\', '/') + "\\";
        foreach (string raw in exclusions)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string candidate = raw.TrimEnd('\\', '/') + "\\";
            if (target.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static EnvironmentCheck CheckVcRedist()
    {
        bool x86 = IsVcRuntimeInstalled(RegistryView.Registry32);
        bool x64 = IsVcRuntimeInstalled(RegistryView.Registry64);
        if (x86 && x64)
        {
            return new EnvironmentCheck
            {
                Id = "vcRedist",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.vcRedist.title"),
                Detail = I18n.T("host.app.envChecks.vcRedist.ok"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "vcRedist",
            Status = EnvironmentCheckStatus.Problem,
            Title = I18n.T("host.app.envChecks.vcRedist.title"),
            Detail = I18n.T("host.app.envChecks.vcRedist.problem"),
            ActionUrl = VcRedistUrl,
            ActionLabel = I18n.T("host.app.envChecks.download"),
        };
    }

    private static bool IsVcRuntimeInstalled(RegistryView view)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\" + (view == RegistryView.Registry64 ? "x64" : "x86"));
            object? installed = key?.GetValue("Installed");
            return installed is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    private static EnvironmentCheck CheckDirectX()
    {
        string sys = Environment.SystemDirectory;
        bool hasXInput = File.Exists(Path.Combine(sys, "xinput1_3.dll"));
        bool hasD3dx = File.Exists(Path.Combine(sys, "d3dx9_43.dll"));
        if (hasXInput && hasD3dx)
        {
            return new EnvironmentCheck
            {
                Id = "directX",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.directX.title"),
                Detail = I18n.T("host.app.envChecks.directX.ok"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "directX",
            Status = EnvironmentCheckStatus.Warning,
            Title = I18n.T("host.app.envChecks.directX.title"),
            Detail = I18n.T("host.app.envChecks.directX.warning"),
            ActionUrl = DirectXUrl,
            ActionLabel = I18n.T("host.app.envChecks.download"),
        };
    }

    /// <summary>Checks whether Windows Developer Mode is enabled so symlinks can be created without Admin UAC.</summary>
    public static EnvironmentCheck CheckDeveloperMode()
    {
        bool enabled = Nucleus.Gaming.Platform.Windows.Interop.Kernel32Interop.IsDeveloperModeEnabled();
        if (enabled)
        {
            return new EnvironmentCheck
            {
                Id = "devMode",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.devMode.title"),
                Detail = I18n.T("host.app.envChecks.devMode.ok"),
                InfoText = I18n.T("host.app.envChecks.devMode.info"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "devMode",
            Status = EnvironmentCheckStatus.Warning,
            Title = I18n.T("host.app.envChecks.devMode.title"),
            Detail = I18n.T("host.app.envChecks.devMode.warning"),
            InfoText = I18n.T("host.app.envChecks.devMode.info"),
            ActionCommand = "enableDeveloperMode",
            ActionLabel = I18n.T("host.app.envChecks.devMode.enable"),
        };
    }

    private static readonly (string ProcessName, string Label)[] KnownOverlayProcesses =
    {
        ("RTSS", "RivaTuner Statistics Server"),
        ("RTSSHooksLoader", "RivaTuner Statistics Server"),
        ("MSIAfterburner", "MSI Afterburner"),
        ("Overwolf", "Overwolf"),
        ("Medal", "Medal"),
        ("MedalEncoder", "Medal"),
        ("obs64", "OBS Studio"),
        ("obs32", "OBS Studio"),
        ("GameBar", "Xbox Game Bar"),
        ("GameBarFTServer", "Xbox Game Bar"),
        ("nvsphelper64", "NVIDIA Overlay"),
        ("NVIDIA Share", "NVIDIA Overlay"),
    };

    /// <summary>Detects running overlay/hook applications that commonly conflict with DirectX and Nucleus hooks.</summary>
    public static EnvironmentCheck CheckOverlaysAndHooks()
    {
        List<string> detected = DetectRunningOverlays();
        if (detected.Count == 0)
        {
            return new EnvironmentCheck
            {
                Id = "overlays",
                Status = EnvironmentCheckStatus.Ok,
                Title = I18n.T("host.app.envChecks.overlays.title"),
                Detail = I18n.T("host.app.envChecks.overlays.ok"),
            };
        }

        return new EnvironmentCheck
        {
            Id = "overlays",
            Status = EnvironmentCheckStatus.Warning,
            Title = I18n.T("host.app.envChecks.overlays.title"),
            Detail = I18n.T("host.app.envChecks.overlays.warning", new { apps = string.Join(", ", detected) }),
        };
    }

    internal static List<string> DetectRunningOverlays()
    {
        HashSet<string> found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (Process proc in Process.GetProcesses())
            {
                try
                {
                    string name = proc.ProcessName;
                    foreach ((string processName, string label) in KnownOverlayProcesses)
                    {
                        if (string.Equals(name, processName, StringComparison.OrdinalIgnoreCase))
                        {
                            found.Add(label);
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
        }

        return found.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
