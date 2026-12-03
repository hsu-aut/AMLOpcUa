using System.Reflection;
using Opc.Ua;
using Opc.Ua.Client;

namespace OpcUaAml.Tests;

/// <summary>
/// A session that passes every call on to a real one, except that a Read answers with the
/// value given, as a server whose clock is not set answers for its CurrentTime.
/// </summary>
public class ClockSession : DispatchProxy
{
    public ISession Inner { get; set; } = null!;
    public object? Answer { get; set; }

    public static ISession Over(ISession inner, object? answer)
    {
        var proxy = Create<ISession, ClockSession>();
        var clock = (ClockSession)(object)proxy;
        clock.Inner = inner;
        clock.Answer = answer;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ISession.ReadAsync) && targetMethod.ReturnType == typeof(Task<ReadResponse>))
            return Task.FromResult(new ReadResponse { Results = new DataValueCollection { new DataValue(new Variant(Answer)) } });
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
