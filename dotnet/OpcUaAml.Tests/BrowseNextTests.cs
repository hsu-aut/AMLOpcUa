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

    [Fact]
    public async Task Ten_browses_at_once_each_get_the_whole_list_from_a_PLC_keeping_five_continuation_points()
    {
        // Review of P2b, M8: the sixth Browse at once was answered BadNoContinuationPoints and failed.
        var lists = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _client.BrowseAsync(LargePlant.Station(1))));

        Assert.All(lists, list => Assert.Equal(25, list.Count));
    }

    [Fact]
    public async Task A_first_browse_refused_for_want_of_continuation_points_is_made_again_once()
    {
        var refusing = UaClient.Over(RefusingSession.Over(_client.Session, refusals: 1), _client.EndpointUrl);

        Assert.Equal(25, (await refusing.BrowseAsync(LargePlant.Station(1))).Count);
    }

    // Final review, M4: for the server check a node it may not browse is empty; one refused twice for want of
    // continuation points is no such node, and the check must not take it as one without children.
    [Fact]
    public async Task A_browse_refused_twice_for_want_of_continuation_points_fails_also_where_refused_counts_as_empty()
    {
        var refusing = RefusingSession.Over(_client.Session, refusals: 2);
        var browser = new BrowseDescription
        {
            NodeId = _client.ToNodeId(LargePlant.Station(1)), BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences, IncludeSubtypes = true, ResultMask = (uint)BrowseResultMask.All,
        };

        await Assert.ThrowsAsync<UaConnectionException>(() =>
            UaClient.BrowseAllAsync(() => refusing, null, browser, "Station001", CancellationToken.None, refusedIsEmpty: true));
    }

    [Fact]
    public async Task A_client_browses_at_most_three_nodes_at_once()
    {
        var counting = RefusingSession.Over(_client.Session, refusals: 0);
        var client = UaClient.Over(counting, _client.EndpointUrl);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.BrowseAsync(LargePlant.Station(1))));

        Assert.InRange(((RefusingSession)(object)counting).Most, 1, 3);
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

/// <summary>
/// A session that passes every call on, except that the first Browse calls are answered BadNoContinuationPoints, as a PLC
/// out of continuation points answers; it counts how many browses run at once (from Browse until the list is whole).
/// </summary>
public class RefusingSession : DispatchProxy
{
    public ISession Inner { get; set; } = null!;
    public int Refusals;
    private int _now;
    public int Most;

    public static ISession Over(ISession inner, int refusals)
    {
        var proxy = Create<ISession, RefusingSession>();
        var refusing = (RefusingSession)(object)proxy;
        refusing.Inner = inner;
        refusing.Refusals = refusals;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ISession.BrowseAsync) && targetMethod.ReturnType == typeof(Task<BrowseResponse>))
        {
            if (Interlocked.Decrement(ref Refusals) >= 0)
                return Task.FromResult(new BrowseResponse
                {
                    ResponseHeader = new ResponseHeader(),
                    Results = new BrowseResultCollection { new BrowseResult { StatusCode = StatusCodes.BadNoContinuationPoints, References = new ReferenceDescriptionCollection() } },
                    DiagnosticInfos = new DiagnosticInfoCollection(),
                });
            return Counted((Task<BrowseResponse>)targetMethod.Invoke(Inner, args)!);
        }
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }

    private async Task<BrowseResponse> Counted(Task<BrowseResponse> browse)
    {
        var now = Interlocked.Increment(ref _now);
        lock (this) Most = Math.Max(Most, now);
        try
        {
            await Task.Delay(100);
            return await browse;
        }
        finally { Interlocked.Decrement(ref _now); }
    }
}
