using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace NodePilot.App;

internal sealed class RemoteDialog : Window
{
    private readonly ComboBox protocol;
    private readonly TextBox target = new() { MaxLength = 450 };
    private readonly TextBox user = new() { MaxLength = 128 };
    private readonly TextBox key = new() { IsReadOnly = true };
    private readonly TextBox name = new() { MaxLength = 100 };
    private readonly TextBox route = new() { MaxLength = 450 };
    private readonly TextBox group = new() { MaxLength = 80 };
    private readonly CheckBox favorite = new() { Content = "Ajouter aux favoris", Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock error;
    private readonly RemoteProfile? original;

    public RemoteDialog(FrameworkElement theme, RemoteProfile? original, RemoteProtocol preferred, string? guestName, string? site,
        bool quick, Action<RemoteProfile> submit, string? selectedFolder = null, string? title = null)
    {
        this.original = original;
        var action = (Style)theme.FindResource("Action");
        var muted = (Brush)theme.FindResource("Muted");
        var accent = (Brush)theme.FindResource("Accent");
        var foreground = new SolidColorBrush(Color.FromRgb(234, 240, 244));
        var panel = new SolidColorBrush(Color.FromRgb(31, 43, 53));
        Foreground = foreground;
        Background = new SolidColorBrush(Color.FromRgb(20, 29, 37));
        Icon = BrandMark.Draw(32);
        Width = 535;
        Title = title ?? (quick ? "Connexion rapide" : original is null ? "Nouveau profil" : "Modifier le profil");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(390, SystemParameters.WorkArea.Height - 34);
        ShowInTaskbar = false;

        var layout = new DockPanel { Margin = new Thickness(23, 18, 23, 19) };
        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        error = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 157)), Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(error, System.Windows.Automation.AutomationLiveSetting.Polite);
        footer.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(actions);
        actions.Children.Add(new Button { Style = action, Content = "Annuler", IsCancel = true });
        var apply = new Button
        {
            Style = action, Content = quick ? "_Lancer" : "_Enregistrer", IsDefault = true, Background = accent,
            Foreground = Brushes.Black, BorderBrush = accent, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0)
        };
        actions.Children.Add(apply);

        var form = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        layout.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        form.Children.Add(new TextBlock { Text = Title, FontSize = 24, FontWeight = FontWeights.SemiBold });
        if (guestName is not null)
            form.Children.Add(new TextBlock { Text = $"Machine Proxmox liée · {guestName} · {site}", Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        protocol = new ComboBox
        {
            ItemsSource = new string[] { "SSH · Terminal", "RDP · Bureau à distance" },
            Style = (Style)theme.FindResource("ChartFilter"),
            Foreground = foreground, MinHeight = 34, SelectedIndex = (int)(original?.Protocol ?? preferred)
        };
        Field(form, "_Protocole", protocol);
        protocol.IsEnabled = guestName is null;
        Field(form, "_Serveur et port", target);
        var hint = new TextBlock { Foreground = muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        form.Children.Add(hint);
        var account = new Label { Content = "_Utilisateur SSH · facultatif", Target = user, Foreground = foreground, Padding = new Thickness(0, 9, 0, 3) };
        form.Children.Add(account);
        ConfigureField(user);
        form.Children.Add(user);
        var routeLabel = new Label { Target = route, Foreground = foreground, Padding = new Thickness(0, 9, 0, 3) };
        form.Children.Add(routeLabel);
        ConfigureField(route);
        form.Children.Add(route);

        var ssh = new StackPanel();
        form.Children.Add(ssh);
        var keyRow = new DockPanel();
        var browse = new Button { Style = action, Content = "Parcourir…", Margin = new Thickness(6, 0, 0, 0) };
        var clear = new Button { Style = action, Content = "Effacer", Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        keyRow.Children.Add(clear);
        keyRow.Children.Add(browse);
        keyRow.Children.Add(key);
        Field(ssh, "Clé privée _OpenSSH · facultative", key, keyRow);
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "Choisir la clé privée SSH" };
            if (dialog.ShowDialog(this) == true) key.Text = dialog.FileName;
        };
        clear.Click += (_, _) => key.Clear();

        if (!quick)
        {
            Field(form, "_Nom du profil", name);
            Field(form, "_Dossier · facultatif", group);
            favorite.Foreground = foreground;
            form.Children.Add(favorite);
        }
        target.Text = original?.Target ?? "";
        user.Text = original?.User ?? "";
        key.Text = original?.KeyFile ?? "";
        route.Text = original?.Route ?? "";
        name.Text = original?.Name ?? guestName ?? "";
        group.Text = original?.Group ?? selectedFolder ?? (guestName is null ? "" : site ?? "");
        favorite.IsChecked = original?.Favorite;

        void UpdateProtocol()
        {
            var isSsh = protocol.SelectedIndex == (int)RemoteProtocol.Ssh;
            ssh.Visibility = isSsh ? Visibility.Visible : Visibility.Collapsed;
            account.Content = isSsh ? "_Utilisateur SSH · facultatif" : "_Utilisateur RDP · facultatif";
            routeLabel.Content = isSsh ? "_Bastion SSH · facultatif" : "_Passerelle RD Gateway · facultative";
            route.ToolTip = isSsh ? "Par exemple ops@bastion.exemple.net:2222." : "Par exemple rdg.exemple.net.";
            hint.Text = isSsh ? "Exemple  admin@serveur.exemple.net:2222. Port par défaut 22."
                : "Exemple  pc.exemple.net:3389. Windows te demandera les identifiants.";
        }
        protocol.SelectionChanged += (_, _) => UpdateProtocol();
        UpdateProtocol();
        apply.Click += (_, _) =>
        {
            try
            {
                submit(Read(quick));
                DialogResult = true;
            }
            catch (Exception failure) when (failure is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                error.Text = failure.Message;
                error.Visibility = Visibility.Visible;
            }
        };
        Loaded += (_, _) => target.Focus();
        Content = layout;

        void Field(Panel parent, string label, Control control, FrameworkElement? element = null)
        {
            parent.Children.Add(new Label { Content = label, Target = control, Foreground = foreground, Padding = new Thickness(0, 9, 0, 3) });
            ConfigureField(control);
            parent.Children.Add(element ?? control);
        }

        void ConfigureField(Control control)
        {
            control.MinHeight = 34;
            if (control is TextBox box)
            {
                box.Background = panel;
                box.Foreground = foreground;
                box.CaretBrush = foreground;
                box.BorderBrush = new SolidColorBrush(Color.FromRgb(73, 96, 113));
                box.Padding = new Thickness(8, 6, 8, 5);
            }
        }
    }

    private RemoteProfile Read(bool quick)
    {
        var selected = (RemoteProtocol)protocol.SelectedIndex;
        var (host, port, inlineUser) = RemoteAddress.Parse(target.Text, selected);
        var login = RemoteAddress.ValidateUser(user.Text, selected);
        if (inlineUser.Length != 0 && login.Length != 0 && inlineUser != login)
            throw new ArgumentException("Indique un seul utilisateur SSH ou utilise le même nom dans les deux champs.");
        var label = name.Text.Trim();
        var profile = new RemoteProfile(original?.Id ?? Guid.NewGuid(), label.Length == 0 ? host : label, selected, host,
            port, inlineUser.Length == 0 ? login : inlineUser, selected == RemoteProtocol.Ssh ? key.Text : "", group.Text.Trim(),
            favorite.IsChecked == true, original?.LastOpened, original?.Guest, RemoteAddress.ValidateRoute(route.Text, selected));
        if (!RemoteAddress.IsValid(profile))
            throw new ArgumentException(quick ? "Vérifie les paramètres de connexion." : "Vérifie le nom, le dossier et les paramètres du profil.");
        return profile;
    }
}
