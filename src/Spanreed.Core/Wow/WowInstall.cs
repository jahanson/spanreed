using System.Globalization;

namespace Spanreed.Core.Wow;

/// <summary>One game flavor folder, for example C:\Program Files (x86)\World of Warcraft\_forever_.</summary>
public sealed record WowInstall(string Root, string Flavor, string Version)
{
    public const string ForeverFlavor = "_forever_";

    public string FlavorPath => Path.Combine(Root, Flavor);
    public string AddOnsPath => Path.Combine(FlavorPath, "Interface", "AddOns");
    public string AccountsPath => Path.Combine(FlavorPath, "WTF", "Account");
    public bool IsForever => string.Equals(Flavor, ForeverFlavor, StringComparison.OrdinalIgnoreCase);

    public string DisplayName => Flavor.ToLowerInvariant() switch
    {
        "_forever_" => "WoW Forever",
        "_retail_" => "Retail",
        "_classic_" => "Classic",
        "_classic_era_" => "Classic Era",
        "_anniversary_" => "Anniversary",
        "_ptr_" => "Retail PTR",
        "_beta_" => "Beta",
        _ => Flavor.Trim('_'),
    };

    /// <summary>"1.60.1.71309" gives 16001, the number a TOC's "## Interface:" line expects.</summary>
    public string? InterfaceVersion
    {
        get
        {
            var parts = Version.Split('.');
            if (parts.Length < 3) return null;
            if (!int.TryParse(parts[0], CultureInfo.InvariantCulture, out int major) ||
                !int.TryParse(parts[1], CultureInfo.InvariantCulture, out int minor) ||
                !int.TryParse(parts[2], CultureInfo.InvariantCulture, out int patch)) return null;
            return (major * 10000 + minor * 100 + patch).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>"1.60.1.71309" gives "71309".</summary>
    public string Build => Version.Split('.') is { Length: 4 } p ? p[3] : "";
}
