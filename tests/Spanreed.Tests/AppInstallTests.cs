using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Spanreed.Core;
using Spanreed.Core.Updates;

internal static class AppInstallTests
{
    internal static async Task RunAsync(Action<string, bool> check, ReleaseHandler fixtures, ReleaseInfo app, byte[] secondZip, byte[] secondInstaller)
    {
        var root = Directory.CreateTempSubdirectory("spanreed-app-publish-");
        try
        {
            var layout = new AppInstallLayout(root.FullName, SemVersion.Parse("0.0.1"));
            var next = Path.Combine(root.FullName, "v" + app.Version);
            var launcher = Path.Combine(root.CreateSubdirectory("bin").FullName, "spanreed.cmd");
            File.WriteAllText(launcher, "old launcher");
            check("handoff: an unavailable parent does not prevent startup",
                new AppInstallLayout(Path.Combine(root.FullName, "unavailable"), layout.Current).NewerForHandoff() is null);
            if (OperatingSystem.IsWindows()) CheckDeniedList(check, root);
            await CheckReservedReceiptName(check, root, app.Version);
            await CheckUnsafeEntries(check, root, app.Version);

            var alternate = RegisterSecondApp(fixtures, secondZip, secondInstaller);
            using var firstHttp = FixtureClient(fixtures);
            using var secondHttp = FixtureClient(fixtures);
            var slow = new ReleaseFeed(firstHttp);
            var fast = new ReleaseFeed(secondHttp);
            var (first, second) = await FinishInReverseOrder(slow, app, fast, app, layout);
            check("app update: two publishers of the same checked package return the same ready folder",
                first == next && second == next && EntryVersion(next) == app.Version.ToString() && layout.NewerForHandoff() == next
                && !root.EnumerateDirectories(".update-*").Any());
            var restarted = new AppInstallLayout(root.FullName, app.Version);
            check("handoff: the current complete version is ready and does not hand off to itself",
                restarted.IsCurrentReady() && restarted.NewerForHandoff() is null);
            await CheckSidecarIdentity(check, app, fixtures.Files[app.Payload!.Url.ToString()], layout, next);
            await CheckPackageInventory(check, fast, app, fixtures.Files[app.Payload!.Url.ToString()], layout, next);

            var sharedRoot = root.CreateSubdirectory("two-versions");
            var shared = new AppInstallLayout(sharedRoot.FullName, layout.Current);
            var sharedLauncher = Path.Combine(sharedRoot.CreateSubdirectory("bin").FullName, "spanreed.cmd");
            File.WriteAllText(sharedLauncher, "old launcher");
            // The runtime fixture is a stable release. Compare its numeric components independently
            // of the updater's comparer; a project prerelease of the same version is older.
            var runtimeVersion = Version.Parse(app.Tag["app-v".Length..]);
            var projectParts = SpanreedVersion.Value.Split('-', 2);
            var projectVersion = Version.Parse(projectParts[0]);
            if (runtimeVersion == projectVersion && projectParts.Length == 1)
                throw new InvalidOperationException("The publication race requires two differently versioned assemblies.");
            var (older, newer) = runtimeVersion < projectVersion ? (app, alternate) : (alternate, app);
            var (slowResult, fastResult) = await FinishInReverseOrder(slow, older, fast, newer, shared);
            check("app update: the slower older release keeps its own install path and the shared launcher starts the newer one",
                slowResult == Path.Combine(sharedRoot.FullName, "v" + older.Version) && EntryVersion(slowResult) == older.Version.ToString()
                && fastResult == Path.Combine(sharedRoot.FullName, "v" + newer.Version) && EntryVersion(fastResult) == newer.Version.ToString()
                && shared.NewerForHandoff() == fastResult && LauncherTests.StartsVersion(sharedLauncher, newer.Version.ToString()));
            if (OperatingSystem.IsWindows())
            {
                using var busy = File.Open(Path.Combine(fastResult, "hostpolicy.dll"), FileMode.Open, FileAccess.Read, FileShare.None);
                check("handoff: an unreadable newest dependency still permits the healthy older candidate",
                    shared.NewerForHandoff() == slowResult);
            }

            var dll = Path.Combine(next, "Spanreed.dll");
            File.Delete(dll);
            check("handoff: a surviving apphost without its entry assembly is skipped",
                !restarted.IsCurrentReady() && layout.NewestInstalled() is null && layout.NewerForHandoff() is null);
            var extra = Path.Combine(next, "retained.txt");
            File.WriteAllText(extra, "keep");
            var repaired = await AppUpdater.InstallAsync(fast, app, layout, _ => AppUpdater.ExpectedPublisher);
            using var archive = new ZipArchive(new MemoryStream(fixtures.Files[app.Payload!.Url.ToString()]));
            using var expectedEntry = archive.GetEntry("Spanreed.dll")!.Open();
            check("app update: a verified retry restores missing files in place",
                repaired == next && File.Exists(dll) && SHA256.HashData(expectedEntry).SequenceEqual(SHA256.HashData(File.ReadAllBytes(dll)))
                && layout.NewerForHandoff() == next && File.ReadAllText(extra) == "keep");
            File.Delete(Path.Combine(next, "Microsoft.ui.xaml.dll"));
            check("handoff: a version missing its WinUI runtime is skipped", layout.NewerForHandoff() is null);
            var core = Path.Combine(next, "Spanreed.Core.dll");
            var conflict = File.ReadAllBytes(core);
            conflict[0] ^= 1;
            File.WriteAllBytes(core, conflict);
            string? error = null;
            try { await AppUpdater.InstallAsync(fast, app, layout, _ => AppUpdater.ExpectedPublisher); }
            catch (IOException ex) { error = ex.Message; }
            check("app update: a conflicting file is preserved and the damaged version stays ineligible",
                error?.Contains(core, StringComparison.Ordinal) == true && layout.NewerForHandoff() is null && File.ReadAllBytes(core).SequenceEqual(conflict));
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task CheckSidecarIdentity(Action<string, bool> check, ReleaseInfo app, byte[] zip, AppInstallLayout layout, string next)
    {
        var payload = app.Payload! with { Sha256 = null };
        var sums = new ReleaseAsset("SHA256SUMS.txt", new Uri(payload.Url, "SHA256SUMS.txt"), 0, null);
        var candidate = app with { Assets = [payload, sums] };
        var requests = new List<string>();
        var handler = new ReleaseHandler { BeforeResponse = requests.Add };
        using var http = new HttpClient(handler);
        var feed = new ReleaseFeed(http);
        handler.Files[sums.Url.ToString()] = Encoding.ASCII.GetBytes($"{Convert.ToHexStringLower(SHA256.HashData(zip))}  {payload.Name}\n");
        var existing = await AppUpdater.InstallAsync(feed, candidate, layout, _ => null);
        check("app update: a matching sidecar verifies an existing version without downloading it again",
            existing == next && requests.SequenceEqual([sums.Url.ToString()]));

        requests.Clear();
        handler.Files[sums.Url.ToString()] = Encoding.ASCII.GetBytes($"{new string('0', 64)}  {payload.Name}\n");
        handler.Files[payload.Url.ToString()] = zip;
        string? error = null;
        try { await AppUpdater.InstallAsync(feed, candidate, layout, _ => null); }
        catch (InvalidOperationException ex) { error = ex.Message; }
        check("app update: a changed sidecar for the same version forces verification of the downloaded ZIP",
            error?.Contains($"Checksum mismatch for {payload.Name}", StringComparison.Ordinal) == true
            && requests.SequenceEqual([sums.Url.ToString(), payload.Url.ToString()]) && layout.NewerForHandoff() == next);
    }

    private static async Task CheckReservedReceiptName(Action<string, bool> check, DirectoryInfo temp, SemVersion version)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry(".Spanreed-Package.SHA256").Open()))
            writer.Write("ordinary fixture text");
        var digest = Convert.ToHexStringLower(SHA256.HashData(zip.ToArray()));
        zip.Position = 0;
        var stage = temp.CreateSubdirectory("reserved-name");
        bool rejected = false;
        try { await AppPackageInventory.ExtractAsync(zip, stage.FullName, version, digest, CancellationToken.None); }
        catch (InvalidDataException) { rejected = true; }
        check("app inventory: the package cannot supply its own receipt under alternate casing",
            rejected && !stage.EnumerateFileSystemInfos().Any());
    }

    private static async Task CheckUnsafeEntries(Action<string, bool> check, DirectoryInfo temp, SemVersion version)
    {
        // Entries that would land outside the version folder ("Zip Slip"): each must be refused before any write.
        string[] names = ["../escaped.txt", "dir/../../escaped.txt", "/rooted.txt", "C:/drive.txt", "dir\\..\\..\\escaped.txt"];
        foreach (var name in names)
        {
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(archive.CreateEntry(name).Open()))
                writer.Write("outside");
            var digest = Convert.ToHexStringLower(SHA256.HashData(zip.ToArray()));
            zip.Position = 0;
            var parent = temp.CreateSubdirectory("unsafe-" + Guid.NewGuid().ToString("N"));
            var stage = parent.CreateSubdirectory("v" + version);
            bool rejected = false;
            try { await AppPackageInventory.ExtractAsync(zip, stage.FullName, version, digest, CancellationToken.None); }
            catch (InvalidDataException) { rejected = true; }
            check($"app inventory: the entry {name} is refused and nothing is written",
                rejected && !stage.EnumerateFileSystemInfos().Any() && parent.EnumerateFileSystemInfos().Single().FullName == stage.FullName);
        }
    }

    private static async Task CheckPackageInventory(Action<string, bool> check, ReleaseFeed feed, ReleaseInfo app, byte[] zip, AppInstallLayout layout, string next)
    {
        var installed = new AppInstallLayout(layout.Root, app.Version);
        var dependency = Path.Combine(next, "hostpolicy.dll");
        var original = File.ReadAllBytes(dependency);
        var changed = (byte[])original.Clone();
        changed[0] ^= 1;
        File.WriteAllBytes(dependency, changed);
        check("app inventory: a same-length change to a launch dependency prevents selection",
            !installed.IsCurrentReady() && layout.NewerForHandoff() is null);
        File.WriteAllBytes(dependency, original);
        var catalog = Path.Combine(next, "Resources", "catalog.txt");
        File.Delete(catalog);
        check("app inventory: a missing packaged resource prevents selection",
            !installed.IsCurrentReady() && layout.NewerForHandoff() is null);
        await AppUpdater.InstallAsync(feed, app, layout, _ => AppUpdater.ExpectedPublisher);
        check("app inventory: a checked package restores the exact missing resource",
            File.Exists(catalog) && File.ReadAllText(catalog) == "packaged resource" && installed.IsCurrentReady());

        var receipt = Path.Combine(next, ".spanreed-package.sha256");
        File.Delete(receipt);
        check("app inventory: a complete legacy directory needs archive verification before handoff", layout.NewerForHandoff() is null);
        await AppUpdater.InstallAsync(feed, app, layout, _ => AppUpdater.ExpectedPublisher);
        check("app inventory: a verified legacy directory gains a receipt and is selectable",
            File.Exists(receipt) && layout.NewerForHandoff() == next);
        if (!File.Exists(receipt)) return;
        var intact = File.ReadAllBytes(receipt);
        var lines = File.ReadAllLines(receipt);
        var rows = lines.Skip(1).ToList();
        using var sourceZip = new ZipArchive(new MemoryStream(zip));
        var expectedRows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in sourceZip.Entries.Where(e => e.Name.Length != 0))
        {
            using var contents = entry.Open();
            expectedRows.Add($"{Convert.ToHexStringLower(SHA256.HashData(contents))}  {entry.FullName}");
        }
        check("app inventory: each packaged file is recorded with its original SHA-256",
            rows.Count == expectedRows.Count && expectedRows.SetEquals(rows));
        var resourceRow = rows.Single(r => r.EndsWith("  Resources/catalog.txt", StringComparison.Ordinal));
        rows.Add(resourceRow.Replace("catalog.txt", "Catalog.txt", StringComparison.Ordinal));
        var header = lines[0].Split('\t');
        var duplicateBody = string.Join('\n', rows) + "\n";
        header[2] = rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        header[4] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(duplicateBody)));
        File.WriteAllText(receipt, string.Join('\t', header) + "\n" + duplicateBody);
        check("app inventory: duplicate paths differing only in case cannot authorize a restart", !installed.IsCurrentReady());
        File.WriteAllBytes(receipt, intact[..^10]);
        check("app inventory: a truncated receipt cannot authorize a restart", !installed.IsCurrentReady());
        await AppUpdater.InstallAsync(feed, app, layout, _ => AppUpdater.ExpectedPublisher);
        check("app inventory: rechecking a malformed receipt republishes the complete inventory",
            File.ReadAllBytes(receipt).SequenceEqual(intact) && installed.IsCurrentReady());

        var extra = Path.Combine(next, "unlisted.dll");
        File.WriteAllText(extra, "inert fixture");
        string? error = null;
        try { await AppUpdater.InstallAsync(feed, app, layout, _ => AppUpdater.ExpectedPublisher); }
        catch (IOException ex) { error = ex.Message; }
        check("app inventory: an unlisted loadable file is diagnosed and preserved",
            error?.Contains("unlisted.dll", StringComparison.Ordinal) == true && !installed.IsCurrentReady() && File.ReadAllText(extra) == "inert fixture");
        File.Delete(extra);
    }

    private static string? EntryVersion(string folder)
    {
        var dll = Path.Combine(folder, "Spanreed.dll");
        return File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).ProductVersion?.Split('+')[0] : null;
    }

    [SupportedOSPlatform("windows")]
    private static void CheckDeniedList(Action<string, bool> check, DirectoryInfo root)
    {
        var restricted = root.CreateSubdirectory("restricted-root");
        var running = restricted.CreateSubdirectory("v0.0.1");
        File.WriteAllText(Path.Combine(restricted.CreateSubdirectory("bin").FullName, "spanreed.cmd"), "old launcher");
        var changed = restricted.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var denyList = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        changed.AddAccessRule(denyList);
        try
        {
            restricted.SetAccessControl(changed);
            var layout = AppInstallLayout.Detect(running.FullName)!;
            bool listingDenied = false;
            try { Directory.GetDirectories(restricted.FullName); }
            catch (UnauthorizedAccessException) { listingDenied = true; }
            check("handoff: denying directory listing alone still allows this installed version to start", listingDenied && layout.NewerForHandoff() is null);
        }
        finally
        {
            changed.RemoveAccessRuleSpecific(denyList);
            restricted.SetAccessControl(changed);
        }
    }

    private static async Task<(string, string)> FinishInReverseOrder(ReleaseFeed slow, ReleaseInfo firstRelease,
        ReleaseFeed fast, ReleaseInfo secondRelease, AppInstallLayout layout)
    {
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var first = Task.Run(() => AppUpdater.InstallAsync(slow, firstRelease, layout, path =>
        {
            if (Path.GetFileName(path) == "Spanreed.Core.dll")
            {
                staged.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The concurrent install did not complete.");
            }
            return AppUpdater.ExpectedPublisher;
        }));
        string second;
        try
        {
            await staged.Task.WaitAsync(TimeSpan.FromSeconds(30));
            second = await AppUpdater.InstallAsync(fast, secondRelease, layout, _ => AppUpdater.ExpectedPublisher);
        }
        finally { resume.Set(); }
        return (await first, second);
    }

    private static ReleaseInfo RegisterSecondApp(ReleaseHandler fixtures, byte[] zip, byte[] installer)
    {
        var version = SemVersion.Parse(SpanreedVersion.Value);
        var page = new Uri($"https://example.com/app-v{version}/");
        ReleaseAsset Asset(string name, byte[] bytes)
        {
            var url = new Uri(page, name);
            fixtures.Files.Add(url.ToString(), bytes);
            return new ReleaseAsset(name, url, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        return new ReleaseInfo($"app-v{version}", ReleaseProduct.App, version, page,
            [Asset($"spanreed-{version}-win-x64.zip", zip), Asset("Install-Spanreed.ps1", installer)]);
    }

    private static HttpClient FixtureClient(ReleaseHandler fixtures)
    {
        var handler = new ReleaseHandler();
        foreach (var file in fixtures.Files) handler.Files.Add(file.Key, file.Value);
        return new HttpClient(handler);
    }
}
