using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Spanreed.Core.Wow;

public sealed record AddonStatus(bool Installed, string? Version, bool LinkPresent);

/// <summary>
/// Installs the Spanreed addon and writes Spanreed_Link, the generated data addon that carries
/// acknowledgements back into the game (WeakAuras Companion's pattern). Both TOCs get the
/// install's own interface number, so the game never marks them out of date.
/// </summary>
public static partial class AddonFiles
{
    public const string AddonName = "Spanreed";
    public const string LinkName = "Spanreed_Link";

    [GeneratedRegex(@"^## Interface:.*$", RegexOptions.Multiline)]
    private static partial Regex InterfaceLine();

    [GeneratedRegex(@"^## Version:\s*(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    public static AddonStatus GetStatus(WowInstall install)
    {
        var toc = Path.Combine(install.AddOnsPath, AddonName, AddonName + ".toc");
        var linkToc = Path.Combine(install.AddOnsPath, LinkName, LinkName + ".toc");
        if (!File.Exists(toc)) return new AddonStatus(false, null, File.Exists(linkToc));
        var match = VersionLine().Match(File.ReadAllText(toc));
        return new AddonStatus(true, match.Success ? match.Groups[1].Value : null, File.Exists(linkToc));
    }

    /// <summary>Copies an addon folder (a checked release from the update cache) into the install and makes sure the link addon exists.</summary>
    /// <param name="stillNeeded">
    /// Asked once the install lock is held, before anything is written. Another Spanreed process may have
    /// installed a newer addon since the caller decided to update; returning false leaves the install alone.
    /// </param>
    /// <returns>False when <paramref name="stillNeeded"/> declined the install.</returns>
    public static bool Install(WowInstall install, string bundledAddonDir, IReadOnlyDictionary<string, long> acks,
        IReadOnlyDictionary<string, long>? catalogAcks = null, Func<bool>? stillNeeded = null)
    {
        var tocName = AddonName + ".toc";
        var source = new DirectoryInfo(bundledAddonDir);
        var mainToc = Path.Combine(source.FullName, tocName);
        var target = Path.Combine(install.AddOnsPath, AddonName);
        using var transaction = new AddonInstallTransaction(install.AddOnsPath);
        if (stillNeeded is not null && !stillNeeded()) return false;
        StageTree(source, target);
        var toc = StampInterface(File.ReadAllText(mainToc), install.InterfaceVersion);
        StageLink(transaction, install, acks, DateTimeOffset.UtcNow, catalogAcks, install.InterfaceVersion ?? InterfaceFromToc(toc) ?? "16001");
        // Publish the version only after all referenced files and acknowledgements are live.
        File.WriteAllText(transaction.Stage(Path.Combine(target, tocName)), toc);
        transaction.Commit();
        return true;

        void StageTree(DirectoryInfo directory, string destination)
        {
            transaction.EnsureDirectory(destination);
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"The addon contains a redirected path: {entry.FullName}.");
                var dest = Path.Combine(destination, entry.Name);
                if (entry is DirectoryInfo nested) StageTree(nested, dest);
                else if (!string.Equals(entry.FullName, mainToc, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    var pending = transaction.Stage(dest);
                    if (entry.Extension.Equals(".toc", StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(pending, StampInterface(File.ReadAllText(entry.FullName), install.InterfaceVersion));
                    else
                    {
                        using var input = File.OpenRead(entry.FullName);
                        using var output = File.Create(pending);
                        input.CopyTo(output);
                    }
                }
            }
        }
    }

    /// <summary>Writes Spanreed_Link. The game reads it at the next login or /reload.</summary>
    public static void WriteLink(WowInstall install, IReadOnlyDictionary<string, long> acks, DateTimeOffset now,
        IReadOnlyDictionary<string, long>? catalogAcks = null)
    {
        using var transaction = new AddonInstallTransaction(install.AddOnsPath);
        StageLink(transaction, install, acks, now, catalogAcks, install.InterfaceVersion ?? ReadInterface(install) ?? "16001");
        transaction.Commit();
    }

    private static void StageLink(AddonInstallTransaction transaction, WowInstall install, IReadOnlyDictionary<string, long> acks, DateTimeOffset now,
        IReadOnlyDictionary<string, long>? catalogAcks, string iface)
    {
        var dir = Path.Combine(install.AddOnsPath, LinkName);
        transaction.EnsureDirectory(dir);
        File.WriteAllText(transaction.Stage(Path.Combine(dir, LinkName + ".toc")),
            $"## Interface: {iface}\n## Title: Spanreed Link\n## Notes: Written by the Spanreed desktop client. Do not edit.\n## Version: {SpanreedVersion.Value}\nLink.lua\n");
        File.WriteAllText(transaction.Stage(Path.Combine(dir, "Link.lua")), RenderLink(acks, now, catalogAcks));
    }

    /// <summary>
    /// SpanreedLink.ack is the last event sequence delivered per addon install id; SpanreedLink.catalog is
    /// the last world catalog generation merged. The addon drops what each one covers.
    /// </summary>
    public static string RenderLink(IReadOnlyDictionary<string, long> acks, DateTimeOffset now,
        IReadOnlyDictionary<string, long>? catalogAcks = null)
    {
        var sb = new StringBuilder(256);
        sb.Append("-- Generated by Spanreed at ").Append(now.ToString("u", CultureInfo.InvariantCulture)).Append(". Do not edit.\n");
        sb.Append("SpanreedLink = {\n  generatedAt = ").Append(now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)).Append(",\n");
        AppendMap(sb, "ack", acks);
        AppendMap(sb, "catalog", catalogAcks ?? new Dictionary<string, long>());
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void AppendMap(StringBuilder sb, string name, IReadOnlyDictionary<string, long> map)
    {
        sb.Append("  ").Append(name).Append(" = {\n");
        foreach (var (source, value) in map.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            sb.Append("    [\"").Append(LuaEscape(source)).Append("\"] = ").Append(value.ToString(CultureInfo.InvariantCulture)).Append(",\n");
        }
        sb.Append("  },\n");
    }

    internal static string StampInterface(string toc, string? iface) =>
        iface is null ? toc : InterfaceLine().Replace(toc, "## Interface: " + iface);

    private static string? ReadInterface(WowInstall install)
    {
        var toc = Path.Combine(install.AddOnsPath, AddonName, AddonName + ".toc");
        return File.Exists(toc) ? InterfaceFromToc(File.ReadAllText(toc)) : null;
    }

    private static string? InterfaceFromToc(string toc)
    {
        var match = InterfaceLine().Match(toc);
        return match.Success ? match.Value["## Interface:".Length..].Trim() : null;
    }

    private static string LuaEscape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
