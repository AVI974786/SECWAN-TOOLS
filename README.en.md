# NodePilot — Windows Proxmox VE client and SSH/RDP connection manager

NodePilot brings a **Proxmox VE dashboard, VM and LXC consoles, an SSH terminal and a Remote Desktop manager** into one Windows desktop application. It is built for administrators who switch between Proxmox clusters, Linux servers and Windows desktops.

[Français](README.md) · [Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases) · [Report an issue](https://github.com/AVI974786/SECWAN-TOOLS/issues/new/choose)

![NodePilot demo dashboard with a Proxmox VM and LXC inventory, node metrics and storage alerts](docs/screenshots/nodepilot-proxmox-dashboard.png)

## Proxmox VE monitoring and consoles

- Browse Proxmox sites, nodes, QEMU virtual machines, LXC containers and storage from a multi-site dashboard.
- Review CPU, memory, network and disk history where Proxmox provides metrics. Open the resource behind a dashboard alert.
- Open the VM’s VNC console or the LXC terminal in an application tab. Compare sessions side by side and choose AZERTY or QWERTY for compatible VM consoles.
- Connect with a password or API token, use TOTP or recovery codes when supported, choose a custom HTTPS port and approve a private Proxmox certificate by fingerprint.

## SSH, SFTP and Remote Desktop sessions

Organize SSH and RDP profiles in nested folders, mark favorites and search by host, user or VMID. Connect through an SSH jump host or RD Gateway when configured. Open an SFTP terminal from a saved SSH profile.

If you are moving from **mRemoteNG** or **Devolutions Remote Desktop Manager**, preview imported folders and ports before saving. NodePilot also imports **PuTTY, MobaXterm, OpenSSH, Remmina, RDP, CSV and TSV**. Re-import the original file to review proposed corrections for profiles previously saved with port 22. Passwords and private keys stay in the originating tool. [Import details in French](docs/guide-utilisation.md#importer-et-exporter-le-carnet)

## Download and run on Windows

[Download NodePilot 0.8.0 Preview 1 for Windows x64](https://github.com/AVI974786/SECWAN-TOOLS/releases/download/v0.8.0-preview.1/NodePilot-0.8.0-x64.msi). This preview installer is **unsigned**, so Windows SmartScreen may display a warning. The SHA-256 checksum is available in the [preview release notes](https://github.com/AVI974786/SECWAN-TOOLS/releases/tag/v0.8.0-preview.1). Signed stable installers will appear in [GitHub Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases).

NodePilot requires **Windows 11 x64** and [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0). To build from source on Windows with the .NET 10 SDK, run:

```powershell
dotnet build NodePilot.slnx
dotnet run --project src/NodePilot.App
dotnet run --project checks/NodePilot.Checks
```

The application interface is currently in French. Select **Essayer la démo** to browse demo data or **Ajouter un hôte** to add a Proxmox endpoint. [Full user guide in French](docs/guide-utilisation.md) · [Security policy](SECURITY.md)
