using System;
using System.Collections.Generic;
using System.Linq;

namespace NodePilot.Core;

public enum MetricsPeriod { Hour, Day, Week }
public enum MetricKind { Cpu, Memory, Network, IoWait, DiskThroughput }

public sealed record MetricSample(DateTimeOffset Time, double? Cpu, double? UsedMemory, double? TotalMemory,
    double? NetworkIn, double? NetworkOut, double? IoWait, double? DiskRead = null, double? DiskWrite = null);

public sealed record MetricPoint(DateTimeOffset Time, double? Value);

public sealed record MetricSummary(int Observations, double? Latest, double? Average, double? Peak, DateTimeOffset? LatestAt);

public sealed record Capacity(double? Fraction, int Measured, int Total, double Used, double Available)
{
    public static Capacity From(IEnumerable<(double Used, double Available)> values, int total)
    {
        var measured = values.Where(pair => double.IsFinite(pair.Used) && pair.Used >= 0 &&
            double.IsFinite(pair.Available) && pair.Available > 0).ToArray();
        var used = measured.Sum(pair => pair.Used);
        var available = measured.Sum(pair => pair.Available);
        return new Capacity(available > 0 ? used / available : null, measured.Length, total, used, available);
    }
}

public sealed record NodeCapacities(Capacity Cpu, Capacity Memory);
public sealed record InventoryAlert(InventoryEntry Entry, string Reason, bool Critical, double Priority);

public static class Metrics
{
    public const double HighUsage = .85;

    public static NodeCapacities Current(IEnumerable<SiteSnapshot> sites, IReadOnlySet<string> staleSites)
    {
        var nodes = Inventory.Find(sites, ResourceView.Nodes, "");
        var live = nodes.Where(entry => entry.Resource.Status == "online" && !staleSites.Contains(entry.Site.Id))
            .Select(entry => entry.Resource).ToArray();
        return new NodeCapacities(
            Capacity.From(live.Select(r => (r.Cpu * r.CpuCapacity ?? double.NaN, r.CpuCapacity ?? double.NaN)), nodes.Length),
            Capacity.From(live.Select(r => ((double?)r.Memory ?? double.NaN, (double?)r.MaxMemory ?? double.NaN)), nodes.Length));
    }

    public static InventoryAlert[] Alerts(IEnumerable<SiteSnapshot> sites, IReadOnlySet<string> staleSites)
    {
        var alerts = new List<InventoryAlert>();
        foreach (var site in sites.Where(site => !staleSites.Contains(site.Id)))
        {
            foreach (var resource in site.Resources)
            {
                var entry = new InventoryEntry(site, resource);
                switch (resource.Kind, resource.Status)
                {
                    case (ResourceKind.Node, "offline"):
                        alerts.Add(new(entry, "Nœud hors ligne", true, 4));
                        break;
                    case (ResourceKind.Storage, "unavailable"):
                        alerts.Add(new(entry, "Stockage indisponible", true, 3));
                        break;
                    case (ResourceKind.Storage, "available") when Ratio(resource.Disk, resource.MaxDisk) is >= HighUsage:
                        var usage = Ratio(resource.Disk, resource.MaxDisk)!.Value;
                        alerts.Add(new(entry, $"Stockage utilisé à {usage:P0}", usage >= .95, 1 + Math.Min(usage, 1)));
                        break;
                    case (ResourceKind.Node, "online") when Ratio(resource.Memory, resource.MaxMemory) is >= .90:
                        var ram = Ratio(resource.Memory, resource.MaxMemory)!.Value;
                        alerts.Add(new(entry, $"Mémoire utilisée à {ram:P0}", false, Math.Min(ram, 1)));
                        break;
                    case (ResourceKind.Node, "online") when Valid(resource.Cpu) is >= .90:
                        var cpu = resource.Cpu!.Value;
                        alerts.Add(new(entry, $"CPU utilisé à {cpu:P0}", false, Math.Min(cpu, 1)));
                        break;
                }
            }
        }
        return alerts.OrderByDescending(alert => alert.Priority)
            .ThenBy(alert => alert.Entry.Site.Name).ThenBy(alert => alert.Entry.Resource.Name).ToArray();
    }

    public static double? Ratio(double? used, double? total) =>
        Valid(used) is { } amount && Valid(total) is > 0 ? amount / total!.Value : null;

    public static TimeSpan Duration(MetricsPeriod period) => period switch
    {
        MetricsPeriod.Hour => TimeSpan.FromHours(1),
        MetricsPeriod.Day => TimeSpan.FromDays(1),
        _ => TimeSpan.FromDays(7)
    };

    public static MetricPoint[] Series(IEnumerable<MetricSample> samples, MetricKind kind) =>
        samples.Select(sample => new MetricPoint(sample.Time, kind switch
        {
            MetricKind.Cpu => Valid(sample.Cpu),
            MetricKind.Memory => Ratio(sample.UsedMemory, sample.TotalMemory),
            MetricKind.Network => Valid(sample.NetworkIn) + Valid(sample.NetworkOut),
            MetricKind.DiskThroughput => Valid(sample.DiskRead) + Valid(sample.DiskWrite),
            _ => Valid(sample.IoWait)
        })).OrderBy(point => point.Time).ToArray();

    public static MetricSummary Summarize(IEnumerable<MetricPoint> points)
    {
        var values = points.Where(point => Valid(point.Value) is not null).OrderBy(point => point.Time).ToArray();
        if (values.Length == 0) return new MetricSummary(0, null, null, null, null);
        return new MetricSummary(values.Length, values[^1].Value, values.Average(p => p.Value),
            values.Max(p => p.Value), values[^1].Time);
    }

    private static double? Valid(double? value) =>
        value is >= 0 && double.IsFinite(value.Value) ? value : null;

    public static MetricSample[] Demo(string name, MetricsPeriod period, DateTimeOffset end)
    {
        var seed = name.Sum(character => (int)character);
        var step = Duration(period) / 60;
        const double gib = 1_073_741_824;
        return Enumerable.Range(0, 61).Select(index =>
        {
            var pulse = .12 + .11 * Math.Sin((index + seed) * .17) + .07 * Math.Cos(index * .79);
            var spike = .50 * Math.Exp(-Math.Pow((index - 43) / 3.3, 2));
            var usage = Math.Max(.02, .16 + pulse + spike);
            var missing = index is 18 or 19;
            return new MetricSample(end - (60 - index) * step, missing ? null : usage,
                missing ? null : (24 + pulse * 17 + index * .10) * gib, 64 * gib,
                usage * 7_400_000, usage * 3_200_000, usage * .09, usage * 1_300_000, usage * 900_000);
        }).ToArray();
    }
}
