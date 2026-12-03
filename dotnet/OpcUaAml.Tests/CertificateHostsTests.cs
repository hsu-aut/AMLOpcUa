using System.Net;
using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using Opc.Ua.Security.Certificates;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Review of P2b, I4: the host check of a server's certificate gave false alarms. Connected by DNS name to a
/// certificate with only IP addresses (as TIA Portal makes them), or by the short name "plc1" to one made for
/// "plc1.plant.local", it counted as made for another host: uaaml --accept refused it and the plugin warned at
/// every connect. A certificate trusted through its CA counted as not agreed to.
/// </summary>
public class CertificateHostsTests
{
    private const string AppUri = "urn:plc:press";

    /// <summary>A PLC's certificate naming <paramref name="hosts"/>, made by .NET: the stack's builder leaves out a wildcard.</summary>
    private static byte[] Certificate(params string[] hosts)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest("CN=Press PLC, O=Plant", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(AppUri));
        foreach (var host in hosts)
        {
            if (IPAddress.TryParse(host, out var ip)) san.AddIpAddress(ip);
            else san.AddDnsName(host);
        }
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.RawData;
    }

    private static Func<string, IReadOnlyList<IPAddress>> Resolving(string name, params string[] addresses) =>
        host => string.Equals(host, name, StringComparison.OrdinalIgnoreCase) ? addresses.Select(IPAddress.Parse).ToList() : [];

    [Fact]
    public void A_certificate_with_only_IP_addresses_fits_a_name_that_resolves_to_one_of_them()
    {
        var tia = Certificate("192.168.0.10");

        Assert.Null(CertificateHosts.Other(tia, "opc.tcp://plc1:4840", Resolving("plc1", "192.168.0.10")));
        Assert.Equal("192.168.0.10", CertificateHosts.Other(tia, "opc.tcp://plc1:4840", Resolving("plc1", "192.168.0.11")));
        Assert.Null(CertificateHosts.Other(tia, "opc.tcp://192.168.0.10:4840", Resolving("none")));
    }

    [Theory]
    [InlineData("plc1.plant.local", "plc1", true)]
    [InlineData("plc1", "plc1.plant.local", true)]
    [InlineData("plc1.plant.local", "PLC1.plant.local", true)]
    [InlineData("plc1.plant.local", "plc1.office.local", false)]
    [InlineData("plc1.plant.local", "plc2", false)]
    [InlineData("plc1", "plc2.plant.local", false)]
    // RFC 6125: a wildcard stands for exactly the left-most label.
    [InlineData("*.plant.local", "plc1.plant.local", true)]
    [InlineData("*.plant.local", "a.plc1.plant.local", false)]
    [InlineData("*.plant.local", "plant.local", false)]
    [InlineData("*.local", "plc1.local", false)]
    public void A_name_fits_the_same_name_its_short_form_and_a_wildcard_for_its_first_label(string named, string host, bool fits)
    {
        var certificate = Certificate(named);

        var other = CertificateHosts.Other(certificate, $"opc.tcp://{host}:4840", Resolving("none"));
        Assert.True(fits == (other == null), $"names {other}");
    }

    [Fact]
    public void An_IPv6_address_fits_with_or_without_its_zone()
    {
        var info = OpcUaAml.Checks.SecurityChecker.Read(Certificate("fe80::1"));

        Assert.True(OpcUaAml.Checks.SecurityChecker.Names(info.Certificate!, "fe80::1%12"));
        Assert.True(OpcUaAml.Checks.SecurityChecker.Names(info.Certificate!, "[fe80::1%25eth0]"));
        Assert.False(OpcUaAml.Checks.SecurityChecker.Names(info.Certificate!, "fe80::2"));
    }

    [Fact]
    public void A_certificate_trusted_through_its_CA_counts_as_agreed_to()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-hosts-").FullName;
        try
        {
            using var ca = CertificateBuilder.Create("CN=Plant CA, O=Plant").SetCAConstraint(-1)
                .SetNotBefore(DateTime.UtcNow.AddDays(-10)).SetNotAfter(DateTime.UtcNow.AddYears(5)).SetRSAKeySize(2048).CreateForRSA();
            using var plc = CertificateBuilder.Create("CN=Press PLC, O=Plant")
                .AddExtension(new X509SubjectAltNameExtension(AppUri, new[] { "plc1.example" }))
                .SetNotBefore(DateTime.UtcNow.AddDays(-1)).SetNotAfter(DateTime.UtcNow.AddYears(1))
                .SetIssuer(ca).SetRSAKeySize(2048).CreateForRSA();
            using var stranger = CertificateBuilder.Create("CN=Other CA, O=Elsewhere").SetCAConstraint(-1)
                .SetNotBefore(DateTime.UtcNow.AddDays(-10)).SetNotAfter(DateTime.UtcNow.AddYears(5)).SetRSAKeySize(2048).CreateForRSA();
            var options = new UaConnectOptions { EndpointUrl = "opc.tcp://127.0.0.1:4840", PkiRoot = pki };
            var trusted = Path.Combine(pki, "trusted", "certs");
            Directory.CreateDirectory(trusted);

            File.WriteAllBytes(Path.Combine(trusted, "other.der"), stranger.RawData);
            Assert.False(CertificateHosts.Consented(plc.RawData, options));

            File.WriteAllBytes(Path.Combine(trusted, "ca.der"), ca.RawData);
            Assert.True(CertificateHosts.Consented(plc.RawData, options));
        }
        finally
        {
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
