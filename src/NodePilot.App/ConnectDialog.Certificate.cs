using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class ConnectDialog
{
    private void ApproveCertificate(ServerCertificateReview certificate)
    {
        if (!certificate.Pin.IsFor(ReadEndpoint()))
            throw new ArgumentException("Le certificat proposé appartient à une autre adresse ou à un autre port.");
        certificatePin = certificate.Pin;
        authority = null;
        ShowApprovedCertificate();
    }

    private void ShowApprovedCertificate()
    {
        var fingerprint = certificatePin!.Sha256;
        certificateName.Text = $"Certificat approuvé pour cet hôte · {fingerprint[..12]}…";
        certificateName.ToolTip = fingerprint;
    }

    private void UseWindowsCertificates()
    {
        authority = null;
        certificatePin = null;
        certificateName.Text = "Certificats de confiance Windows";
        certificateName.ToolTip = null;
    }

    private void ClearCertificateReview()
    {
        pendingCertificate = null;
        reviewCertificate.Visibility = Visibility.Collapsed;
    }

    private bool ConfirmCertificate(ServerCertificateReview certificate)
    {
        var dialog = new Window
        {
            Owner = this, Title = "Vérifier le certificat du serveur", Width = 585,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = BackgroundColor,
            Foreground = TextColor, Icon = Icon
        };
        var content = new StackPanel { Margin = new Thickness(22) };
        content.Children.Add(Line("Vérifier le certificat du serveur", TextColor, 21, FontWeights.SemiBold));
        AddDetail("Adresse et port", certificate.Pin.Origin);
        AddDetail("Nom du certificat", certificate.Subject);
        AddDetail("Émis par", certificate.Issuer);
        AddDetail("Valide jusqu’au", certificate.ExpiresAt.ToString("g", CultureInfo.CurrentCulture));
        if (certificate.NameMismatch)
            AddDetail("Nom différent", "Le certificat ne couvre pas le nom saisi. Vérifie que l’empreinte appartient à ce serveur.");

        var fingerprint = new TextBox
        {
            Text = certificate.Pin.Sha256, IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.Wrap
        };
        content.Children.Add(Field("_Empreinte SHA-256", fingerprint));

        var guidance = Line("Compare cette empreinte avec celle obtenue via un accès de confiance au serveur.", MutedColor, 13);
        guidance.Margin = new Thickness(0, 9, 0, 0);
        content.Children.Add(guidance);
        var verified = new CheckBox { Content = "J’ai vérifié l’empreinte du certificat", Foreground = TextColor, Margin = new Thickness(0, 11, 0, 0) };
        content.Children.Add(verified);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        actions.Children.Add(new Button { Content = "Annuler", IsCancel = true, Style = test.Style });
        var confirm = new Button
        {
            Content = "Approuver et retester", Style = test.Style, IsEnabled = false, IsDefault = true,
            Margin = new Thickness(8, 0, 0, 0)
        };
        verified.Checked += (_, _) => confirm.IsEnabled = true;
        verified.Unchecked += (_, _) => confirm.IsEnabled = false;
        confirm.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(confirm);
        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog() == true;

        void AddDetail(string label, string value)
        {
            var caption = Line(label, MutedColor, 12);
            caption.Margin = new Thickness(0, 8, 0, 0);
            content.Children.Add(caption);
            content.Children.Add(Line(value, TextColor, 13));
        }
    }
}
