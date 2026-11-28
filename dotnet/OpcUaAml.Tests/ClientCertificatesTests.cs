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

    private static byte[] Certificate(string cn, string host, int validDays = 365)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri($"urn:{host}:{cn.Replace(' ', '-')}"));
        san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(validDays)).RawData;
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

    [Fact]
    public void The_own_certificate_is_exported_without_its_private_key()
    {
        var raw = Certificate("AMLOpcUa", "workstation");
        Put("own", "AMLOpcUa.der", raw);
        var own = ClientCertificates.List(_pki).Single();
        var path = Path.Combine(_pki, "export.der");

        ClientCertificates.Export(own, path);

        using var exported = new X509Certificate2(File.ReadAllBytes(path));
        Assert.Equal("CN=AMLOpcUa", exported.Subject);
        Assert.False(exported.HasPrivateKey);
        Assert.Equal(raw, File.ReadAllBytes(path));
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
}
