using System;
using System.Collections.Generic;
using System.Linq;

namespace NodePilot.Core;

public enum ResourceKind { Qemu, Container, Node, Storage }

public sealed record Resource(
    string Id, string Name, string Node, ResourceKind Kind, string Status,
    double? Cpu = null, long? Memory = null, long? MaxMemory = null,
    long? Disk = null, long? MaxDisk = null, long? Uptime = null, string? StorageType = null,
    double? CpuCapacity = null, bool IsTemplate = false)
{
    public bool IsGuest => Kind is ResourceKind.Qemu or ResourceKind.Container;
    public bool Running => IsGuest && Status == "running";
    public string KindLabel => Kind switch
    {
        ResourceKind.Qemu => "VM",
        ResourceKind.Container => "LXC",
        ResourceKind.Node => "Nœud",
        _ => "Stockage"
    };
}

public sealed record SiteSnapshot(
    string Id, string Name, string Version, DateTimeOffset ObservedAt, bool IsDemo,
    IReadOnlyList<Resource> Resources);

public sealed record InventoryEntry(SiteSnapshot Site, Resource Resource);

public enum ResourceView { Overview, Guests, Nodes, Storage }

public static class Inventory
{
    public static InventoryEntry[] Find(
        IEnumerable<SiteSnapshot> sites, ResourceView view, string filter, string? siteId = null)
    {
        var terms = filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return sites
            .Where(site => siteId is null || site.Id == siteId)
            .SelectMany(site => site.Resources.Select(resource => new InventoryEntry(site, resource)))
            .Where(entry => MatchesView(entry.Resource, view) && terms.All(term => Contains(entry, term)))
            .OrderBy(entry => entry.Resource.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Site.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static bool MatchesView(Resource resource, ResourceView view) => view switch
    {
        ResourceView.Overview or ResourceView.Guests => resource.IsGuest,
        ResourceView.Nodes => resource.Kind == ResourceKind.Node,
        ResourceView.Storage => resource.Kind == ResourceKind.Storage,
        _ => false
    };

    private static bool Contains(InventoryEntry entry, string term) =>
        new[] { entry.Resource.Name, entry.Resource.Id, entry.Resource.Node, entry.Site.Name, entry.Resource.KindLabel }
            .Any(value => value.Contains(term, StringComparison.CurrentCultureIgnoreCase));
}
