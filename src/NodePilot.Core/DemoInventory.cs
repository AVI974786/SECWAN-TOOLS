using System;

namespace NodePilot.Core;

public static class DemoInventory
{
    private const long G = 1024L * 1024 * 1024;

    public static SiteSnapshot[] Create(DateTimeOffset observedAt) =>
    [
        new("demo-ovh", "OVH · Démo", "PVE 9.2", observedAt, true,
        [
            new("101", "mail-edge", "pve-ovh-01", ResourceKind.Qemu, "running", .12, 3 * G, 8 * G, null, 120 * G, 315900),
            new("102", "cloud-services", "pve-ovh-01", ResourceKind.Qemu, "running", .08, 7 * G, 12 * G, null, 1304 * G, 81200),
            new("103", "network-gateway", "pve-ovh-01", ResourceKind.Qemu, "running", .03, 2 * G, 4 * G, null, 32 * G, 62900),
            new("pve-ovh-01", "pve-ovh-01", "pve-ovh-01", ResourceKind.Node, "online", .22, 24 * G, 64 * G, CpuCapacity: 16),
            new("pve-ovh-02", "pve-ovh-02", "pve-ovh-02", ResourceKind.Node, "online", .05, 9 * G, 32 * G, CpuCapacity: 8),
            new("local", "local", "pve-ovh-01", ResourceKind.Storage, "available", Disk: 129 * G, MaxDisk: 300 * G, StorageType: "dir"),
            new("local-lvm", "local-lvm", "pve-ovh-01", ResourceKind.Storage, "available", Disk: 430 * G, MaxDisk: 500 * G, StorageType: "lvmthin")
        ]),
        new("demo-lab", "Lab · Démo", "PVE 8.4", observedAt, true,
        [
            new("101", "labo-update", "pve-lab-01", ResourceKind.Qemu, "stopped", MaxMemory: 4 * G, MaxDisk: 40 * G),
            new("220", "labo-web", "pve-lab-01", ResourceKind.Container, "running", .02, G / 2, 2 * G, 4 * G, 16 * G, 7260),
            new("pve-lab-01", "pve-lab-01", "pve-lab-01", ResourceKind.Node, "online", .07, 8 * G, 16 * G, CpuCapacity: 4),
            new("pve-lab-02", "pve-lab-02", "pve-lab-02", ResourceKind.Node, "offline"),
            new("lab-zfs", "lab-zfs", "pve-lab-01", ResourceKind.Storage, "available", Disk: 29 * G, MaxDisk: 100 * G, StorageType: "zfspool")
        ])
    ];
}
