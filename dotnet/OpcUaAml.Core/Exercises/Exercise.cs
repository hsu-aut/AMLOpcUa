// Exercises with an automatic check (idea 24, 2026-11-28), for teaching: a task a lecturer
// writes as a small JSON file (docs/exercises.md), worked on freely in the open document and
// the practice plant, and checked on request. Unlike a lesson, nothing is shown step by step;
// the check says per point what is done and gives the hint the lecturer wrote for what is not.
//
// Elements are found by the end of their path: "ST30_Processing/Speed" is any element named
// Speed below one named ST30_Processing, wherever the student put them.

using System.Globalization;
using System.Text.Json;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;
using OpcUaAml.Checks;
using OpcUaAml.Import;

namespace OpcUaAml.Exercises;

/// <summary>What one point of an exercise checks.</summary>
public enum CheckKind
{
    /// <summary>An element is in the document (<see cref="ExerciseCheck.Path"/>).</summary>
    Element,
    /// <summary>The element is bound to a variable of a server, to <see cref="ExerciseCheck.Node"/> if given.</summary>
    Bound,
    /// <summary>An attribute of the element in the document has the value <see cref="ExerciseCheck.Expected"/>.</summary>
    Value,
    /// <summary>The variable the element is bound to has the value <see cref="ExerciseCheck.Expected"/> in the plant.</summary>
    PlantValue,
    /// <summary>The document holds the libraries of the UA namespace <see cref="ExerciseCheck.Uri"/>.</summary>
    Namespace,
    /// <summary>Check (the instances against their UA types) finds no error.</summary>
    CheckClean,
}

/// <summary>One point of an exercise: what is checked, what it says, and the hint when it is not met.</summary>
public sealed record ExerciseCheck(CheckKind Kind, string Text, string? Hint = null)
{
    public string? Path { get; init; }
    public string? Attribute { get; init; }
    public string? Expected { get; init; }
    public double Tolerance { get; init; }
    public string? Uri { get; init; }
    public string? Node { get; init; }
}

/// <summary>An exercise: its title, the task, and the points checked.</summary>
public sealed record Exercise(string Title, string Text, IReadOnlyList<ExerciseCheck> Checks)
{
    /// <summary>Where it came from: a file, or the name of a built-in one.</summary>
    public string? Source { get; init; }
}

/// <summary>An exercise file that cannot be used, and why.</summary>
public sealed class ExerciseFormatException(string message) : Exception(message);

/// <summary>How a point came out; <see cref="Detail"/> says what was found.</summary>
public sealed record CheckOutcome(ExerciseCheck Check, bool Passed, string? Detail)
{
    /// <summary>The text <see cref="Detail"/> was made from, with <see cref="Args"/>, for a translation.</summary>
    public string? Format { get; init; }

    public IReadOnlyList<string> Args { get; init; } = [];
}

/// <summary>What the check says it found, as texts to translate.</summary>
public static class OutcomeTexts
{
    public const string Errors = "{0} error(s)";
    public const string NoElement = "no element {0}";
    public const string NotBound = "not bound";
    public const string BoundTo = "bound to {0}";
    public const string BoundIndirectly = "bound by a browse path or an alias";
    public const string NoAttribute = "no attribute {0}";
    public const string Is = "is {0}";
    public const string IsEmpty = "is empty";
    public const string NotBoundToAddress = "not bound to an address";
    public const string NoServer = "no server connected";
    public const string NotRead = "could not be read: {0}";
    public const string IsInPlant = "is {0} in the plant";
    public const string IsEmptyInPlant = "is empty in the plant";
    public const string NothingToCheck = "the document holds no element to check";
    public const string NotConnected = "the server {0} is not connected";

    public static readonly IReadOnlyList<string> All =
        [Errors, NoElement, NotBound, BoundTo, BoundIndirectly, NoAttribute, Is, IsEmpty, NotBoundToAddress, NoServer, NotRead, IsInPlant, IsEmptyInPlant,
         NothingToCheck, NotConnected];
}

public static class ExerciseFile
{
    private static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// Reads an exercise from its JSON text. A text may be a string or one per language
    /// (<c>{ "en": "…", "de": "…" }</c>): <paramref name="language"/> is taken, else English, else the first.
    /// </summary>
    public static Exercise Parse(string json, string? source = null, string? language = null)
    {
        string? Text(JsonElement e, string name) => Localized(e, name, language);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, Options); }
        catch (JsonException ex) { throw new ExerciseFormatException($"Not JSON: {ex.Message}"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ExerciseFormatException("An exercise is a JSON object with title, text and checks.");
            var title = Text(root, "title") ?? throw new ExerciseFormatException("The exercise has no title.");
            var text = Text(root, "text") ?? throw new ExerciseFormatException("The exercise has no text.");
            if (!root.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Array || checks.GetArrayLength() == 0)
                throw new ExerciseFormatException("The exercise has no checks.");
            var list = new List<ExerciseCheck>();
            var n = 0;
            foreach (var c in checks.EnumerateArray())
            {
                n++;
                if (c.ValueKind != JsonValueKind.Object) throw new ExerciseFormatException($"Check {n} is no object.");
                var kindText = Text(c, "kind") ?? throw new ExerciseFormatException($"Check {n} has no kind.");
                if (!Enum.TryParse<CheckKind>(kindText, ignoreCase: true, out var kind) || int.TryParse(kindText, out _))
                    throw new ExerciseFormatException($"Check {n}: '{kindText}' is no kind of check (element, bound, value, plantValue, namespace, checkClean).");
                var check = new ExerciseCheck(kind, Text(c, "text") ?? throw new ExerciseFormatException($"Check {n} has no text."), Text(c, "hint"))
                {
                    Path = Text(c, "path"),
                    Attribute = Text(c, "attribute"),
                    Expected = c.TryGetProperty("equals", out var eq) ? eq.ValueKind == JsonValueKind.String ? eq.GetString() : eq.GetRawText() : null,
                    Tolerance = c.TryGetProperty("tolerance", out var tol) && tol.ValueKind == JsonValueKind.Number ? tol.GetDouble() : 0,
                    Uri = Text(c, "uri"),
                    Node = Text(c, "node"),
                };
                var missing = kind switch
                {
                    CheckKind.Element or CheckKind.Bound when check.Path == null => "path",
                    CheckKind.Value or CheckKind.PlantValue when check.Path == null => "path",
                    CheckKind.Value or CheckKind.PlantValue when check.Expected == null => "equals",
                    CheckKind.Namespace when check.Uri == null => "uri",
                    _ => null,
                };
                if (missing != null) throw new ExerciseFormatException($"Check {n} ({kindText}) needs '{missing}'.");
                // A namespace index (ns=1) differs from server to server; the check needs the URI (review 2026-11-28).
                if (check.Node != null && (!check.Node.Contains("nsu=", StringComparison.Ordinal) || !UaNodeAddress.TryParse(check.Node, null, out _)))
                    throw new ExerciseFormatException($"Check {n}: '{check.Node}' is no NodeId with its namespace URI, as nsu=http://example.org/Plant/;i=1167.");
                list.Add(check);
            }
            return new Exercise(title, text, list) { Source = source };
        }
    }

    /// <summary>Reads an exercise file.</summary>
    public static Exercise Load(string path, string? language = null) => Parse(File.ReadAllText(path), path, language);

    private static string? Localized(JsonElement e, string name, string? language)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Object)
        {
            var texts = v.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())).ToList();
            var pick = texts.FirstOrDefault(p => string.Equals(p.Name, language, StringComparison.OrdinalIgnoreCase)).Value;
            if (pick.ValueKind != JsonValueKind.String) pick = texts.FirstOrDefault(p => p.Name.Equals("en", StringComparison.OrdinalIgnoreCase)).Value;
            if (pick.ValueKind != JsonValueKind.String && texts.Count > 0) pick = texts[0].Value;
            return pick.ValueKind == JsonValueKind.String ? pick.GetString()!.Trim() : null;
        }
        return v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
    }
}

/// <summary>
/// Thrown by a plant reader when no server connected serves the server a binding names: the
/// check says so instead of reading the variable of another server with the same NodeIds.
/// </summary>
public sealed class ServerNotConnectedException(string serverUri) : Exception($"The server {serverUri} is not connected.")
{
    public string ServerUri { get; } = serverUri;
}

public static class ExerciseChecker
{
    /// <summary>
    /// Checks every point of the exercise in the document; <paramref name="readPlant"/> reads a
    /// bound variable from the server it belongs to (null when none is connected). It runs on the
    /// caller's thread throughout: the document is not to be read beside the editor's changes.
    /// </summary>
    public static async Task<IReadOnlyList<CheckOutcome>> CheckAsync(Exercise exercise, CAEXDocument document,
        Func<UaNodeAddress, CancellationToken, Task<object?>>? readPlant, CancellationToken ct = default)
    {
        var outcomes = new List<CheckOutcome>();
        foreach (var check in exercise.Checks)
        {
            ct.ThrowIfCancellationRequested();
            outcomes.Add(await OneAsync(check, document, readPlant, ct));
        }
        return outcomes;
    }

    private static async Task<CheckOutcome> OneAsync(ExerciseCheck check, CAEXDocument document,
        Func<UaNodeAddress, CancellationToken, Task<object?>>? readPlant, CancellationToken ct)
    {
        CheckOutcome Result(bool passed, string? format = null, params string[] args) =>
            new(check, passed, format == null ? null : string.Format(CultureInfo.InvariantCulture, format, args)) { Format = format, Args = args };
        switch (check.Kind)
        {
            case CheckKind.Namespace:
                return Result(NamespaceOverview.Of(document).Any(n => string.Equals(n.NamespaceUri, check.Uri, StringComparison.Ordinal)));
            case CheckKind.CheckClean:
            {
                // Nothing to check is no "no error found" (review 2026-11-28).
                if (!document.CAEXFile.InstanceHierarchy.Any(ih => ih.InternalElement.Any())) return Result(false, OutcomeTexts.NothingToCheck);
                var errors = AnnexAChecker.Check(document).Count(f => f.Severity == Severity.Error);
                return errors == 0 ? Result(true) : Result(false, OutcomeTexts.Errors, errors.ToString(CultureInfo.InvariantCulture));
            }
        }
        // Every element on the path, and with a node every element bound to it, whatever its name:
        // one that meets the point is enough (review 2026-11-28).
        var candidates = Candidates(document, check);
        if (candidates.Count == 0) return Result(false, OutcomeTexts.NoElement, check.Path ?? check.Node!);
        switch (check.Kind)
        {
            case CheckKind.Element:
                return Result(true);
            case CheckKind.Bound:
            {
                CheckOutcome? first = null;
                foreach (var element in candidates)
                {
                    var address = Address(element, out var otherwise);
                    var outcome = address == null && !otherwise ? Result(false, OutcomeTexts.NotBound)
                        : check.Node == null ? Result(true)
                        : address == null ? Result(false, OutcomeTexts.BoundIndirectly)
                        : Same(address, check.Node) ? Result(true) : Result(false, OutcomeTexts.BoundTo, address.ToString());
                    if (outcome.Passed) return outcome;
                    first ??= outcome;
                }
                return first!;
            }
            case CheckKind.Value:
            {
                CheckOutcome? first = null;
                foreach (var element in candidates)
                {
                    var attribute = element.Attribute[check.Attribute ?? "Value"];
                    var outcome = attribute == null ? Result(false, OutcomeTexts.NoAttribute, check.Attribute ?? "Value")
                        : Matches(attribute.Value, check) ? Result(true)
                        : string.IsNullOrEmpty(attribute.Value) ? Result(false, OutcomeTexts.IsEmpty) : Result(false, OutcomeTexts.Is, $"'{attribute.Value}'");
                    if (outcome.Passed) return outcome;
                    first ??= outcome;
                }
                return first!;
            }
            case CheckKind.PlantValue:
            {
                // One read: the variable the point names, else that of the first element bound.
                var bound = candidates.Select(e => Address(e, out _)).Where(a => a != null).Select(a => a!).ToList();
                var address = check.Node != null ? bound.FirstOrDefault(a => Same(a, check.Node)) ?? bound.FirstOrDefault() : bound.FirstOrDefault();
                if (address == null) return Result(false, OutcomeTexts.NotBoundToAddress);
                if (readPlant == null) return Result(false, OutcomeTexts.NoServer);
                object? value;
                try { value = await readPlant(address, ct); }
                catch (ServerNotConnectedException ex) { return Result(false, OutcomeTexts.NotConnected, ex.ServerUri); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return Result(false, OutcomeTexts.NotRead, ex.Message); }
                // As Read values into document writes it, so one "equals" fits both (review 2026-11-28).
                var text = OpcUaAml.Server.ValueFormatting.ToAml(value);
                if (Matches(text, check)) return Result(true);
                return string.IsNullOrEmpty(text) ? Result(false, OutcomeTexts.IsEmptyInPlant) : Result(false, OutcomeTexts.IsInPlant, $"'{text}'");
            }
        }
        return Result(false);
    }

    private static List<InternalElementType> Candidates(CAEXDocument document, ExerciseCheck check)
    {
        var list = check.Path != null ? FindAll(document, check.Path).ToList() : new List<InternalElementType>();
        if (check.Node != null && check.Kind is CheckKind.Bound or CheckKind.PlantValue or CheckKind.Value)
            foreach (var ih in document.CAEXFile.InstanceHierarchy)
                foreach (var e in ih.Descendants<InternalElementType>())
                    if (!list.Contains(e) && Address(e, out _) is { } a && Same(a, check.Node)) list.Add(e);
        return list;
    }

    /// <summary>The first element whose path ends with the names of <paramref name="path"/> ("A/B": a B below an A).</summary>
    public static InternalElementType? Find(CAEXDocument document, string path) => FindAll(document, path).FirstOrDefault();

    /// <summary>Every element whose path ends with the names of <paramref name="path"/>, in document order.</summary>
    public static IEnumerable<InternalElementType> FindAll(CAEXDocument document, string path)
    {
        var names = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) yield break;
        foreach (var ih in document.CAEXFile.InstanceHierarchy)
            foreach (var e in ih.Descendants<InternalElementType>())
            {
                if (e.Name != names[^1]) continue;
                CAEXObject? at = e;
                var ok = true;
                for (var i = names.Length - 2; i >= 0 && ok; i--)
                {
                    at = at?.CAEXParent as CAEXObject;
                    ok = at?.Name == names[i];
                }
                if (ok) yield return e;
            }
    }

    private static UaNodeAddress? Address(InternalElementType element, out bool otherwise)
    {
        otherwise = false;
        try
        {
            if (AnnexANodeId.Of(element) is { } address) return address;
            // A browse path or an alias: bound, though not to an address read here.
            otherwise = AnnexANodeId.IndirectOf(element) != null;
            return null;
        }
        catch (AddressingException) { otherwise = true; return null; }
    }

    private static bool Same(UaNodeAddress address, string node) =>
        UaNodeAddress.TryParse(node.Trim(), null, out var other) && other != null
        && (address with { ServerUri = null }).Equals(other with { ServerUri = null });

    private static bool Matches(string? actual, ExerciseCheck check)
    {
        if (actual == null) return false;
        var expected = check.Expected!;
        if (double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
            && double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
            return Math.Abs(a - b) <= check.Tolerance + 1e-9;
        return string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The result of a check as Markdown, to hand in.</summary>
public static class ExerciseReport
{
    public static string Markdown(Exercise exercise, IReadOnlyList<CheckOutcome> outcomes, string? document, DateTime checkedAtUtc)
    {
        static string Cell(string? text) => (text ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        var passed = outcomes.Count(o => o.Passed);
        var w = new System.Text.StringBuilder();
        w.AppendLine($"# {exercise.Title}").AppendLine();
        w.AppendLine($"- Document: {(document == null ? "not saved" : Path.GetFileName(document))}");
        w.AppendLine($"- Checked: {checkedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        w.AppendLine($"- Result: {passed} of {outcomes.Count} point(s) met");
        if (exercise.Source != null) w.AppendLine($"- Exercise: {Path.GetFileName(exercise.Source)}");
        w.AppendLine().AppendLine(exercise.Text).AppendLine();
        w.AppendLine("| | Point | Found |").AppendLine("|---|---|---|");
        foreach (var o in outcomes) w.AppendLine($"| {(o.Passed ? "✓" : "✗")} | {Cell(o.Check.Text)} | {Cell(o.Detail)} |");
        return w.ToString();
    }
}
