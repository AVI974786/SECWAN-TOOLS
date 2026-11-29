using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed record TestedHost(SiteSnapshot Snapshot, ProxmoxClient Client);
internal sealed record HostInput(SiteEndpoint Endpoint, ProxmoxAuthentication Mode, string Login, string Secret,
    byte[]? Authority, Func<ProxmoxSecondFactor, CancellationToken, Task<ProxmoxFactorCode?>>? RequestFactor = null,
    ServerCertificatePin? CertificatePin = null)
{
    public override string ToString() => Endpoint.Name;
}

internal sealed partial class ConnectDialog : Window
{
    private static readonly Brush BackgroundColor = Paint("#141D25");
    private static readonly Brush FieldColor = Paint("#202C35");
    private static readonly Brush TextColor = Paint("#EDF3F6");
    private static readonly Brush MutedColor = Paint("#AEBFCC");
    private static readonly Brush AccentColor = Paint("#F6AB78");
    private static readonly Brush OkColor = Paint("#93DFC4");
    private static readonly Brush ErrorColor = Paint("#FCA59D");

    private readonly TextBox address = new() { MaxLength = 500 };
    private readonly TextBox port = new() { MaxLength = 5 };
    private readonly TextBox name = new() { MaxLength = 80 };
    private readonly TextBox account = new() { MaxLength = 256 };
    private readonly TextBox realm = new() { Text = "pam", MaxLength = 80 };
    private readonly TextBox tokenId = new() { MaxLength = 256 };
    private readonly PasswordBox secret = new() { MaxLength = 1024 };
    private readonly CheckBox remember = new();
    private readonly RadioButton passwordMode = new() { Content = "Identifiant et mot de passe", GroupName = "ProxmoxAuthentication" };
    private readonly RadioButton tokenMode = new() { Content = "Jeton API", GroupName = "ProxmoxAuthentication" };
    private readonly TextBlock endpointPreview = Line("", MutedColor, 12);
    private readonly TextBlock certificateName = new() { Text = "Certificats de confiance Windows", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly Button test;
    private readonly Button save;
    private readonly StackPanel fields;
    private readonly Expander tls;
    private readonly Button reviewCertificate;
    private readonly HostProfile? original;
    private readonly CancellationTokenSource closing = new();
    private readonly Func<HostInput, CancellationToken, Task<TestedHost>> probe;
    private readonly Action<HostProfile> commit;
    private byte[]? authority;
    private ServerCertificatePin? certificatePin;
    private ServerCertificateReview? pendingCertificate;
    private string? savedSecret;
    private HostInput? verifiedInput;
    private TestedHost? verified;
    private bool closed;

    public ConnectDialog(Style actionStyle, HostProfile? profile, Func<HostInput, CancellationToken, Task<TestedHost>> probe,
        Action<HostProfile> commit)
    {
        original = profile;
        this.probe = probe;
        this.commit = commit;
        Title = profile is null ? "Ajouter un hôte Proxmox" : "Reconnecter un hôte Proxmox";
        Icon = BrandMark.Draw(32);
        Width = 600;
        MinWidth = 480;
        MaxHeight = Math.Max(385, SystemParameters.WorkArea.Height - 38);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        Background = BackgroundColor;
        Foreground = TextColor;
        FontFamily = new FontFamily("Segoe UI");
        ShowInTaskbar = false;
        UseLayoutRounding = true;

        var layout = new DockPanel { Margin = new Thickness(24, 19, 24, 18) };
        var footer = new StackPanel { Margin = new Thickness(0, 13, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(new Border
        {
            Padding = new Thickness(12, 9, 12, 9), Background = FieldColor, CornerRadius = new CornerRadius(8), Child = status
        });

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Annuler", Style = actionStyle, IsCancel = true };
        test = new Button { Content = "Tester la connexion", Style = actionStyle, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        save = new Button
        {
            Content = profile is null ? "Ajouter l’hôte" : "Enregistrer et reconnecter",
            Style = actionStyle, Foreground = Paint("#221A16"), Background = AccentColor,
            BorderBrush = AccentColor, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = false
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(test);
        buttons.Children.Add(save);
        footer.Children.Add(buttons);

        fields = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        layout.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        fields.Children.Add(Line(Title, TextColor, 25, FontWeights.SemiBold));
        var instruction = Line("Renseigne l’adresse de Proxmox, puis teste la connexion.", MutedColor, 13);
        instruction.Margin = new Thickness(0, 4, 0, 4);
        fields.Children.Add(instruction);

        var target = new DockPanel();
        var portField = Field("_Port HTTPS", port);
        portField.Width = 112;
        portField.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(portField, Dock.Right);
        target.Children.Add(portField);
        target.Children.Add(Field("_Adresse Proxmox", address));
        fields.Children.Add(target);
        endpointPreview.Margin = new Thickness(0, 4, 0, 0);
        fields.Children.Add(endpointPreview);
        AddField("_Nom d’affichage · facultatif", name);

        var modes = new WrapPanel { Margin = new Thickness(0, 13, 0, 2) };
        passwordMode.Foreground = tokenMode.Foreground = TextColor;
        tokenMode.Margin = new Thickness(16, 0, 0, 0);
        modes.Children.Add(passwordMode);
        modes.Children.Add(tokenMode);
        fields.Children.Add(modes);

        var accountFields = new DockPanel();
        var realmField = Field("_Domaine", realm);
        realmField.Width = 132;
        realmField.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(realmField, Dock.Right);
        accountFields.Children.Add(realmField);
        accountFields.Children.Add(Field("_Identifiant", account));
        realm.ToolTip = "pam pour les comptes Linux, pve pour les comptes Proxmox VE, ou le domaine configuré sur le serveur.";
        fields.Children.Add(accountFields);
        var tokenField = Field("_Identifiant du jeton API", tokenId, "Par exemple supervision@pve!nodepilot.");
        fields.Children.Add(tokenField);
        var secretField = Field("_Mot de passe", secret);
        var secretLabel = (Label)secretField.Children[0];
        fields.Children.Add(secretField);
        var hint = Line("", MutedColor, 12);
        hint.Margin = new Thickness(0, 4, 0, 0);
        fields.Children.Add(hint);
        remember.Foreground = TextColor;
        remember.Margin = new Thickness(0, 9, 0, 1);
        remember.ToolTip = "Le secret est chiffré et lié à ton compte Windows. NodePilot pourra reconnecter cet hôte au démarrage.";
        fields.Children.Add(remember);

        tls = new Expander { Header = "Certificat privé · facultatif", Foreground = TextColor, Margin = new Thickness(0, 10, 0, 0) };
        var tlsBody = new StackPanel { Margin = new Thickness(16, 4, 0, 2) };
        tls.Content = tlsBody;
        tlsBody.Children.Add(Line("Charge la CA privée du cluster ou approuve le certificat du serveur à partir de son empreinte après un test.", MutedColor, 12));
        certificateName.Foreground = MutedColor;
        certificateName.Margin = new Thickness(0, 5, 0, 0);
        tlsBody.Children.Add(certificateName);
        var caButtons = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        var pick = new Button { Content = "Choisir la CA…", Style = actionStyle };
        var clear = new Button { Content = "Utiliser Windows", Style = actionStyle, Margin = new Thickness(8, 0, 0, 0) };
        reviewCertificate = new Button
        {
            Content = "Examiner le certificat…", Style = actionStyle, Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left
        };
        reviewCertificate.Click += async (_, _) =>
        {
            if (pendingCertificate is not { } offered || !ConfirmCertificate(offered)) return;
            ApproveCertificate(offered);
            await TestAsync();
        };
        tlsBody.Children.Add(reviewCertificate);
        caButtons.Children.Add(pick);
        caButtons.Children.Add(clear);
        tlsBody.Children.Add(caButtons);
        var browser = new Button
        {
            Content = "Ouvrir cette adresse dans le navigateur", Style = actionStyle,
            Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left
        };
        browser.Click += (_, _) =>
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(ReadEndpoint().Origin.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception error) when (error is ArgumentException or Win32Exception)
            {
                SetStatus("Impossible d’ouvrir cette adresse HTTPS. Vérifie l’hôte et le port.", ErrorColor);
            }
        };
        tlsBody.Children.Add(browser);
        fields.Children.Add(tls);
        Content = new Border { Background = BackgroundColor, Child = layout };

        if (profile is not null)
        {
            address.Text = profile.Address;
            address.IsReadOnly = true;
            port.Text = new Uri(profile.Address).Port.ToString(CultureInfo.InvariantCulture);
            port.IsReadOnly = true;
            name.Text = profile.Name;
            if (profile.Mode == ProxmoxAuthentication.Password)
            {
                var identity = profile.Login.Split('@', 2);
                account.Text = identity[0];
                if (identity.Length == 2) realm.Text = identity[1];
            }
            else tokenId.Text = profile.TokenId;
            authority = profile.Authority;
            certificatePin = profile.CertificatePin;
            if (certificatePin is not null) ShowApprovedCertificate();
            else if (authority is not null) certificateName.Text = "CA privée enregistrée pour cet hôte";
            try { savedSecret = profile.GetSecret(); }
            catch (CryptographicException) { }
            remember.IsChecked = savedSecret is not null;
        }

        tokenMode.IsChecked = profile?.Mode == ProxmoxAuthentication.ApiToken;
        passwordMode.IsChecked = tokenMode.IsChecked != true;
        void UpdateForm()
        {
            var password = Mode == ProxmoxAuthentication.Password;
            accountFields.Visibility = password ? Visibility.Visible : Visibility.Collapsed;
            tokenField.Visibility = password ? Visibility.Collapsed : Visibility.Visible;
            secretLabel.Content = password ? "_Mot de passe" : "_Secret du jeton";
            AutomationProperties.SetName(secret, password ? "Mot de passe" : "Secret du jeton");
            remember.Content = password ? "Mémoriser le mot de passe sur ce PC" : "Mémoriser le secret du jeton sur ce PC";
            var boundSecret = false;
            try { boundSecret = CanReuseSecret(CurrentLogin()); } catch (ArgumentException) { }
            hint.Text = boundSecret ? "Laisse ce champ vide pour utiliser le secret mémorisé."
                : password ? "Utilise le mot de passe de ton compte Proxmox." : "Saisis le secret UUID fourni à la création du jeton.";
            realm.IsEnabled = !account.Text.Contains('@');
            endpointPreview.Text = "Port automatique · 8006 pour un nom d’hôte, 443 pour une URL HTTPS sans port.";
            if (!string.IsNullOrWhiteSpace(address.Text))
            {
                try
                {
                    var endpoint = ReadEndpoint();
                    if (certificatePin is not null && !certificatePin.IsFor(endpoint)) UseWindowsCertificates();
                    endpointPreview.Text = $"Destination HTTPS · {endpoint.Origin.Host} · Port {endpoint.Origin.Port}";
                }
                catch (ArgumentException error) { endpointPreview.Text = error.Message; }
            }
            ResetTest();
        }
        void ChangeMode()
        {
            secret.Clear();
            remember.IsChecked = original?.Mode == Mode && savedSecret is not null;
            UpdateForm();
        }

        Loaded += (_, _) => (profile is null ? (Control)address : Mode == ProxmoxAuthentication.Password ? account : tokenId).Focus();
        test.Click += async (_, _) => await TestAsync();
        save.Click += (_, _) => SaveVerified();
        address.TextChanged += (_, _) => UpdateForm();
        port.TextChanged += (_, _) => UpdateForm();
        name.TextChanged += (_, _) => ResetTest();
        tokenId.TextChanged += (_, _) => UpdateForm();
        account.TextChanged += (_, _) => UpdateForm();
        realm.TextChanged += (_, _) => UpdateForm();
        passwordMode.Checked += (_, _) => ChangeMode();
        tokenMode.Checked += (_, _) => ChangeMode();
        secret.PasswordChanged += (_, _) => ResetTest();
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "Choisir le certificat racine", Filter = "Certificats PEM ou DER (*.pem;*.crt;*.cer;*.der)|*.pem;*.crt;*.cer;*.der|Tous les fichiers|*.*" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                using var stream = File.OpenRead(dialog.FileName);
                if (stream.Length is <= 0 or > 65536) throw new ArgumentException("Sélectionne un certificat racine de 64 Kio maximum.");
                var data = new byte[(int)stream.Length];
                stream.ReadExactly(data);
                authority = ProxmoxClient.ReadAuthority(data);
                certificatePin = null;
                certificateName.Text = $"CA privée · {Path.GetFileName(dialog.FileName)}";
                certificateName.ToolTip = null;
                ResetTest();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                SetStatus($"Certificat non chargé. {error.Message}", ErrorColor);
            }
        };
        clear.Click += (_, _) =>
        {
            UseWindowsCertificates();
            ResetTest();
        };
        Closed += (_, _) =>
        {
            closed = true;
            closing.Cancel();
            closing.Dispose();
            DiscardTest();
            savedSecret = null;
            secret.Clear();
        };
        UpdateForm();
    }

    public TestedHost? Result { get; private set; }

    private ProxmoxAuthentication Mode => tokenMode.IsChecked == true ? ProxmoxAuthentication.ApiToken : ProxmoxAuthentication.Password;

    private SiteEndpoint ReadEndpoint()
    {
        var text = port.Text.Trim();
        if (text.Length == 0) return SiteEndpoint.Create(address.Text, name.Text);
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var selected) || selected is < 1 or > 65535)
            throw new ArgumentException("Le port doit être compris entre 1 et 65535.");
        return SiteEndpoint.Create(address.Text, name.Text, selected);
    }

    private string CurrentLogin() => Mode == ProxmoxAuthentication.Password ? ProxmoxAccount.Normalize(account.Text, realm.Text)
        : tokenId.Text.Trim();

    private bool CanReuseSecret(string login) => savedSecret is not null && original?.Mode == Mode && original.Login == login;

    private Task<ProxmoxFactorCode?> RequestFactorAsync(ProxmoxSecondFactor methods, CancellationToken cancellationToken) =>
        Dispatcher.InvokeAsync(() => PromptSecondFactor(methods), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task;

    private ProxmoxFactorCode? PromptSecondFactor(ProxmoxSecondFactor methods)
    {
        var dialog = new Window
        {
            Owner = this, Title = "Double authentification Proxmox", Width = 435, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Background = BackgroundColor, Foreground = TextColor, Icon = Icon
        };
        var content = new StackPanel { Margin = new Thickness(19) };
        content.Children.Add(Line("Confirmer la connexion", TextColor, 20, FontWeights.SemiBold));
        var guidance = Line("", MutedColor, 13);
        guidance.Margin = new Thickness(0, 5, 0, 3);
        content.Children.Add(guidance);
        var totp = new RadioButton
        {
            Content = "Application TOTP", GroupName = "SecondFactor", Foreground = TextColor,
            IsChecked = methods.HasFlag(ProxmoxSecondFactor.Totp)
        };
        var recovery = new RadioButton
        {
            Content = "Code de secours", GroupName = "SecondFactor", Foreground = TextColor,
            IsChecked = !methods.HasFlag(ProxmoxSecondFactor.Totp), Margin = new Thickness(13, 0, 0, 0)
        };
        if (methods == (ProxmoxSecondFactor.Totp | ProxmoxSecondFactor.Recovery))
        {
            var choices = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
            choices.Children.Add(totp);
            choices.Children.Add(recovery);
            content.Children.Add(choices);
        }
        var code = new PasswordBox { MaxLength = 32 };
        content.Children.Add(Field("_Code", code));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = "Annuler", Style = test.Style, IsCancel = true });
        var confirm = new Button
        {
            Content = "Vérifier le code", Style = test.Style, IsDefault = true, IsEnabled = false,
            Margin = new Thickness(8, 0, 0, 0)
        };
        actions.Children.Add(confirm);
        content.Children.Add(actions);
        ProxmoxSecondFactor SelectedMethod() => totp.IsChecked == true ? ProxmoxSecondFactor.Totp : ProxmoxSecondFactor.Recovery;
        void Update()
        {
            guidance.Text = SelectedMethod() == ProxmoxSecondFactor.Totp
                ? "Saisis le code temporaire affiché dans ton application d’authentification."
                : "Saisis l’un des codes de secours Proxmox à usage unique.";
            confirm.IsEnabled = ProxmoxFactorCode.IsValid(SelectedMethod(), code.Password.Trim());
        }
        totp.Checked += (_, _) => { code.Clear(); Update(); };
        recovery.Checked += (_, _) => { code.Clear(); Update(); };
        code.PasswordChanged += (_, _) => Update();
        confirm.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => code.Focus();
        dialog.Content = content;
        Update();
        return dialog.ShowDialog() == true ? new ProxmoxFactorCode(SelectedMethod(), code.Password) : null;
    }

    private async Task TestAsync()
    {
        DiscardTest();
        ClearCertificateReview();
        SetTesting(true);
        SetStatus("Connexion à Proxmox et vérification des droits de lecture…", MutedColor);
        try
        {
            var endpoint = ReadEndpoint();
            var login = CurrentLogin();
            var credential = secret.Password;
            if (credential.Length == 0 && CanReuseSecret(login)) credential = savedSecret!;
            if (Mode == ProxmoxAuthentication.ApiToken) credential = credential.Trim();
            if (login.Length == 0) throw new ArgumentException("Saisis l’identifiant du jeton API.");
            if (credential.Length == 0) throw new ArgumentException(Mode == ProxmoxAuthentication.Password
                ? "Saisis le mot de passe Proxmox." : "Saisis le secret du jeton API.");
            var input = new HostInput(endpoint, Mode, login, credential, authority, RequestFactorAsync, certificatePin);
            var result = await probe(input, closing.Token);
            if (closed)
            {
                result.Client.Dispose();
                return;
            }
            verified = result;
            verifiedInput = input;
            var count = result.Snapshot.Resources.Count;
            var summary = count == 0
                ? "Aucune ressource visible. Vérifie les droits de lecture du compte Proxmox."
                : $"{count} ressource{(count == 1 ? "" : "s")} visible{(count == 1 ? "" : "s")}.";
            var factorStatus = result.Client.UsedSecondFactor ? " · 2FA validée" : "";
            SetStatus($"Connexion validée · {result.Snapshot.Version}{factorStatus}\n{input.Endpoint.Origin.AbsoluteUri} · Port {input.Endpoint.Origin.Port}\n{summary}", OkColor);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception error) when (error is ArgumentException or ProxmoxException)
        {
            if (error is ProxmoxException { Cause: ConnectionError.Tls } tlsError)
            {
                pendingCertificate = tlsError.Certificate;
                reviewCertificate.Visibility = pendingCertificate is null ? Visibility.Collapsed : Visibility.Visible;
                tls.IsExpanded = true;
                _ = tls.Dispatcher.InvokeAsync(() => tls.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            SetStatus(error.Message, ErrorColor);
        }
        finally { if (!closed) SetTesting(false); }
    }

    private bool CommitVerified()
    {
        if (verified is null || verifiedInput is not { } input) return false;
        try
        {
            commit(HostProfile.Create(input, remember.IsChecked == true, verified.Client.UsedSecondFactor));
            Result = verified;
            verified = null;
            verifiedInput = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            var message = error is CryptographicException
                ? "Windows n’a pas pu protéger le secret. Décoche la mémorisation pour enregistrer l’hôte."
                : $"Impossible d’enregistrer l’hôte sur ce PC. {error.Message}";
            SetStatus(message, ErrorColor);
            return false;
        }
    }

    private void SaveVerified()
    {
        if (CommitVerified()) DialogResult = true;
    }

    private void SetTesting(bool testing)
    {
        fields.IsEnabled = !testing;
        test.IsEnabled = !testing;
        test.Content = testing ? "Test en cours…" : "Tester la connexion";
        save.IsEnabled = !testing && verified is not null;
        test.IsDefault = !save.IsEnabled;
        save.IsDefault = save.IsEnabled;
    }

    private void ResetTest()
    {
        if (closed) return;
        DiscardTest();
        ClearCertificateReview();
        SetTesting(false);
        SetStatus("Teste la connexion pour activer l’enregistrement.", MutedColor);
    }

    private void DiscardTest()
    {
        verified?.Client.Dispose();
        verified = null;
        verifiedInput = null;
    }

    private void SetStatus(string message, Brush color)
    {
        status.Text = message;
        status.Foreground = color;
        var peer = UIElementAutomationPeer.FromElement(status);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void AddField(string label, Control field) => fields.Children.Add(Field(label, field));

    private static StackPanel Field(string label, Control field, string? help = null)
    {
        var panel = new StackPanel();
        panel.Children.Add(new Label { Content = label, Target = field, Foreground = TextColor, Padding = new Thickness(0, 10, 0, 3) });
        AutomationProperties.SetName(field, label.Replace("_", "", StringComparison.Ordinal));
        field.Background = FieldColor;
        field.Foreground = TextColor;
        field.BorderBrush = Paint("#475B68");
        field.Padding = new Thickness(9, 6, 9, 6);
        field.FontSize = 14;
        field.MinHeight = 34;
        if (field is TextBox text) text.CaretBrush = TextColor;
        if (field is PasswordBox password) password.CaretBrush = TextColor;
        panel.Children.Add(field);
        if (help is null) return panel;
        var hint = Line(help, MutedColor, 12);
        hint.Margin = new Thickness(0, 3, 0, 0);
        panel.Children.Add(hint);
        return panel;
    }

    private static TextBlock Line(string text, Brush color, double size, FontWeight? weight = null) =>
        new() { Text = text, Foreground = color, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap };

    private static Brush Paint(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }
}
