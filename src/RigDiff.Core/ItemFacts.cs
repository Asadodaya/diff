using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// What Windows itself records about an app, Store package or driver: its name, maker and own description.
/// Shown in "All the details" for anything Diff flags (founder, Dec 15, 2026). Read-only; only what Windows has.
/// No file paths or user names are kept (they can contain the person's name).
/// </summary>
/// <param name="Source">Where it was read, in plain words ("the package's own manifest").</param>
public sealed record ItemFacts(string? DisplayName, string? Publisher, string? Description, string? Plugs, string? Source);

/// <summary>Why Windows couldn't install something, from its own records.</summary>
public sealed record InstallError(DateTime When, string Code, string Text);

public static partial class ItemFactsReader
{
    private const string AppxLog = "Microsoft-Windows-AppXDeploymentServer/Operational";
    private static string WindowsApps => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");

    /// <summary>A Store package: its manifest (installed, or the copy Windows staged for a failed install).</summary>
    public static ItemFacts? StorePackage(string package, string? version)
    {
        foreach (string folder in PackageFolders(package, version))
        {
            string manifest = Path.Combine(folder, "AppxManifest.xml");
            try
            {
                if (!File.Exists(manifest)) continue;
                var xml = new XmlDocument { XmlResolver = null };
                using (var reader = XmlReader.Create(manifest, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    xml.Load(reader);
                string? Text(string local) => xml.GetElementsByTagName(local).Cast<XmlNode>().FirstOrDefault()?.InnerText;
                string? Attr(string element, string name) => xml.GetElementsByTagName(element).Cast<XmlElement>()
                    .Select(e => e.GetAttribute(name)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                string? display = Clean(Text("DisplayName"));
                string? description = Clean(Attr("uap:VisualElements", "Description"));
                string? plugs = xml.GetElementsByTagName("uap3:AppExtension").Cast<XmlElement>().Select(e => e.GetAttribute("Name"))
                    .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                return new ItemFacts(display, Clean(Text("PublisherDisplayName")), description == display ? null : description, plugs, "the package's own manifest");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException) { }
        }
        return null;
    }

    /// <summary>The installed package's folder (from the person's package list), else the one a failed install named.</summary>
    private static IEnumerable<string> PackageFolders(string package, string? version)
    {
        const string repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        using (var key = Registry.CurrentUser.OpenSubKey(repo))
            foreach (string full in key?.GetSubKeyNames().Where(n => n.StartsWith(package + "_", StringComparison.OrdinalIgnoreCase)) ?? [])
                if (key!.OpenSubKey(full)?.GetValue("PackageRootFolder") is string root) yield return root;
        if (LastInstallError(package) is { FullName: string fullName }) yield return Path.Combine(WindowsApps, fullName);
        if (version is not null)
            foreach (string publisher in new[] { "cw5n1h2txyewy", "8wekyb3d8bbwe" }) // Windows', Microsoft's
                yield return Path.Combine(WindowsApps, $"{package}_{version}_neutral__{publisher}");
    }

    /// <summary>The latest reason Windows gave for not installing this Store package (its error code and text).</summary>
    public static InstallError? InstallErrorFor(string package) => LastInstallError(package)?.Error;

    private static readonly Dictionary<string, (InstallError? Error, string? FullName)?> ErrorCache = new(StringComparer.OrdinalIgnoreCase);

    private static (InstallError? Error, string? FullName)? LastInstallError(string package)
    {
        if (ErrorCache.TryGetValue(package, out var cached)) return cached;
        (InstallError?, string?)? found = null;
        try
        {
            // Event 404: "AppX Deployment operation failed for package X with error 0x... The specific error text ...".
            var query = new EventLogQuery(AppxLog, PathType.LogName, "*[System[(EventID=404)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 500 && reader.ReadEvent() is { } record; i++)
                using (record)
                {
                    string message = record.FormatDescription() ?? "";
                    var m = Failed().Match(message);
                    if (!m.Success || !m.Groups[1].Value.StartsWith(package + "_", StringComparison.OrdinalIgnoreCase)) continue;
                    string text = m.Groups[3].Value.Trim();
                    text = Privacy.Scrub(text.Replace(m.Groups[1].Value, package)); // the name is enough; no user names
                    found = (new InstallError(record.TimeCreated ?? DateTime.Now, m.Groups[2].Value, text), m.Groups[1].Value);
                    break;
                }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { }
        ErrorCache[package] = found;
        return found;
    }

    /// <summary>A desktop app: its entry in Windows' list of installed programs, and the program file's own description.</summary>
    public static ItemFacts? DesktopApp(string name)
    {
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, view) in new[] { (Registry.CurrentUser, RegistryView.Default), (Registry.LocalMachine, RegistryView.Registry64), (Registry.LocalMachine, RegistryView.Registry32) })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view).OpenSubKey(uninstall);
                foreach (string sub in root?.GetSubKeyNames() ?? [])
                {
                    using var k = root!.OpenSubKey(sub);
                    if (k?.GetValue("DisplayName") is not string display || !display.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                    string? description = null;
                    if (k.GetValue("DisplayIcon") is string icon)
                    {
                        string exe = icon.Split(',')[0].Trim('"');
                        try
                        {
                            if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe))
                                description = Clean(FileVersionInfo.GetVersionInfo(exe).FileDescription);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                    return new ItemFacts(Clean(display), Clean(k.GetValue("Publisher") as string),
                        description is not null && !display.StartsWith(description, StringComparison.OrdinalIgnoreCase) ? description : null,
                        null, "Windows' list of installed programs");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return null;
    }

    /// <summary>A driver: the kind of device it runs (Windows' device class) and its maker.</summary>
    public static ItemFacts? Driver(string deviceName)
    {
        // Each driver Windows installed is listed under its device class, with its description and maker.
        const string classes = @"SYSTEM\CurrentControlSet\Control\Class";
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(classes);
            foreach (string guid in root?.GetSubKeyNames() ?? [])
            {
                using var cls = root!.OpenSubKey(guid);
                if (cls is null) continue;
                foreach (string sub in cls.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !char.IsDigit(sub[0])) continue;
                    try
                    {
                        using var d = cls.OpenSubKey(sub);
                        if (d?.GetValue("DriverDesc") is not string desc || !desc.Equals(deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                        return new ItemFacts(deviceName, Clean(d.GetValue("ProviderName") as string),
                            DeviceKind(cls.GetValue("Class") as string), null, "Windows' list of installed drivers");
                    }
                    catch (System.Security.SecurityException) { }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>Windows' device classes in plain words.</summary>
    public static string? DeviceKind(string? cls) => cls?.ToUpperInvariant() switch
    {
        "DISPLAY" => "Runs your graphics card: everything you see on screen, including games.",
        "MEDIA" => "Runs a sound device: speakers, headphones or the sound over your monitor's cable.",
        "AUDIOENDPOINT" => "A sound output or input that Windows lists in its sound settings.",
        "NET" => "Runs a network adapter: your wired or wireless connection to the internet.",
        "USB" => "Runs USB ports or a USB controller.",
        "HIDCLASS" or "KEYBOARD" or "MOUSE" => "Runs an input device: keyboard, mouse, controller or similar.",
        "BLUETOOTH" => "Runs Bluetooth.",
        "SYSTEM" => "Runs a part of the motherboard or of Windows' own device handling.",
        "DISKDRIVE" or "SCSIADAPTER" or "HDC" => "Runs a drive or the controller your drives connect to.",
        "MONITOR" => "Tells Windows what your monitor can do (resolutions, refresh rates).",
        "FIRMWARE" => "Updates the firmware inside a device or the motherboard.",
        "SOFTWARECOMPONENT" => "A helper part of another driver (often a maker's background service or control panel).",
        null => null,
        _ => null,
    };

    private static string? Clean(string? s)
    {
        s = s?.Trim();
        return string.IsNullOrEmpty(s) || s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) || s.StartsWith('@') ? null : s;
    }

    [GeneratedRegex(@"failed for package (\S+) with error (0x[0-9A-Fa-f]{8})\. The specific error text for this failure is: (.+)", RegexOptions.Singleline)]
    private static partial Regex Failed();
}
