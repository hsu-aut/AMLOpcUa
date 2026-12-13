// Runs the two chains and hands the results to the analyses. A step that
// fails does not throw: where a chain breaks is itself a result.

using System.Diagnostics;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Roundtrip;

/// <summary>The measurement checks of chain C and the null round trip (docs/roundtrip.md, "Measurement checks").</summary>
public sealed record RoundtripOptions
{
    /// <summary>The criteria beyond the thirteen: node and node class apart, the attributes of Annex A Tables A.5 to A.7, facts by group.</summary>
    public bool Extended { get; init; }

    /// <summary>Chain C a second time from the first result, compared with the first result (fixed point).</summary>
    public bool Twice { get; init; }

    /// <summary>Validate the written NodeSet against UANodeSet.xsd and load it with the OPC UA .NET stack after its required models.</summary>
    public bool LoadCheck { get; init; }

    /// <summary>The load check on the original NodeSet as well, so that what does not load as published is not put down to the round trip.</summary>
    public bool LoadCheckOriginal { get; init; }

    /// <summary>The schema of the load check; the one that ships with the tool when absent.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// The OPC Foundation's ModelCompiler as a second loader of the load check:
    /// it compiles the written NodeSet with the models it requires. Not run when absent.
    /// </summary>
    public string? ModelCompiler { get; init; }

    /// <summary>
    /// A folder for the whole output of every ModelCompiler run, one file per NodeSet and side
    /// ("result", "original"), the verdict on its first line. Not written when absent.
    /// </summary>
    public string? ModelCompilerLog { get; init; }

    /// <summary>See <see cref="AnnexAInverseOptions.UseBundledEncodings"/>.</summary>
    public bool UseBundledEncodings { get; init; } = true;

    /// <summary>Optional additions to Annex A, written by the converter and read back by the inverse (chain C only).</summary>
    public MarkdownProcessor.AnnexAExtensions Extensions { get; init; }

    public bool Any => Extended || Twice || LoadCheck;
}

public static class RoundtripRunner
{
    public const string ChainA = "UA -> AML (OPC 10000-83 Annex A) -> UA (AML-UA-XSLT rules)";
    public const string ChainB = "AML -> UA (AML-UA-XSLT rules) -> AML (OPC 10000-83 Annex A)";
    public const string ChainC = "UA -> AML (OPC 10000-83 Annex A) -> UA (inverse of Annex A)";
    public const string ChainNull = "UA -> UA (the writer of the inverse, no AML)";

    public const string CheckExtended = "Extended criteria";
    public const string CheckFixedPoint = "Fixed point: chain C on the result of chain C, against that result";
    public const string CheckLoad = "Load check";
    public const string CheckLoadOriginal = "Load check of the original";

    /// <summary>Chain C for a NodeSet: through Annex A and back through its inverse, compared node by node.</summary>
    public static RoundtripReport UaAmlUaInverse(string nodeSetPath, NodeSetCatalog catalog, RoundtripOptions? options = null)
    {
        options ??= new RoundtripOptions();
        var watch = Stopwatch.StartNew();
        var subject = Path.GetFileName(nodeSetPath);
        var notes = new List<string>();
        var checks = new List<RoundtripCheck>();
        string step = "read the NodeSet";
        try
        {
            var info = NodeSetInfo.Read(nodeSetPath);
            var modelUri = info.PrimaryModel.Model.ModelUri;

            step = "Annex A import (Opc2Aml)";
            var conversion = NodeSetImporter.Convert(nodeSetPath, catalog, options.Extensions);
            notes.AddRange(conversion.Warnings.Select(w => "Import: " + w));

            step = "export (inverse of Annex A)";
            var exported = Inverse(conversion.Document, modelUri, options);

            step = "analysis";
            var original = SafeXml.Load(nodeSetPath);
            var aml = conversion.Document.CAEXFile.Node;
            var criteria = InverseAnalysis.Analyze(original, aml, exported, modelUri);

            if (options.Extended)
                checks.Add(Guarded(CheckExtended, () => new RoundtripCheck(CheckExtended, ExtendedAnalysis.Analyze(original, aml, exported, modelUri), Array.Empty<string>())));
            if (options.Twice)
                checks.Add(Guarded(CheckFixedPoint, () => FixedPoint(exported, info, catalog, modelUri, options)));
            if (options.LoadCheck)
                checks.Add(Guarded(CheckLoad, () => Load(exported, info, catalog, options)));
            if (options.LoadCheck && options.LoadCheckOriginal)
                checks.Add(Guarded(CheckLoadOriginal, () => Load(original, info, catalog, options, CheckLoadOriginal)));
            return new RoundtripReport(subject, ChainC, criteria, null, null, watch.Elapsed, notes, checks);
        }
        catch (Exception ex)
        {
            return new RoundtripReport(subject, ChainC, Array.Empty<Criterion>(), step, Describe(ex), watch.Elapsed, notes, checks);
        }
    }

    /// <summary>
    /// The null round trip: the NodeSet written again by the writer of the
    /// inverse, without AML, and compared as chain C compares. What it loses,
    /// the writer or the comparison lose.
    /// </summary>
    public static RoundtripReport Null(string nodeSetPath, NodeSetCatalog catalog, RoundtripOptions? options = null)
    {
        options ??= new RoundtripOptions();
        var watch = Stopwatch.StartNew();
        var subject = Path.GetFileName(nodeSetPath);
        var checks = new List<RoundtripCheck>();
        string step = "read the NodeSet";
        try
        {
            var info = NodeSetInfo.Read(nodeSetPath);
            var model = info.PrimaryModel.Model;
            var original = SafeXml.Load(nodeSetPath);

            step = "write (writer of the inverse)";
            var written = AnnexAInverse.Rewrite(original, new AnnexAInverseOptions
            {
                NamespaceUri = model.ModelUri, Version = model.Version, PublicationDate = model.PublicationDate,
                UseBundledEncodings = options.UseBundledEncodings,
            });
            // Through text, as a written file is read again: by the same reader as the
            // original, which keeps text of white space (a String of a line break is data).
            using (var text = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(written.ToString(SaveOptions.DisableFormatting))))
                written = SafeXml.Load(text);

            step = "analysis";
            var criteria = InverseAnalysis.Analyze(original, null, written, model.ModelUri);
            if (options.Extended)
                checks.Add(Guarded(CheckExtended, () => new RoundtripCheck(CheckExtended, ExtendedAnalysis.Analyze(original, null, written, model.ModelUri), Array.Empty<string>())));
            if (options.LoadCheck)
                checks.Add(Guarded(CheckLoad, () => Load(written, info, catalog, options)));
            return new RoundtripReport(subject, ChainNull, criteria, null, null, watch.Elapsed, Array.Empty<string>(), checks);
        }
        catch (Exception ex)
        {
            return new RoundtripReport(subject, ChainNull, Array.Empty<Criterion>(), step, Describe(ex), watch.Elapsed, Array.Empty<string>(), checks);
        }
    }

    /// <summary>
    /// A check that fails is reported as stopped, with its error; the criteria
    /// and the other checks stay. A failure here is a finding of the check (the
    /// fixed point stops where Opc2Aml cannot read what the inverse wrote).
    /// </summary>
    private static RoundtripCheck Guarded(string name, Func<RoundtripCheck> check)
    {
        try
        {
            return check();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new RoundtripCheck(name, Array.Empty<Criterion>(), new[] { "stopped: " + Describe(ex) });
        }
    }

    private static XDocument Inverse(CAEXDocument document, string modelUri, RoundtripOptions options) =>
        NodeSetExporter.Export(document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = modelUri, UseBundledEncodings = options.UseBundledEncodings,
            AnnexAExtensions = options.Extensions,
        });

    /// <summary>
    /// Chain C again on the result of the first pass: a NodeSet that is
    /// already in the image of Annex A and its inverse should come back
    /// unchanged. The second result is compared with the first.
    /// </summary>
    private static RoundtripCheck FixedPoint(XDocument first, NodeSetInfo info, NodeSetCatalog catalog, string modelUri, RoundtripOptions options)
    {
        var work = Directory.CreateTempSubdirectory("opcuaaml-fixedpoint-");
        try
        {
            var file = Path.Combine(work.FullName, Path.GetFileName(info.FilePath));
            first.Save(file);
            var conversion = NodeSetImporter.Convert(file, catalog, options.Extensions);
            var second = Inverse(conversion.Document, modelUri, options);
            var aml = conversion.Document.CAEXFile.Node;
            var criteria = InverseAnalysis.Analyze(first, aml, second, modelUri).ToList();
            if (options.Extended) criteria.AddRange(ExtendedAnalysis.Analyze(first, aml, second, modelUri));
            return new RoundtripCheck(CheckFixedPoint, criteria, conversion.Warnings.Select(w => "Import of the first result: " + w).ToList());
        }
        finally
        {
            try { work.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static RoundtripCheck Load(XDocument written, NodeSetInfo info, NodeSetCatalog catalog, RoundtripOptions options, string name = CheckLoad)
    {
        var required = catalog.Dependencies(info)
            .Where(d => d.PrimaryModel.Model.ModelUri != NodeSetInfo.UaNamespace)
            .Select(d => d.FilePath).ToList();
        var result = LoadCheck.Check(written, required, catalog, options.Schema);
        var notes = new List<string>
        {
            $"Result: {result.Kind}",
            result.Schema == null ? "Schema: none found, not validated" : $"Schema {Path.GetFileName(result.Schema)}: {result.SchemaErrors} errors" + (result.FirstSchemaError is { } e ? $", first: {e}" : ""),
            result.Imported ? $"Imported by the OPC UA .NET stack after {required.Count} required models: {result.Nodes} nodes" : $"Import failed: {result.ImportError}",
            $"Unresolved NodeIds: {result.Unresolved}" + (result.UnresolvedExamples.Count > 0 ? ", for example " + string.Join("; ", result.UnresolvedExamples.Take(5)) : ""),
        };
        if (options.ModelCompiler != null)
            notes.Add("ModelCompiler: " + Compile(written, info, catalog, options, name == CheckLoadOriginal ? "original" : "result"));
        return new RoundtripCheck(name, Array.Empty<Criterion>(), notes);
    }

    /// <summary>
    /// The second loader: the ModelCompiler reads the written NodeSet with the
    /// models it requires and generates its NodeSet and code. It stops at a
    /// type definition or supertype it cannot find; a plain reference to a
    /// missing node it passes over.
    /// </summary>
    private static string Compile(XDocument written, NodeSetInfo info, NodeSetCatalog catalog, RoundtripOptions options, string side)
    {
        var work = Directory.CreateTempSubdirectory("opcuaaml-compile-");
        string verdict, output;
        try
        {
            var file = Path.Combine(work.FullName, Path.GetFileName(info.FilePath));
            written.Save(file);
            var result = OpcUaAml.ModelDesign.ModelCompilerTool.CompileAsync(file, Path.Combine(work.FullName, "out"),
                new OpcUaAml.ModelDesign.CompileOptions { Executable = options.ModelCompiler, Catalog = catalog, SpecificationVersion = "v105" })
                .GetAwaiter().GetResult();
            output = result.Output;
            verdict = FirstException(output) is { } exception ? "failed: " + exception : "compiled";
        }
        catch (OpcUaAml.ModelDesign.ModelCompilerException ex)
        {
            // The decisive line from the whole output: the compiler's stack trace pushes it out of the
            // last lines the message keeps (an IOException read as "wrote no NodeSet", R2-2).
            output = ex.Output ?? ex.Message;
            verdict = "failed: " + (FirstException(output) ?? FirstException(ex.Message) ?? Lines(ex.Message)[0].Trim());
        }
        finally
        {
            try { work.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (options.ModelCompilerLog is { } log)
        {
            Directory.CreateDirectory(log);
            var name = Path.GetRelativePath(Environment.CurrentDirectory, info.FilePath).Replace('\\', '~').Replace('/', '~').Replace(':', '~');
            File.WriteAllText(Path.Combine(log, $"{name}.{side}.txt"), verdict + "\n\n" + output);
        }
        return verdict;
    }

    private static string? FirstException(string text) =>
        Lines(text).FirstOrDefault(l => l.Contains("exception", StringComparison.OrdinalIgnoreCase))?.Trim();

    /// <summary>Chain A for a NodeSet; the catalog supplies the models it requires.</summary>
    public static RoundtripReport UaAmlUa(string nodeSetPath, NodeSetCatalog catalog)
    {
        var watch = Stopwatch.StartNew();
        var subject = Path.GetFileName(nodeSetPath);
        var notes = new List<string>();
        string step = "read the NodeSet";
        try
        {
            var info = NodeSetInfo.Read(nodeSetPath);
            var modelUri = info.PrimaryModel.Model.ModelUri;

            step = "Annex A import (Opc2Aml)";
            var conversion = NodeSetImporter.Convert(nodeSetPath, catalog);
            notes.AddRange(conversion.Warnings.Select(w => "Import: " + w));

            step = "export (AML-UA-XSLT rules)";
            var exported = NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1) });

            step = "analysis";
            var criteria = UaAmlUaAnalysis.Analyze(UaGraph.Load(nodeSetPath), UaGraph.Load(exported), modelUri, RequiredGraphs(info, catalog));
            return new RoundtripReport(subject, ChainA, criteria, null, null, watch.Elapsed, notes);
        }
        catch (Exception ex)
        {
            return new RoundtripReport(subject, ChainA, Array.Empty<Criterion>(), step, Describe(ex), watch.Elapsed, notes);
        }
    }

    /// <summary>
    /// Chain B for an AML document. The catalog must supply the AML base types
    /// NodeSet (http://opcfoundation.org/UA/AML/); the exported file's own
    /// models are added from the export.
    /// </summary>
    public static RoundtripReport AmlUaAml(string amlPath, NodeSetCatalog catalog)
    {
        var watch = Stopwatch.StartNew();
        var subject = Path.GetFileName(amlPath);
        var notes = new List<string>();
        string step = "read the document";
        var work = Directory.CreateTempSubdirectory("opcuaaml-roundtrip-");
        try
        {
            var original = SafeXml.Load(amlPath);

            step = "export (AML-UA-XSLT rules)";
            var exported = NodeSetExporter.Export(original, new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1) });
            var nodeSetFile = Path.Combine(work.FullName, Path.GetFileNameWithoutExtension(amlPath) + ".NodeSet2.xml");
            exported.Save(nodeSetFile);

            step = "Annex A import (Opc2Aml)";
            catalog.AddFile(nodeSetFile);
            var conversion = NodeSetImporter.Convert(nodeSetFile, catalog);
            notes.AddRange(conversion.Warnings.Select(w => "Import: " + w));
            var roundtrip = new XDocument(new XElement(conversion.Document.CAEXFile.Node));

            step = "analysis";
            var criteria = AmlUaAmlAnalysis.Analyze(original, roundtrip);
            return new RoundtripReport(subject, ChainB, criteria, null, null, watch.Elapsed, notes);
        }
        catch (Exception ex)
        {
            return new RoundtripReport(subject, ChainB, Array.Empty<Criterion>(), step, Describe(ex), watch.Elapsed, notes);
        }
        finally
        {
            try { work.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The models a NodeSet requires, transitively, without the UA base model.</summary>
    private static IEnumerable<UaGraph> RequiredGraphs(NodeSetInfo root, NodeSetCatalog catalog)
    {
        var seen = new HashSet<string>(root.Models.Select(m => m.Model.ModelUri), StringComparer.Ordinal) { UaGraph.Ua };
        var queue = new Queue<NodeSetInfo>(new[] { root });
        while (queue.Count > 0)
            foreach (var req in queue.Dequeue().Models.SelectMany(m => m.RequiredModels))
                if (seen.Add(req.ModelUri) && catalog.Find(req.ModelUri) is { } provider)
                {
                    queue.Enqueue(provider);
                    yield return UaGraph.Load(provider.FilePath);
                }
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    private static string Describe(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException != null && inner is ImportException) inner = inner.InnerException;
        var frame = new StackTrace(inner, true).GetFrames()?.FirstOrDefault(f => f.GetMethod()?.DeclaringType?.Namespace?.StartsWith("MarkdownProcessor") == true);
        var where = frame?.GetMethod() is { } m ? $" (in {m.DeclaringType?.Name}.{m.Name})" : "";
        return $"{inner.GetType().Name}: {inner.Message}{where}";
    }
}
