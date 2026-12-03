using System.Reflection;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P2b: a PLC keeps few browse continuation points (an S7-1500 five per session) and drops the
/// oldest when more are asked; BrowseNext then answers BadContinuationPointInvalid. The client took the answer's
/// empty list as the end, and a large folder was shown cut off without a word.
/// </summary>
[Trait("Speed", "Slow")]
public class BrowseNextTests : IAsyncLifetime
{
    private string _pki = "";
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;

    public async Task InitializeAsync()
    {
        _pki = Directory.CreateTempSubdirectory("opcuaaml-browsenext-").FullName;
        var nodeSet = LargePlant.WriteNodeSet(_pki, stations: 1, perStation: 25);
        _host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "server"),
            // Ten references per answer: the 25 values of the station come in three parts.
            Like = PlcProfile.S7 with { Limits = PlcLimits.S7.With("MaxReferencesPerNode", 10) },
        });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(_pki, "client"),
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
        try { Directory.Delete(_pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task A_continuation_point_the_server_dropped_has_the_browse_made_again_and_the_list_is_whole()
    {
        var whole = await _client.BrowseAsync(LargePlant.Station(1));
        Assert.Equal(25, whole.Count);
        var dropping = UaClient.Over(DroppingSession.Over(_client.Session, drops: 1), _client.EndpointUrl);

        var again = await dropping.BrowseAsync(LargePlant.Station(1));

        Assert.Equal(whole.Select(i => i.Address), again.Select(i => i.Address));
    }

    [Fact]
    public async Task A_list_the_server_cuts_off_twice_is_said_not_shown_short()
    {
        var dropping = UaClient.Over(DroppingSession.Over(_client.Session, drops: int.MaxValue), _client.EndpointUrl);

        var ex = await Assert.ThrowsAsync<UaConnectionException>(() => dropping.BrowseAsync(LargePlant.Station(1)));

        Assert.Contains("BadContinuationPointInvalid", ex.Message);
        Assert.Contains("cut off", ex.Message);
    }

    [Fact]
    public async Task The_server_check_browses_again_once_and_says_a_list_cut_off_twice()
    {
        var plain = await OpcUaAml.Checks.ServerChecker.CheckAsync(_client, LargePlant.Station(1));
        var once = UaClient.Over(DroppingSession.Over(_client.Session, drops: 1), _client.EndpointUrl);
        var always = UaClient.Over(DroppingSession.Over(_client.Session, drops: int.MaxValue), _client.EndpointUrl);

        var again = await OpcUaAml.Checks.ServerChecker.CheckAsync(once, LargePlant.Station(1));
        var ex = await Assert.ThrowsAsync<UaConnectionException>(() => OpcUaAml.Checks.ServerChecker.CheckAsync(always, LargePlant.Station(1)));

        Assert.Equal(26, plain.Checked);
        Assert.Equal(plain.Checked, again.Checked);
        Assert.Contains("cut off", ex.Message);
    }
}

/// <summary>A session whose first BrowseNext calls answer BadContinuationPointInvalid, as a PLC that dropped the point.</summary>
public class DroppingSession : DispatchProxy
{
    public ISession Inner { get; set; } = null!;
    public int Drops;

    public static ISession Over(ISession inner, int drops)
    {
        var proxy = Create<ISession, DroppingSession>();
        var dropping = (DroppingSession)(object)proxy;
        dropping.Inner = inner;
        dropping.Drops = drops;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ISession.BrowseNextAsync) && targetMethod.ReturnType == typeof(Task<BrowseNextResponse>) && Drops > 0)
        {
            Drops--;
            return Task.FromResult(new BrowseNextResponse
            {
                ResponseHeader = new ResponseHeader(),
                Results = new BrowseResultCollection { new BrowseResult { StatusCode = StatusCodes.BadContinuationPointInvalid, References = new ReferenceDescriptionCollection() } },
                DiagnosticInfos = new DiagnosticInfoCollection(),
            });
        }
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
