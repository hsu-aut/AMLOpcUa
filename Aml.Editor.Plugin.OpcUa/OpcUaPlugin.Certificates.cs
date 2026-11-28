// Settings ▾ › Certificates… (idea 23, 2026-11-28): the certificates of the client in one window
// (CertificatesWindow), matched to the servers known: the recent addresses, the servers
// connected, the practice plant.

using System.Windows;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>Shows the Certificates window; tests answer it without a window.</summary>
    internal Func<CertificatesWindow, Task>? ShowCertificates { get; set; }

    private async void CertificatesButton_Click(object sender, RoutedEventArgs e) => await ShowCertificatesAsync();

    internal async Task ShowCertificatesAsync()
    {
        var servers = _settings.RecentEndpoints
            .Concat(_connections.Select(c => c.Url))
            .Concat(_plant?.EndpointUrl is { } plant ? [plant] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var window = new CertificatesWindow(ClientPkiRoot ?? ClientCertificates.DefaultPkiRoot, servers) { Owner = Window.GetWindow(this) };
        await (ShowCertificates ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }
}
