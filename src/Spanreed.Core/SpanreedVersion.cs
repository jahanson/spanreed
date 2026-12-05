using System.Reflection;

namespace Spanreed.Core;

/// <summary>
/// The product version from Version.props (the assembly's informational version without the source
/// revision), so the journal envelope and the generated Spanreed_Link addon never carry a stale number.
/// </summary>
public static class SpanreedVersion
{
    public static string Value { get; } =
        typeof(SpanreedVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}
