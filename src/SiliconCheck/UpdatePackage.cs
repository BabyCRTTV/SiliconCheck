using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SiliconCheck;

[DataContract]
internal sealed class UpdateJob
{
    [DataMember] public string Target { get; set; } = "";
    [DataMember] public string CurrentVersion { get; set; } = "";
    [DataMember] public string NewVersion { get; set; } = "";
    [DataMember] public string AssetName { get; set; } = "";
    [DataMember] public string Digest { get; set; } = "";
    [DataMember] public long Size { get; set; }
    [DataMember] public int ParentId { get; set; }
    [DataMember] public long ParentStartedUtc { get; set; }
    [DataMember] public bool Demo { get; set; }

    public void Save(string folder)
    {
        using var file = new FileStream(Path.Combine(folder, "job.json"), FileMode.CreateNew);
        new DataContractJsonSerializer(typeof(UpdateJob)).WriteObject(file, this);
    }

    public static UpdateJob Load(string folder)
    {
        using var file = File.OpenRead(Path.Combine(folder, "job.json"));
        return (UpdateJob?)new DataContractJsonSerializer(typeof(UpdateJob)).ReadObject(file)
            ?? throw new InvalidDataException("The update instructions are missing.");
    }
}

internal static class UpdatePackage
{
    public const string Setup = "SiliconCheck-Setup.exe";
    public const string App = "SiliconCheck.exe";
    public const string Runner = "SiliconCheck.Updater.exe";
    public const string Manifest = "SiliconCheck.files";
    public const string Uninstall = "Uninstall.exe";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SiliconCheck";
    public const long Limit = 128L * 1024 * 1024;

    public static string WorkRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SiliconCheck", "Updates");

    public static string NormalizeDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        return full.Length == Path.GetPathRoot(full)!.Length ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool SameDirectory(string first, string second) =>
        string.Equals(NormalizeDirectory(first), NormalizeDirectory(second), StringComparison.OrdinalIgnoreCase);

    #if NET8_0_OR_GREATER
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    #endif
    public static bool IsInstalled(string folder)
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") is string path && path.Length > 0 &&
            SameDirectory(path, folder) && File.Exists(Path.Combine(folder, Uninstall));
    }

    public static string AssetName(string executable, bool installed) =>
        installed ? Setup : "SiliconCheck-Windows-" + Architecture(executable) + "-Portable.zip";

    private static string Architecture(string executable)
    {
        using var file = File.OpenRead(executable);
        using var reader = new BinaryReader(file);
        if (reader.ReadUInt16() != 0x5A4D || file.Length < 64) throw new InvalidDataException("Invalid Windows executable.");
        file.Position = 0x3C;
        int header = reader.ReadInt32();
        if (header < 64 || header > file.Length - 6) throw new InvalidDataException("Invalid Windows executable header.");
        file.Position = header;
        if (reader.ReadUInt32() != 0x4550) throw new InvalidDataException("Invalid Windows executable signature.");
        return reader.ReadUInt16() switch
        {
            0x014c => "x86",
            0x8664 => "x64",
            0xaa64 => "arm64",
            _ => throw new InvalidDataException("This Windows architecture has no portable update.")
        };
    }

    public static Version ReadVersion(string executable)
    {
        var info = AssemblyName.GetAssemblyName(executable);
        if (info.Name != "SiliconCheck" || info.Version == null)
            throw new InvalidDataException("The update does not contain a SiliconCheck executable.");
        return new Version(info.Version.Major, info.Version.Minor, info.Version.Build);
    }

    public static bool ValidDigest(string? digest) =>
        digest != null && Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z", RegexOptions.CultureInvariant);

    public static void Verify(Stream file, long length, string? digest)
    {
        if (length <= 0 || length > Limit || file.Length != length || !ValidDigest(digest))
            throw new InvalidDataException("The update package size or checksum metadata is invalid.");
        using var sha = SHA256.Create();
        string actual = "sha256:" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        if (!actual.Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update package did not match its GitHub SHA-256 checksum.");
        file.Position = 0;
    }

    public static string MutexName(string folder)
    {
        using var sha = SHA256.Create();
        return @"Local\SiliconCheck.Update." + BitConverter.ToString(sha.ComputeHash(
            Encoding.UTF8.GetBytes(NormalizeDirectory(folder).ToUpperInvariant()))).Replace("-", "");
    }

    public static void ExtractZip(Stream file, string destination)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long unpacked = 0;
        foreach (var entry in zip.Entries)
        {
            ValidateName(entry.FullName, installed: false);
            if (entry.Length > Limit - unpacked || names.Count >= 256 || !names.Add(entry.FullName))
                throw new InvalidDataException("The portable update contains duplicate files or exceeds the size limit.");
            unpacked += entry.Length;
            string target = LocalPath(destination, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
    }

    public static void Apply(string destination, string payload, bool installed, Version version, Action register)
    {
        var previous = ReadFiles(destination, installed, requireContents: false);
        var next = ReadFiles(payload, installed, requireContents: true);
        if (ReadVersion(Path.Combine(payload, App)) != version)
            throw new InvalidDataException("The downloaded build has a different version than the GitHub release.");
        if (!installed && Architecture(Path.Combine(destination, App)) != Architecture(Path.Combine(payload, App)))
            throw new InvalidDataException("The portable update targets a different Windows architecture.");

        string work = Path.Combine(destination, ".siliconcheck-update-" + Guid.NewGuid().ToString("N"));
        string incoming = Path.Combine(work, "incoming");
        string backup = Path.Combine(work, "backup");
        var saved = new List<string>();
        var placed = new List<string>();
        bool cleanup = true;
        try
        {
            // Prepare the new files on the destination volume before touching the running installation.
            foreach (string name in next)
            {
                string target = CheckedPath(destination, name);
                if (File.Exists(target) && !previous.Contains(name))
                    throw new IOException("An unrelated file already exists at " + name + ".");
                string temp = LocalPath(incoming, name);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                File.Copy(LocalPath(payload, name), temp);
            }

            foreach (string name in previous.Union(next, StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name.Equals(App, StringComparison.OrdinalIgnoreCase)))
            {
                string target = CheckedPath(destination, name);
                if (File.Exists(target))
                {
                    string copy = LocalPath(backup, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Move(target, copy);
                    saved.Add(name);
                }
                if (!next.Contains(name)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(LocalPath(incoming, name), target);
                placed.Add(name);
            }

            register();
        }
        catch (Exception original)
        {
            try
            {
                foreach (string name in placed.AsEnumerable().Reverse())
                    File.Delete(LocalPath(destination, name));
                foreach (string name in saved.AsEnumerable().Reverse())
                    File.Move(LocalPath(backup, name), LocalPath(destination, name));
            }
            catch (Exception rollback)
            {
                cleanup = false;
                throw new IOException("The update could not restore every file. Backups are in " + backup + ".",
                    new AggregateException(original, rollback));
            }
            throw;
        }
        finally
        {
            if (cleanup) DeleteWork(work);
        }
    }

    public static void DeleteWork(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static HashSet<string> ReadFiles(string folder, bool installed, bool requireContents)
    {
        var contents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Manifest };
        foreach (string name in File.ReadLines(CheckedPath(folder, Manifest)))
        {
            ValidateName(name, installed: false);
            if (contents.Count >= 256 || !contents.Add(name))
                throw new InvalidDataException("The installation file list contains duplicate or excessive entries.");
        }

        if (!contents.Contains(App) || !contents.Contains(Runner))
            throw new InvalidDataException("The installation file list is incomplete.");
        if (installed) contents.Add(Uninstall);
        foreach (string name in contents)
            if (requireContents && !File.Exists(CheckedPath(folder, name)))
                throw new InvalidDataException("A file is missing from the installation: " + name);
        return contents;
    }

    private static void ValidateName(string name, bool installed)
    {
        bool flat = Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,120}\z", RegexOptions.CultureInvariant);
        bool license = Regex.IsMatch(name, @"\Alicenses/[A-Za-z0-9][A-Za-z0-9._-]{0,100}\.txt\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        bool reserved = Regex.IsMatch(name.Split('/').Last(), @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        bool applicationFile = name.Equals(App, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(Runner, StringComparison.OrdinalIgnoreCase) || name.Equals(App + ".config", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(Manifest, StringComparison.OrdinalIgnoreCase) || name.Equals("ThirdPartyNotices.txt", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || (installed && name.Equals(Uninstall, StringComparison.OrdinalIgnoreCase));
        if (reserved || !(license || (flat && applicationFile)))
            throw new InvalidDataException("The update contains an unexpected file.");
    }

    private static string LocalPath(string folder, string name) =>
        Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));

    private static string CheckedPath(string folder, string name)
    {
        ValidateName(name, installed: true);
        string path = LocalPath(folder, name);
        if ((name.IndexOf('/') >= 0 && IsLink(Path.GetDirectoryName(path)!)) || IsLink(path))
            throw new IOException("The update cannot replace files redirected to another folder.");
        return path;
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
