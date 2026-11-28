using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Nucleus.Gaming;

namespace Nucleus.Coop.Services.Profiles;

/// <summary>
/// Creates desktop shortcuts (.lnk) that start a handler (optionally with a saved profile or CLI preset) through the
/// Nucleus CLI: <c>NucleusCoop.exe --game "&lt;GUID&gt;" [--profile &lt;id&gt; | --preset &lt;name&gt;]</c>.
/// </summary>
public static class ProfileShortcut
{
    /// <summary>Formats the CLI arguments used by desktop shortcuts and 3rd-party launchers.</summary>
    public static string BuildArguments(string gameGuid, int profileId = 0, string? preset = null)
    {
        string args = $"--game \"{gameGuid}\"";

        if (profileId > 0)
        {
            args += $" --profile {profileId}";
        }
        else if (!string.IsNullOrWhiteSpace(preset))
        {
            args += $" --preset \"{preset!.Trim()}\"";
        }

        return args;
    }

    /// <summary>
    /// Creates a desktop shortcut (.lnk) for the given game and optional profile or preset.
    /// </summary>
    /// <param name="gameGuid">Handler/game GUID.</param>
    /// <param name="gameName">Game display name used for the shortcut file name.</param>
    /// <param name="profileId">Profile number, 0 when creating a preset or game-only shortcut.</param>
    /// <param name="profileTitle">Profile title used in the shortcut file name.</param>
    /// <param name="preset">Optional CLI preset name when <paramref name="profileId"/> is 0.</param>
    /// <param name="iconPath">Game executable (or any icon source) used for the shortcut icon.</param>
    /// <param name="description">Optional shortcut description.</param>
    /// <returns>The created shortcut path.</returns>
    public static string CreateDesktopShortcut(
        string gameGuid,
        string gameName,
        int profileId,
        string? profileTitle,
        string? preset,
        string? iconPath,
        string? description = null)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string exePath = Path.Combine(InstallPaths.Root, "NucleusCoop.exe");

        string label = !string.IsNullOrWhiteSpace(profileTitle)
            ? profileTitle!.Trim()
            : profileId > 0
                ? $"Profile {profileId}"
                : !string.IsNullOrWhiteSpace(preset)
                    ? preset!.Trim()
                    : "";

        string gameLabel = string.IsNullOrWhiteSpace(gameName) ? "Game" : gameName;
        string shortcutName = Sanitize(string.IsNullOrEmpty(label)
            ? $"Nucleus Co-op - {gameLabel}"
            : $"Nucleus Co-op - {label} - {gameLabel}");
        string shortcutPath = Path.Combine(desktop, shortcutName + ".lnk");

        string args = BuildArguments(gameGuid, profileId, preset);
        string resolvedIcon = (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath) && iconPath!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? iconPath
            : exePath) + ",0";

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            throw new InvalidOperationException("WScript.Shell COM object is unavailable.");
        }

        object shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Could not create WScript.Shell instance.");

        try
        {
            object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath })
                ?? throw new InvalidOperationException("CreateShortcut returned null.");
            Type scType = shortcut.GetType();

            Set(scType, shortcut, "TargetPath", exePath);
            Set(scType, shortcut, "Arguments", args);
            Set(scType, shortcut, "WorkingDirectory", InstallPaths.Root);
            Set(scType, shortcut, "Description", string.IsNullOrWhiteSpace(description) ? $"Start {gameLabel} with Nucleus Co-op" : description!);
            Set(scType, shortcut, "IconLocation", resolvedIcon);

            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }

        return shortcutPath;
    }

    private static void Set(Type type, object target, string property, object value) =>
        type.InvokeMember(property, BindingFlags.SetProperty, null, target, new object[] { value });

    private static string Sanitize(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }
}
