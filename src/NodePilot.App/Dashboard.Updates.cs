using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private static readonly string RepositoryFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NodePilot", "update-repository.txt");
    private readonly DispatcherTimer releaseTimer = new() { Interval = TimeSpan.FromHours(12) };
    private string? configuredRepository;
    private PublicRelease? availableRelease;
    private bool checkingRelease;
    private string? ReleaseRepository => PublicReleases.Repository ?? configuredRepository;

    private void InitializeUpdates()
    {
        Find<TextBlock>("BuildLabel").Text = $"NodePilot {PublicReleases.CurrentVersion}";
        Find<Button>("ReleaseNotice").Click += (_, _) =>
        {
            if (availableRelease is { } release) OpenGitHub(release.Page);
        };
        if (PublicReleases.Repository is null)
        {
            try
            {
                if (File.Exists(RepositoryFile) && new FileInfo(RepositoryFile).Length <= 256)
                {
                    var saved = File.ReadAllText(RepositoryFile).Trim();
                    if (PublicReleases.IsRepository(saved)) configuredRepository = saved;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        releaseTimer.Tick += (_, _) => _ = CheckUpdatesAsync(manual: false);
        ContentRendered += StartReleaseChecks;
    }

    private void StartReleaseChecks(object? sender, EventArgs args)
    {
        ContentRendered -= StartReleaseChecks;
        releaseTimer.Start();
        _ = CheckUpdatesAsync(manual: false);
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        var token = shuttingDown.Token;
        if (ReleaseRepository is not { } repository)
        {
            if (manual) ConfigureReleaseRepository();
            return;
        }
        if (checkingRelease)
        {
            if (manual) MessageBox.Show(this, "Une vérification est déjà en cours.", "Mises à jour");
            return;
        }
        checkingRelease = true;
        try
        {
            var release = await PublicReleases.LatestAsync(repository, token);
            if (token.IsCancellationRequested || repository != ReleaseRepository) return;
            availableRelease = release is { } candidate && candidate.Version > PublicReleases.CurrentVersion ? candidate : null;
            RenderReleaseNotice();
            if (!manual) return;
            if (availableRelease is { } update)
            {
                var open = MessageBox.Show(this, $"NodePilot {update.Version} est disponible. Ouvrir la page de cette version sur GitHub ?",
                    "Mise à jour disponible", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (open == MessageBoxResult.Yes) OpenGitHub(update.Page);
            }
            else MessageBox.Show(this, release is null
                ? $"Aucune version publique avec un installateur compatible trouvée sur {repository}."
                : $"NodePilot {PublicReleases.CurrentVersion} est à jour.", "Mises à jour");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            if (manual && !token.IsCancellationRequested)
                MessageBox.Show(this, "GitHub n’a pas répondu à la vérification. Réessaie plus tard.", "Mises à jour");
        }
        finally { checkingRelease = false; }
    }

    private void RenderReleaseNotice()
    {
        var notice = Find<Button>("ReleaseNotice");
        notice.Visibility = availableRelease is null ? Visibility.Collapsed : Visibility.Visible;
        notice.Content = availableRelease is { } update ? $"Mise à jour · {update.Version}" : null;
    }

    private void ConfigureReleaseRepository()
    {
        if (PublicReleases.Repository is not null) return;
        var window = new Window
        {
            Title = "Dépôt des mises à jour", Owner = this, Width = 495, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = new SolidColorBrush(Color.FromRgb(20, 29, 37)),
            Foreground = Brushes.White
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Dépôt GitHub public", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Saisis uniquement le dépôt officiel. Format attendu OWNER/REPO.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 10)
        });
        var input = new TextBox { Text = configuredRepository ?? "", FontSize = 15, MaxLength = 140, Padding = new Thickness(6) };
        System.Windows.Automation.AutomationProperties.SetName(input, "Dépôt GitHub");
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var action = (Style)surface.FindResource("Action");
        var cancel = new Button { Content = "Annuler", Style = action, IsCancel = true };
        var save = new Button { Content = "Enregistrer et vérifier", Style = action, IsDefault = true, Margin = new Thickness(6, 0, 0, 0) };
        save.IsEnabled = PublicReleases.IsRepository(input.Text.Trim());
        input.TextChanged += (_, _) => save.IsEnabled = PublicReleases.IsRepository(input.Text.Trim());
        save.Click += (_, _) =>
        {
            var repository = input.Text.Trim();
            if (!PublicReleases.IsRepository(repository)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RepositoryFile)!);
                File.WriteAllText(RepositoryFile, repository);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(window, "Impossible d’enregistrer le dépôt sur ce poste.", "Mises à jour");
                return;
            }
            configuredRepository = repository;
            availableRelease = null;
            RenderReleaseNotice();
            window.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.Loaded += (_, _) => input.Focus();
        if (window.ShowDialog() == true) _ = CheckUpdatesAsync(manual: true);
    }

    private void OpenReleasesPage()
    {
        if (ReleaseRepository is { } repository) OpenGitHub(new Uri($"https://github.com/{repository}/releases"));
    }

    private void OpenGitHub(Uri page)
    {
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, "Impossible d’ouvrir GitHub dans le navigateur.", "NodePilot");
        }
    }

    private void ShowAbout() => MessageBox.Show(this,
        $"NodePilot {PublicReleases.CurrentVersion}\nProxmox, SSH et RDP pour Windows.\n\n" +
        (ReleaseRepository is { } repository ? $"Versions officielles sur {repository}." : "Dépôt GitHub à configurer dans le menu Aide."),
        "À propos de NodePilot", MessageBoxButton.OK, MessageBoxImage.Information);
}
