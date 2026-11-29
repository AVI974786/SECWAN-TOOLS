using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace NodePilot.App;

internal sealed class ImportDialog : Window
{
    private readonly RemoteProfile[] existing;
    private readonly List<ImportItem> imported = [];
    private readonly List<ImportNote> notes = [];
    private readonly DataGrid preview;
    private readonly TextBlock summary;
    private readonly TextBlock problems;
    private readonly Expander issuePanel;
    private readonly Button commit;
    private ImportRow[] rows = [];
    private bool loading;
    private bool closed;
    private bool bulkSelection;

    public ImportDialog(FrameworkElement theme, IEnumerable<RemoteProfile> existing, Action<List<RemoteProfile>> save)
    {
        this.existing = existing.ToArray();
        var action = (Style)theme.FindResource("Action");
        var muted = (Brush)theme.FindResource("Muted");
        var accent = (Brush)theme.FindResource("Accent");
        var text = Paint("#EAF0F4");
        var background = Paint("#141D25");
        Title = "Importer des connexions";
        Width = 880;
        Height = 600;
        MinWidth = 670;
        MinHeight = 440;
        MaxHeight = Math.Max(440, SystemParameters.WorkArea.Height - 32);
        Background = background;
        Foreground = text;
        Icon = BrandMark.Draw(32);
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;

        var layout = new DockPanel { Margin = new Thickness(22, 17, 22, 16) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(new TextBlock { Text = Title, FontSize = 26, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock
        {
            Text = "mRemoteNG, Devolutions RDM, PuTTY, MobaXterm, OpenSSH, Remmina, RDP, CSV et JSON.",
            Foreground = muted, FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        var sources = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
        header.Children.Add(sources);
        var choose = new Button { Content = "Choisir des fichiers…", Style = action };
        var putty = new Button { Content = "Lire PuTTY sur ce PC", Style = action, Margin = new Thickness(7, 0, 0, 0) };
        var reset = new Button { Content = "Vider l’aperçu", Style = action, Margin = new Thickness(7, 0, 0, 0) };
        sources.Children.Add(choose);
        sources.Children.Add(putty);
        sources.Children.Add(reset);
        var all = new Button { Content = "Tout cocher", Style = action, Margin = new Thickness(7, 0, 0, 0) };
        var none = new Button { Content = "Tout décocher", Style = action, Margin = new Thickness(7, 0, 0, 0) };
        sources.Children.Add(all);
        sources.Children.Add(none);
        reset.Click += (_, _) => { imported.Clear(); notes.Clear(); ShowPreview(); };
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);

        var footer = new DockPanel { Margin = new Thickness(0, 13, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "Fermer", IsCancel = true, Style = action });
        commit = new Button
        {
            Style = action, Content = "Importer", Foreground = Brushes.Black, Background = accent, BorderBrush = accent,
            IsDefault = true, FontWeight = FontWeights.SemiBold, MinWidth = 92, Margin = new Thickness(8, 0, 0, 0)
        };
        buttons.Children.Add(commit);
        summary = new TextBlock { Foreground = muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        footer.Children.Add(summary);

        issuePanel = new Expander { Foreground = accent, Margin = new Thickness(0, 9, 0, 0) };
        DockPanel.SetDock(issuePanel, Dock.Bottom);
        layout.Children.Add(issuePanel);
        var problemBox = new ScrollViewer { MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(1, 5, 0, 0) };
        issuePanel.Content = problemBox;
        problems = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Paint("#F5BB89"), FontSize = 12 };
        problemBox.Content = problems;

        var panel = new Grid();
        layout.Children.Add(panel);
        preview = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = Paint("#18212A"), Foreground = text, RowBackground = Paint("#18212A"), AlternatingRowBackground = Paint("#1C2933"),
            BorderBrush = Paint("#344452"), HorizontalGridLinesBrush = Paint("#344452"), GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            BorderThickness = new Thickness(1), RowHeight = 32, ColumnHeaderHeight = 30
        };
        AutomationProperties.SetName(preview, "Aperçu des profils à importer");
        var columnHeader = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        columnHeader.Setters.Add(new Setter(Control.BackgroundProperty, Paint("#23323E")));
        columnHeader.Setters.Add(new Setter(Control.ForegroundProperty, text));
        columnHeader.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 0, 4, 0)));
        preview.ColumnHeaderStyle = columnHeader;
        var toggle = new Style(typeof(CheckBox));
        toggle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center));
        toggle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        toggle.Setters.Add(new Setter(UIElement.IsEnabledProperty, new Binding(nameof(ImportRow.Available))));
        var template = new FrameworkElementFactory(typeof(CheckBox));
        template.SetValue(FrameworkElement.StyleProperty, toggle);
        template.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(ImportRow.Include)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        preview.Columns.Add(new DataGridTemplateColumn { Header = "Choix", Width = 58, CellTemplate = new DataTemplate { VisualTree = template } });
        Column("Profil", nameof(ImportRow.Name), 147);
        Column("Type", nameof(ImportRow.Type), 55);
        Column("Adresse", nameof(ImportRow.Address), 154);
        Column("Port", nameof(ImportRow.Port), 72);
        Column("Dossier", nameof(ImportRow.Folder), 127);
        Column("Source", nameof(ImportRow.Source), 91);
        Column("État", nameof(ImportRow.Status), 98);
        panel.Children.Add(preview);

        commit.Click += (_, _) =>
        {
            var selected = rows.Where(row => row.Include).Select(row => row.Change.Profile).ToList();
            if (selected.Count == 0) return;
            try
            {
                save(selected);
                DialogResult = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowError(error.Message);
            }
        };
        Content = new Border { Background = background, Child = layout };
        Closed += (_, _) => closed = true;
        choose.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = RemoteImport.FileFilter, Multiselect = true, Title = "Choisir les carnets à importer" };
            if (picker.ShowDialog(this) != true) return;
            var paths = picker.FileNames;
            if (paths.Length > 40)
            {
                ShowError("Sélectionne jusqu’à 40 fichiers par opération.");
                return;
            }
            await LoadAsync(() => RemoteImport.Read(paths));
        };
        putty.Click += async (_, _) => await LoadAsync(RemoteImport.ReadLocalPutty);
        Loaded += (_, _) => choose.Focus();
        ShowPreview();

        async Task LoadAsync(Func<ImportBatch> read)
        {
            if (loading) return;
            loading = true;
            sources.IsEnabled = false;
            preview.IsEnabled = false;
            commit.IsEnabled = false;
            summary.Text = "Lecture des profils…";
            try
            {
                var batch = await Task.Run(read);
                if (!closed) AddBatch(batch);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (!closed) ShowError("Impossible de lire cette source.");
            }
            finally
            {
                loading = false;
                if (!closed)
                {
                    sources.IsEnabled = true;
                    preview.IsEnabled = true;
                    UpdateSelection();
                }
            }
        }

        void Column(string label, string property, double width)
        {
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(7, 0, 2, 0)));
            cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            preview.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(property), Width = width, ElementStyle = cell, IsReadOnly = true });
        }
    }

    internal void AddBatch(ImportBatch batch)
    {
        var capacity = Math.Max(0, RemoteImport.PreviewLimit - imported.Count);
        imported.AddRange(batch.Profiles.Take(capacity));
        notes.AddRange(batch.Notes.Take(100));
        if (batch.Profiles.Count > capacity) notes.Add(new("Aperçu", "Limite de 8 000 profils par import. Procède en plusieurs lots."));
        ShowPreview();
    }

    internal static string DuplicateKey(RemoteProfile item)
    {
        var user = item.Protocol == RemoteProtocol.Rdp ? item.User.ToUpperInvariant() : item.User;
        return $"{item.Protocol}\n{item.Host.TrimEnd('.').ToUpperInvariant()}\n{item.Port}\n{user}\n{item.Route}";
    }

    internal sealed record ImportChange(ImportItem Item, RemoteProfile Profile, bool Available, int? OldPort);

    internal static ImportChange[] PlanChanges(IReadOnlyList<RemoteProfile> existing, IReadOnlyList<ImportItem> incoming)
    {
        var identities = new HashSet<string>(existing.Select(DuplicateKey), StringComparer.Ordinal);
        var candidates = incoming.Select(item => new ImportChange(item, item.Profile, identities.Add(DuplicateKey(item.Profile)), null)).ToArray();
        var saved = existing.ToLookup(RepairKey, StringComparer.Ordinal);
        var custom = candidates.Where(row => row.Available && row.Profile.Port != RemoteAddress.DefaultPort(row.Profile.Protocol))
            .ToLookup(row => RepairKey(row.Profile), StringComparer.Ordinal);

        return candidates.Select(row =>
        {
            var key = RepairKey(row.Profile);
            if (!row.Available || !row.Item.PortProvided || row.Profile.Port == RemoteAddress.DefaultPort(row.Profile.Protocol) ||
                custom[key].Count() != 1 || saved[key].Count() != 1) return row;
            var original = saved[key].Single();
            return original.Port == RemoteAddress.DefaultPort(original.Protocol)
                ? row with { Profile = original with { Port = row.Profile.Port }, OldPort = original.Port }
                : row;
        }).ToArray();
    }

    private static string RepairKey(RemoteProfile item)
    {
        var folder = string.Join("/", item.Group.Split(['/', '\\'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        return $"{DuplicateKey(item with { Port = 0 })}\n{folder.ToUpperInvariant()}\n{item.Name.Trim().ToUpperInvariant()}";
    }

    private void ShowPreview()
    {
        var previous = rows.ToDictionary(row => row.Item.Profile.Id, row => row.Include);
        rows = PlanChanges(existing, imported).Select(change => new ImportRow(change,
            previous.GetValueOrDefault(change.Item.Profile.Id, true), UpdateSelection)).ToArray();
        preview.ItemsSource = rows;
        problems.Text = string.Join("\n", notes.Select(note => $"{note.Source} · {note.Message}"));
        issuePanel.Header = notes.Count == 0 ? "Données récupérées"
            : notes.Count == 1 ? "1 point à vérifier" : $"{notes.Count} points à vérifier";
        if (notes.Count == 0)
            problems.Text = "« Défaut » indique un port absent de la source. « Corriger le port » met à jour le profil existant. Les mots de passe et les clés privées restent dans leur application d’origine.";
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (bulkSelection) return;
        var ready = rows.Count(row => row.Include);
        var duplicates = rows.Count(row => !row.Available);
        var updates = rows.Count(row => row.Include && row.Change.OldPort is not null);
        commit.IsEnabled = ready != 0 && !loading;
        commit.Content = ready == 0 ? "Importer" : updates == 0 ? $"Importer {ready}" : $"Appliquer {ready}";
        summary.Text = rows.Length == 0 ? "Choisis une source pour afficher son aperçu."
            : $"{ready - updates} à importer · {updates} port(s) à corriger · {duplicates} doublon(s)";
    }

    private void SetAll(bool include)
    {
        bulkSelection = true;
        foreach (var row in rows) row.Include = include;
        bulkSelection = false;
        UpdateSelection();
    }

    private void ShowError(string message)
    {
        issuePanel.Header = "Import interrompu";
        problems.Text = message;
        issuePanel.IsExpanded = true;
    }

    private static Brush Paint(string value) => (Brush)new BrushConverter().ConvertFromString(value)!;

    private sealed class ImportRow(ImportChange change, bool selected, Action changed) : INotifyPropertyChanged
    {
        private bool include = change.Available && selected;
        public ImportChange Change => change;
        public ImportItem Item => change.Item;
        public bool Available => change.Available;
        public string Name => Item.Profile.Name;
        public string Type => Item.Profile.ProtocolLabel;
        public string Address => Item.Profile.Host;
        public string Port => change.OldPort is { } old ? $"{old} → {Item.Profile.Port}" : Item.Profile.Port.ToString();
        public string Folder => Item.Profile.Group;
        public string Source => Item.Source;
        public string Status => !Available ? "Doublon" : change.OldPort is not null ? "Corriger le port" : Item.PortProvided ? "À importer" : "Port par défaut";
        public bool Include
        {
            get => include;
            set
            {
                if (!Available || include == value) return;
                include = value;
                PropertyChanged?.Invoke(this, new(nameof(Include)));
                changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
