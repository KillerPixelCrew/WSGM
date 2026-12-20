using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WSGM.Install;

/// <summary>RTSS's global injection policy, shared by setup and the resident performance owner.</summary>
public static partial class RtssProfileSettings
{
    private static readonly string[] Keys = ["ReflexSleep", "ReflexSetLatencyMarker"];

    /// <summary>Creates missing Reflex settings and disables both injection paths before RTSS starts.</summary>
    /// <param name="profile">The Global profile path inside the verified RTSS installation.</param>
    /// <returns>The names of settings that were created or changed.</returns>
    /// <remarks>
    ///     RTSS uses Windows profile-file semantics. These APIs preserve other sections and the file's
    ///     existing ANSI/Unicode format, and create a fresh Global file when RTSS has never run.
    /// </remarks>
    /// <exception cref="IOException">A profile setting did not retain the disabled value.</exception>
    /// <exception cref="Win32Exception">Windows refused a profile write.</exception>
    public static IReadOnlyList<string> DisableReflexInjection(string profile)
    {
        var changed = new List<string>();
        foreach (var key in Keys)
        {
            if (Ensure(profile, "Framerate", key, "0"))
            {
                changed.Add(key);
            }
        }

        return changed;
    }

    /// <summary>Keeps RTSS on Microsoft Detours hooking in one profile.</summary>
    /// <param name="profile">A profile path inside the verified RTSS installation: Global or an application's.</param>
    /// <returns>Whether the setting was created or changed.</returns>
    /// <remarks>
    ///     RTSS's own hooking route gets players banned in some online games, so WSGM keeps
    ///     <c>UseDetours=1</c> in every profile it writes. The setting is per profile, and RTSS's profile API
    ///     saves every key it does not have with RTSS's defaults: a frame limit written through
    ///     <c>SaveProfile</c> for one game wrote <c>UseDetours=0</c> into that game's profile and overrode the
    ///     global setting (2026-12-20).
    /// </remarks>
    /// <exception cref="IOException">The profile did not retain the setting.</exception>
    /// <exception cref="Win32Exception">Windows refused the profile write.</exception>
    public static bool EnforceDetours(string profile)
    {
        return Ensure(profile, "Hooking", "UseDetours", "1");
    }

    private static bool Ensure(string profile, string section, string key, string value)
    {
        profile = Path.GetFullPath(profile);
        if (Read(profile, section, key) == value)
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
        var attributes = File.Exists(profile) ? File.GetAttributes(profile) : FileAttributes.Normal;
        var readOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        if (readOnly)
        {
            File.SetAttributes(profile, attributes & ~FileAttributes.ReadOnly);
        }

        try
        {
            if (!WritePrivateProfileString(section, key, value, profile))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(),
                    $"RTSS {key} could not be set to {value} in {profile}.");
            }

            if (Read(profile, section, key) != value)
            {
                throw new IOException($"RTSS {key} did not retain the value {value} in {profile}.");
            }

            return true;
        }
        finally
        {
            if (readOnly && File.Exists(profile))
            {
                File.SetAttributes(profile, File.GetAttributes(profile) | FileAttributes.ReadOnly);
            }
        }
    }

    private static string Read(string profile, string section, string key)
    {
        var value = new StringBuilder(capacity: 32);
        _ = GetPrivateProfileString(section, key, string.Empty, value, value.Capacity, profile);
        return value.ToString().Trim();
    }

    [DllImport("kernel32.dll", EntryPoint = "GetPrivateProfileStringW", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileString(string section, string key, string defaultValue,
        StringBuilder value, int size, string profile);

    [LibraryImport("kernel32.dll", EntryPoint = "WritePrivateProfileStringW", StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WritePrivateProfileString(string section, string key, string value, string profile);
}
