using System.Diagnostics;
using Spanreed.Core.Lua;
using Spanreed.Core.Wow;

internal static class AddonInstallTests
{
    public static void Run(string temp, Action<string, bool> check)
    {
        var root = Path.Combine(temp, "addon-install");
        var source = Path.Combine(root, "source");
        var current = new WowInstall(Path.Combine(root, "installed"), "_forever_", "1.60.1.12");
        var first = new WowInstall(Path.Combine(root, "first"), "_forever_", "1.60.1.12");
        Dictionary<string, long> newAck = new() { ["account"] = 8 };
        Dictionary<string, long> newCatalog = new() { ["account"] = 4 };
        var target = Path.Combine(current.AddOnsPath, AddonFiles.AddonName);
        var link = Path.Combine(current.AddOnsPath, AddonFiles.LinkName);

        // Model an existing release independently of today's installer and generated link format.
        WriteSource(target, "1.0.0");
        Directory.CreateDirectory(link);
        File.WriteAllText(Path.Combine(link, "Spanreed_Link.toc"), "## Interface: 15999\nLink.lua\n");
        File.WriteAllText(Path.Combine(link, "Link.lua"), "SpanreedLink = { ack = { account = 2 }, catalog = { account = 1 } }\n");
        File.WriteAllText(Path.Combine(target, "personal.txt"), "keep");
        var previousVersion = AddonFiles.GetStatus(current).Version;
        var oldFiles = Snapshot(current.AddOnsPath);
        WriteSource(source, "1.0.1");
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
                oldFiles.SequenceEqual(Snapshot(current.AddOnsPath)));
        }
        else Console.WriteLine("SKIP addon install: the locked acknowledgement rollback case requires Windows file sharing.");
        AddonFiles.Install(current, source, newAck, newCatalog);
        check("addon status: follows the installed addon version across an upgrade",
            previousVersion == "1.0.0" && AddonFiles.GetStatus(current).Version == "1.0.1");
        check("addon install: retry publishes nested files, version and both acknowledgements together",
            HasRelease(current) && File.ReadAllText(Path.Combine(target, "personal.txt")) == "keep");

        // A directory where the link data file belongs blocks the last write on every platform.
        var obstacle = Path.Combine(first.AddOnsPath, AddonFiles.LinkName, "Link.lua");
        Directory.CreateDirectory(obstacle);
        File.WriteAllText(Path.Combine(first.AddOnsPath, "personal.txt"), "keep this game file");
        var firstFiles = Snapshot(first.AddOnsPath);
        check("addon install: a failed first install leaves the original game folders intact",
            Error(first)?.Contains(obstacle, StringComparison.Ordinal) == true && Snapshot(first.AddOnsPath).SequenceEqual(firstFiles));
        Directory.Delete(obstacle);
        AddonFiles.Install(first, source, newAck, newCatalog);
        check("addon install: fresh install retries after the write obstruction is removed", HasRelease(first));

        // A game folder may contain an addon manager's directory link. Never copy through it.
        var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
        var redirect = Path.Combine(target, "Redirect");
        if (OperatingSystem.IsWindows())
        {
            // A junction works on Windows without elevation or Developer Mode. Both operands are
            // fixed fixture-relative paths; the user's temp directory is only the working directory.
            var relative = Path.GetRelativePath(target, elsewhere.FullName);
            var start = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J Redirect {relative}")
            { UseShellExecute = false, WorkingDirectory = target, CreateNoWindow = true };
            using var command = Process.Start(start)!;
            command.WaitForExit();
            if (command.ExitCode != 0) throw new IOException("Couldn't create the test directory junction.");
        }
        else Directory.CreateSymbolicLink(redirect, elsewhere.FullName);
        // Both directories already exist. This checks the transaction's root before staging any files.
        check("addon install: the AddOns root may be an ordinary directory", AllowsRoot(elsewhere.FullName));
        check("addon install: the AddOns root cannot be a directory link", !AllowsRoot(redirect));
        Directory.CreateDirectory(Path.Combine(source, "Redirect"));
        File.WriteAllText(Path.Combine(source, "Redirect", "Untouched.lua"), "new data");
        var outsideFile = Path.Combine(elsewhere.FullName, "Untouched.lua");
        File.WriteAllText(outsideFile, "original external data");
        check("addon install: a nested directory link cannot redirect a file outside the managed addon",
            Error(current)?.Contains(redirect, StringComparison.Ordinal) == true && File.ReadAllText(outsideFile) == "original external data"
            && new DirectoryInfo(redirect).ResolveLinkTarget(returnFinalTarget: true)?.FullName == elsewhere.FullName);
        Directory.Delete(redirect);

        static bool AllowsRoot(string directory)
        {
            try
            {
                using var transaction = new AddonInstallTransaction(directory);
                transaction.EnsureDirectory(directory);
                return true;
            }
            catch (IOException ex) when (ex.Message.Contains(directory, StringComparison.Ordinal)) { return false; }
        }

        static void WriteSource(string directory, string version)
        {
            Directory.CreateDirectory(Path.Combine(directory, "Modules"));
            File.WriteAllText(Path.Combine(directory, "Spanreed.toc"), $"## Interface: 1\n## Version: {version}\nSpanreed.lua\nModules\\Core.lua\n");
            File.WriteAllText(Path.Combine(directory, "Spanreed.lua"), version);
            File.WriteAllText(Path.Combine(directory, "Modules", "Core.lua"), "module " + version);
        }

        static bool HasRelease(WowInstall install)
        {
            var addon = Path.Combine(install.AddOnsPath, "Spanreed");
            var generated = Path.Combine(install.AddOnsPath, "Spanreed_Link");
            var toc = File.ReadAllLines(Path.Combine(addon, "Spanreed.toc"));
            var data = SavedVariablesParser.Parse(File.ReadAllBytes(Path.Combine(generated, "Link.lua")))["SpanreedLink"].AsTable!;
            return toc.Contains("## Version: 1.0.1") && toc.Contains("## Interface: 16001")
                && File.ReadAllLines(Path.Combine(generated, "Spanreed_Link.toc")).Contains("Link.lua")
                && File.ReadAllText(Path.Combine(addon, "Spanreed.lua")) == "1.0.1"
                && File.ReadAllText(Path.Combine(addon, "Modules", "Core.lua")) == "module 1.0.1"
                && File.ReadAllText(Path.Combine(addon, "New", "Nested", "New.lua")) == "new"
                && data["ack"].AsTable?["account"].AsNumber == 8 && data["catalog"].AsTable?["account"].AsNumber == 4;
        }

        string? Error(WowInstall install)
        {
            try { AddonFiles.Install(install, source, newAck, newCatalog); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
            return null;
        }
    }

    private static (string Name, string? Contents)[] Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => (Path.GetRelativePath(root, path), Directory.Exists(path) ? null : Convert.ToBase64String(File.ReadAllBytes(path)))).ToArray();
}
