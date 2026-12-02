// Brings the libraries of a converted NodeSet into an existing document.
//
// Libraries are the unit of exchange: Opc2Aml generates one ATL, ICL, RCL and
// SUC library per UA namespace, and every class in them is addressed by a path
// that starts with the library name. Replacing a library as a whole therefore
// keeps every reference into it valid, as long as the class names survive,
// while merging class by class could leave a half-updated namespace behind.
//
// The AutomationML base libraries come along with every conversion, in the
// version the converter carries. A document that already gets them through an
// ExternalReference keeps that one: the imported classes are pointed at it
// (Alias@Library/Class) instead of adding a second, older copy, which the
// editor reports as libraries that cannot be verified. That happens only when
// the referenced file holds every class the import points at.

using System.Xml.Linq;
using Aml.Engine.CAEX;

namespace OpcUaAml.Import;

public enum LibraryAction { Added, Replaced, Kept }

public sealed record LibraryChange(string Kind, string Name, LibraryAction Action, string? ModelVersion, string? Note = null);

public sealed record MergeReport(IReadOnlyList<LibraryChange> Changes)
{
    public int Added => Changes.Count(c => c.Action == LibraryAction.Added);
    public int Replaced => Changes.Count(c => c.Action == LibraryAction.Replaced);
    public int Kept => Changes.Count(c => c.Action == LibraryAction.Kept);

    public override string ToString() =>
        $"{Added} librar{(Added == 1 ? "y" : "ies")} added, {Replaced} replaced, {Kept} kept";
}

public sealed class MergeOptions
{
    /// <summary>
    /// Replace a library the document already has when it was generated from
    /// OPC UA (see <see cref="LibraryMerger.IsGeneratedLibrary"/>). Off, an
    /// existing library is kept and the imported one dropped.
    /// </summary>
    public bool ReplaceGeneratedLibraries { get; init; } = true;

    /// <summary>Told what was left out on purpose, such as an external library on another computer.</summary>
    public Action<string>? Warn { get; init; }

    /// <summary>
    /// Replace a library even when the document's copy was generated from a
    /// newer publication of the same model. Off, the newer copy stays and the
    /// change carries a note saying so.
    /// </summary>
    public bool AllowDowngrade { get; init; }

    /// <summary>
    /// The folder of the target document, where the files its ExternalReferences
    /// name are looked for. Without it, external references are not looked into.
    /// </summary>
    public string? DocumentFolder { get; init; }
}

public static class LibraryMerger
{
    /// <summary>The CAEX version the Annex A libraries are written in.</summary>
    public const string RequiredSchemaVersion = "3.0";

    /// <summary>
    /// True for libraries Annex A generates: one per UA namespace (prefix and
    /// namespace URI) and the OpcAmlMetaModel libraries. The AutomationML base
    /// libraries are not generated and are never replaced.
    /// </summary>
    public static bool IsGeneratedLibrary(string name) =>
        name.StartsWith("ATL_", StringComparison.Ordinal)
        || name.StartsWith("ICL_", StringComparison.Ordinal)
        || name.StartsWith("RCL_", StringComparison.Ordinal)
        || name.StartsWith("SUC_", StringComparison.Ordinal);

    /// <summary>
    /// Copies every library of <paramref name="source"/> into
    /// <paramref name="target"/>, keeping IDs: Opc2Aml encodes the UA NodeId in
    /// each ID, and a later import of the same namespace must hit the same IDs.
    /// </summary>
    /// <exception cref="ImportException">The target is not a CAEX 3.0 document.</exception>
    public static MergeReport Merge(CAEXDocument target, CAEXDocument source, MergeOptions? options = null)
    {
        options ??= new MergeOptions();
        // CAEX 3.0 of AutomationML Edition 2 only: Edition 1 cannot hold the libraries,
        // and another edition references otherwise than they do (AmlEditions).
        AmlEditions.Require(target);

        var changes = new List<LibraryChange>();
        var s = source.CAEXFile;
        var t = target.CAEXFile;
        var elsewhere = new Elsewhere(ExternalLibraries.Read(target, options.DocumentFolder, options.Warn), source);

        var steps = new List<Step>();
        steps.AddRange(PlanKind("AttributeTypeLib", s.AttributeTypeLib, t.AttributeTypeLib, options, elsewhere, changes));
        steps.AddRange(PlanKind("InterfaceClassLib", s.InterfaceClassLib, t.InterfaceClassLib, options, elsewhere, changes));
        steps.AddRange(PlanKind("RoleClassLib", s.RoleClassLib, t.RoleClassLib, options, elsewhere, changes));
        steps.AddRange(PlanKind("SystemUnitClassLib", s.SystemUnitClassLib, t.SystemUnitClassLib, options, elsewhere, changes));

        // All old libraries go first, then the new ones come, with the
        // editor's services held (EditorServices): with automatic reference
        // updates on, removing a library cleared every reference into it.
        EditorServices.Hold(target, () =>
        {
            foreach (var step in steps.Where(x => x.Remove != null)) step.Remove!();
            // Back at the places the old ones had: in the order of those
            // places, so each lands where its predecessor was.
            foreach (var step in steps.OrderBy(x => x.Kind).ThenBy(x => x.Index)) step.Insert();
        });

        return new MergeReport(changes);
    }

    /// <summary>
    /// One library of a merge: the old one to remove, if any, and the new one
    /// to insert, at <see cref="Index"/> among its kind or, for an added one
    /// (<see cref="int.MaxValue"/>), at the end.
    /// </summary>
    private sealed record Step(int Kind, int Index, Action? Remove, Action Insert);

    /// <summary>
    /// Inserts a library at <paramref name="index"/>, or at the end when the
    /// sequence is shorter, without making its name unique. InsertAt adds a
    /// sibling as it is, but past the end it falls back to an insert that
    /// does: with the editor's unique name service that rewrote every
    /// reference into the library under the same path again, 58 000 recorded
    /// changes for the UA base model and DI.
    /// </summary>
    private static void InsertAsIs<T>(CAEXSequence<T> into, int index, T library) where T : CAEXObject
    {
        if (index < into.Count) into.InsertAt(index, library);
        else into.Insert(library, asFirst: false, asIs: true);
    }

    private static int KindOrder(string kind) => kind switch
    {
        "AttributeTypeLib" => 0,
        "InterfaceClassLib" => 1,
        "RoleClassLib" => 2,
        _ => 3,
    };

    /// <summary>Decides for each library of one kind what happens to it, and reports it; <see cref="Merge"/> carries it out.</summary>
    private static List<Step> PlanKind<T>(string kind, CAEXSequence<T> from, CAEXSequence<T> into,
        MergeOptions options, Elsewhere elsewhere, List<LibraryChange> changes)
        where T : CAEXObject
    {
        var steps = new List<Step>();
        var order = KindOrder(kind);
        var present = into.ToList();
        foreach (var lib in from.ToList())
        {
            var existing = into.FirstOrDefault(x => x.Name == lib.Name);
            var incoming = OpcUaLibraryInfo.Read((CAEXBasicObject)(object)lib);
            string? note = null;

            if (existing == null && !IsGeneratedLibrary(lib.Name) && elsewhere.Provider(lib.Name) is { } provider)
            {
                if (elsewhere.Redirects.ContainsKey(lib.Name))
                {
                    changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Kept, null,
                        $"taken from the external reference {provider.Alias} ({provider.Path}, {provider.Version ?? "no version"})"));
                    continue;
                }
                note = $"the external reference {provider.Alias} ({provider.Path}) lacks " +
                       $"{string.Join(", ", elsewhere.Missing(lib.Name))}, so the import's copy is added";
            }

            if (existing != null)
            {
                var info = OpcUaLibraryInfo.Read((CAEXBasicObject)(object)existing);
                if (!IsGeneratedLibrary(lib.Name) || !options.ReplaceGeneratedLibraries)
                {
                    changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Kept, info?.ModelVersion));
                    continue;
                }
                if (!options.AllowDowngrade && IsNewer(info, incoming))
                {
                    changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Kept, info?.ModelVersion,
                        $"the document has {Describe(info!)}, the import only {Describe(incoming!)}"));
                    continue;
                }

                // Same place in the document, so a replaced library does not
                // jump to the end of the tree the user is looking at.
                var index = present.IndexOf(existing);
                var replacement = elsewhere.Rewrite(Detached(lib));
                // A library that did not change stays as it is. Each conversion
                // hands out new IDs, so the UA base model and DI came anew with
                // every import that requires them; replacing them made the editor
                // work for minutes when instances used their classes.
                if (SameContent(existing.Node, replacement.Node))
                {
                    changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Kept, info?.ModelVersion));
                    continue;
                }
                steps.Add(new Step(order, index, () => existing.Remove(), () => InsertAsIs(into, index, replacement)));
                changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Replaced, incoming?.ModelVersion,
                    info != null && incoming != null && !Equals(info, incoming)
                        ? $"{Describe(info)} replaced by {Describe(incoming)}" : null));
                continue;
            }

            var added = elsewhere.Rewrite(Detached(lib));
            steps.Add(new Step(order, int.MaxValue, null, () => into.Insert(added, asFirst: false, asIs: true)));
            changes.Add(new LibraryChange(kind, lib.Name, LibraryAction.Added, incoming?.ModelVersion, note));
        }
        return steps;
    }

    /// <summary>
    /// Two libraries alike but for the IDs of their elements: names, other
    /// attributes, children in order and texts. Classes are found by path, and
    /// links name their sides by reference and NodeId, so the IDs carry nothing.
    /// </summary>
    internal static bool SameContent(System.Xml.Linq.XElement a, System.Xml.Linq.XElement b)
    {
        if (a.Name != b.Name) return false;
        static List<System.Xml.Linq.XAttribute> Attributes(System.Xml.Linq.XElement e) =>
            e.Attributes().Where(x => !x.IsNamespaceDeclaration && x.Name.LocalName != "ID")
                .OrderBy(x => x.Name.ToString(), StringComparer.Ordinal).ToList();
        var aa = Attributes(a);
        var ba = Attributes(b);
        if (aa.Count != ba.Count) return false;
        for (var i = 0; i < aa.Count; i++)
            if (aa[i].Name != ba[i].Name || aa[i].Value != ba[i].Value) return false;
        var ac = a.Elements().ToList();
        var bc = b.Elements().ToList();
        if (ac.Count != bc.Count) return false;
        if (ac.Count == 0) return a.Value == b.Value;
        for (var i = 0; i < ac.Count; i++)
            if (!SameContent(ac[i], bc[i])) return false;
        return true;
    }

    private static bool IsNewer(OpcUaLibraryInfo? present, OpcUaLibraryInfo? incoming) =>
        present?.PublicationDate != null && incoming?.PublicationDate != null
        && present.PublicationDate > incoming.PublicationDate;

    private static string Describe(OpcUaLibraryInfo info) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{info.ModelVersion ?? "?"} ({info.PublicationDate:yyyy-MM-dd})");

    /// <summary>
    /// Which base libraries the target gets through an ExternalReference, and
    /// whether each holds every class the imported libraries point at.
    /// </summary>
    internal sealed class Elsewhere
    {
        private readonly IReadOnlyDictionary<string, ExternalLibraries.Library> _external;
        private readonly Dictionary<string, List<string>> _missing = new(StringComparer.Ordinal);

        /// <summary>Library name to the alias its class paths get.</summary>
        public Dictionary<string, string> Redirects { get; } = new(StringComparer.Ordinal);

        public Elsewhere(IReadOnlyDictionary<string, ExternalLibraries.Library> external, CAEXDocument source)
        {
            _external = external;
            if (external.Count == 0) return;
            var needed = source.CAEXFile.Node.Descendants().Attributes()
                .Where(a => ClassPathAttributes.Contains(a.Name.LocalName))
                .Select(a => a.Value)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var (name, library) in external)
            {
                var missing = needed.Where(p => p.StartsWith(name + "/", StringComparison.Ordinal) && !library.ClassPaths.Contains(p)).ToList();
                if (missing.Count == 0) Redirects[name] = library.Alias;
                else _missing[name] = missing.Select(p => p[(name.Length + 1)..]).Distinct().Order(StringComparer.Ordinal).ToList();
            }
        }

        public ExternalLibraries.Library? Provider(string name) => _external.GetValueOrDefault(name);

        public IEnumerable<string> Missing(string name) => _missing.GetValueOrDefault(name) ?? new List<string>();

        /// <summary>Points the class paths of a copied library at the external libraries.</summary>
        public T Rewrite<T>(T copy) where T : CAEXObject
        {
            if (Redirects.Count == 0) return copy;
            foreach (var attribute in ((CAEXBasicObject)(object)copy).Node.DescendantsAndSelf().Attributes()
                         .Where(a => ClassPathAttributes.Contains(a.Name.LocalName)).ToList())
            {
                var slash = attribute.Value.IndexOf('/');
                if (slash > 0 && Redirects.TryGetValue(attribute.Value[..slash], out var alias))
                    attribute.Value = alias + "@" + attribute.Value;
            }
            return copy;
        }
    }

    /// <summary>The CAEX attributes that hold a path to a class or an attribute type.</summary>
    internal static readonly HashSet<string> ClassPathAttributes = new(StringComparer.Ordinal)
    {
        "RefBaseClassPath", "RefBaseSystemUnitPath", "RefRoleClassPath", "RefBaseRoleClassPath", "RefAttributeType",
    };

    /// <summary>A deep copy with IDs unchanged, not attached to any document.</summary>
    private static T Detached<T>(T lib) where T : CAEXObject =>
        (T)lib.Copy(deepCopy: true, assignNewIDs: false, includeSubClasses: true);
}
