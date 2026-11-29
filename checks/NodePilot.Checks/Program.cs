using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.Checks;

internal static partial class Program
{
    private const string TokenId = "reader@pve!inventory";
    private const string Secret = "00000000-0000-4000-8000-000000000001";
    private static readonly SiteEndpoint Endpoint = SiteEndpoint.Create("https://pve.example.test:8006", "Lab");

    private static async Task Main()
    {
        await VerifyAccountSignInAsync();
        await VerifyHttpsPortAsync();
        var demo = DemoInventory.Create(DateTimeOffset.Now);
        Check(Inventory.Find(demo, ResourceView.Guests, "101").Length == 2, "Same VMID across demo sites");
        Check(Inventory.Find(demo, ResourceView.Guests, "101", "demo-lab").Single().Resource.Name == "labo-update", "Site filter");
        Check(Inventory.Find(demo, ResourceView.Storage, "ZFS").Single().Resource.Kind == ResourceKind.Storage, "Storage filter");
        Check(Inventory.Find(demo, ResourceView.Guests, "ovh cloud").Length == 1, "Multi-term search");
        var capacity = Metrics.Current(demo, new HashSet<string>());
        Check(capacity.Cpu.Measured == 3 && capacity.Cpu.Total == 4 && Math.Abs(capacity.Cpu.Fraction!.Value - .15) < .0001,
            "CPU is weighted by core capacity and excludes offline rows");
        Check(Math.Abs(capacity.Memory.Fraction!.Value - 41d / 112) < .0001, "Memory is weighted by capacity");
        var stale = new HashSet<string> { "demo-ovh" };
        Check(Metrics.Current(demo, stale).Cpu.Measured == 1, "Stale site excluded from totals");
        Check(Metrics.Alerts(demo, stale).Single().Entry.Resource.Name == "pve-lab-02", "Stale alerts are excluded");
        Check(Metrics.Alerts(demo, new HashSet<string>()).Select(alert => alert.Entry.Resource.Name)
            .SequenceEqual(new[] { "pve-lab-02", "local-lvm" }), "Operational alert ordering");
        Check(SiteEndpoint.Create("pve.example.test", "").Origin == Endpoint.Origin, "Bare host defaults to 8006");
        Check(SiteEndpoint.Create("192.0.2.10:8443", "").Origin.Port == 8443, "Custom port kept");
        Check(SiteEndpoint.Create("::1", "").Origin.AbsoluteUri == "https://[::1]:8006/", "IPv6 defaults to 8006");
        Check(SiteEndpoint.Create("pve.example.test:443", "").Origin.Port == 443, "Bare host with explicit 443");
        Check(SiteEndpoint.Create("https://pve.example.test/#v1:0:4", "").Origin.AbsoluteUri == "https://pve.example.test/",
            "Browser URL retains default HTTPS port and discards navigation state");
        foreach (var address in new[]
        {
            "http://pve.example.test", "https://reader:secret@pve.example.test",
            "https://pve.example.test/api", "https://pve.example.test/?q=1"
        })
        {
            try { SiteEndpoint.Create(address, ""); throw new InvalidOperationException("Invalid origin accepted."); }
            catch (ArgumentException) { }
        }

        using var good = Client(request =>
        {
            Check(request.Method == HttpMethod.Get, "Only read requests");
            Check(request.RequestUri?.Authority == Endpoint.Origin.Authority, "Bound origin");
            Check(request.Headers.GetValues("Authorization").Single() == $"PVEAPIToken={TokenId}={Secret}", "Auth format");
            return request.RequestUri?.AbsolutePath switch
            {
                "/api2/json/version" => Reply(HttpStatusCode.OK, """{"data":{"version":"9.2.1"}}"""),
                "/api2/json/cluster/resources" => Reply(HttpStatusCode.OK, """
                    {"data":[
                      {"type":"node","node":"pve-one","status":"online","maxcpu":"16"},
                      {"type":"qemu","node":"pve-one","name":"web","vmid":102,"status":"running","cpu":0.18},
                      {"type":"lxc","node":"pve-one","vmid":220,"status":"stopped","maxmem":"2147483648"},
                      {"type":"storage","node":"pve-one","storage":"local","status":"available","disk":100,"maxdisk":200},
                      {"type":"pool","name":"Ignored"}
                    ]}
                    """),
                "/api2/json/nodes/pve-one/rrddata" when request.RequestUri.Query == "?timeframe=day&cf=AVERAGE"
                    => Reply(HttpStatusCode.OK, """
                        {"data":[{"time":210,"cpu":0.4,"memused":50,"memtotal":100,"netin":3,"netout":2,"iowait":0.04},
                                 {"time":150},{"time":90,"cpu":"0.2"},{"memused":999},{"time":-1}]}
                        """),
                "/api2/json/nodes/pve-one/qemu/102/rrddata" when request.RequestUri.Query == "?timeframe=week&cf=AVERAGE"
                    => Reply(HttpStatusCode.OK, """{"data":[{"time":90,"mem":1,"maxmem":4,"diskread":5,"diskwrite":7}]}"""),
                "/api2/json/nodes/pve-one/lxc/220/rrddata" when request.RequestUri.Query == "?timeframe=hour&cf=AVERAGE"
                    => Reply(HttpStatusCode.OK, """{"data":[]}"""),
                _ => throw new InvalidOperationException("Unexpected API route.")
            };
        });
        var result = await good.ReadInventoryAsync();
        Check(result.Version == "PVE 9.2.1" && result.Resources.Count == 4 && !result.IsDemo, "Snapshot mapping");
        Check(result.Resources.Single(r => r.Id == "102") is { Running: true, MaxDisk: null }, "Missing metric stays unknown");
        Check(result.Resources.Single(r => r.Id == "220").MaxMemory == 2147483648L, "Numeric string mapping");
        Check(result.Resources.Single(r => r.Kind == ResourceKind.Node).CpuCapacity == 16, "Node CPU capacity mapping");

        var vm = result.Resources.Single(r => r.Id == "102");
        var lxc = result.Resources.Single(r => r.Id == "220");
        var vmConsole = good.GuestConsoleUri(vm);
        Check(vmConsole.GetLeftPart(UriPartial.Path) == "https://pve.example.test:8006/" &&
            vmConsole.Query.Length == 0 && vmConsole.Fragment == "#v1:0:=qemu%2F102:4:::::8::", "QEMU console route");
        Check(good.GuestConsoleUri(lxc).Fragment == "#v1:0:=lxc%2F220:4::::::=consolejs:", "LXC console route");
        using var remote = new ProxmoxClient(SiteEndpoint.Create("https://pve-remote.example.test", "Remote"),
            TokenId, Secret, new StubHandler(_ => throw new InvalidOperationException("Console link must not call API.")));
        var remoteConsole = remote.GuestConsoleUri(vm);
        Check(remoteConsole.Host == "pve-remote.example.test" && remoteConsole.Fragment == vmConsole.Fragment,
            "Same VMID on different sites");
        foreach (var ineligible in new[] { vm with { Id = "102:8" }, vm with { IsTemplate = true }, vm with { Kind = ResourceKind.Node } })
        {
            try { good.GuestConsoleUri(ineligible); throw new InvalidOperationException("Invalid console target accepted."); }
            catch (ArgumentException) { }
        }

        var node = await good.ReadMetricsAsync("pve-one", ResourceKind.Node, "pve-one", MetricsPeriod.Day);
        var cpu = Metrics.Series(node, MetricKind.Cpu);
        Check(cpu.Length == 3 && cpu[1].Value is null, "RRD holes kept and invalid timestamps ignored");
        var summary = Metrics.Summarize(cpu);
        Check(summary.Observations == 2 && summary.Latest == .4 && Math.Abs(summary.Average!.Value - .3) < .0001 &&
            summary.Peak == .4, "RRD statistics ignore unknown values");
        Check(Metrics.Series(node, MetricKind.Network).Last().Value == 5 && Metrics.Series(node, MetricKind.Memory).Last().Value == .5, "RRD node units");
        var guest = await good.ReadMetricsAsync("pve-one", ResourceKind.Qemu, "102", MetricsPeriod.Week);
        Check(Metrics.Series(guest, MetricKind.Memory).Single().Value == .25 &&
            Metrics.Series(guest, MetricKind.DiskThroughput).Single().Value == 12, "Legacy guest RAM and disk rate");
        var container = await good.ReadMetricsAsync("pve-one", ResourceKind.Container, "220", MetricsPeriod.Hour);
        Check(Metrics.Summarize(Metrics.Series(container, MetricKind.Cpu)).Observations == 0, "Empty RRD stays unknown");

        await Reject(HttpStatusCode.Unauthorized, ConnectionError.Unauthorized);
        await Reject(HttpStatusCode.Forbidden, ConnectionError.Forbidden);
        await Reject(HttpStatusCode.Redirect, ConnectionError.Redirect);
        await Reject(HttpStatusCode.OK, ConnectionError.Api);
        await RejectTransport(HttpRequestError.NameResolutionError, ConnectionError.Dns);
        await RejectTransport(HttpRequestError.SecureConnectionError, ConnectionError.Tls);
        VerifyAuthority();
        Console.WriteLine("PASS · Inventaire, agrégats, alertes, historiques RRD, liens console et garde-fous HTTP.");
    }

    private static async Task RejectTransport(HttpRequestError failure, ConnectionError expected)
    {
        using var client = Client(_ => throw new HttpRequestException(failure, "fixture"));
        try { await client.ReadInventoryAsync(); }
        catch (ProxmoxException ex) when (ex.Cause == expected) { return; }
        throw new InvalidOperationException($"Expected {expected}.");
    }

    private static void VerifyAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=NodePilot fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var leaf = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        try { ProxmoxClient.ReadAuthority(leaf.RawData); throw new InvalidOperationException("An end-entity certificate was accepted as a CA."); }
        catch (ArgumentException) { }
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Check(ProxmoxClient.ReadAuthority(Encoding.UTF8.GetBytes(ca.ExportCertificatePem())).SequenceEqual(ca.RawData), "Root CA PEM import");
        using var scoped = new ProxmoxClient(Endpoint, TokenId, Secret, ca.RawData);
    }

    private static async Task Reject(HttpStatusCode status, ConnectionError expected)
    {
        using var client = Client(_ => Reply(status, "untrusted error body"));
        try { await client.ReadInventoryAsync(); }
        catch (ProxmoxException ex) when (ex.Cause == expected)
        {
            Check(!ex.Message.Contains("untrusted", StringComparison.Ordinal), "Server body never shown");
            return;
        }
        throw new InvalidOperationException($"Expected {expected}.");
    }

    private static ProxmoxClient Client(Func<HttpRequestMessage, HttpResponseMessage> response) =>
        new(Endpoint, TokenId, Secret, new StubHandler(response));

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request));
    }
}
