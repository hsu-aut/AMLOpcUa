// Following changed bindings without walking the document every two seconds (industry round P3).
// Keeping values live, checking bindings and watching limits each looked every two seconds whether
// the document's bindings had changed, by reading every element of it on the UI thread: with 5000
// bindings that was most of the editor's time. The document's XML says when it changes; a change
// that only writes a value (what live values do several times a second) is no change of bindings.
// A follower looks again only when something else changed since it looked last.

using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>Counts the changes of the document that may change what is bound; another document counts too.</summary>
    private long _bindingChanges;

    /// <summary>What the followers of live values and of the binding check saw last; -1 looks at once.</summary>
    private long _liveSeen = -1, _checkSeen = -1;

    /// <summary>How long following trusts the XML events alone: then it looks at the whole document (review 2026-12-03, M6).</summary>
    internal TimeSpan FullLook { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>For tests: how often following read the document's bindings to compare.</summary>
    internal int BindingLooks { get; private set; }

    /// <summary>Counts every change of the document but a value written (a unit or a name counts): what a read of bound values takes from it.</summary>
    private long _documentChanges;
    /// <summary>
    /// The attributes whose Value text live values write (each binding's bound attribute), as live values found them at
    /// their last look; null after a change that may change them, until live values look again.
    /// </summary>
    private HashSet<XElement>? _boundTargets;

    /// <summary>For tests: how often the changes of the XML had the whole document read (once per look at most since the whole-branch review, C1).</summary>
    internal int TargetWalks { get; private set; }

    /// <summary>Attributes whose Value changed while the bound attributes were not known: told apart at the next look.</summary>
    private readonly HashSet<XElement> _valuesPending = new();

    /// <summary>
    /// Called for every change of the watched XML (and with null for another document). Never reads the document: each
    /// XML event did (BindingSet.Of, 170 ms on a document of 10 000 variables), and creating and binding 20 elements
    /// took a minute (whole-branch review, C1). A Value written is told apart by the attributes bound (as live values
    /// found them, or as read once at the next look); while they are not known, it waits for that look.
    /// </summary>
    private void NoteBindingChange(XObject? changed)
    {
        // Text replaced comes as the old text removed, without its parent by then, and the new text added under it.
        if (changed is XText { Parent: null }) return;
        // Another document: what waited was of the one before.
        if (changed == null) _valuesPending.Clear();
        if (changed != null && ValueOf(changed) is { } attribute)
        {
            if (_boundTargets is { } targets)
            {
                if (targets.Contains(attribute)) return;
            }
            else
            {
                _valuesPending.Add(attribute);
                return;
            }
        }
        Count(changed);
    }

    private void Count(XObject? changed)
    {
        _documentChanges++;
        // A unit or a data type changes no binding, nor which attributes are bound.
        if (changed != null && UnitOrType(changed)) return;
        _bindingChanges++;
        _boundTargets = null;
    }

    /// <summary>The attribute whose Value a change writes (the Value element or its text); null for any other change.</summary>
    private static XElement? ValueOf(XObject changed)
    {
        var value = changed as XElement ?? changed.Parent;
        return value?.Name.LocalName == "Value" && value.Parent?.Name.LocalName == "Attribute" ? value.Parent : null;
    }

    /// <summary>
    /// Tells apart the Values written while the bound attributes were not known: one read of the document for all of them.
    /// Called before the counts are read; a Value of an attribute not bound (a NodeId's part, a data source) is a change.
    /// </summary>
    internal void SettleChanges()
    {
        if (_valuesPending.Count == 0) return;
        if (_boundTargets == null)
        {
            TargetWalks++;
            _boundTargets = BoundTargets(_document);
        }
        var changed = _valuesPending.Any(a => !_boundTargets.Contains(a));
        _valuesPending.Clear();
        if (changed) Count(null);
    }

    /// <summary>The changes of the document but a value written, once the Values written meanwhile are told apart.</summary>
    private long DocumentChanges
    {
        get
        {
            SettleChanges();
            return _documentChanges;
        }
    }

    /// <summary>Takes the bound attributes from what live values follow now: values written there are no change.</summary>
    private void KeepTargets(LiveSet? live)
    {
        if (live?.Lives.Values.FirstOrDefault() is not { } first) return;
        _boundTargets = first.Bindings.Bindings.Select(b => b.Attribute?.Node).OfType<XElement>().ToHashSet();
    }

    /// <summary>The attributes that hold bound values (a NodeId's Value attribute, an aml-opcua-variable's, a DataVariable).</summary>
    internal static HashSet<XElement> BoundTargets(CAEXDocument? document) =>
        document == null ? [] : BindingSet.Of(document).Bindings.Select(b => b.Attribute?.Node).OfType<XElement>().ToHashSet();

    /// <summary>
    /// Whether a change only writes a value: the text of the Value of an attribute that holds a bound value (what live values
    /// write). Any other Value counts as a change: a DataVariable's RefDataSource, its data source's address or namespace
    /// table, a NodeId's parts (review 2026-12-03, I1).
    /// </summary>
    internal static bool ValueWritten(XObject changed, IReadOnlySet<XElement> targets)
    {
        // Text replaced comes as the old text removed, without its parent by then, and the new text added under it.
        if (changed is XText { Parent: null }) return true;
        var value = changed as XElement ?? changed.Parent;
        if (value?.Name.LocalName != "Value" || value.Parent?.Name.LocalName != "Attribute") return false;
        return targets.Contains(value.Parent);
    }

    private static bool UnitOrType(XObject changed) =>
        changed is XAttribute { Name.LocalName: "Unit" or "AttributeDataType" } a && a.Parent?.Name.LocalName == "Attribute";

    /// <summary>Whether a change of the document's XML may change a binding: anything but a value written, a unit or a data type.</summary>
    internal static bool ChangesBound(XObject changed, IReadOnlySet<XElement> targets) => !ValueWritten(changed, targets) && !UnitOrType(changed);

    /// <summary>
    /// The plan of a read of bound values, kept while the document and the servers stay (industry round P3: each read of
    /// the live page walked the document on the UI thread). Made where the document may be read.
    /// </summary>
    private sealed class PlanCache
    {
        private (long Changes, CAEXDocument Document, BoundValueElement? Element, BoundValuePlan Plan, DateTime At)? _kept;

        /// <summary>How many plans were made: for tests.</summary>
        public int Made { get; private set; }

        public async Task<BoundValuePlan> GetAsync(CAEXDocument document, IReadOnlyList<(UaClient Client, string Name)> servers,
            BoundValueElement? element, long changes, CancellationToken ct)
        {
            if (_kept is { } k && k.Changes == changes && ReferenceEquals(k.Document, document) && Equals(k.Element, element) && k.Plan.Fits(servers)
                && DateTime.UtcNow - k.At < KeptFor)
                return k.Plan;
            var plan = await BoundValuePlan.PrepareAsync(document, servers, element, ct);
            ct.ThrowIfCancellationRequested();
            Made++;
            // One with a server that failed or a browse path not resolved is taken again at the next read.
            _kept = plan.Complete ? (changes, document, element, plan, DateTime.UtcNow) : null;
            return plan;
        }
    }

    private readonly PlanCache _pagePlans = new(), _aasPlans = new();

    /// <summary>How long a plan is kept at most, for a change the XML events do not tell (review 2026-12-03, M6).</summary>
    private static readonly TimeSpan KeptFor = TimeSpan.FromSeconds(60);

    /// <summary>What the shells served take from the document, kept while it and the element stay (industry round P3).</summary>
    private sealed class ShellPlanCache
    {
        private (long Changes, CAEXDocument Document, InternalElementType Element, bool PerChild, AasShellPlan Plan, DateTime At)? _kept;

        /// <summary>How many plans were made: for tests.</summary>
        public int Made { get; private set; }

        public AasShellPlan Get(CAEXDocument document, InternalElementType element, bool perChild, long changes)
        {
            if (_kept is { } k && k.Changes == changes && ReferenceEquals(k.Document, document) && ReferenceEquals(k.Element.Node, element.Node)
                && k.PerChild == perChild && DateTime.UtcNow - k.At < KeptFor)
                return k.Plan;
            var plan = AasExport.Plan(document, element, perChild);
            Made++;
            _kept = (changes, document, element, perChild, plan, DateTime.UtcNow);
            return plan;
        }
    }

    private readonly ShellPlanCache _aasShells = new();

    /// <summary>For tests: how often the shells served took what they need from the document.</summary>
    internal int AasShellPlansMade => _aasShells.Made;

    /// <summary>For tests: how often the live page took what it reads from the document.</summary>
    internal int PagePlansMade => _pagePlans.Made;

    /// <summary>When the followers of live values and of the binding check last read the whole document.</summary>
    private DateTime _liveLookedAt, _checkLookedAt;

    /// <summary>
    /// Whether the bindings may have changed since <paramref name="seen"/>, or the last look is <see cref="FullLook"/> ago (a
    /// change the XML events do not tell); the count now to remember when the look succeeded.
    /// </summary>
    private bool BindingsMayHaveChanged(long seen, ref DateTime lookedAt, out long now)
    {
        SettleChanges();
        now = _bindingChanges;
        var at = DateTime.UtcNow;
        if (now == seen && at - lookedAt < FullLook) return false;
        lookedAt = at;
        BindingLooks++;
        return true;
    }
}
