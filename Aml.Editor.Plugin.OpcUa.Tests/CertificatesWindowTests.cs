using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 23 (2026-11-28): Settings ▾ › Certificates…: trusted and refused servers, this computer's certificate.</summary>
public class CertificatesWindowTests
{
    private static byte[] Certificate(string cn, string host, int validDays = 365)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri($"urn:{host}:{cn.Replace(' ', '-')}"));
        san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow.AddDays(validDays)).RawData;
    }

    private static string Pki()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-certwindow-").FullName;
        foreach (var (folder, name, raw) in new[]
        {
            ("trusted", "plc1.der", Certificate("Plant PLC", "plc1")),
            ("rejected", "plc2.der", Certificate("Other PLC", "plc2")),
            ("own", "AMLOpcUa.der", Certificate("AMLOpcUa", "workstation")),
        })
        {
            Directory.CreateDirectory(Path.Combine(pki, folder, "certs"));
            File.WriteAllBytes(Path.Combine(pki, folder, "certs", name), raw);
        }
        return pki;
    }

    private static void Delete(string pki)
    {
        try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void A_refused_server_trusted_moves_to_the_trusted_ones()
    {
        var pki = Pki();
        try
        {
            (int Trusted, int Refused, string Message) seen = default;
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, ["opc.tcp://plc2:4840"]);
                window.Select(window.Certificates.Single(c => c.Place == CertificatePlace.Rejected));
                window.TrustSelected();
                seen = (window.Certificates.Count(c => c.Place == CertificatePlace.Trusted), window.Certificates.Count(c => c.Place == CertificatePlace.Rejected), window.MessageText);
                window.Close();
                return Task.CompletedTask;
            });

            Assert.Equal((2, 0), (seen.Trusted, seen.Refused));
            Assert.Contains("Other PLC", seen.Message);
            Assert.True(File.Exists(Path.Combine(pki, "trusted", "certs", "plc2.der")));
        }
        finally { Delete(pki); }
    }

    [Fact]
    public void A_trusted_server_removed_after_asking_is_gone_and_no_answer_keeps_it()
    {
        var pki = Pki();
        try
        {
            var asked = new List<string>();
            int afterNo = 0, afterYes = 0;
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, []);
                var trusted = window.Certificates.Single(c => c.Place == CertificatePlace.Trusted);
                window.Select(trusted);
                window.ConfirmRemove = c => { asked.Add(c.Info.Subject); return false; };
                window.RemoveSelected();
                afterNo = window.Certificates.Count(c => c.Place == CertificatePlace.Trusted);
                window.Select(trusted);
                window.ConfirmRemove = _ => true;
                window.RemoveSelected();
                afterYes = window.Certificates.Count(c => c.Place == CertificatePlace.Trusted);
                window.Close();
                return Task.CompletedTask;
            });

            Assert.Equal(new[] { "CN=Plant PLC" }, asked);
            Assert.Equal((1, 0), (afterNo, afterYes));
        }
        finally { Delete(pki); }
    }

    [Fact]
    public void The_own_certificate_cannot_be_removed_and_is_exported_for_an_administrator()
    {
        var pki = Pki();
        try
        {
            var path = Path.Combine(pki, "mine.der");
            string message = "";
            bool removed = false;
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, []);
                window.Select(window.Certificates.Single(c => c.Place == CertificatePlace.Own));
                window.ConfirmRemove = _ => removed = true;
                window.RemoveSelected();
                window.ChooseExport = _ => path;
                window.ExportSelected();
                message = window.MessageText;
                window.Close();
                return Task.CompletedTask;
            });

            Assert.False(removed);
            Assert.True(File.Exists(Path.Combine(pki, "own", "certs", "AMLOpcUa.der")));
            using var exported = new X509Certificate2(File.ReadAllBytes(path));
            Assert.Equal("CN=AMLOpcUa", exported.Subject);
            Assert.Contains("administrator", message);
        }
        finally { Delete(pki); }
    }

    // Through Settings ▾ › Certificates…: after connecting, this computer's certificate is there,
    // and the server connected is among the servers known.
    [Fact]
    public void After_connecting_the_window_shows_this_computers_certificate()
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-certwindow-plugin-").FullName;
        try
        {
            (int Own, string Hint) seen = default;
            OnUiThread(async () =>
            {
                var window = new System.Windows.Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    plugin.ShowCertificates = w =>
                    {
                        seen = (w.Certificates.Count(c => c.Place == CertificatePlace.Own), w.MessageText);
                        return Task.CompletedTask;
                    };
                    await plugin.ShowCertificatesAsync();
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });

            Assert.Equal(1, seen.Own);
        }
        finally { Delete(pki); }
    }
}
