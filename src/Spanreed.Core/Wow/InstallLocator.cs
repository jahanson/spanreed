using Microsoft.Win32;

namespace Spanreed.Core.Wow;

/// <summary>
/// Finds WoW installs the way WowUp does (Battle.net's product.db on every fixed drive),
/// with the registry InstallPath as a fallback (WeakAuras Companion's approach).
/// </summary>
public static class InstallLocator
{
    public static IReadOnlyList<WowInstall> Discover(IEnumerable<string>? extraRoots = null)
    {
        var found = new Dictionary<string, WowInstall>(StringComparer.OrdinalIgnoreCase);
        foreach (var dbPath in ProductDbCandidates())
        {
            try
            {
                foreach (var p in ProductDb.Parse(File.ReadAllBytes(dbPath)))
                {
                    if (!string.Equals(p.Family, "wow", StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.Location.Length == 0 || p.FolderName.Length == 0) continue;
                    var install = new WowInstall(Path.GetFullPath(p.Location), p.FolderName, p.Version);
                    if (Directory.Exists(install.FlavorPath)) found[install.FlavorPath] = install;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            {
                // A locked or unreadable product.db: fall through to the other sources.
            }
        }

        var roots = new List<string>(extraRoots ?? []);
        if (OperatingSystem.IsWindows() && RegistryRoot() is { } fromRegistry) roots.Add(fromRegistry);
        foreach (var root in roots)
        {
            foreach (var install in ScanRoot(root))
                found.TryAdd(install.FlavorPath, install);
        }

        return [.. found.Values.OrderByDescending(i => i.IsForever).ThenBy(i => i.Flavor, StringComparer.Ordinal)];
    }

    /// <summary>Lists the _flavor_ folders under a WoW root a person picked by hand. Version comes from .build.info when present.</summary>
    public static IEnumerable<WowInstall> ScanRoot(string root)
    {
        if (!Directory.Exists(root)) yield break;
        // People often pick the flavor folder itself.
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (name.Length > 2 && name[0] == '_' && name[^1] == '_')
        {
            root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!;
        }
        foreach (var dir in Directory.EnumerateDirectories(root, "_*_"))
        {
            var flavor = Path.GetFileName(dir);
            if (Directory.Exists(Path.Combine(dir, "Interface")) || Directory.Exists(Path.Combine(dir, "WTF")))
                yield return new WowInstall(root, flavor, "");
        }
    }

    private static IEnumerable<string> ProductDbCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (programData.Length > 0) seen.Add(Path.Combine(programData, "Battle.net", "Agent", "product.db"));
        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                // Only fixed drives: a dead network drive can stall for seconds.
                if (drive.DriveType == DriveType.Fixed)
                    seen.Add(Path.Combine(drive.RootDirectory.FullName, "ProgramData", "Battle.net", "Agent", "product.db"));
            }
        }
        return seen.Where(File.Exists);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? RegistryRoot()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft");
        if (key?.GetValue("InstallPath") is not string path || path.Length == 0) return null;
        // InstallPath points at a flavor folder (usually _retail_); its parent is the root.
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
    }
}
