using System.Security.Cryptography;
using System.Text;

namespace Spanreed.Core.Wow;

/// <summary>Stages and backs up files beside their destinations. Only files supplied by the addon or the link writer are replaced.</summary>
internal sealed class AddonInstallTransaction : IDisposable
{
    private sealed record StagedFile(string Target, string Pending, string Backup);
    private readonly string _root;
    private readonly Mutex _mutex;
    private readonly List<StagedFile> _files = [];
    private readonly Stack<string> _newDirectories = [];
    private bool _committed;

    public AddonInstallTransaction(string addOnsPath)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addOnsPath));
        var key = OperatingSystem.IsWindows() ? _root.ToUpperInvariant() : _root;
        var name = "Spanreed.AddonInstall." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        _mutex = new Mutex(false, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try { _mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* The previous process exited; this thread owns the mutex. */ }
    }

    public void EnsureDirectory(string directory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!string.Equals(full, _root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            EnsureDirectory(Path.GetDirectoryName(full) ?? throw new IOException($"Addon destination is outside {_root}: {directory}."));
            RefuseReparsePoint(full);
        }
        if (Directory.Exists(full)) return;
        Directory.CreateDirectory(full);
        _newDirectories.Push(full);
    }

    public string Stage(string target)
    {
        RefuseReparsePoint(target);
        var temp = Path.Combine(Path.GetDirectoryName(target)!, ".spanreed-" + Guid.NewGuid().ToString("N"));
        var file = new StagedFile(target, temp + ".tmp", temp + ".bak");
        _files.Add(file);
        return file.Pending;
    }

    private static void RefuseReparsePoint(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"The addon destination contains a redirected path: {path}.");
    }

    public void Commit()
    {
        var applied = 0;
        try
        {
            foreach (var file in _files)
            {
                if (File.Exists(file.Target)) File.Replace(file.Pending, file.Target, file.Backup);
                else File.Move(file.Pending, file.Target);
                applied++;
            }
            _committed = true;
        }
        catch (Exception writeError)
        {
            var target = _files[applied].Target;
            List<string> failed = [];
            // ReplaceFile can leave the old file under its backup name even if the call itself fails.
            for (int i = applied; i >= 0; i--)
            {
                var file = _files[i];
                try
                {
                    if (File.Exists(file.Backup)) File.Move(file.Backup, file.Target, overwrite: true);
                    else if (i < applied) File.Delete(file.Target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add(File.Exists(file.Backup) ? $"{file.Target} (backup {file.Backup}): {e.Message}" : $"{file.Target}: {e.Message}");
                }
            }
            if (failed.Count > 0)
                throw new IOException($"Couldn't install {target}. Addon rollback failed. Existing backups were kept. {string.Join(" ", failed)}", writeError);
            if (writeError is IOException or UnauthorizedAccessException)
                throw new IOException($"Couldn't install {target}: {writeError.Message}", writeError);
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in _files)
            {
                Clean(() => File.Delete(file.Pending));
                if (_committed) Clean(() => File.Delete(file.Backup));
            }
            if (!_committed)
                foreach (var directory in _newDirectories) Clean(() => Directory.Delete(directory));
        }
        finally
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }

    // Cleanup cannot undo a committed installation. Leave any locked temporary files for inspection.
    private static void Clean(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
