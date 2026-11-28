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
    private static byte[] Certificate(string cn, string host, int validDays = 365, bool authority = false)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri($"urn:{host}:{cn.Replace(' ', '-')}"));
        san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        if (!authority) return req.CreateSelfSigned(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow.AddDays(validDays)).RawData;
        // An issuer as the stack keeps it with a refused chain: a CA, issued by a root.
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Plant Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootReq.CreateSelfSigned(DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(4000));
        using var ca = req.Create(root, DateTime.UtcNow.AddDays(-30), DateTime.UtcNow.AddDays(validDays), [4, 5, 6]);
        return ca.RawData;
    }

    private static void Add(string pki, string folder, string name, byte[] raw)
    {
        Directory.CreateDirectory(Path.Combine(pki, folder, "certs"));
        File.WriteAllBytes(Path.Combine(pki, folder, "certs", name), raw);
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

    // Review 2026-11-28 (I1, I3): no Trust for an issuer, nor for a certificate that is not valid now.
    [Fact]
    public void Trust_is_offered_only_for_a_refused_server_certificate_valid_now()
    {
        var pki = Pki();
        try
        {
            Add(pki, "rejected", "ca.der", Certificate("Plant CA", "ca", authority: true));
            Add(pki, "rejected", "old.der", Certificate("Old PLC", "plc9", validDays: -2));
            var offered = new Dictionary<string, bool>();
            string caName = "";
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, []);
                foreach (var c in window.Certificates.Where(c => c.Place == CertificatePlace.Rejected))
                {
                    window.Select(c);
                    offered[c.Info.Subject] = window.TrustButton.IsEnabled;
                }
                caName = window.EntryName(window.Certificates.Single(c => c.IsAuthority));
                window.Close();
                return Task.CompletedTask;
            });

            Assert.Equal(new Dictionary<string, bool> { ["CN=Other PLC"] = true, ["CN=Plant CA"] = false, ["CN=Old PLC"] = false }, offered);
            Assert.Contains("CA", caName);
        }
        finally { Delete(pki); }
    }

    // Review 2026-11-28 (I2): a file that cannot be read is said, and the rest is listed.
    [Fact]
    public void A_file_that_cannot_be_read_is_said_in_the_window()
    {
        var pki = Pki();
        try
        {
            string message = "";
            int listed = 0;
            using (new FileStream(Path.Combine(pki, "trusted", "certs", "plc1.der"), FileMode.Open, FileAccess.Read, FileShare.None))
                OnUiThread(() =>
                {
                    var window = new CertificatesWindow(pki, []);
                    (message, listed) = (window.MessageText, window.Certificates.Count);
                    window.Close();
                    return Task.CompletedTask;
                });

            Assert.Equal(2, listed);
            Assert.Contains("plc1.der", message);
        }
        finally { Delete(pki); }
    }

    // Review 2026-11-28 (M9): a screen reader hears the group of each entry; after Remove the
    // selection stays in the list instead of on a button that just went grey.
    [Fact]
    public void Entries_name_their_group_and_Remove_leaves_a_neighbour_selected()
    {
        var pki = Pki();
        try
        {
            Add(pki, "trusted", "plc3.der", Certificate("Third PLC", "plc3"));
            string refusedName = "";
            StoredCertificate? after = null;
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, []);
                refusedName = window.EntryName(window.Certificates.Single(c => c.Place == CertificatePlace.Rejected));
                window.Select(window.Certificates.First(c => c.Place == CertificatePlace.Trusted));
                window.ConfirmRemove = _ => true;
                window.RemoveSelected();
                after = window.SelectedCertificate;
                window.Close();
                return Task.CompletedTask;
            });

            Assert.StartsWith("Refused servers: Other PLC", refusedName);
            Assert.NotNull(after);
        }
        finally { Delete(pki); }
    }

    // Editor run 2026-11-28: a local server's certificate said every local address, and this
    // computer's own certificate named servers at all.
    [Fact]
    public void A_local_server_says_it_runs_here_and_the_own_certificate_names_no_server()
    {
        var pki = Pki();
        try
        {
            Add(pki, "trusted", "local.der", Certificate("Local server", "localhost"));
            string local = "", own = "";
            OnUiThread(() =>
            {
                var window = new CertificatesWindow(pki, ["opc.tcp://127.0.0.1:4840/AMLOpcUa", "opc.tcp://workstation:4840"]);
                local = window.EntryName(window.Certificates.Single(c => c.Info.Subject == "CN=Local server"));
                own = window.EntryName(window.Certificates.Single(c => c.Place == CertificatePlace.Own));
                window.Close();
                return Task.CompletedTask;
            });

            Assert.Contains("on this computer", local);
            Assert.DoesNotContain("opc.tcp://", local);
            Assert.DoesNotContain("opc.tcp://", own);
        }
        finally { Delete(pki); }
    }
}
