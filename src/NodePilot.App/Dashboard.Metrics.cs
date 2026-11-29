using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private readonly MetricPlot plot = new();
    private bool settingTrendNodes;
    private TrendKey? activeTrend;
    private TrendResult? history;
    private DateTimeOffset? lastTrendFailure;
    private string trendError = "";
    private CancellationTokenSource? trendRequest;

    private void InitializeMetrics()
    {
        Find<ContentControl>("TrendPlot").Content = plot;
        var metric = Find<ComboBox>("TrendMetric");
        SetMetricOptions(false);
        var period = Find<ComboBox>("TrendPeriod");
        period.ItemsSource = new Choice<MetricsPeriod>[]
        {
            new(MetricsPeriod.Hour, "1 h"), new(MetricsPeriod.Day, "24 h"), new(MetricsPeriod.Week, "7 j")
        };
        period.SelectedIndex = 0;
        Find<ComboBox>("TrendNode").SelectionChanged += async (_, _) =>
        {
            if (settingTrendNodes) return;
            SetMetricOptions(Find<ComboBox>("TrendNode").SelectedItem is TrendTarget { Kind: not ResourceKind.Node });
            await UpdateTrendAsync();
        };
        metric.SelectionChanged += async (_, _) => await UpdateTrendAsync();
        period.SelectionChanged += async (_, _) => await UpdateTrendAsync();
    }

    private void SetMetricOptions(bool isGuest)
    {
        var metric = Find<ComboBox>("TrendMetric");
        var extra = isGuest ? new Choice<MetricKind>(MetricKind.DiskThroughput, "Débit disque") : new(MetricKind.IoWait, "Attente E/S");
        if (metric.ItemsSource is Choice<MetricKind>[] current && current[^1] == extra) return;
        var previous = (metric.SelectedItem as Choice<MetricKind>)?.Value ?? MetricKind.Cpu;
        var options = new Choice<MetricKind>[]
        {
            new(MetricKind.Cpu, "CPU"), new(MetricKind.Memory, "RAM"), new(MetricKind.Network, "Réseau total"), extra
        };
        var wasSetting = settingTrendNodes;
        settingTrendNodes = true;
        metric.ItemsSource = options;
        metric.SelectedItem = options.FirstOrDefault(option => option.Value == previous) ?? options[0];
        settingTrendNodes = wasSetting;
    }

    private void RenderOverview(SiteSnapshot[] sites)
    {
        var show = view == ResourceView.Overview;
        Find<Grid>("MetricCards").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Find<Grid>("Insights").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            StopTrendRequest();
            return;
        }

        var capacities = Metrics.Current(sites, failedSites);
        SetText("CpuTotal", Percent(capacities.Cpu.Fraction));
        SetText("CpuCoverage", $"{capacities.Cpu.Measured}/{capacities.Cpu.Total} nœuds mesurés");
        SetText("MemoryTotal", Percent(capacities.Memory.Fraction));
        SetText("MemoryCoverage", capacities.Memory.Measured == 0 ? "Aucune mesure"
            : $"{capacities.Memory.Used / 1_073_741_824:N1} / {capacities.Memory.Available / 1_073_741_824:N0} Gio · {capacities.Memory.Measured}/{capacities.Memory.Total}");

        var resources = sites.Where(site => !failedSites.Contains(site.Id)).SelectMany(site => site.Resources).ToArray();
        var guests = resources.Where(resource => resource.IsGuest).ToArray();
        var active = guests.Count(resource => resource.Running);
        var stopped = guests.Count(resource => resource.Status == "stopped");
        var unknown = guests.Length - active - stopped;
        SetText("GuestCount", guests.Length == 0 ? "—" : $"{active} / {guests.Length}");
        SetText("GuestBreakdown", guests.Length == 0 ? "Aucune machine observée" : $"{stopped} à l’arrêt" +
            (unknown == 0 ? "" : $" · {unknown} sans état"));
        var pools = resources.Where(resource => resource.Kind == ResourceKind.Storage && resource.Status == "available")
            .Select(resource => Metrics.Ratio(resource.Disk, resource.MaxDisk)).Where(value => value.HasValue).ToArray();
        SetText("PoolCount", pools.Length == 0 ? "—" : pools.Count(usage => usage >= Metrics.HighUsage).ToString());
        SetText("PoolCoverage", pools.Length == 0 ? "Aucune mesure" : $"{pools.Length} stockages mesurés");
        RenderAlerts(sites);
        UpdateTrendNodes(sites);
    }

    private void RenderAlerts(SiteSnapshot[] sites)
    {
        var alerts = Metrics.Alerts(sites, failedSites);
        var stale = sites.Count(site => failedSites.Contains(site.Id));
        var panel = Find<StackPanel>("AlertItems");
        panel.Children.Clear();
        SetText("AlertTitle", alerts.Length == 0 ? "À surveiller" : $"À surveiller · {alerts.Length}");
        SetText("AlertNote", stale > 0 ? $"{stale} site(s) sans relevé récent."
            : alerts.Length == 0 ? "Aucun seuil dépassé dans les données disponibles." : "Ouvrir une ressource");
        foreach (var alert in alerts.Take(3))
        {
            var reason = new TextBlock { Text = alert.Reason, FontSize = 11, Foreground = alert.Critical ? FaultState : UnknownState,
                TextTrimming = TextTrimming.CharacterEllipsis };
            var target = new TextBlock { Text = $"{alert.Entry.Resource.Name} · {alert.Entry.Site.Name}",
                FontSize = 11, Foreground = NeutralState, TextTrimming = TextTrimming.CharacterEllipsis };
            var content = new StackPanel();
            content.Children.Add(reason);
            content.Children.Add(target);
            var button = new Button
            {
                Style = (Style)surface.FindResource("Action"),
                Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7, 3, 7, 3),
                MinHeight = 34,
                Margin = new Thickness(0, 0, 0, 3),
                ToolTip = $"{alert.Reason} · {target.Text}"
            };
            AutomationProperties.SetName(button, (string)button.ToolTip);
            button.Click += (_, _) => SelectInventoryEntry(alert.Entry);
            panel.Children.Add(button);
        }
        if (alerts.Length > 3)
            panel.Children.Add(new TextBlock { Text = $"+ {alerts.Length - 3} dans Nœuds / Stockage", Foreground = NeutralState, FontSize = 11, Margin = new Thickness(2, 3, 0, 0) });
    }

    private void SelectInventoryEntry(InventoryEntry entry)
    {
        settingTrendNodes = true;
        try
        {
            search.Clear();
            siteFilter.SelectedItem = siteFilter.Items.OfType<SiteChoice>().First(choice => choice.Id == entry.Site.Id);
            var target = entry.Resource.Kind switch
            {
                ResourceKind.Storage => "StorageNav", ResourceKind.Node => "NodesNav", _ => "GuestsNav"
            };
            Find<RadioButton>(target).IsChecked = true;
            var row = grid.Items.OfType<ResourceRow>().FirstOrDefault(row => SameResource(row.Entry, entry));
            if (row is not null)
            {
                grid.SelectedItem = row;
                grid.ScrollIntoView(row);
                grid.Focus();
            }
        }
        finally { settingTrendNodes = false; }
    }

    private void UpdateTrendNodes(SiteSnapshot[] sites)
    {
        var selector = Find<ComboBox>("TrendNode");
        var available = sites.SelectMany(site => site.Resources.Where(resource => resource.Kind != ResourceKind.Storage)
            .Select(resource => new TrendTarget(site.Id, resource.Node, resource.Kind, resource.Id, site.IsDemo,
                resource.Status == "online", resource.Kind == ResourceKind.Node
                    ? $"Nœud · {resource.Name} · {site.Name}"
                    : $"{resource.KindLabel} {resource.Id} · {resource.Name} · {site.Name}")))
            .OrderByDescending(target => target.IsOnline).ThenBy(target => target.Kind != ResourceKind.Node)
            .ThenBy(target => target.Label).ToArray();
        var previous = selector.SelectedItem as TrendTarget;
        if (selector.ItemsSource is not TrendTarget[] current || !current.SequenceEqual(available))
        {
            settingTrendNodes = true;
            selector.ItemsSource = available;
            selector.SelectedItem = available.FirstOrDefault(target => previous is not null &&
                target.SiteId == previous.SiteId && target.Kind == previous.Kind && target.Id == previous.Id)
                ?? available.FirstOrDefault();
            settingTrendNodes = false;
        }
        SetMetricOptions(selector.SelectedItem is TrendTarget { Kind: not ResourceKind.Node });
        _ = UpdateTrendAsync();
    }

    private void OpenSelectedMetrics()
    {
        if (grid.SelectedItem is not ResourceRow row) return;
        Find<RadioButton>("OverviewNav").IsChecked = true;
        var selector = Find<ComboBox>("TrendNode");
        var target = selector.Items.OfType<TrendTarget>().FirstOrDefault(item =>
            item.SiteId == row.Entry.Site.Id && item.Kind == row.Entry.Resource.Kind && item.Id == row.Entry.Resource.Id);
        if (target is null) return;
        selector.SelectedItem = target;
        selector.Focus();
    }

    private async Task UpdateTrendAsync()
    {
        if (settingTrendNodes || view != ResourceView.Overview) return;
        var metric = ((Choice<MetricKind>)Find<ComboBox>("TrendMetric").SelectedItem).Value;
        var period = ((Choice<MetricsPeriod>)Find<ComboBox>("TrendPeriod").SelectedItem).Value;
        if (Find<ComboBox>("TrendNode").SelectedItem is not TrendTarget target)
        {
            StopTrendRequest();
            ShowTrend(null, period, metric, "Aucune ressource visible", "");
            return;
        }

        var now = DateTimeOffset.Now;
        var key = new TrendKey(target.SiteId, target.Node, target.Kind, target.Id, period);
        if (activeTrend != key)
        {
            StopTrendRequest();
            activeTrend = key;
            history = null;
            lastTrendFailure = null;
            trendError = "";
        }
        if (target.IsDemo)
        {
            history ??= new(Metrics.Demo(target.Label, period, now), now);
            ShowTrend(history, period, metric, "Mesure absente", "Simulation");
            return;
        }
        var stale = failedSites.Contains(target.SiteId);
        var note = stale ? "Site sans relevé récent" : "Proxmox · moyennes par intervalle";
        if (history is not null || lastTrendFailure is not null)
            ShowTrend(history, period, metric, trendError.Length == 0 ? "Aucun point mesuré" : "Historique indisponible",
                trendError.Length == 0 ? note : trendError);
        if (stale)
        {
            if (history is null && lastTrendFailure is null) ShowTrend(null, period, metric, "Site indisponible", note);
            return;
        }
        var lastAttempt = lastTrendFailure ?? history?.FetchedAt;
        if (trendRequest is not null || (lastAttempt is { } checkedAt && now - checkedAt < TimeSpan.FromSeconds(45)))
            return;
        if (!clients.TryGetValue(target.SiteId, out var client)) return;
        if (history is null) ShowTrend(null, period, metric, "Chargement…", note);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shuttingDown.Token);
        trendRequest = cancellation;
        try
        {
            var samples = await client.ReadMetricsAsync(target.Node, target.Kind, target.Id, period, cancellation.Token);
            if (trendRequest != cancellation) return;
            history = new(samples, DateTimeOffset.Now);
            lastTrendFailure = null;
            trendError = "";
        }
        catch (ProxmoxException error) when (trendRequest == cancellation)
        {
            lastTrendFailure = DateTimeOffset.Now;
            trendError = history is not null ? "Actualisation en échec · Derniers points conservés"
                : error.Cause != ConnectionError.Forbidden ? error.Message
                : target.Kind == ResourceKind.Node ? "Vérifie le droit Sys.Audit sur le nœud." : "Vérifie le droit VM.Audit sur cette machine.";
        }
        catch (ProxmoxException) { }
        catch (OperationCanceledException) { }
        finally
        {
            if (trendRequest == cancellation)
            {
                trendRequest = null;
                metric = ((Choice<MetricKind>)Find<ComboBox>("TrendMetric").SelectedItem).Value;
                ShowTrend(history, period, metric, trendError.Length == 0 ? "Aucun point mesuré" : "Historique indisponible",
                    trendError.Length == 0 ? note : trendError);
            }
        }
    }

    private void StopTrendRequest()
    {
        var pending = trendRequest;
        trendRequest = null;
        pending?.Cancel();
    }

    private void ShowTrend(TrendResult? result, MetricsPeriod period, MetricKind metric, string empty, string note)
    {
        var end = result?.FetchedAt ?? DateTimeOffset.Now;
        var start = end - Metrics.Duration(period);
        var points = result is null ? [] : Metrics.Series(result.Samples.Where(sample => sample.Time >= start && sample.Time <= end), metric);
        var summary = Metrics.Summarize(points);
        plot.Update(points, end, period, metric, empty);
        SetText("TrendStats", summary.Observations == 0 ? "Dernier —    Moy. —    Pic —"
            : $"Dernier {MetricPlot.Format(metric, summary.Latest)}    Moy. {MetricPlot.Format(metric, summary.Average)}    Pic {MetricPlot.Format(metric, summary.Peak)}");
        var suffix = summary.LatestAt is { } latest ? $" · {summary.Observations} points · {latest.LocalDateTime:dd/MM HH:mm}" : "";
        SetText("TrendNote", note + suffix);
        AutomationProperties.SetName(plot, Find<TextBlock>("TrendStats").Text + ". " + note + suffix);
    }

    private void SetText(string name, string value)
    {
        var field = Find<TextBlock>(name);
        field.Text = value;
        field.ToolTip = value;
    }

    private sealed record Choice<T>(T Value, string Label);
    private sealed record TrendTarget(string SiteId, string Node, ResourceKind Kind, string Id, bool IsDemo, bool IsOnline, string Label);
    private sealed record TrendKey(string SiteId, string Node, ResourceKind Kind, string Id, MetricsPeriod Period);
    private sealed record TrendResult(MetricSample[] Samples, DateTimeOffset FetchedAt);
}
