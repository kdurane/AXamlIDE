namespace AXamlIDE.Services.NuGet;

/// <summary>
/// A NuGet version range (https://learn.microsoft.com/nuget/concepts/package-versioning#version-ranges):
/// "1.0" (1.0 or newer), "[1.0]" (exactly), "[1.0, 2.0)", "(, 1.0]", "(1.0,)". Either end may be open.
/// </summary>
public sealed class NuGetVersionRange
{
    private NuGetVersionRange(NuGetVersion? min, bool minInclusive, NuGetVersion? max, bool maxInclusive)
    {
        Min = min;
        MinInclusive = minInclusive;
        Max = max;
        MaxInclusive = maxInclusive;
    }

    public NuGetVersion? Min { get; }
    public bool MinInclusive { get; }
    public NuGetVersion? Max { get; }
    public bool MaxInclusive { get; }

    public static NuGetVersionRange? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();

        // A bare version means "this or newer".
        if (trimmed[0] is not ('[' or '('))
            return NuGetVersion.TryParse(trimmed) is { } floor ? new NuGetVersionRange(floor, true, null, false) : null;

        if (trimmed.Length < 2 || trimmed[^1] is not (']' or ')'))
            return null;
        var minInclusive = trimmed[0] == '[';
        var maxInclusive = trimmed[^1] == ']';
        var inside = trimmed[1..^1];

        var comma = inside.IndexOf(',');
        if (comma < 0)
        {
            // "[1.0]": exactly that version.
            return minInclusive && maxInclusive && NuGetVersion.TryParse(inside) is { } exact
                ? new NuGetVersionRange(exact, true, exact, true)
                : null;
        }

        var minText = inside[..comma].Trim();
        var maxText = inside[(comma + 1)..].Trim();
        if (maxText.Contains(','))
            return null;
        NuGetVersion? min = null, max = null;
        if (minText.Length > 0 && (min = NuGetVersion.TryParse(minText)) is null)
            return null;
        if (maxText.Length > 0 && (max = NuGetVersion.TryParse(maxText)) is null)
            return null;
        return new NuGetVersionRange(min, minInclusive && min is not null, max, maxInclusive && max is not null);
    }

    public bool Contains(NuGetVersion version)
    {
        if (Min is not null && (MinInclusive ? version < Min : version <= Min))
            return false;
        if (Max is not null && (MaxInclusive ? version > Max : version >= Max))
            return false;
        return true;
    }
}
