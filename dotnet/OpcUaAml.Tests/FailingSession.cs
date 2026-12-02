using System.Reflection;
using Opc.Ua;
using Opc.Ua.Client;

namespace OpcUaAml.Tests;

/// <summary>
/// A session that passes every call on to a real one, except that the HistoryRead
/// calls reading a page (not releasing) after the first <see cref="PagesBeforeFailing"/>
/// fail as a call with BadTimeout, as a server that times out does. Releases are counted.
/// </summary>
public class FailingSession : DispatchProxy
{
    public ISession Inner { get; set; } = null!;
    public int PagesBeforeFailing { get; set; } = 1;
    public int Pages { get; private set; }
    public List<byte[]?> Released { get; } = [];

    public static FailingSession Over(ISession inner, int pagesBeforeFailing)
    {
        var proxy = Create<ISession, FailingSession>();
        var failing = (FailingSession)(object)proxy;
        failing.Inner = inner;
        failing.PagesBeforeFailing = pagesBeforeFailing;
        return failing;
    }

    public ISession AsSession => (ISession)(object)this;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ISession.HistoryReadAsync) && args is { Length: 6 } && args[3] is bool release)
        {
            if (release)
                Released.Add(((HistoryReadValueIdCollection)args[4]!)[0].ContinuationPoint);
            else if (++Pages > PagesBeforeFailing)
                return Task.FromException<HistoryReadResponse>(new ServiceResultException(StatusCodes.BadTimeout));
        }
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
