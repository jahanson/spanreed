using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Spanreed.Core.Sync;
using Spanreed.Core.Updates;
using Spanreed.Core.Wow;

internal static class MixedUpdateTests
{
    private enum Failure { Copy, Checksum, ReadToc, StalledBody, OversizedSums }

    internal static async Task RunAsync(Action<string, bool> check, ReleaseHandler fixtures, ReleaseInfo app, ReleaseInfo addon)
    {
        const string listing = "https://api.github.com/repos/jahanson/spanreed/releases?per_page=100&page=1";
        var all = JsonNode.Parse(fixtures.Files[listing])!.AsArray();
        var appVersion = app.Tag["app-v".Length..];
        var addonVersion = addon.Tag["addon-v".Length..];
        var appBytes = PayloadFile(app, $"spanreed-{appVersion}-win-x64.zip", "Spanreed.exe");
        var addonBytes = PayloadFile(addon, $"spanreed-addon-{addonVersion}.zip", "Spanreed/Spanreed.lua");
        foreach (var failure in Enum.GetValues<Failure>())
        {
            if (failure == Failure.ReadToc && !OperatingSystem.IsWindows())
            {
                Console.WriteLine("SKIP mixed update: the locked TOC case requires Windows file sharing.");
                continue;
            }
            using var handler = new ReleaseHandler();
            foreach (var file in fixtures.Files) handler.Files.Add(file.Key, file.Value);
            var addonEntry = all.Single(r => (string?)r!["tag_name"] == addon.Tag)!.DeepClone();
            var appEntry = all.Single(r => (string?)r!["tag_name"] == app.Tag)!.DeepClone();
            var pair = new JsonArray(appEntry, addonEntry);
            var healthyListing = Encoding.UTF8.GetBytes(pair.ToJsonString());
            if (failure == Failure.Checksum) addonEntry["assets"]![0]!["digest"] = "sha256:" + new string('0', 64);
            using var http = new HttpClient(handler);
            StalledStream? body = null;
            ChunkedStream? sumsBody = null;
            if (failure == Failure.StalledBody)
            {
                http.Timeout = TimeSpan.FromSeconds(1);
                body = new StalledStream();
                handler.ContentFor = url => url == addon.Payload!.Url.AbsoluteUri ? new StreamContent(body) : null;
            }
            if (failure == Failure.OversizedSums)
            {
                var asset = addon.Payload!;
                var sumsUrl = new Uri(asset.Url, "SHA256SUMS.txt").AbsoluteUri;
                var assets = addonEntry["assets"]!.AsArray();
                assets.Single(a => (string?)a!["name"] == asset.Name)!["digest"] = null;
                assets.Add(new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = sumsUrl });
                // Both responses begin with the correct checksum of the actual addon ZIP.
                var checksum = Convert.ToHexStringLower(SHA256.HashData(handler.Files[asset.Url.AbsoluteUri]));
                var firstLine = $"{checksum}  {asset.Name}\n";
                handler.Files[sumsUrl] = Encoding.ASCII.GetBytes(firstLine);
                var other = Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>()));
                var lines = Enumerable.Range(1, 850).Select(i => $"{other}  notes-{i:D3}.txt\n");
                sumsBody = new ChunkedStream(Encoding.ASCII.GetBytes(firstLine + string.Concat(lines)));
                handler.ContentFor = url => url == sumsUrl ? new StreamContent(sumsBody) : null;
            }
            handler.Files[listing] = Encoding.UTF8.GetBytes(pair.ToJsonString());
            var temp = Directory.CreateTempSubdirectory("spanreed-mixed-update-");
            try
            {
                var paths = new SpanreedPaths(Path.Combine(temp.FullName, "state"));
                using var engine = new SyncEngine(paths);
                var checkUpdates = new UpdateCheck(new ReleaseFeed(http), engine, Path.Combine(paths.Root, "updates"));
                var first = CreateOldAddon(temp, "first");
                var second = CreateOldAddon(temp, "second");
                // A directory at the file destination forces a real copy failure on Windows and Unix.
                var addonFolder = Path.Combine(first.AddOnsPath, "Spanreed");
                var blockedFile = Path.Combine(addonFolder, "Spanreed.lua");
                if (failure == Failure.Copy) Directory.CreateDirectory(blockedFile);
                var programs = temp.CreateSubdirectory("programs");
                var previousExe = Path.Combine(programs.CreateSubdirectory("v0.0.1").FullName, "Spanreed.exe");
                File.WriteAllText(previousExe, "previous executable");
                var layout = new AppInstallLayout(programs.FullName, SemVersion.Parse("0.0.1"));
                var launcher = Path.Combine(Directory.CreateDirectory(Path.Combine(layout.Root, "bin")).FullName, "spanreed.cmd");
                File.WriteAllText(launcher, "old launcher");

                UpdateCheckResult result;
                using (var tocLock = failure == Failure.ReadToc
                    ? File.Open(Path.Combine(addonFolder, "Spanreed.toc"), FileMode.Open, FileAccess.Read, FileShare.None) : null)
                    result = await checkUpdates.RunAsync([first, second], layout, layout.Current, _ => AppUpdater.ExpectedPublisher, manual: false);
                var ready = Path.Combine(programs.FullName, "v" + appVersion);
                check($"mixed update: addon {failure} failure preserves the installed app and restart action",
                    result.RestartFolder == ready && File.ReadAllBytes(Path.Combine(ready, "Spanreed.exe")).SequenceEqual(appBytes)
                    && File.ReadAllText(previousExe) == "previous executable" && LauncherTests.StartsVersion(launcher, appVersion));
                if (failure is Failure.Checksum or Failure.StalledBody or Failure.OversizedSums)
                {
                    var message = failure switch
                    {
                        Failure.Checksum => "Checksum mismatch",
                        Failure.StalledBody => "timed out",
                        _ => "larger",
                    };
                    var cache = Path.Combine(paths.Root, "updates");
                    check($"mixed update: {failure} is reported once, cleans up the download and leaves both folders ready to retry",
                        result.Errors is [var error] && error.StartsWith($"Addon {addonVersion}: ", StringComparison.Ordinal)
                        && error.Contains(message, StringComparison.Ordinal)
                        && (failure != Failure.OversizedSums || error.Contains("SHA256SUMS.txt", StringComparison.Ordinal))
                        && (failure != Failure.StalledBody || body!.WaitedForRemainingBytes)
                        && result.UpdatedInstalls.Count == 0 && HasOldAddon(first) && HasOldAddon(second)
                        && (Directory.Exists(cache) ? !Directory.EnumerateFileSystemEntries(cache).Any() : failure == Failure.OversizedSums));
                    if (failure == Failure.OversizedSums)
                        check("mixed update: a checksum response without Content-Length is rejected before its remaining chunks are read",
                            sumsBody is { BytesRead: > 64 * 1024, HasUnreadBytes: true });
                    handler.ContentFor = null;
                    if (failure != Failure.OversizedSums) handler.Files[listing] = healthyListing;
                    var retry = await checkUpdates.RunAsync([first, second], layout, layout.Current, _ => AppUpdater.ExpectedPublisher, manual: true);
                    check($"mixed update: restoring the {failure} download installs both addons on retry",
                        retry.Errors.Count == 0 && retry.UpdatedInstalls.Count == 2 && retry.UpdatedInstalls.Contains(first)
                        && retry.UpdatedInstalls.Contains(second) && HasRelease(first) && HasRelease(second));
                }
                else
                {
                    check("mixed update: the failed folder is identified and the next folder is updated",
                        result.Errors is [var error] && error.Contains(first.FlavorPath, StringComparison.Ordinal)
                        && result.UpdatedInstalls.SequenceEqual([second]) && HasOldAddon(first) && HasRelease(second));
                    if (failure == Failure.Copy) Directory.Delete(blockedFile);
                    var retry = await checkUpdates.RunAsync([first, second], layout, layout.Current, _ => AppUpdater.ExpectedPublisher, manual: true);
                    check("mixed update: fixing the folder lets a manual check complete the addon and offer the already-installed app",
                        retry.Errors.Count == 0 && retry.UpdatedInstalls.SequenceEqual([first]) && HasRelease(first) && retry.RestartFolder == ready);
                }
            }
            finally { temp.Delete(recursive: true); }
        }

        byte[] PayloadFile(ReleaseInfo release, string assetName, string path)
        {
            var url = release.Assets.Single(asset => asset.Name == assetName).Url.AbsoluteUri;
            using var archive = new ZipArchive(new MemoryStream(fixtures.Files[url]));
            using var input = archive.GetEntry(path)!.Open();
            using var content = new MemoryStream();
            input.CopyTo(content);
            return content.ToArray();
        }

        bool HasRelease(WowInstall install)
        {
            var folder = Path.Combine(install.AddOnsPath, "Spanreed");
            return File.ReadAllLines(Path.Combine(folder, "Spanreed.toc")).Contains("## Version: " + addonVersion)
                && File.ReadAllBytes(Path.Combine(folder, "Spanreed.lua")).SequenceEqual(addonBytes);
        }
    }

    // An HTTP body with unknown length. Fixed-size chunks keep the end of this finite fixture
    // observable even when HttpClient asks for a large buffer or buffers the response itself.
    private sealed class ChunkedStream(byte[] body) : Stream
    {
        public int BytesRead { get; private set; }
        public bool HasUnreadBytes => BytesRead < body.Length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = Math.Min(Math.Min(count, 512), body.Length - BytesRead);
            Array.Copy(body, BytesRead, buffer, offset, read);
            BytesRead += read;
            return read;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StalledStream : MemoryStream
    {
        private bool _sentFirstByte;
        public bool WaitedForRemainingBytes { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentFirstByte)
            {
                _sentFirstByte = true;
                buffer.Span[0] = 1;
                return 1;
            }
            // Bound the regression test even if the updater stops forwarding its deadline.
            WaitedForRemainingBytes = true;
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            throw new IOException("The test stream reached its safety timeout.");
        }
    }

    private static WowInstall CreateOldAddon(DirectoryInfo root, string name)
    {
        var install = new WowInstall(Path.Combine(root.FullName, name), "_forever_", "1.60.1.71309");
        var folder = Directory.CreateDirectory(Path.Combine(install.AddOnsPath, "Spanreed"));
        File.WriteAllText(Path.Combine(folder.FullName, "Spanreed.toc"), "## Version: 0.0.1\nPrevious.lua\n");
        File.WriteAllText(Path.Combine(folder.FullName, "Previous.lua"), "old contents");
        return install;
    }

    private static bool HasOldAddon(WowInstall install)
    {
        var folder = Path.Combine(install.AddOnsPath, "Spanreed");
        return File.ReadAllText(Path.Combine(folder, "Spanreed.toc")) == "## Version: 0.0.1\nPrevious.lua\n"
            && File.ReadAllText(Path.Combine(folder, "Previous.lua")) == "old contents"
            && !File.Exists(Path.Combine(folder, "Spanreed.lua")) && !Directory.Exists(Path.Combine(install.AddOnsPath, "Spanreed_Link"));
    }
}
