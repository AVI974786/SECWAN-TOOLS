using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NodePilot.Core;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private QuickDestination[] QuickDestinations()
    {
        var active = sessions.Select(item => new QuickDestination(item.Name, $"Session {item.Protocol}  ·  {item.Target}",
            item.State, () => SelectSession(item)));
        var profiles = remoteProfiles.OrderByDescending(item => item.Favorite).ThenByDescending(item => item.LastOpened)
            .Select(item => new QuickDestination(item.Name, $"{item.ProtocolLabel}  ·  {item.Target}  ·  {FolderPath(item.Group)}",
                item.User, () => LaunchSavedRemote(item)));
        var inventory = snapshots.SelectMany(site => site.Resources.Select(resource =>
        {
            var title = $"{resource.KindLabel}  ·  {site.Name}  ·  {resource.Node}  ·  {resource.Id}";
            if (resource.IsGuest && !resource.IsTemplate && !site.IsDemo && clients.ContainsKey(site.Id))
                return new QuickDestination(resource.Name, "Console Proxmox  ·  " + title, resource.Status,
                    () => OpenConsoleSession(new GuestConsoleTarget(site.Id, site.Name, resource)));
            return new QuickDestination(resource.Name, title, resource.Status, () =>
            {
                Find<RadioButton>("ProxmoxTab").IsChecked = true;
                SelectInventoryEntry(new InventoryEntry(site, resource));
            });
        }));
        return active.Concat(profiles).Concat(inventory).ToArray();
    }

    private void OpenQuickAccess()
    {
        var destinations = QuickDestinations();
        var dialog = new Window
        {
            Owner = this, Title = "Accès direct", Width = 635, Height = 484, MinWidth = 440, MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = new SolidColorBrush(Color.FromRgb(20, 29, 37)),
            Foreground = Brushes.White, ShowInTaskbar = false, Icon = Icon
        };
        var layout = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "Accès direct", FontSize = 24, FontWeight = FontWeights.SemiBold });
        var input = new TextBox
        {
            FontSize = 15, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 7, 10, 7),
            Foreground = Brushes.White, CaretBrush = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(28, 39, 49))
        };
        AutomationProperties.SetName(input, "Rechercher une machine, un profil ou une session");
        input.ToolTip = "Nom de la machine, VMID, hôte, port, dossier ou utilisateur.";
        header.Children.Add(input);
        layout.Children.Add(header);

        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var action = (Style)surface.FindResource("Action");
        var open = new Button { Content = "Ouvrir", Style = action, IsDefault = true };
        DockPanel.SetDock(open, Dock.Right);
        footer.Children.Add(open);
        var caption = new TextBlock { Foreground = (Brush)surface.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center };
        footer.Children.Add(caption);
        layout.Children.Add(footer);

        var results = new ListBox
        {
            Foreground = Brushes.White, Background = dialog.Background, BorderThickness = new Thickness(0)
        };
        results.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(results, "Destinations disponibles");
        results.ItemTemplate = (DataTemplate)surface.FindResource("QuickDestination");
        layout.Children.Add(results);
        dialog.Content = layout;

        QuickDestination? selected = null;
        input.TextChanged += (_, _) => Refresh();
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is not (Key.Up or Key.Down) || results.Items.Count == 0) return;
            results.SelectedIndex = Math.Clamp(results.SelectedIndex + (args.Key == Key.Up ? -1 : 1), 0, results.Items.Count - 1);
            results.ScrollIntoView(results.SelectedItem);
            args.Handled = true;
        };
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            dialog.Close();
        };
        results.SelectionChanged += (_, _) => open.IsEnabled = results.SelectedItem is QuickDestination;
        results.MouseDoubleClick += (_, args) =>
        {
            if (ItemsControl.ContainerFromElement(results, args.OriginalSource as DependencyObject) is ListBoxItem) Accept();
        };
        open.Click += (_, _) => Accept();
        dialog.Loaded += (_, _) => input.Focus();
        Refresh();
        if (dialog.ShowDialog() != true || selected is null) return;
        try { selected.Open(); }
        catch (Exception error) when (IsSessionError(error)) { ReportSessionError(error); }

        void Accept()
        {
            if (results.SelectedItem is not QuickDestination destination) return;
            selected = destination;
            dialog.DialogResult = true;
        }

        void Refresh()
        {
            var matches = FindQuickDestinations(destinations, input.Text).ToArray();
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length == 0 ? -1 : 0;
            open.IsEnabled = matches.Length != 0;
            caption.Text = matches.Length == 0 ? "Aucune destination trouvée." : "↑ ↓  Choisir    ·    Entrée  Ouvrir    ·    Échap  Fermer";
        }
    }

    private static IEnumerable<QuickDestination> FindQuickDestinations(IEnumerable<QuickDestination> destinations, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return destinations.Where(item => words.All(word => Contains($"{item.Name} {item.Detail} {item.Keywords}", word)))
            .OrderByDescending(item => words.Length != 0 && item.Name.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase))
            .Take(50);
        static bool Contains(string value, string word) => value.Contains(word, StringComparison.CurrentCultureIgnoreCase);
    }

    private sealed record QuickDestination(string Name, string Detail, string Keywords, Action Open);
}
