using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private void OpenConnectionDiagnostic(RemoteProfile profile)
    {
        var endpoint = DiagnosticEndpoint.FromProfile(profile);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shuttingDown.Token);
        var window = new Window
        {
            Title = "Test de connexion", Owner = this, Width = 500, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = new SolidColorBrush(Color.FromRgb(20, 29, 37)),
            Foreground = Brushes.White
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = profile.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = $"{endpoint.Label} · {endpoint.Address}", Margin = new Thickness(0, 5, 0, 12) });
        var status = new TextBlock { Text = "Vérification DNS et TCP…", TextWrapping = TextWrapping.Wrap, MinHeight = 42 };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock
        {
            Text = profile.Route.Length == 0 ? "Ce test vérifie le réseau jusqu’au port. Il ne tente aucune authentification."
                : $"Le test porte sur le relais. La destination {profile.Target} est vérifiée à l’ouverture de la session.",
            TextWrapping = TextWrapping.Wrap, Foreground = NeutralState, Margin = new Thickness(0, 6, 0, 13)
        });
        var close = new Button
        {
            Content = "Fermer", Style = (Style)surface.FindResource("Action"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right
        };
        panel.Children.Add(close);
        window.Content = panel;
        window.Closed += (_, _) => cancellation.Cancel();
        window.Loaded += async (_, _) =>
        {
            var token = cancellation.Token;
            try
            {
                var result = await ConnectionDiagnostic.ProbeAsync(endpoint, token);
                if (token.IsCancellationRequested) return;
                status.Text = result.Detail;
                status.Foreground = result.Reachable ? GoodState : FaultState;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (System.Net.Sockets.SocketException) when (token.IsCancellationRequested) { }
        };
        window.ShowDialog();
    }
}
