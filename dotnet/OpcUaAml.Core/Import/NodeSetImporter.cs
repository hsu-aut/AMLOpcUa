// UA to AML according to OPC 10000-83 Annex A, by way of Opc2Aml.
//
// Opc2Aml writes an AML file next to a path it is given. This class
// runs it against a private temporary folder, reads the container back and
// hands out the CAEX document, so callers never see the file round trip.

using Aml.Engine.AmlObjects;
using Aml.Engine.CAEX;
using MarkdownProcessor;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Import;

public sealed class ImportException : Exception
{
    public ImportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The libraries generated for one NodeSet.</summary>
public sealed record ConversionResult(
    CAEXDocument Document,
    NodeSetInfo NodeSet,
    IReadOnlyList<string> LoadedModels,
    IReadOnlyList<string> Warnings,
    TimeSpan Duration,
    bool FromCache = false);

public static class NodeSetImporter
{
    /// <summary>
    /// Where conversions are kept (<see cref="ConversionCache.Default"/>); null
    /// converts every time.
    /// </summary>
    public static ConversionCache? Cache { get; set; } = ConversionCache.Default;

    /// <summary>
    /// Opc2Aml runs one at a time in a process, and no document is loaded
    /// meanwhile: Aml.Engine keeps static state while it copies classes and
    /// resolves paths (the ID map of XmlOperation, the loaded documents), and a
    /// conversion fails with "Collection was modified" when another thread
    /// changes it. Loading a document takes the same lock (ReadContainer,
    /// AmlFiles.Load).
    /// </summary>
    internal static readonly object EngineGate = new();

    /// <summary>
    /// Converts one NodeSet into a CAEX 3.0 document holding the AML libraries
    /// of Annex A: the metamodel libraries and one ATL/ICL/RCL/SUC library per
    /// model, the model itself and everything it requires.
    /// </summary>
    /// <param name="extensions">
    /// Optional additions to Annex A to write (<see cref="AnnexAExtensionNames"/>);
    /// none by default, which gives the plain Annex A result.
    /// </param>
    /// <exception cref="ImportException">
    /// The file is not a NodeSet, a required model is missing from the catalog,
    /// or Opc2Aml failed.
    /// </exception>
    public static ConversionResult Convert(string nodeSetPath, NodeSetCatalog catalog, AnnexAExtensions extensions = AnnexAExtensions.None)
    {
        var fullPath = Path.GetFullPath(nodeSetPath);
        NodeSetInfo? read;
        try
        {
            read = NodeSetInfo.TryRead(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportException($"'{nodeSetPath}' could not be read: {ex.Message}", ex);
        }
        var info = read ?? throw new ImportException($"'{nodeSetPath}' is not an OPC UA NodeSet (no UANodeSet root element).");
        // Without Models, Opc2Aml takes the first namespace as the model and
        // loads only the UA base model (ModelManager.Read); the types of the
        // other namespaces are never loaded, and an instance of one ends in a
        // NullReferenceException (Pumps/instanceexample.xml of UA-Nodeset).
        // No rule says which models such a file requires, so it is refused.
        if (!info.HasModelsElement && info.NamespaceUris.Count > 1)
            throw new ImportException(
                $"'{Path.GetFileName(nodeSetPath)}' declares no models (no <Models> element), but uses the namespaces " +
                $"{string.Join(", ", info.NamespaceUris)}; add a <Models> element with the model and its RequiredModels.");
        if (info.Models.Count == 0)
            throw new ImportException($"'{nodeSetPath}' declares no model, so its namespace cannot be identified.");

        var missing = catalog.MissingDependencies(info);
        if (missing.Count > 0)
        {
            var list = string.Join(", ", missing.Select(m => m.ModelUri));
            throw new ImportException(
                $"'{Path.GetFileName(nodeSetPath)}' requires models that are not available: {list}. " +
                "Add a folder that contains their NodeSet files.");
        }

        var started = DateTime.UtcNow;
        var cache = Cache;
        var key = cache == null ? null : ConversionCache.Key(info, catalog, extensions);
        if (cache != null && cache.Find(key!) is { } hit)
        {
            try
            {
                var cached = ReadDocument(hit.File);
                LibraryNotices.Add(cached, info, catalog);
                SourceDocument.Stamp(cached);
                return new ConversionResult(cached, info, hit.LoadedModels, hit.Warnings, DateTime.UtcNow - started, FromCache: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A damaged entry, whatever the XML reader throws on it: convert again and replace it.
            }
        }

        var loaded = new List<string>();
        var manager = new ModelManager();
        manager.ModelRequired += (_, e) =>
        {
            var provider = catalog.Find(e.ModelUri);
            if (provider == null)
                throw new ImportException($"Opc2Aml asked for model '{e.ModelUri}', which the catalog does not know.");
            e.ModelFilePath = provider.FilePath;
            loaded.Add(e.ModelUri);
        };

        var workDir = Directory.CreateTempSubdirectory("opcuaaml-");
        try
        {
            // Opc2Aml names the container after the path it is given and stores
            // the root document inside under that file name.
            var baseName = Path.Combine(workDir.FullName, SafeFileName(Path.GetFileNameWithoutExtension(fullPath)));
            var converter = new NodeSetToAML(manager) { Extensions = extensions };
            try
            {
                lock (EngineGate)
                    using (ConversionIds.Use()) converter.CreateAML(fullPath, baseName);
            }
            catch (ImportException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ImportException($"Opc2Aml failed on '{Path.GetFileName(nodeSetPath)}': {ex.Message}", ex);
            }

            var document = ReadDocument(baseName + ".aml");
            var warnings = converter.Warnings.ToList();
            // The cache keeps Opc2Aml's own result; the notices are added to every copy read.
            cache?.Store(key!, baseName + ".aml", loaded, warnings);
            LibraryNotices.Add(document, info, catalog);
            SourceDocument.Stamp(document);
            return new ConversionResult(document, info, loaded, warnings, DateTime.UtcNow - started);
        }
        finally
        {
            try { workDir.Delete(recursive: true); }
            catch (IOException) { /* a scanner holding the file; the OS cleans temp */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Reads a converted AML file, under the lock Aml.Engine needs.</summary>
    public static CAEXDocument ReadDocument(string amlPath)
    {
        lock (EngineGate) return CAEXDocument.LoadFromFile(amlPath);
    }

    /// <summary>The root document of an .amlx unpacked at most: it is read into memory.</summary>
    private const long MaxContainerPart = 1024L * 1024 * 1024;

    /// <summary>Holds the zip entry of the container's root document to the limits of <see cref="SafeZip"/>.</summary>
    private static void CheckRoot(string amlxPath)
    {
        Uri? root;
        using (var package = System.IO.Packaging.Package.Open(amlxPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var relation = package.GetRelationshipsByType("http://schemas.automationml.org/container/relationship/RootDocument").FirstOrDefault();
            root = relation == null ? null : System.IO.Packaging.PackUriHelper.ResolvePartUri(relation.SourceUri, relation.TargetUri);
        }
        if (root == null) return;
        using var zip = System.IO.Compression.ZipFile.OpenRead(amlxPath);
        var name = Uri.UnescapeDataString(root.OriginalString.TrimStart('/'));
        var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));
        if (entry != null) SafeZip.Check(entry, MaxContainerPart);
    }

    /// <summary>Reads the root CAEX document of an .amlx container.</summary>
    public static CAEXDocument ReadContainer(string amlxPath)
    {
        // A root document that unpacks to far more than it holds is not read (review 2026-12-02); the other
        // parts (geometry, pictures) are not read here, so they are not held to it (second review).
        try { CheckRoot(amlxPath); }
        catch (InvalidDataException ex) { throw new ImportException($"'{amlxPath}': {ex.Message}", ex); }
        using var container = new AutomationMLContainer(amlxPath, FileMode.Open, FileAccess.Read);
        var root = container.RootDocumentStream()
            ?? throw new ImportException($"'{amlxPath}' has no root AML document.");
        using var copy = new MemoryStream();
        using (var limited = SafeZip.Limit(root, MaxContainerPart, "root AML document")) limited.CopyTo(copy);
        copy.Position = 0;
        lock (EngineGate) return CAEXDocument.LoadFromStream(copy);
    }

    private static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }
}
