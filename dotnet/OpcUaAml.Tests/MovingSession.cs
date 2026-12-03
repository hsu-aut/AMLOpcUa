using System.Reflection;
using Opc.Ua;
using Opc.Ua.Client;

namespace OpcUaAml.Tests;

/// <summary>
/// A session that passes every call on to a real one, except that a read of the server's NamespaceArray answers
/// with its last two namespaces swapped, as a PLC whose program was downloaded anew may (review of P2b, I5).
/// </summary>
public class MovingSession : DispatchProxy
{
    public ISession Inner { get; set; } = null!;

    /// <summary>Holds the namespace tables read again (by the restore) until the test lets them go.</summary>
    public TaskCompletionSource Fetch { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static ISession Over(ISession inner)
    {
        var proxy = Create<ISession, MovingSession>();
        ((MovingSession)(object)proxy).Inner = inner;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ISession.ReadAsync) && targetMethod.ReturnType == typeof(Task<ReadResponse>)
            && args?.OfType<ReadValueIdCollection>().FirstOrDefault() is [{ } only] && only.NodeId == VariableIds.Server_NamespaceArray)
        {
            var table = Inner.NamespaceUris.ToArray();
            (table[^1], table[^2]) = (table[^2], table[^1]);
            return Task.FromResult(new ReadResponse
            {
                ResponseHeader = new ResponseHeader(),
                Results = new DataValueCollection { new DataValue(new Variant(table)) },
                DiagnosticInfos = new DiagnosticInfoCollection(),
            });
        }
        if (targetMethod.Name == nameof(ISession.FetchNamespaceTablesAsync)) return HeldAsync(targetMethod, args);
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }

    private async Task HeldAsync(MethodInfo method, object?[]? args)
    {
        await Fetch.Task;
        await (Task)method.Invoke(Inner, args)!;
    }
}
