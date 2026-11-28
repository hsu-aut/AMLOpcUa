using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Idea 23 (2026-11-28): the certificates of the client: trusted and refused servers, its own.</summary>
public sealed class ClientCertificatesTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _pki = Directory.CreateTempSubdirectory("opcuaaml-clientcerts-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_pki, recursive: true); } catch (IOException) { }
    }

    private static byte[] Certificate(string cn, string host, int validDays = 365, int startsInDays = -30)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri($"urn:{host}:{cn.Replace(' ', '-')}"));
        san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(Now.AddDays(startsInDays), Now.AddDays(validDays)).RawData;
    }

    /// <summary>A CA and a server certificate it issued.</summary>
    private static (byte[] Ca, byte[] Leaf) Issued(string host)
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=Plant CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var ca = caReq.CreateSelfSigned(Now.AddDays(-60), Now.AddDays(3650));
        // The CA as a server presents it: issued by a root, so not self-signed.
        using var rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Plant Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootReq.CreateSelfSigned(Now.AddDays(-90), Now.AddDays(4000));
        using var intermediate = caReq.Create(root, Now.AddDays(-60), Now.AddDays(3650), [9, 8, 7]);
        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest("CN=Plant PLC", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        leafReq.CertificateExtensions.Add(san.Build());
        using var leaf = leafReq.Create(ca, Now.AddDays(-30), Now.AddDays(365), [1, 2, 3]);
        return (intermediate.RawData, leaf.RawData);
    }

    private string Put(string folder, string name, byte[] raw)
    {
        var dir = Path.Combine(_pki, folder, "certs");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name);
        File.WriteAllBytes(file, raw);
        return file;
    }

    [Fact]
    public void The_trusted_the_refused_and_the_own_certificate_are_listed()
    {
        Put("trusted", "plc1.der", Certificate("Plant PLC", "plc1"));
        Put("rejected", "plc2.der", Certificate("Other PLC", "plc2"));
        Put("own", "AMLOpcUa.der", Certificate("AMLOpcUa", "workstation"));
        Put("trusted", "notes.txt", "not a certificate"u8.ToArray());

        var all = ClientCertificates.List(_pki);

        Assert.Equal(new[] { (CertificatePlace.Trusted, "CN=Plant PLC"), (CertificatePlace.Rejected, "CN=Other PLC"), (CertificatePlace.Own, "CN=AMLOpcUa") },
            all.Select(c => (c.Place, c.Info.Subject)));
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", all[0].Sha256);
        Assert.Empty(ClientCertificates.List(Path.Combine(_pki, "none")));
    }

    [Fact]
    public void A_certificate_is_matched_to_the_known_servers_whose_host_it_names()
    {
        Put("trusted", "plc1.der", Certificate("Plant PLC", "plc1"));
        var plc1 = ClientCertificates.List(_pki).Single();

        Assert.Equal(new[] { "opc.tcp://plc1:4840", "opc.tcp://PLC1.plant.local:4841" },
            ClientCertificates.ServersOf(plc1, ["opc.tcp://plc1:4840", "opc.tcp://plc2:4840", "opc.tcp://PLC1.plant.local:4841", "not a url"]));
    }

    [Fact]
    public void A_refused_certificate_trusted_moves_to_the_trusted_ones()
    {
        var file = Put("rejected", "plc2.der", Certificate("Other PLC", "plc2"));
        var refused = ClientCertificates.List(_pki).Single();

        var trusted = ClientCertificates.Trust(refused, _pki);

        Assert.False(File.Exists(file));
        Assert.Equal(CertificatePlace.Trusted, trusted.Place);
        Assert.Equal(Path.Combine(_pki, "trusted", "certs", "plc2.der"), trusted.File);
        Assert.Equal(CertificatePlace.Trusted, ClientCertificates.List(_pki).Single().Place);
        Assert.Throws<InvalidOperationException>(() => ClientCertificates.Trust(trusted, _pki));
    }

    [Fact]
    public void A_trusted_certificate_removed_is_gone_and_the_own_one_is_never_removed()
    {
        Put("trusted", "plc1.der", Certificate("Plant PLC", "plc1"));
        Put("own", "AMLOpcUa.der", Certificate("AMLOpcUa", "workstation"));
        var all = ClientCertificates.List(_pki);

        ClientCertificates.Remove(all.Single(c => c.Place == CertificatePlace.Trusted));

        Assert.Equal(new[] { CertificatePlace.Own }, ClientCertificates.List(_pki).Select(c => c.Place));
        Assert.Throws<InvalidOperationException>(() => ClientCertificates.Remove(all.Single(c => c.Place == CertificatePlace.Own)));
    }

    // Review 2026-11-28 (M11): the real own certificate, whose key lies in own/private.
    [Fact]
    public async Task The_own_certificate_is_exported_without_its_private_key()
    {
        await UaClient.CreateConfigurationAsync(new UaConnectOptions { EndpointUrl = "opc.tcp://localhost:4840", PkiRoot = _pki }, CancellationToken.None);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_pki, "own", "private")));
        var own = ClientCertificates.List(_pki).Single();
        var path = Path.Combine(_pki, "export.der");

        ClientCertificates.Export(own, path);

        using var exported = new X509Certificate2(File.ReadAllBytes(path));
        Assert.False(exported.HasPrivateKey);
        Assert.Equal(File.ReadAllBytes(own.File), File.ReadAllBytes(path));
    }

    [Fact]
    public void How_a_certificate_stands_now()
    {
        Put("trusted", "a.der", Certificate("A", "a", validDays: 365));
        Put("trusted", "b.der", Certificate("B", "b", validDays: 10));
        Put("trusted", "c.der", Certificate("C", "c", validDays: -1));
        var states = ClientCertificates.List(_pki).ToDictionary(c => c.Info.Subject, c => ClientCertificates.State(c, Now));

        Assert.Equal(CertificateState.Valid, states["CN=A"]);
        Assert.Equal(CertificateState.ExpiresSoon, states["CN=B"]);
        Assert.Equal(CertificateState.Expired, states["CN=C"]);
    }

    // The client's real certificate, as UaClient makes it, is found where the client keeps it.
    [Fact]
    public async Task The_certificate_the_client_makes_is_listed_as_its_own()
    {
        await UaClient.CreateConfigurationAsync(new UaConnectOptions { EndpointUrl = "opc.tcp://localhost:4840", PkiRoot = _pki }, CancellationToken.None);

        var own = Assert.Single(ClientCertificates.List(_pki));
        Assert.Equal(CertificatePlace.Own, own.Place);
        Assert.Contains("AMLOpcUa", own.Info.Subject);
    }

    // Review 2026-11-28 (C1): the stack keeps a copy in rejected/certs of every server it first
    // refused, the trust prompt a second one in trusted/certs; it is one certificate, trusted.
    [Fact]
    public void A_certificate_trusted_and_also_kept_as_refused_is_listed_once_as_trusted()
    {
        var raw = Certificate("Plant PLC", "plc1");
        Put("rejected", "Plant PLC [AB12].der", raw);
        Put("trusted", "CN_Plant PLC [CD34].der", raw);
        Put("trusted", "copy.der", raw);

        var listed = Assert.Single(ClientCertificates.List(_pki));

        Assert.Equal(CertificatePlace.Trusted, listed.Place);
        Assert.Equal(2, listed.Files.Count);
    }

    // Review 2026-11-28 (C1): Remove takes the trust back for good, every trusted copy at once.
    [Fact]
    public void Removing_trust_removes_every_trusted_copy()
    {
        var raw = Certificate("Plant PLC", "plc1");
        Put("trusted", "a.der", raw);
        Put("trusted", "b.der", raw);
        Put("rejected", "c.der", raw);

        ClientCertificates.Remove(ClientCertificates.List(_pki).Single());

        Assert.Empty(Directory.GetFiles(Path.Combine(_pki, "trusted", "certs")));
        Assert.Equal(new[] { CertificatePlace.Rejected }, ClientCertificates.List(_pki).Select(c => c.Place));
    }

    // Review 2026-11-28 (C1, M2): trusting moves nothing over another certificate of the same name.
    [Fact]
    public void Trusting_keeps_a_different_certificate_of_the_same_file_name()
    {
        Put("trusted", "server.der", Certificate("Plant PLC", "plc1"));
        Put("rejected", "server.der", Certificate("Other PLC", "plc2"));

        ClientCertificates.Trust(ClientCertificates.List(_pki).Single(c => c.Place == CertificatePlace.Rejected), _pki);

        Assert.Equal(new[] { "CN=Other PLC", "CN=Plant PLC" },
            ClientCertificates.List(_pki).Where(c => c.Place == CertificatePlace.Trusted).Select(c => c.Info.Subject).OrderBy(x => x));
        Assert.Empty(Directory.GetFiles(Path.Combine(_pki, "rejected", "certs")));
    }

    // Review 2026-11-28 (C1): the copy the stack left in rejected/certs goes when the prompt trusts the server.
    [Fact]
    public void Trusting_at_the_prompt_takes_the_refused_copy_away()
    {
        var raw = Certificate("Plant PLC", "plc1");
        Put("rejected", "Plant PLC [AB12].der", raw);

        UaClient.TrustServer(ServerCertificate.From(raw), _pki);

        Assert.Empty(Directory.GetFiles(Path.Combine(_pki, "rejected", "certs")));
        Assert.Equal(CertificatePlace.Trusted, Assert.Single(ClientCertificates.List(_pki)).Place);
    }

    // Review 2026-11-28 (I1): the stack keeps the whole chain; an issuer is no server to trust.
    [Fact]
    public void An_issuer_kept_with_a_refused_server_is_marked_and_not_trusted()
    {
        var (ca, leaf) = Issued("plc1");
        Put("rejected", "ca.der", ca);
        Put("rejected", "leaf.der", leaf);
        var all = ClientCertificates.List(_pki);
        var issuer = all.Single(c => c.Info.Subject == "CN=Plant CA");

        Assert.True(issuer.IsAuthority);
        Assert.False(all.Single(c => c.Info.Subject == "CN=Plant PLC").IsAuthority);
        Assert.Throws<InvalidOperationException>(() => ClientCertificates.Trust(issuer, _pki));
    }

    // Review 2026-11-28 (M1): the stack reads .der and .pem only; a .cer there is not used.
    [Fact]
    public void Only_the_files_the_stack_reads_are_listed()
    {
        var raw = Certificate("Plant PLC", "plc1");
        Put("trusted", "server.cer", raw);
        Put("trusted", "pem.pem", System.Text.Encoding.ASCII.GetBytes(new string(PemEncoding.Write("CERTIFICATE", Certificate("Pem PLC", "plc3")))));

        Assert.Equal(new[] { "CN=Pem PLC" }, ClientCertificates.List(_pki).Select(c => c.Info.Subject));
    }

    // Review 2026-11-28 (I2): what cannot be read is said, not thrown.
    [Fact]
    public void A_file_that_cannot_be_read_is_reported()
    {
        var file = Put("trusted", "locked.der", Certificate("Plant PLC", "plc1"));
        var unreadable = new List<string>();
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Empty(ClientCertificates.List(_pki, unreadable));

        Assert.Equal(new[] { file }, unreadable);
    }

    // Review 2026-11-28 (M3): the fingerprint is the certificate's, also when the file holds a chain.
    [Fact]
    public void The_fingerprint_is_that_of_the_certificate_not_of_the_file()
    {
        var raw = Certificate("Plant PLC", "plc1");
        Put("trusted", "chain.der", raw.Concat(Certificate("Plant CA", "ca")).ToArray());

        var expected = string.Join(":", Convert.ToHexString(SHA256.HashData(raw)).Chunk(2).Select(c => new string(c)));
        Assert.Equal(expected, ClientCertificates.List(_pki).Single().Sha256);
    }

    [Fact]
    public void A_certificate_not_valid_yet_and_any_clock()
    {
        Put("trusted", "d.der", Certificate("D", "d", startsInDays: 3));
        var d = ClientCertificates.List(_pki).Single();

        Assert.Equal(CertificateState.NotYetValid, ClientCertificates.State(d, Now));
        Assert.Equal(CertificateState.NotYetValid, ClientCertificates.State(d, Now.ToLocalTime()));
    }

    // Editor run 2026-11-28: servers on this computer differ only in their port, which no
    // certificate names; matched by host, every local certificate named every local server.
    [Fact]
    public void Servers_on_this_computer_are_not_matched_by_host_and_the_certificate_says_it_runs_here()
    {
        Put("trusted", "local.der", Certificate("Local server", "localhost"));
        Put("trusted", "plc1.der", Certificate("Plant PLC", "plc1"));
        var all = ClientCertificates.List(_pki);
        var local = all.Single(c => c.Info.Subject == "CN=Local server");
        string[] urls = ["opc.tcp://127.0.0.1:4840/AMLOpcUa", "opc.tcp://localhost:48477/DiProbe", $"opc.tcp://{System.Net.Dns.GetHostName()}:4841", "opc.tcp://plc1:4840"];

        Assert.Empty(ClientCertificates.ServersOf(local, urls));
        Assert.True(ClientCertificates.RunsHere(local));
        Assert.Equal(new[] { "opc.tcp://plc1:4840" }, ClientCertificates.ServersOf(all.Single(c => c.Info.Subject == "CN=Plant PLC"), urls));
        Assert.False(ClientCertificates.RunsHere(all.Single(c => c.Info.Subject == "CN=Plant PLC")));
    }
}
