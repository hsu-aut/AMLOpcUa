using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace PluginTests;

/// <summary>
/// Industry round P2b: connecting fails because of the server's certificate, and trusting it would not help.
/// The plugin says what does, in its language, instead of the stack's text or "the server did not accept this
/// computer's certificate".
/// </summary>
public class CertificateProblemTextTests
{
    private const string Url = "opc.tcp://plc1:4840";
    private static readonly ServerCertificate Shown = new("CN=Press PLC", "CN=Plant CA", "AA:BB", new DateTime(2024, 1, 1), new DateTime(2025, 1, 1), []);

    private static string Text(CertificateProblem problem, bool german)
    {
        var before = L.German;
        L.German = german;
        try
        {
            var ex = new UaConnectionException("stack text") { CertificateProblem = problem, ProblemCertificate = Shown };
            var (text, isError) = OpcUaPlugin.DescribeConnectFailure(ex, Url, @"C:\pki");
            Assert.True(isError);
            return text;
        }
        finally { L.German = before; }
    }

    [Fact]
    public void Each_problem_of_a_certificate_says_what_to_do()
    {
        Assert.Equal("The certificate of opc.tcp://plc1:4840 is valid from 2024-01-01 to 2025-01-01, not now. Check the clock of the PLC and of this computer: a PLC whose clock was not set makes its certificate in the past or the future. If both clocks are right, the certificate has expired: make the PLC a new one. Trusting it does not help.",
            Text(CertificateProblem.TimeInvalid, false));
        Assert.Equal(@"The certificate of opc.tcp://plc1:4840 is issued by 'CN=Plant CA', whose certificate this computer lacks. Copy the issuer's certificate (the CA of the plant) into 'C:\pki\issuer\certs' and its revocation list into 'C:\pki\issuer\crl'. Trusting the server's certificate alone does not help.",
            Text(CertificateProblem.IssuerMissing, false));
        Assert.Contains("Sperrliste", Text(CertificateProblem.RevocationListMissing, true));
        Assert.Contains("Uhr der Steuerung", Text(CertificateProblem.TimeInvalid, true));
        Assert.Contains("plc1", Text(CertificateProblem.HostNameInvalid, false));
        Assert.Contains("widerrufen", Text(CertificateProblem.Revoked, true));
        Assert.DoesNotContain("stack text", Text(CertificateProblem.Invalid, false));
    }
}

/// <summary>Industry round P2b: a connection not restored for its certificate says what is wrong with it, not only the status.</summary>
public class CertificateRefusalTextTests
{
    [Fact]
    public void A_connection_not_restored_for_a_certificate_not_valid_now_says_to_check_the_clock()
    {
        var before = L.German;
        L.German = false;
        try
        {
            var state = new UaConnectionState(UaConnectionKind.Refused, new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc))
            {
                Refusal = UaRefusal.CertificateNotTrusted, Reason = "BadCertificateTimeInvalid", CertificateProblem = CertificateProblem.TimeInvalid,
            };

            var text = OpcUaPlugin.ConnectionStateText("ST20", state, @"C:\pki");

            Assert.StartsWith("The certificate of ST20 is not valid now. Check the clock of the PLC", text);
            Assert.EndsWith("The connection was not restored; connect again once that is done.", text);
            Assert.Equal("Not restored: the server's certificate is not valid now (BadCertificateTimeInvalid)", OpcUaPlugin.ConnectionTip(state));
        }
        finally { L.German = before; }
    }
}

/// <summary>Industry round P2b: a trusted certificate made for another host is said at every connect, and when asked to trust one.</summary>
public class CertificateHostTextTests
{
    [Fact]
    public void A_certificate_for_another_host_is_said_on_connecting_and_beside_the_trust_question()
    {
        var before = L.German;
        try
        {
            L.German = false;
            Assert.Equal("Connected to opc.tcp://10.0.0.5:4840, but its certificate was made for another host: it names plc1.example. Make sure this is the server you mean; a name the certificate names is safer to connect by.",
                OpcUaPlugin.HostWarningText("opc.tcp://10.0.0.5:4840", "plc1.example"));
            Assert.Equal("made for plc1.example, not 10.0.0.5", OpcUaPlugin.HostFact("opc.tcp://10.0.0.5:4840", "plc1.example"));
            L.German = true;
            Assert.Contains("anderen Rechner", OpcUaPlugin.HostWarningText("opc.tcp://10.0.0.5:4840", "plc1.example"));
        }
        finally { L.German = before; }
    }
}
