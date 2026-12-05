using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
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
            var next = layout.VersionDirectory(app.Version);
            var launcher = Path.Combine(root.CreateSubdirectory("bin").FullName, "spanreed.cmd");
            File.WriteAllText(launcher, "old launcher");
            check("handoff: an unavailable parent does not prevent startup",
                new AppInstallLayout(Path.Combine(root.FullName, "unavailable"), layout.Current).NewerForHandoff() is null);
            if (OperatingSystem.IsWindows()) CheckDeniedList(check, root);

            var alternate = RegisterSecondApp(fixtures, secondZip, secondInstaller);
            using var firstHttp = FixtureClient(fixtures);
            using var secondHttp = FixtureClient(fixtures);
            var slow = new ReleaseFeed(firstHttp);
            var fast = new ReleaseFeed(secondHttp);
            var (first, second) = await FinishInReverseOrder(slow, app, fast, app, layout);
            check("app update: two publishers of the same checked package return the same ready folder",
                first == next && second == next && layout.NewerForHandoff() == next && !root.EnumerateDirectories(".update-*").Any());

            var sharedRoot = root.CreateSubdirectory("two-versions");
            var shared = new AppInstallLayout(sharedRoot.FullName, layout.Current);
            var sharedLauncher = Path.Combine(sharedRoot.CreateSubdirectory("bin").FullName, "spanreed.cmd");
            File.WriteAllText(sharedLauncher, "old launcher");
            var (older, newer) = app.Version < alternate.Version ? (app, alternate) : (alternate, app);
            var (slowResult, fastResult) = await FinishInReverseOrder(slow, older, fast, newer, shared);
            check("app update: the slower older release keeps its own install path and the shared launcher starts the newer one",
                older.Version < newer.Version && slowResult == shared.VersionDirectory(older.Version) && fastResult == shared.VersionDirectory(newer.Version)
                && shared.NewerForHandoff() == fastResult && File.ReadAllText(sharedLauncher).Contains($@"v{newer.Version}\Spanreed.exe", StringComparison.Ordinal));

            var dll = Path.Combine(next, "Spanreed.dll");
            File.Delete(dll);
            check("handoff: a surviving apphost without its entry assembly is skipped",
                !new AppInstallLayout(root.FullName, app.Version).IsCurrentReady() && layout.NewestInstalled() is null && layout.NewerForHandoff() is null);
            var extra = Path.Combine(next, "retained.txt");
            File.WriteAllText(extra, "keep");
            var repaired = await AppUpdater.InstallAsync(fast, app, layout, _ => AppUpdater.ExpectedPublisher);
            check("app update: a verified retry restores missing files in place",
                repaired == next && File.Exists(dll) && layout.NewerForHandoff() == next && File.ReadAllText(extra) == "keep");
            File.Delete(Path.Combine(next, "Microsoft.ui.xaml.dll"));
            check("handoff: a version missing its WinUI runtime is skipped", layout.NewerForHandoff() is null);
            File.WriteAllText(Path.Combine(next, "Spanreed.Core.dll"), "different file");
            string? error = null;
            try { await AppUpdater.InstallAsync(fast, app, layout, _ => AppUpdater.ExpectedPublisher); }
            catch (IOException ex) { error = ex.Message; }
            check("app update: a conflicting file is preserved and the damaged version stays ineligible",
                error?.Contains("differs from the verified release", StringComparison.Ordinal) == true
                && layout.NewerForHandoff() is null && File.ReadAllText(Path.Combine(next, "Spanreed.Core.dll")) == "different file");
        }
        finally { root.Delete(recursive: true); }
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
            try { layout.NewestInstalled(); }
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
            [Asset(ReleaseInfo.PayloadName(ReleaseProduct.App, version), zip), Asset(AppUpdater.InstallerName, installer)]);
    }

    private static HttpClient FixtureClient(ReleaseHandler fixtures)
    {
        var handler = new ReleaseHandler();
        foreach (var file in fixtures.Files) handler.Files.Add(file.Key, file.Value);
        return new HttpClient(handler);
    }
}
