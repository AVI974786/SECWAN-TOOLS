using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class Dashboard : Window
{
    private readonly FrameworkElement surface;
    private static readonly Brush GoodState = new SolidColorBrush(Color.FromRgb(147, 223, 196));
    private static readonly Brush FaultState = new SolidColorBrush(Color.FromRgb(252, 165, 157));
    private static readonly Brush NeutralState = new SolidColorBrush(Color.FromRgb(174, 191, 204));
    private static readonly Brush UnknownState = new SolidColorBrush(Color.FromRgb(245, 187, 137));
    private readonly List<SiteSnapshot> snapshots = [];
    private readonly Dictionary<string, ProxmoxClient> clients = [];
    private readonly HashSet<string> failedSites = [];
    private readonly CancellationTokenSource shuttingDown = new();
    private readonly TextBox search;
    private readonly DataGrid grid;
    private readonly ListBox siteFilter;
    private readonly Button connect;
    private readonly Button refresh;
    private readonly Button portal;
    private readonly Button console;
    private ResourceView view;
    private bool updatingSites;
    private bool busy;
    private readonly DispatcherTimer polling = new() { Interval = TimeSpan.FromSeconds(45) };

    public Dashboard(HostProfileStore? profileStore = null, RemoteProfileStore? remoteStore = null)
    {
        this.profileStore = profileStore;
        this.remoteStore = remoteStore;
        Title = "NodePilot · Proxmox et connexions";
        Width = 1320;
        Height = 770;
        MinWidth = 1030;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        using var xaml = typeof(Dashboard).Assembly.GetManifestResourceStream("NodePilot.Dashboard.xaml")
            ?? throw new InvalidOperationException("Interface NodePilot manquante.");
        surface = (FrameworkElement)XamlReader.Load(xaml);
        Content = surface;
        search = Find<TextBox>("Search");
        grid = Find<DataGrid>("Resources");
        siteFilter = Find<ListBox>("Sites");
        connect = Find<Button>("Connect");
        refresh = Find<Button>("Refresh");
        portal = Find<Button>("OpenPortal");
        console = Find<Button>("OpenConsole");

        AddNavigation("OverviewNav", ResourceView.Overview);
        AddNavigation("GuestsNav", ResourceView.Guests);
        AddNavigation("NodesNav", ResourceView.Nodes);
        AddNavigation("StorageNav", ResourceView.Storage);
        search.TextChanged += (_, _) => Render(updateOverview: false);
        grid.SelectionChanged += (_, _) => RenderInspector();
        grid.SizeChanged += (_, _) => ResizeInventoryColumns();
        refresh.Click += async (_, _) => await RefreshAsync();
        portal.Click += (_, _) => OpenPortal();
        console.Click += (_, _) => OpenGuestConsole();
        Find<Button>("OpenMetrics").Click += (_, _) => OpenSelectedMetrics();
        InitializeMetrics();
        polling.Tick += async (_, _) => await RefreshAsync();
        PreviewKeyDown += OnKeyDown;
        Closed += (_, _) =>
        {
            polling.Stop();
            releaseTimer.Stop();
            CloseAllSessions();
            StopTrendRequest();
            shuttingDown.Cancel();
            foreach (var client in clients.Values) client.Dispose();
            shuttingDown.Dispose();
        };

        InitializeHosts();
        InitializeRemoteWorkspace();
        InitializeSessions();
        InitializeMenus();
        InitializeUpdates();
        UpdateSiteOptions();
        Render();
        UpdateButtons();
    }

    private T Find<T>(string name) where T : class =>
        (T)(surface.FindName(name) ?? throw new InvalidOperationException($"Élément XAML introuvable : {name}"));

    private void AddNavigation(string controlName, ResourceView resourceView) =>
        Find<RadioButton>(controlName).Checked += (_, _) =>
        {
            view = resourceView;
            Render();
        };

    private async void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.K && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            args.Handled = true;
            OpenQuickAccess();
            return;
        }
        if (sessionsVisible && args.Key == Key.F11 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            args.Handled = true;
            SetSessionFocus(!sessionFocus);
            return;
        }
        if (Keyboard.FocusedElement is SshTerminal or VncScreen) return;
        if (args.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (sessionsVisible) Find<RadioButton>("RemoteTab").IsChecked = true;
            if (!remoteVisible && snapshots.Count == 0) return;
            var activeSearch = remoteVisible ? RemoteSearch : search;
            activeSearch.Focus();
            activeSearch.SelectAll();
            args.Handled = true;
        }
        else if (args.Key == Key.J && Keyboard.Modifiers == ModifierKeys.Control)
        {
            args.Handled = true;
            OpenQuickRemote();
        }
        else if (args.Key == Key.F5 && !remoteVisible && !sessionsVisible)
        {
            args.Handled = true;
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        if (busy || clients.Count == 0) return;
        SetBusy(true);
        SetStatus("Actualisation des sites connectés…");
        var cancellationToken = shuttingDown.Token;
        try
        {
            var errors = new Dictionary<string, string>();
            foreach (var (id, client) in clients.ToArray())
            {
                if (!IsCurrentClient(id, client)) continue;
                try
                {
                    var snapshot = await client.ReadInventoryAsync(cancellationToken);
                    ApplyInventory(id, client, snapshot);
                }
                catch (Exception error) when (!IsCurrentClient(id, client) && error is
                    (ObjectDisposedException or OperationCanceledException or ProxmoxException)) { }
                catch (ProxmoxException ex)
                {
                    failedSites.Add(id);
                    errors[id] = $"{snapshots.Find(item => item.Id == id)?.Name ?? id} · {ex.Message}";
                }
            }
            if (cancellationToken.IsCancellationRequested || clients.Count == 0) return;
            Render();
            var visibleErrors = errors.Where(error => clients.ContainsKey(error.Key)).Select(error => error.Value).ToArray();
            SetStatus(visibleErrors.Length == 0
                ? $"Inventaire actualisé · {DateTime.Now:HH:mm:ss}"
                : string.Join(" | ", visibleErrors) + " · Dernières données conservées.");
        }
        catch (OperationCanceledException) { }
        finally { SetBusy(false); }
    }

    private bool IsCurrentClient(string id, ProxmoxClient client) =>
        clients.TryGetValue(id, out var current) && ReferenceEquals(current, client);

    private void ApplyInventory(string id, ProxmoxClient client, SiteSnapshot snapshot)
    {
        if (!IsCurrentClient(id, client)) return;
        var index = snapshots.FindIndex(item => item.Id == id);
        if (index < 0) return;
        snapshots[index] = snapshot;
        failedSites.Remove(id);
    }

    private void UpdateSiteOptions(string? preferredSite = null)
    {
        updatingSites = true;
        var selectedSite = preferredSite ?? (siteFilter.SelectedItem as SiteChoice)?.Id;
        var choices = new List<SiteChoice> { new(null, "Tous les sites") };
        choices.AddRange(snapshots.Select(site => new SiteChoice(site.Id, site.Name)));
        siteFilter.ItemsSource = choices;
        siteFilter.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selectedSite) ?? choices[0];
        updatingSites = false;
    }

    private void Render(bool updateOverview = true)
    {
        var siteId = (siteFilter.SelectedItem as SiteChoice)?.Id;
        var relevantSites = snapshots.Where(site => siteId is null || site.Id == siteId).ToArray();
        if (updateOverview) RenderOverview(relevantSites);
        var (title, table) = view switch
        {
            ResourceView.Guests => ("Machines", "VM et conteneurs"),
            ResourceView.Nodes => ("Nœuds", "Nœuds Proxmox"),
            ResourceView.Storage => ("Stockage", "Pools de stockage"),
            _ => ("Vue d’ensemble", "Machines et conteneurs")
        };
        Find<TextBlock>("Heading").Text = title;
        Find<TextBlock>("TableTitle").Text = table;
        var stale = relevantSites.Count(site => failedSites.Contains(site.Id));
        var scope = $"{relevantSites.Length} {(relevantSites.Length == 1 ? "site" : "sites")}";
        var hasSites = snapshots.Count > 0;
        UpdateProxmoxToolbar();
        Find<Border>("ProxmoxWelcome").Visibility = hasSites ? Visibility.Collapsed : Visibility.Visible;
        Find<Border>("ProxmoxNavigation").Visibility = hasSites ? Visibility.Visible : Visibility.Collapsed;
        Find<Grid>("ProxmoxInventory").Visibility = hasSites ? Visibility.Visible : Visibility.Collapsed;
        Find<Border>("ProxmoxInspector").Visibility = hasSites ? Visibility.Visible : Visibility.Collapsed;
        Find<TextBlock>("Context").Text = relevantSites.Any(site => site.IsDemo) ? $"Démonstration · {scope}"
            : stale == 0 ? $"{scope} · Relevés Proxmox" : $"{scope} · {stale} sans relevé récent";
        var cpuVisibility = view == ResourceView.Storage ? Visibility.Collapsed : Visibility.Visible;
        if (grid.Columns[4].Visibility != cpuVisibility)
        {
            grid.Columns[4].Visibility = cpuVisibility;
            ResizeInventoryColumns();
        }
        grid.Columns[5].Header = view == ResourceView.Storage ? "Utilisé" : "RAM";
        var percentColumn = (DataGridTextColumn)grid.Columns[5];
        var percentProperty = view == ResourceView.Storage ? nameof(ResourceRow.StorageUse) : nameof(ResourceRow.Ram);
        var sortProperty = view == ResourceView.Storage ? nameof(ResourceRow.StorageFraction) : nameof(ResourceRow.MemoryFraction);
        if (percentColumn.SortMemberPath != sortProperty)
        {
            percentColumn.Binding = new System.Windows.Data.Binding(percentProperty);
            percentColumn.SortMemberPath = sortProperty;
        }
        var previous = (grid.SelectedItem as ResourceRow)?.Entry;
        var rows = Inventory.Find(relevantSites, view, search.Text).Select(entry => new ResourceRow(entry)).ToArray();
        grid.ItemsSource = rows;
        grid.SelectedItem = rows.FirstOrDefault(row => SameResource(row.Entry, previous)) ?? rows.FirstOrDefault();
        Find<TextBlock>("ResultCount").Text = $"{rows.Length} {(rows.Length == 1 ? "ressource" : "ressources")}";
        var empty = Find<TextBlock>("Empty");
        empty.Text = siteId is not null && !clients.ContainsKey(siteId) && !relevantSites.Any(site => site.IsDemo)
            ? "Hôte déconnecté. Clique sur Reconnecter dans la liste des hôtes."
            : "Aucune ressource ne correspond à cette vue.";
        empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderInspector();
    }

    private void UpdateProxmoxToolbar()
    {
        var state = !remoteVisible && !sessionsVisible && snapshots.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Find<StackPanel>("ProxmoxTools").Visibility = state;
        Find<Border>("ProxmoxSearchBox").Visibility = state;
    }

    private void ResizeInventoryColumns()
    {
        if (grid.ActualWidth <= 0) return;
        var otherColumns = grid.Columns.Skip(1).Where(column => column.Visibility == Visibility.Visible);
        var width = grid.ActualWidth - otherColumns.Sum(column => column.Width.Value) - SystemParameters.VerticalScrollBarWidth;
        grid.Columns[0].Width = Math.Max(grid.Columns[0].MinWidth, Math.Floor(width));
    }

    private void RenderInspector()
    {
        SetGuestRemoteActions();
        var facts = Find<StackPanel>("SelectedFacts");
        facts.Children.Clear();
        portal.Visibility = Visibility.Collapsed;
        console.Visibility = Visibility.Collapsed;
        var metricsButton = Find<Button>("OpenMetrics");
        metricsButton.Visibility = Visibility.Collapsed;
        var title = Find<TextBlock>("SelectedName");
        var path = Find<TextBlock>("SelectedPath");
        var state = Find<TextBlock>("SelectedState");
        if (grid.SelectedItem is not ResourceRow row)
        {
            title.Text = "Aucune sélection";
            path.Text = "Choisis une ressource dans l’inventaire.";
            state.Text = "";
            return;
        }
        var (site, resource) = row.Entry;
        if (resource.IsGuest)
        {
            console.Visibility = Visibility.Visible;
            console.IsEnabled = !site.IsDemo && !resource.IsTemplate && clients.ContainsKey(site.Id);
            console.ToolTip = site.IsDemo ? "Connecte un site Proxmox pour ouvrir la console."
                : resource.IsTemplate ? "Un modèle ne peut pas ouvrir de console."
                : "Ouvrir la console de cette machine dans les sessions NodePilot.";
        }
        if (resource.Kind != ResourceKind.Storage) metricsButton.Visibility = Visibility.Visible;
        title.Text = resource.Name;
        path.Text = $"{row.Identifier} · {site.Name}\n{resource.Node}";
        state.Text = row.Status;
        state.Foreground = resource.Status switch
        {
            "running" or "online" or "available" => GoodState,
            "offline" or "unavailable" => FaultState,
            "stopped" => NeutralState,
            _ => UnknownState
        };
        var observed = site.IsDemo ? "Simulation"
            : $"{site.ObservedAt.LocalDateTime:HH:mm:ss}" + (failedSites.Contains(site.Id) ? " · Actualisation en échec" : "");
        AddFact(facts, "Dernière observation", observed);
        AddFact(facts, "Version", site.Version);
        if (resource.Kind == ResourceKind.Storage)
        {
            AddFact(facts, "Type", resource.StorageType ?? "Non communiqué");
            AddFact(facts, "Capacité du pool", Bytes(resource.MaxDisk));
            AddFact(facts, "Espace occupé", Bytes(resource.Disk));
            var remaining = resource.MaxDisk - resource.Disk;
            AddFact(facts, "Espace libre estimé", remaining >= 0 ? Bytes(remaining) : "—");
        }
        else
        {
            AddFact(facts, "CPU", row.Cpu);
            AddFact(facts, "Mémoire", $"{Bytes(resource.Memory)} / {Bytes(resource.MaxMemory)}");
            if (resource.Uptime is >= 0 and <= 3155760000)
            {
                var up = TimeSpan.FromSeconds(resource.Uptime.Value);
                AddFact(facts, "Temps de fonctionnement", up.Days > 0 ? $"{up.Days} j {up.Hours} h" : $"{up.Hours} h {up.Minutes} min");
            }
            if (resource.IsGuest)
            {
                AddFact(facts, "Capacité disque rapportée par PVE", Bytes(resource.MaxDisk));
                AddFact(facts, "Systèmes de fichiers de l’invité", "Non observés dans cette vue");
            }
        }
        if (!site.IsDemo) portal.Visibility = Visibility.Visible;
    }

    private static void AddFact(Panel panel, string label, string value)
    {
        panel.Children.Add(new TextBlock
        {
            Text = label, Foreground = new SolidColorBrush(Color.FromRgb(174, 191, 204)),
            FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = value, FontSize = 14, Margin = new Thickness(0, 3, 0, 12),
            TextWrapping = TextWrapping.Wrap
        });
    }

    private void OpenPortal()
    {
        if (grid.SelectedItem is not ResourceRow { Entry.Site.IsDemo: false } row) return;
        OpenPortal(row.Entry.Site.Id);
    }

    private void OpenPortal(string address)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception) { SetStatus("Impossible d’ouvrir Proxmox dans le navigateur par défaut."); }
    }

    private void OpenGuestConsole()
    {
        if (grid.SelectedItem is not ResourceRow { Entry.Site.IsDemo: false } row) return;
        try
        {
            OpenConsoleSession(new GuestConsoleTarget(row.Entry.Site.Id, row.Entry.Site.Name, row.Entry.Resource));
        }
        catch (Exception error) when (IsSessionError(error)) { ReportSessionError(error); }
    }

    private static bool SameResource(InventoryEntry entry, InventoryEntry? previous) =>
        previous is not null && entry.Site.Id == previous.Site.Id && entry.Resource.Id == previous.Resource.Id &&
        entry.Resource.Kind == previous.Resource.Kind;

    private void SetBusy(bool value) { busy = value; UpdateButtons(); }
    private void UpdateButtons()
    {
        connect.IsEnabled = !busy;
        Find<Button>("WelcomeConnect").IsEnabled = !busy;
        refresh.IsEnabled = !busy && clients.Count > 0;
        UpdateHostActions();
    }
    private void SetStatus(string text)
    {
        proxmoxStatus = text;
        RenderWorkspaceStatus();
    }

    internal void VerifyDemo()
    {
        if (snapshots.Count != 0 || Find<Border>("ProxmoxWelcome").Visibility != Visibility.Visible)
            throw new InvalidOperationException("Un premier démarrage doit proposer un espace Proxmox vide.");
        Find<Button>("StartDemo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!Find<TextBlock>("TrendStats").Text.Contains('%') || Find<StackPanel>("AlertItems").Children.Count != 2)
            throw new InvalidOperationException("Le tableau de bord de démonstration est incomplet.");
        var metric = Find<ComboBox>("TrendMetric");
        var period = Find<ComboBox>("TrendPeriod");
        metric.SelectedIndex = 2;
        period.SelectedIndex = 2;
        if (!Find<TextBlock>("TrendStats").Text.Contains("io/s", StringComparison.Ordinal))
            throw new InvalidOperationException("Le graphique réseau ne change pas d’unité.");
        period.SelectedIndex = 0;
        metric.SelectedIndex = 0;
        search.Text = "101";
        if (grid.Items.Count != 2) throw new InvalidOperationException("Le filtre VMID multisite a échoué.");
        search.Clear();
        Find<RadioButton>("StorageNav").IsChecked = true;
        if (grid.Items.Count != 3 || console.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("La vue de stockage est incohérente.");
        Find<RadioButton>("OverviewNav").IsChecked = true;
        if (grid.Items.Count != 5 || refresh.IsEnabled) throw new InvalidOperationException("La vue de démo est incohérente.");
        if (console.Visibility != Visibility.Visible || console.IsEnabled)
            throw new InvalidOperationException("La console de démonstration doit être désactivée.");
        var original = Find<ComboBox>("TrendNode").SelectedItem;
        OpenSelectedMetrics();
        if (metric.Items.OfType<Choice<MetricKind>>().Last().Value != MetricKind.DiskThroughput)
            throw new InvalidOperationException("L’historique de la VM n’affiche pas son débit disque.");
        Find<ComboBox>("TrendNode").SelectedItem = original;
    }

    internal void VerifyDemoRemoval()
    {
        var first = snapshots.First();
        UpdateSiteOptions(first.Id);
        UpdateButtons();
        var remove = Find<Button>("RemoveHost");
        if (!remove.IsEnabled || remove.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Le retrait du site de démonstration doit être disponible.");
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (snapshots.Count != 1 || snapshots.Any(site => site.Id == first.Id) || SelectedSite is not null)
            throw new InvalidOperationException("Le retrait d’un site doit laisser les autres sites de démonstration.");
        var exit = Find<Button>("ExitDemo");
        if (exit.Visibility != Visibility.Visible)
            throw new InvalidOperationException("La sortie de la démo doit être visible même sans site sélectionné.");
        exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (snapshots.Count != 0 || grid.Items.Count != 0 || Find<Border>("ProxmoxWelcome").Visibility != Visibility.Visible)
            throw new InvalidOperationException("La sortie de la démo doit restaurer l’accueil vide.");
    }

    internal static double? Fraction(long? used, long? total) =>
        used is { } amount && total is > 0 ? (double)amount / total.Value : null;

    private static string Bytes(long? value) =>
        value is { } number ? $"{number / 1073741824d:N1} Gio" : "—";

    internal static string Percent(double? value) => value is { } fraction ? fraction.ToString("P0") : "—";

    private sealed record SiteChoice(string? Id, string Name);
}

internal sealed record ResourceRow(InventoryEntry Entry)
{
    public string Name => Entry.Resource.Name;
    public string Site => Entry.Site.Name;
    public string Identifier => Entry.Resource.IsGuest
        ? $"{Entry.Resource.KindLabel} {Entry.Resource.Id}" : Entry.Resource.KindLabel;
    public string Status => Entry.Resource.Status switch
    {
        "running" => "En marche", "stopped" => "Arrêtée", "online" => "En ligne",
        "offline" => "Hors ligne", "available" => "Disponible", "unavailable" => "Indisponible",
        _ => "Inconnu"
    };
    public string Cpu => Dashboard.Percent(Entry.Resource.Cpu);
    public double? MemoryFraction => Dashboard.Fraction(Entry.Resource.Memory, Entry.Resource.MaxMemory);
    public double? StorageFraction => Dashboard.Fraction(Entry.Resource.Disk, Entry.Resource.MaxDisk);
    public string Ram => Dashboard.Percent(MemoryFraction);
    public string StorageUse => Dashboard.Percent(StorageFraction);
}
