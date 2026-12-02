// Bindings from a signal list: a row per signal, one column naming the element
// of the model (its name, or a path with or without the instance hierarchy),
// one naming the variable of the server (a NodeId, a path or just its name).
// Which columns they are is guessed from a heading and can be chosen; what a
// row finds, and why not, is said per row. Names and paths are compared
// without regard to case. Binding is what Bind model does: the element gets
// the variable's address as its NodeId (Annex A) and a Value attribute.

using System.Text.RegularExpressions;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Binding;

/// <summary>
/// Which row holds the heading (-1 for none; the rows up to it are skipped) and which
/// columns name the element and the variable; <see cref="Attribute"/> is the column a
/// table of bindings names the bound attribute in.
/// </summary>
public sealed record SignalColumns(int Header, int Element, int Variable)
{
    public int? Attribute { get; init; }
}

/// <summary>What a row of a signal list finds.</summary>
public enum SignalRowState
{
    /// <summary>Element and variable found, the element is not bound yet: bound when ticked.</summary>
    Found,
    /// <summary>The element is bound to this variable already.</summary>
    BoundAlready,
    /// <summary>The element is bound to another variable; ticked, it is bound to this one instead.</summary>
    BoundElsewhere,
    /// <summary>No element of the model has this name or path.</summary>
    ElementMissing,
    /// <summary>Several elements have it; one is to be chosen.</summary>
    ElementAmbiguous,
    /// <summary>No variable of the server has this NodeId, path or name.</summary>
    VariableMissing,
    /// <summary>Several variables have it; one is to be chosen.</summary>
    VariableAmbiguous,
    /// <summary>A row before binds the same element.</summary>
    Twice,
    /// <summary>The element is bound another way (an aml-opcua-variable, a BPR DataVariable, a NodeId the plugin cannot read).</summary>
    BoundOtherwise,
    /// <summary>Not a signal: an element or variable cell is empty, or the row binds another attribute than Value.</summary>
    Skipped,
}

/// <summary>A row of a signal list with the elements and variables it may mean, the ones taken, and what that gives.</summary>
public sealed record SignalRow(int Line, string ElementText, string VariableText,
    IReadOnlyList<InternalElementType> Elements, IReadOnlyList<ServerVariable> Variables)
{
    /// <summary>The element taken: the only one found, or the one chosen.</summary>
    public InternalElementType? Element { get; init; } = Elements.Count == 1 ? Elements[0] : null;

    /// <summary>The variable taken: the only one found, or the one chosen.</summary>
    public ServerVariable? Variable { get; init; } = Variables.Count == 1 ? Variables[0] : null;

    public SignalRowState State { get; init; } = SignalRowState.Skipped;

    /// <summary>Whether it is bound: proposed for a row found, set by the person otherwise.</summary>
    public bool Bind { get; init; }

    /// <summary>A row that can be bound when ticked.</summary>
    public bool Bindable => State is SignalRowState.Found or SignalRowState.BoundElsewhere;
}

public static class SignalList
{
    private static readonly string[][] ElementWords = [["element"], ["bezeichnung", "name", "signal", "symbol", "kennzeichen", "tag"]];
    private static readonly string[][] VariableWords = [["nodeid", "node id"], ["opc"], ["variable"], ["adresse", "address", "browse", "pfad", "path"]];
    private static readonly Regex NodeIdForm = new(@"^(svu=[^;]*;)?(nsu=[^;]*;|ns=\d+;)?[isgb]=", RegexOptions.CultureInvariant);

    /// <summary>
    /// The heading and columns, from the first row within the first 15 that names both an
    /// element and a variable ("Element", "Bezeichnung", "Name" ...; "NodeId", "OPC", "Variable",
    /// "Adresse" ...); without one the first column is the element's, the second the variable's.
    /// </summary>
    public static SignalColumns Guess(SignalTable table)
    {
        for (var r = 0; r < Math.Min(15, table.Rows.Count); r++)
        {
            var row = table.Rows[r];
            var element = Best(row, ElementWords, -1);
            var variable = Best(row, VariableWords, element);
            if (element < 0 || variable < 0) continue;
            var attribute = row.Select((c, i) => (c, i)).Where(x => x.c.Trim() is var t && (t.Equals("Attribute", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Attribut", StringComparison.OrdinalIgnoreCase))).Select(x => (int?)x.i).FirstOrDefault();
            return new SignalColumns(r, element, variable) { Attribute = attribute };
        }
        return new SignalColumns(-1, 0, 1);
    }

    /// <summary>The column whose heading holds a word of the highest group, not <paramref name="other"/>; -1 for none.</summary>
    private static int Best(IReadOnlyList<string> row, string[][] groups, int other)
    {
        foreach (var words in groups)
            for (var i = 0; i < row.Count; i++)
                if (i != other && words.Any(w => row[i].Contains(w, StringComparison.OrdinalIgnoreCase))) return i;
        return -1;
    }

    /// <summary>
    /// The rows after the heading with what each finds in the document and among the server's
    /// <paramref name="variables"/>; a NodeId with an index ("ns=3;...") is read with the
    /// server's <paramref name="namespaceTable"/>. Rows without any text are left out.
    /// </summary>
    public static IReadOnlyList<SignalRow> Propose(CAEXDocument doc, SignalTable table, SignalColumns columns,
        IReadOnlyList<ServerVariable> variables, IReadOnlyList<string> namespaceTable,
        IReadOnlyDictionary<System.Xml.Linq.XElement, UaNodeAddress>? resolved = null, Func<string?, bool>? serves = null)
    {
        var elements = doc.CAEXFile.InstanceHierarchy
            .SelectMany(ih => ih.Descendants<InternalElementType>().Select(e => (Element: e, Path: PathOf(e))))
            .ToList();
        var rows = new List<SignalRow>();
        for (var r = columns.Header + 1; r < table.Rows.Count; r++)
        {
            var cells = table.Rows[r];
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            var e = SignalTable.Cell(cells, columns.Element).Trim();
            var v = SignalTable.Cell(cells, columns.Variable).Trim();
            var attribute = columns.Attribute is { } a ? SignalTable.Cell(cells, a).Trim() : "";
            if (e.Length == 0 || v.Length == 0 || (attribute.Length > 0 && !attribute.Equals("Value", StringComparison.OrdinalIgnoreCase)))
            {
                rows.Add(new SignalRow(r + 1, e, v, [], []) { State = SignalRowState.Skipped });
                continue;
            }
            rows.Add(new SignalRow(r + 1, e, v, FindElements(elements, e), FindVariables(variables, v, namespaceTable)) { State = SignalRowState.Found });
        }
        return Judge(rows, resolved, serves);
    }

    /// <summary>
    /// What each row gives with the element and variable it takes, against the document's
    /// bindings and the rows before; ticked are the rows found. Called again after a choice.
    /// <paramref name="serves"/> tells whether a binding naming a server (or none) is one of the server
    /// the list is bound to, as <see cref="UaClient.Serves"/>; without it the server is not compared.
    /// </summary>
    public static IReadOnlyList<SignalRow> Judge(IReadOnlyList<SignalRow> rows,
        IReadOnlyDictionary<System.Xml.Linq.XElement, UaNodeAddress>? resolved = null, Func<string?, bool>? serves = null)
    {
        var taken = new HashSet<System.Xml.Linq.XElement>();
        var judged = new List<SignalRow>(rows.Count);
        foreach (var row in rows)
        {
            if (row.State == SignalRowState.Skipped)
            {
                judged.Add(row with { Bind = false });
                continue;
            }
            SignalRowState state;
            if (row.Element == null) state = row.Elements.Count == 0 ? SignalRowState.ElementMissing : SignalRowState.ElementAmbiguous;
            else if (row.Variable == null) state = row.Variables.Count == 0 ? SignalRowState.VariableMissing : SignalRowState.VariableAmbiguous;
            else
            {
                var bound = BoundTo(row.Element, resolved, serves);
                state = bound.Same(row.Variable.Address) ? SignalRowState.BoundAlready
                    : taken.Contains(row.Element.Node) ? SignalRowState.Twice
                    : bound.Otherwise ? SignalRowState.BoundOtherwise
                    : bound.Any ? SignalRowState.BoundElsewhere
                    : SignalRowState.Found;
                taken.Add(row.Element.Node);
            }
            judged.Add(row with { State = state, Bind = state == SignalRowState.Found });
        }
        return judged;
    }

    /// <summary>Binds the ticked rows that can be bound, with <paramref name="serverUri"/> as their ServerInstanceUri; how many.</summary>
    public static int Apply(IEnumerable<SignalRow> rows, string? serverUri)
    {
        var n = 0;
        foreach (var row in rows)
        {
            if (!row.Bind || !row.Bindable || row.Element is not { } element || row.Variable is not { } variable) continue;
            AnnexANodeId.Write(element, variable.Address with { ServerUri = serverUri });
            if (element.Attribute["Value"] == null) element.Attribute.Append("Value");
            n++;
        }
        return n;
    }

    /// <summary>
    /// The variables the list names by NodeId that are not among <paramref name="variables"/>
    /// (deeper than the search went, say): every such NodeId of every sheet asked of the
    /// server in batches; those it has as variables (their value can be read, or is refused
    /// to this client) are given, with no path. A lost connection is thrown, not one timeout a row.
    /// </summary>
    public static async Task<IReadOnlyList<ServerVariable>> CompleteAsync(SignalWorkbook book,
        IReadOnlyList<ServerVariable> variables, UaClient client, CancellationToken ct = default)
    {
        var known = variables.Select(v => v.Address with { ServerUri = null }).ToHashSet();
        var asked = new List<UaNodeAddress>();
        foreach (var cell in book.Sheets.SelectMany(s => s.Rows).SelectMany(r => r))
            if (Parse(cell.Trim(), client.NamespaceTable) is { } address && known.Add(address)) asked.Add(address);
        var more = new List<ServerVariable>();
        for (var i = 0; i < asked.Count; i += 500)
        {
            var chunk = asked.Skip(i).Take(500).ToList();
            var reads = await client.ReadManyAsync(chunk, ct);
            for (var k = 0; k < chunk.Count; k++)
                if (reads[k].Good || (reads[k].Status.StartsWith("Bad", StringComparison.Ordinal) && !NoVariable.Contains(reads[k].Status)))
                    more.Add(new ServerVariable(chunk[k], [], reads[k].DataType));
        }
        return more;
    }

    /// <summary>What a server answers for reading the value of a node that is no variable, or none at all.</summary>
    private static readonly HashSet<string> NoVariable = ["BadNodeIdUnknown", "BadNodeIdInvalid", "BadAttributeIdInvalid"];

    /// <summary>
    /// Variables read below a node, with the path of that node (from below the Objects folder)
    /// put before theirs, so a full path in the list finds them as well.
    /// </summary>
    public static IReadOnlyList<ServerVariable> Rooted(IReadOnlyList<ServerVariable> variables, IReadOnlyList<string> prefix) =>
        prefix.Count == 0 ? variables : variables.Select(v => v with { Path = [.. prefix, .. v.Path] }).ToList();

    /// <summary>
    /// How an element is bound: its address where known, whether at all, whether by another kind of binding,
    /// and whether to the server the list is bound to.
    /// </summary>
    private readonly record struct Bound(UaNodeAddress? Address, bool Any, bool Otherwise = false, bool Here = true)
    {
        public bool Same(UaNodeAddress address) => Here && Address is { } a && a with { ServerUri = null } == address with { ServerUri = null };
    }

    /// <summary>
    /// The element's binding: an Annex A NodeId (a browse path or alias as the server resolved it,
    /// in <paramref name="resolved"/>); an unreadable or unresolved one is bound elsewhere, binding
    /// again puts it right. An aml-opcua-variable or a BPR DataVariable is another kind of binding,
    /// which binding from a list would double. A NodeId of a server <paramref name="serves"/> does not
    /// take is bound elsewhere: twin plants have the same NodeIds (review 2026-11-27).
    /// </summary>
    private static Bound BoundTo(InternalElementType element, IReadOnlyDictionary<System.Xml.Linq.XElement, UaNodeAddress>? resolved,
        Func<string?, bool>? serves)
    {
        static IEnumerable<AttributeType> All(IEnumerable<AttributeType> attributes) => attributes.SelectMany(a => new[] { a }.Concat(All(a.Attribute)));
        var otherwise = All(element.Attribute).Any(LegacyOpcUaVariable.IsBound) || element.Attribute.Any(BprDataVariable.IsDataVariable);
        try
        {
            // Resolved by the server the list is bound to: its own.
            if (AnnexANodeId.IndirectOf(element) != null)
                return resolved != null && resolved.TryGetValue(element.Node, out var to) ? new Bound(to, true, otherwise) : new Bound(null, true, otherwise);
            return AnnexANodeId.Of(element) is { } a ? new Bound(a, true, otherwise, serves?.Invoke(a.ServerUri) ?? true) : new Bound(null, otherwise, otherwise);
        }
        catch (AddressingException) { return new Bound(null, true, otherwise); }
    }

    private static List<string> PathOf(InternalElementType element)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = element; o is CAEXObject c; o = c.CAEXParent as CAEXBasicObject)
        {
            parts.Insert(0, c.Name);
            if (c is InstanceHierarchyType) break;
        }
        return parts;
    }

    // '/' as AML and the plugin write paths; '\' as a list written on Windows may (cleanup 2026-12-01), tried only
    // when '/' finds nothing, since a name may hold a '\' (review 2026-12-01, R5).
    private static string[] Segments(string text, bool backslash = false) =>
        text.Split(backslash ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static List<T> Matching<T>(string text, Func<string[], List<T>> find)
    {
        var found = find(Segments(text));
        return found.Count == 0 && text.Contains('\\') ? find(Segments(text, backslash: true)) : found;
    }

    private static bool EndsWith(IReadOnlyList<string> path, string[] tail) =>
        tail.Length > 0 && path.Count >= tail.Length
        && tail.Select((t, i) => string.Equals(path[path.Count - tail.Length + i], t, StringComparison.OrdinalIgnoreCase)).All(x => x);

    private static List<InternalElementType> FindElements(List<(InternalElementType Element, List<string> Path)> elements, string text) =>
        Matching(text, tail => elements.Where(e => EndsWith(e.Path, tail)).Select(e => e.Element).ToList());

    private static List<ServerVariable> FindVariables(IReadOnlyList<ServerVariable> variables, string text, IReadOnlyList<string> namespaceTable)
    {
        if (NodeIdForm.IsMatch(text))
        {
            var address = Parse(text, namespaceTable);
            return address == null ? [] : variables.Where(v => v.Address with { ServerUri = null } == address).Take(1).ToList();
        }
        return Matching(text, tail =>
        {
            if (tail.Length > 1 && tail[0].Equals("Objects", StringComparison.OrdinalIgnoreCase)) tail = tail[1..];
            return variables.Where(v => EndsWith(v.Path, tail)).ToList();
        });
    }

    /// <summary>A NodeId's text read with the server's namespace table; null for no NodeId or a namespace the server lacks.</summary>
    private static UaNodeAddress? Parse(string text, IReadOnlyList<string> namespaceTable)
    {
        if (!NodeIdForm.IsMatch(text)) return null;
        try { return UaNodeAddress.Parse(text, namespaceTable) with { ServerUri = null }; }
        catch (FormatException) { return null; }
    }
}
