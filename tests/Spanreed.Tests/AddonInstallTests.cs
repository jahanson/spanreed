using Spanreed.Core.Updates;
using Spanreed.Core.Wow;

internal static class AddonInstallTests
{
    public static void Run(string temp, Action<string, bool> check)
    {
        var root = Path.Combine(temp, "addon-install");
        var source = Path.Combine(root, "source");
        var current = new WowInstall(Path.Combine(root, "installed"), "_forever_", "1.60.1.12");
        var first = new WowInstall(Path.Combine(root, "first"), "_forever_", "1.60.1.12");
        Dictionary<string, long> oldAck = new() { ["account"] = 2 };
        Dictionary<string, long> newAck = new() { ["account"] = 8 };
        Dictionary<string, long> newCatalog = new() { ["account"] = 4 };
        var target = Path.Combine(current.AddOnsPath, AddonFiles.AddonName);
        var link = Path.Combine(current.AddOnsPath, AddonFiles.LinkName);

        WriteSource("1.0.0");
        AddonFiles.Install(current, source, oldAck);
        File.WriteAllText(Path.Combine(target, "personal.txt"), "keep");
        var oldFiles = Snapshot(current.AddOnsPath);
        WriteSource("1.0.1");
        var added = Path.Combine(source, "New", "Nested");
        Directory.CreateDirectory(added);
        File.WriteAllText(Path.Combine(added, "New.lua"), "new");
        if (OperatingSystem.IsWindows())
        {
            var lockedPath = Path.Combine(link, "Link.lua");
            using var locked = File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            check("addon install: a locked acknowledgement file is identified for retry",
                Error(current)?.Contains(lockedPath, StringComparison.Ordinal) == true);
            check("addon install: a late failure restores every addon and link file, including old acknowledgements",
                oldFiles.SequenceEqual(Snapshot(current.AddOnsPath)) && !Directory.Exists(Path.Combine(target, "New"))
                && AddonUpdater.NeedsUpdate(current, SemVersion.Parse("1.0.1")));
        }
        AddonFiles.Install(current, source, newAck, newCatalog);
        var generated = File.ReadAllText(Path.Combine(link, "Link.lua"));
        check("addon install: retry publishes nested files, version and both acknowledgements together",
            AddonFiles.GetStatus(current).Version == "1.0.1"
            && File.ReadAllText(Path.Combine(target, "Modules", "Core.lua")) == "1.0.1"
            && File.ReadAllText(Path.Combine(target, "New", "Nested", "New.lua")) == "new"
            && File.ReadAllText(Path.Combine(target, "personal.txt")) == "keep"
            && generated.Contains("[\"account\"] = 8", StringComparison.Ordinal) && generated.Contains("[\"account\"] = 4", StringComparison.Ordinal));

        // A directory where the link data file belongs blocks the last write on every platform.
        var obstacle = Path.Combine(first.AddOnsPath, AddonFiles.LinkName, "Link.lua");
        Directory.CreateDirectory(obstacle);
        var firstFiles = Snapshot(first.AddOnsPath);
        check("addon install: a failed first install leaves the original game folders intact",
            Error(first) is not null && !Directory.Exists(Path.Combine(first.AddOnsPath, AddonFiles.AddonName))
            && Directory.Exists(obstacle) && Snapshot(first.AddOnsPath).SequenceEqual(firstFiles));
        Directory.Delete(obstacle);
        AddonFiles.Install(first, source, newAck, newCatalog);
        check("addon install: fresh install retries after the write obstruction is removed",
            AddonFiles.GetStatus(first) is { Version: "1.0.1", LinkPresent: true });

        // A game folder may contain an addon manager's directory link. Never copy through it.
        var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
        var redirect = Path.Combine(target, "Redirect");
        bool linked;
        try { Directory.CreateSymbolicLink(redirect, elsewhere.FullName); linked = true; }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { linked = false; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314) { linked = false; }
        if (linked)
        {
            Directory.CreateDirectory(Path.Combine(source, "Redirect"));
            File.WriteAllText(Path.Combine(source, "Redirect", "Untouched.lua"), "new data");
            check("addon install: a nested directory link cannot redirect a file outside the managed addon",
                Error(current) is not null && !File.Exists(Path.Combine(elsewhere.FullName, "Untouched.lua"))
                && new DirectoryInfo(redirect).LinkTarget is not null);
            Directory.Delete(redirect);
        }

        void WriteSource(string version)
        {
            Directory.CreateDirectory(Path.Combine(source, "Modules"));
            File.WriteAllText(Path.Combine(source, "Spanreed.toc"), $"## Interface: 1\n## Version: {version}\nSpanreed.lua\nModules\\Core.lua\n");
            File.WriteAllText(Path.Combine(source, "Spanreed.lua"), version);
            File.WriteAllText(Path.Combine(source, "Modules", "Core.lua"), version);
        }

        string? Error(WowInstall install)
        {
            try { AddonFiles.Install(install, source, newAck, newCatalog); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
            return null;
        }
    }

    private static IEnumerable<(string Name, string Contents)> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => (Path.GetRelativePath(root, path), Convert.ToBase64String(File.ReadAllBytes(path)))).ToArray();
}
