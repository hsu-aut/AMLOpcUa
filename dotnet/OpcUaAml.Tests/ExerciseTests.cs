using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Exercises;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Idea 24 (2026-11-28): exercises a lecturer writes, checked in the document and the plant.</summary>

public class ExerciseTests
{
    private const string Plant = "http://www.hsu-hh.de/aut/MPS500/";

    private static readonly string Json = """
        {
          "title": "Set the spindle",
          "text": "Take ST30 into the document, bind its Speed and set it to 1200 in the plant.",
          // comments are allowed, for the lecturer's notes
          "checks": [
            { "kind": "element", "path": "ST30_Processing", "text": "ST30 is in the document", "hint": "Take nodes into document" },
            { "kind": "bound", "path": "ST30_Processing/Speed", "text": "Speed is bound", "node": "nsu=http://www.hsu-hh.de/aut/MPS500/;i=6012" },
            { "kind": "value", "path": "ST30_Processing/Speed", "equals": 1200, "tolerance": 5, "text": "the document says 1200" },
            { "kind": "plantValue", "path": "ST30_Processing/Speed", "equals": "1200", "text": "the plant runs at 1200" },
            { "kind": "namespace", "uri": "http://opcfoundation.org/UA/DI/", "text": "DI is imported" },
            { "kind": "checkClean", "text": "Check finds no error" },
          ],
        }
        """;

    private static CAEXDocument Document(string? speed = "1197", bool bind = true)
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Plant");
        var station = ih.InternalElement.Append("ST30_Processing");
        var spindle = station.InternalElement.Append("Speed");
        if (speed != null) spindle.Attribute.Append("Value").Value = speed;
        if (bind) AnnexANodeId.Write(spindle, new UaNodeAddress(Plant, UaIdType.Numeric, "6012", "urn:practice"));
        // Another Speed elsewhere, not below ST30: not the one meant.
        ih.InternalElement.Append("ST10_Distributing").InternalElement.Append("Speed");
        return doc;
    }

    [Fact]
    public void An_exercise_file_is_read_with_its_checks()
    {
        var exercise = ExerciseFile.Parse(Json, "spindle.json");

        Assert.Equal("Set the spindle", exercise.Title);
        Assert.Equal(new[] { CheckKind.Element, CheckKind.Bound, CheckKind.Value, CheckKind.PlantValue, CheckKind.Namespace, CheckKind.CheckClean },
            exercise.Checks.Select(c => c.Kind));
        Assert.Equal("1200", exercise.Checks[2].Expected);
        Assert.Equal(5, exercise.Checks[2].Tolerance);
        Assert.Equal("Take nodes into document", exercise.Checks[0].Hint);
    }

    [Theory]
    [InlineData("[]", "JSON object")]
    [InlineData("{ \"text\": \"t\", \"checks\": [] }", "no title")]
    [InlineData("{ \"title\": \"t\", \"text\": \"t\", \"checks\": [] }", "no checks")]
    [InlineData("{ \"title\": \"t\", \"text\": \"t\", \"checks\": [ { \"kind\": \"magic\", \"text\": \"x\" } ] }", "'magic' is no kind")]
    [InlineData("{ \"title\": \"t\", \"text\": \"t\", \"checks\": [ { \"kind\": \"1\", \"text\": \"x\" } ] }", "'1' is no kind")]
    [InlineData("{ \"title\": \"t\", \"text\": \"t\", \"checks\": [ { \"kind\": \"value\", \"path\": \"A\", \"text\": \"x\" } ] }", "needs 'equals'")]
    [InlineData("{ \"title\": \"t\", \"text\": \"t\", \"checks\": [ { \"kind\": \"namespace\", \"text\": \"x\" } ] }", "needs 'uri'")]
    [InlineData("{ nope", "Not JSON")]
    public void A_broken_exercise_file_says_what_is_wrong(string json, string expected)
    {
        var ex = Assert.Throws<ExerciseFormatException>(() => ExerciseFile.Parse(json));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task The_points_are_checked_in_the_document_and_the_plant()
    {
        var read = new List<UaNodeAddress>();
        var outcomes = await ExerciseChecker.CheckAsync(ExerciseFile.Parse(Json), Document(),
            (a, _) => { read.Add(a); return Task.FromResult<object?>(1200.0); });

        Assert.Equal(new[] { true, true, true, true, false, true }, outcomes.Select(o => o.Passed));
        Assert.Equal("6012", Assert.Single(read).Identifier);
    }

    [Fact]
    public async Task What_is_missing_is_said()
    {
        var outcomes = await ExerciseChecker.CheckAsync(ExerciseFile.Parse(Json), Document(speed: "900", bind: false), null);

        Assert.Equal(new[] { true, false, false, false }, outcomes.Take(4).Select(o => o.Passed));
        Assert.Equal("not bound", outcomes[1].Detail);
        Assert.Equal("is '900'", outcomes[2].Detail);
        Assert.Equal("not bound to an address", outcomes[3].Detail);
    }

    [Fact]
    public async Task Without_a_server_the_plant_is_not_asked_and_a_read_that_fails_is_said()
    {
        var exercise = ExerciseFile.Parse(Json);

        var none = await ExerciseChecker.CheckAsync(exercise, Document(), null);
        var failing = await ExerciseChecker.CheckAsync(exercise, Document(), (_, _) => throw new InvalidOperationException("BadNodeIdUnknown"));

        Assert.Equal("no server connected", none[3].Detail);
        Assert.Contains("BadNodeIdUnknown", failing[3].Detail);
    }

    [Fact]
    public void An_element_is_found_by_the_end_of_its_path()
    {
        var doc = Document();

        Assert.Equal("ST30_Processing", (ExerciseChecker.Find(doc, "ST30_Processing/Speed")?.CAEXParent as CAEXObject)?.Name);
        Assert.Equal("ST30_Processing", (ExerciseChecker.Find(doc, "Plant/ST30_Processing/Speed")?.CAEXParent as CAEXObject)?.Name);
        Assert.Null(ExerciseChecker.Find(doc, "ST20_PartsDistributing/Speed"));
        Assert.NotNull(ExerciseChecker.Find(doc, "Speed"));
    }

    [Fact]
    public async Task A_binding_to_another_variable_does_not_count()
    {
        var doc = Document();
        AnnexANodeId.Write(ExerciseChecker.Find(doc, "ST30_Processing/Speed")!, new UaNodeAddress(Plant, UaIdType.Numeric, "6099"));

        var outcomes = await ExerciseChecker.CheckAsync(ExerciseFile.Parse(Json), doc, null);

        Assert.False(outcomes[1].Passed);
        Assert.Contains("i=6099", outcomes[1].Detail);
        Assert.Equal(OutcomeTexts.BoundTo, outcomes[1].Format);
    }

    // A lecturer may write a text per language; the plugin's language is taken, else English, else the first.
    [Fact]
    public void Texts_may_be_given_per_language()
    {
        const string json = """
            {
              "title": { "en": "Set the spindle", "de": "Spindel einstellen" },
              "text": { "fr": "Réglez la broche", "en": "Set the spindle to 1200" },
              "checks": [ { "kind": "element", "path": "A", "text": { "de": "A ist da" }, "hint": "Take it" } ]
            }
            """;

        var de = ExerciseFile.Parse(json, language: "de");
        var es = ExerciseFile.Parse(json, language: "es");

        Assert.Equal(("Spindel einstellen", "Set the spindle to 1200", "A ist da", "Take it"), (de.Title, de.Text, de.Checks[0].Text, de.Checks[0].Hint));
        Assert.Equal(("Set the spindle", "Set the spindle to 1200", "A ist da"), (es.Title, es.Text, es.Checks[0].Text));
    }

    // What a student hands in: the exercise, the document, when, each point with what was found.
    [Fact]
    public async Task The_result_is_written_as_a_report_to_hand_in()
    {
        var exercise = ExerciseFile.Parse(Json, "spindle.json");
        var outcomes = await ExerciseChecker.CheckAsync(exercise, Document(speed: "900"), null);

        var report = ExerciseReport.Markdown(exercise, outcomes, @"C:\Students\plant.aml", new DateTime(2026, 11, 28, 14, 30, 0, DateTimeKind.Utc));

        Assert.StartsWith("# Set the spindle", report);
        Assert.Contains("plant.aml", report);
        Assert.Contains("2026-11-28 14:30 UTC", report);
        Assert.Contains("3 of 6", report);
        Assert.Contains("| ✗ | the document says 1200 | is '900' |", report);
        Assert.Contains("| ✓ | ST30 is in the document |", report);
    }

    private static string Builtin(string name) => Path.Combine(Repository.Root, "examples", "exercises", name);

    // The exercises the plugin brings read in both languages they are written in.
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void The_built_in_exercises_read(string language)
    {
        var files = Directory.GetFiles(Path.Combine(Repository.Root, "examples", "exercises"), "*.json");

        Assert.Equal(2, files.Length);
        foreach (var file in files)
        {
            var exercise = ExerciseFile.Load(file, language);
            Assert.All(exercise.Checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Hint)));
        }
    }

    // The built-in exercises, done on the real practice plant as a student does them: take the
    // station into the document, write 1200 to the spindle, read the values into the document.
    [Fact]
    [Trait("Speed", "Slow")]
    public async Task The_built_in_exercises_are_met_when_done_on_the_practice_plant()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-exercise-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var take = ExerciseFile.Load(Builtin("1-take-a-station.json"));
        var spindle = ExerciseFile.Load(Builtin("2-set-the-drill-spindle.json"));
        Task<object?> Read(UaNodeAddress a, CancellationToken ct) => client.ReadAsync(a, ct).ContinueWith(t => t.Result.Value, ct);

        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Plant");
        Assert.DoesNotContain(await ExerciseChecker.CheckAsync(take, doc, Read), o => o.Passed && o.Check.Kind != CheckKind.CheckClean);

        var st30 = (await client.BrowseAsync(await client.ResolveAsync("/MPS500"))).Single(i => i.BrowseName == "ST30_Processing");
        await AddressSpaceMirror.MirrorAsync(client, st30, ih);
        var taken = await ExerciseChecker.CheckAsync(take, doc, Read);
        Assert.All(taken, o => Assert.True(o.Passed, $"{o.Check.Text}: {o.Detail}"));

        var before = await ExerciseChecker.CheckAsync(spindle, doc, Read);
        Assert.Equal(new[] { true, false, false }, before.Select(o => o.Passed));

        var speed = ExerciseChecker.Find(doc, "DV_Drill_spindle/Speed")!;
        Assert.True((await client.WriteValueAsync(AnnexANodeId.Of(speed)!, "1200")).Good);
        ExerciseChecker.Find(doc, "DV_Drill_spindle/Speed")!.Attribute["Value"]!.Value =
            Convert.ToString((await client.ReadAsync(AnnexANodeId.Of(speed)!)).Value, System.Globalization.CultureInfo.InvariantCulture);
        var after = await ExerciseChecker.CheckAsync(spindle, doc, Read);
        Assert.All(after, o => Assert.True(o.Passed, $"{o.Check.Text}: {o.Detail}"));
    }
}
