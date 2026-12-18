using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace AXamlIDE.Services.NuGet;

/// <summary>One known vulnerability of a package version: how bad it is (0 low .. 3 critical) and its advisory.</summary>
public sealed record NuGetVulnerability(int Severity, string AdvisoryUrl)
{
    public string SeverityName => Severity switch
    {
        0 => "Low", 1 => "Moderate", 2 => "High", 3 => "Critical", _ => "Unknown"
    };

    /// <summary>High or critical: shown in the error colour, the others in the warning colour.</summary>
    public bool IsSevere => Severity >= 2;

    public override string ToString() => $"{SeverityName}: {AdvisoryUrl}";
}

/// <summary>
/// The known vulnerabilities on the sources, from their VulnerabilityInfo resource
/// (https://learn.microsoft.com/nuget/api/vulnerability-info): the same data Visual Studio and NuGetAudit use. Each
/// page maps a lower-case package id to its advisories, each with the version range it affects.
/// </summary>
public sealed class NuGetVulnerabilityIndex
{
    private readonly Dictionary<string, List<(NuGetVersionRange Range, NuGetVulnerability Vulnerability)>> _byId =
        new(StringComparer.OrdinalIgnoreCase);

    public static NuGetVulnerabilityIndex Empty { get; } = new();

    public bool IsEmpty => _byId.Count == 0;

    /// <summary>The advisories that cover this version, worst first; empty when there are none (or it isn't a version).</summary>
    public IReadOnlyList<NuGetVulnerability> Find(string id, string? version)
    {
        if (NuGetVersion.TryParse(version) is not { } parsed || !_byId.TryGetValue(id, out var entries))
            return [];
        return [.. entries.Where(entry => entry.Range.Contains(parsed))
            .Select(entry => entry.Vulnerability)
            .Distinct()
            .OrderByDescending(vulnerability => vulnerability.Severity)];
    }

    /// <summary>Several sources' (or pages') data as one.</summary>
    public static NuGetVulnerabilityIndex Merge(IEnumerable<NuGetVulnerabilityIndex> indexes)
    {
        var merged = new NuGetVulnerabilityIndex();
        foreach (var index in indexes)
            foreach (var (id, entries) in index._byId)
                merged.Entries(id).AddRange(entries);
        return merged;
    }

    /// <summary>One page: { "package.id": [ { "url": ..., "severity": 2, "versions": "(, 1.2.3)" } ] }.</summary>
    public static NuGetVulnerabilityIndex Parse(JsonElement page)
    {
        var index = new NuGetVulnerabilityIndex();
        if (page.ValueKind != JsonValueKind.Object)
            return index;

        foreach (var package in page.EnumerateObject())
        {
            if (package.Value.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in package.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("versions", out var versions) || NuGetVersionRange.TryParse(versions.GetString()) is not { } range)
                    continue;
                var severity = item.TryGetProperty("severity", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n) ? n : -1;
                index.Entries(package.Name).Add((range, new NuGetVulnerability(severity, url.GetString()!)));
            }
        }
        return index;
    }

    private List<(NuGetVersionRange, NuGetVulnerability)> Entries(string id)
    {
        if (!_byId.TryGetValue(id, out var list))
            _byId[id] = list = [];
        return list;
    }
}
