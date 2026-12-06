using System.Text.RegularExpressions;

internal static class LauncherTests
{
    internal static bool StartsVersion(string launcher, string version)
    {
        var starts = File.ReadLines(launcher).Select(line => line.TrimStart().TrimStart('@'))
            .Where(line => Regex.IsMatch(line, @"^start\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
        if (starts is not [var command]) return false;
        var folder = Regex.Escape($@"%~dp0..\v{version}");
        return Regex.IsMatch(command, $"""^start\s+""\s+/D\s+"{folder}"\s+"{folder}\\Spanreed\.exe"\s+%\*\s*$""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
