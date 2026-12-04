using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>A server on this computer that offers only an endpoint without security.</summary>
public sealed class UnsecuredOnlyTestServer : TestServer
{
    protected override bool OffersSecured => false;
}

/// <summary>
/// Editor campaign 06 (2026-12-04): the manual said that with allowInsecure:false servers on this computer are
/// "still reached", while the plugin keeps Secure ticked for them too. What the library does with a server on this
/// computer that offers no secured endpoint, with and without security asked for, under that lock.
/// </summary>
public class NoSecuredEndpointTests(UnsecuredOnlyTestServer server) : IClassFixture<UnsecuredOnlyTestServer>
{
    private static AdminPolicy InsecureLocked()
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        var path = Path.Combine(folder, "policy.json");
        File.WriteAllText(path, """{ "allowInsecure": false }""");
        return AdminPolicy.Load(path);
    }

    private string Pki { get; } = Directory.CreateTempSubdirectory("amlopcua-nosecured-").FullName;

    [Fact]
    public async Task Asked_for_security_a_server_without_secured_endpoints_is_refused_as_such()
    {
        var error = await Assert.ThrowsAsync<UaConnectionException>(() => UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = server.EndpointUrl, UseSecurity = true, PkiRoot = Pki, Policy = InsecureLocked(),
        }));

        Assert.True(error.NoSecuredEndpoint, error.Message);
    }

    [Fact]
    public async Task Under_the_lock_the_library_still_connects_without_security_to_this_computer()
    {
        // What uaaml --insecure and the library do (AdminPolicy.AllowsUnsecured); the plugin keeps Secure ticked instead.
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = server.EndpointUrl, UseSecurity = false, PkiRoot = Pki, Policy = InsecureLocked(),
        });

        Assert.True(client.Reachable);
    }
}
