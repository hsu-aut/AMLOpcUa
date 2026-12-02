using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Several servers at once, step 3 (2026-11-28): the servers the document's bindings name are
/// connected from the document, with the address, security and user remembered for each; the
/// bindings that name no server are given one in the window Assign bindings.
/// </summary>
public class SeveralServersFromDocumentTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private const string Check = "http://example.org/Check/";
    private const string Second = "urn:AMLOpcUa:ST20";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");
    /// <summary>A variable only the second server has: it serves the small NodeSet of the server check.</summary>
    private static readonly UaNodeAddress CheckSpeed = new(Check, UaIdType.Numeric, "1002");

    private sealed record Plant(OpcUaPlugin Plugin, CAEXDocument Document, NodeSetServerHost Second, string Pki)
    {
        public Task AddSecondAsync() => AddAsync(this);
    }

    private static void Run(Func<Plant, Task> body, Action<CAEXDocument>? before = null)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-fromdocument-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                plugin.Settings.KnownServers.Clear();
                NodeSetServerHost? second = null;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
                    before?.Invoke(document);
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    second = await NodeSetServerHost.StartAsync(new[] { CheckNodeSet() },
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "second"), Instance = "ST20" });
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var first = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(first, url);
                    await body(new Plant(plugin, document, second, pki));
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    if (second != null) await second.DisposeAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static string CheckNodeSet()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return Path.Combine(dir.FullName, "dotnet", "OpcUaAml.Tests", "Fixtures", "servercheck", "Check.NodeSet2.xml");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static async Task AddAsync(Plant p)
    {
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = p.Second.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(p.Pki, "client") });
        await p.Plugin.AttachClientAsync(client, p.Second.EndpointUrl);
    }

    private static InternalElementType Bound(CAEXDocument doc, string path, UaNodeAddress address)
    {
        var parent = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!;
        var names = path.Split('/');
        foreach (var name in names[..^1]) parent = parent.InternalElement[name] ?? parent.InternalElement.Append(name);
        var element = parent.InternalElement.Append(names[^1]);
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        return element;
    }

    [Fact]
    public void The_status_bar_offers_to_connect_the_servers_the_document_names()
    {
        (bool Shown, int Missing, string Status) seen = default;
        Run(async p =>
        {
            await Task.Yield();
            seen = (p.Plugin.DocumentServersLink.Visibility == Visibility.Visible, p.Plugin.MissingServers.Count, p.Plugin.StatusText.Text);
        }, doc => Bound(doc, "ST20/Speed", CheckSpeed with { ServerUri = Second }));

        Assert.Equal((true, 1), (seen.Shown, seen.Missing));
        Assert.Contains("1 more server", seen.Status);
    }

    [Fact]
    public void A_server_connected_is_remembered_with_its_address_security_and_user()
    {
        KnownServer? known = null;
        string url = "";
        Run(async p =>
        {
            await p.AddSecondAsync();
            known = p.Plugin.Settings.KnownServers.FirstOrDefault(k => k.ServerUri == Second);
            url = p.Second.EndpointUrl;
        });

        Assert.NotNull(known);
        Assert.Equal((url, false, (string?)null), (known!.Url, known.Secure, known.User));
    }

    [Fact]
    public void Connect_all_connects_a_remembered_server_without_asking()
    {
        (int Connections, bool Asked, bool Shown) after = default;
        Run(async p =>
        {
            p.Plugin.Settings.KnownServers.Add(new KnownServer { ServerUri = Second, Url = p.Second.EndpointUrl, Secure = false });
            var asked = false;
            p.Plugin.ShowConnectAll = _ => asked = true;
            await p.Plugin.ConnectAllAsync();
            after = (p.Plugin.Connections.Count, asked, p.Plugin.DocumentServersLink.Visibility == Visibility.Visible);
        }, doc => Bound(doc, "ST20/Speed", CheckSpeed with { ServerUri = Second }));

        Assert.Equal((2, false, false), after);
    }

    /// <summary>A binding of the old kind, which names its server only by address (ServerAddress), on ST20/Speed.</summary>
    private static void BindByAddress(Plant p)
    {
        var value = p.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!.InternalElement.Append("ST20").Attribute.Append("Speed");
        var legacy = value.Attribute.Append(LegacyOpcUaVariable.SubAttribute);
        legacy.Attribute.Append("ServerAddress").Value = p.Second.EndpointUrl;
        legacy.Attribute.Append("VariableNodeId").Value = "ns=2;i=1002";
    }

    // Review 2026-11-28: a server known only by its address took the switch Secure of the connection band, off
    // for the practice plant, and was connected without security and without asking. A server never connected
    // is asked for now (review 2026-12-02), with Secure ticked.
    [Fact]
    public void Connect_all_asks_for_a_server_it_never_connected_with_Secure_ticked()
    {
        (bool? Ticked, bool? Secured) seen = default;
        Run(async p =>
        {
            BindByAddress(p);
            p.Plugin.Settings.UseSecurity = false;
            p.Plugin.ShowConnectAll = w =>
            {
                seen.Ticked = w.Rows.Single().Secure.IsChecked;
                return true;
            };
            p.Plugin.ConnectDocumentServer = (options, ct) =>
            {
                seen.Secured = options.UseSecurity;
                return UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = options.EndpointUrl, UseSecurity = false, PkiRoot = options.PkiRoot }, ct);
            };
            await p.Plugin.ConnectAllAsync();
        });

        Assert.Equal((true, true), (seen.Ticked, seen.Secured));
    }

    // Review 2026-12-02: a server named only by address was looked up by ServerUri, found never, and connected
    // secured: a server with endpoints without security only was refused every time.
    [Fact]
    public void Connect_all_connects_a_server_named_by_address_as_remembered_without_security()
    {
        (bool Asked, bool? Secured, int Connections) after = default;
        Run(async p =>
        {
            BindByAddress(p);
            p.Plugin.Settings.KnownServers.Add(new KnownServer { ServerUri = Second, Url = p.Second.EndpointUrl, Secure = false });
            var asked = false;
            bool? secured = null;
            p.Plugin.ShowConnectAll = _ => asked = true;
            p.Plugin.ConnectDocumentServer = (options, ct) => { secured = options.UseSecurity; return UaClient.ConnectAsync(options, ct); };
            await p.Plugin.ConnectAllAsync();
            after = (asked, secured, p.Plugin.Connections.Count);
        });

        Assert.Equal((false, (bool?)false, 2), after);
    }

    // Review 2026-12-02: a server with endpoints without security only, never connected, was refused
    // ("offers no secured endpoint") without asking; it is asked for, and unticked it connects.
    [Fact]
    public void Connect_all_does_not_refuse_a_server_without_secured_endpoints_without_asking()
    {
        (bool Asked, int Connections) after = default;
        Run(async p =>
        {
            BindByAddress(p);
            var asked = false;
            p.Plugin.ShowConnectAll = w =>
            {
                asked = true;
                w.Rows.Single().Secure.IsChecked = false;
                return true;
            };
            p.Plugin.ConnectDocumentServer = (options, ct) => UaClient.ConnectAsync(options, ct);
            await p.Plugin.ConnectAllAsync();
            after = (asked, p.Plugin.Connections.Count);
        });

        Assert.Equal((true, 2), after);
    }

    [Fact]
    public void Connect_all_keeps_the_security_remembered_for_a_server()
    {
        bool? secured = null;
        Run(async p =>
        {
            p.Plugin.Settings.UseSecurity = true;
            p.Plugin.Settings.KnownServers.Add(new KnownServer { ServerUri = Second, Url = p.Second.EndpointUrl, Secure = false });
            p.Plugin.ConnectDocumentServer = (options, ct) => { secured = options.UseSecurity; return UaClient.ConnectAsync(options, ct); };
            await p.Plugin.ConnectAllAsync();
        }, doc => Bound(doc, "ST20/Speed", CheckSpeed with { ServerUri = Second }));

        Assert.False(secured);
    }

    [Fact]
    public void Connect_all_asks_for_the_addresses_it_does_not_know_and_skips_those_left_empty()
    {
        (int Rows, int Connections, int Missing, string Status) after = default;
        Run(async p =>
        {
            var rows = 0;
            p.Plugin.ShowConnectAll = w =>
            {
                rows = w.Rows.Count;
                var row = w.Rows.Single(r => r.ServerUri == Second);
                row.Address.Text = p.Second.EndpointUrl;
                row.Secure.IsChecked = false;
                return true;
            };
            await p.Plugin.ConnectAllAsync();
            after = (rows, p.Plugin.Connections.Count, p.Plugin.MissingServers.Count, p.Plugin.StatusText.Text);
        }, doc =>
        {
            Bound(doc, "ST20/Speed", CheckSpeed with { ServerUri = Second });
            Bound(doc, "ST30/Speed", SwivelSpeed with { ServerUri = "urn:plc:ST30" });
        });

        Assert.Equal((2, 2, 1), (after.Rows, after.Connections, after.Missing));
        Assert.Contains("1 skipped", after.Status);
    }

    [Fact]
    public void Assign_bindings_chooses_the_one_server_that_has_the_variable()
    {
        (int?[] Choices, string?[] Uris, bool Shown) after = default;
        Run(async p =>
        {
            var onFirst = Bound(p.Document, "ST10/Speed", SwivelSpeed);
            var onSecond = Bound(p.Document, "ST20/Speed", CheckSpeed);
            var onNone = Bound(p.Document, "ST30/Speed", new UaNodeAddress(Mps500, UaIdType.Numeric, "999999"));
            await p.AddSecondAsync();
            int?[] choices = [];
            p.Plugin.ShowAssignBindings = w =>
            {
                choices = new[] { onFirst, onSecond, onNone }.Select(w.ChoiceOf).ToArray();
                return true;
            };
            await p.Plugin.AssignBindingsAsync();
            after = (choices, new[] { onFirst, onSecond, onNone }.Select(e => AnnexANodeId.Of(e)!.ServerUri).ToArray(),
                p.Plugin.AssignLink.Visibility == Visibility.Visible);
        });

        Assert.Equal(new int?[] { 0, 1, null }, after.Choices);
        Assert.Equal(new[] { OwnApplicationUris.NodeSetServer, Second, null }, after.Uris);
        // One binding still names no server: the link stays.
        Assert.True(after.Shown);
    }

    [Fact]
    public void A_part_of_the_model_is_given_one_server_at_once()
    {
        string?[] uris = [];
        Run(async p =>
        {
            var a = Bound(p.Document, "ST20/Arm/Speed", SwivelSpeed);
            var b = Bound(p.Document, "ST20/Belt/Speed", new UaNodeAddress(Mps500, UaIdType.Numeric, "999999"));
            var other = Bound(p.Document, "ST10/Speed", new UaNodeAddress(Mps500, UaIdType.Numeric, "999998"));
            await p.AddSecondAsync();
            p.Plugin.ShowAssignBindings = w =>
            {
                w.PartBox("Plant/Line/ST20").SelectedIndex = 2;
                return true;
            };
            await p.Plugin.AssignBindingsAsync();
            uris = new[] { a, b, other }.Select(e => AnnexANodeId.Of(e)!.ServerUri).ToArray();
        });

        Assert.Equal(new[] { Second, Second, null }, uris);
    }

    [Fact]
    public void Assign_bindings_opens_once_after_a_server_was_added()
    {
        var opened = 0;
        Run(async p =>
        {
            Bound(p.Document, "ST10/Speed", SwivelSpeed);
            p.Plugin.ShowAssignBindings = _ => { opened++; return false; };
            p.Plugin.ShowAddServer = w =>
            {
                w.Address.Text = p.Second.EndpointUrl;
                w.Secure.IsChecked = false;
                return true;
            };
            await p.Plugin.AddServerAsync();
            await p.Plugin.DisconnectAsync(p.Plugin.Connections[1].Client);
            await p.Plugin.AddServerAsync();
        });

        Assert.Equal(1, opened);
    }

    [Fact]
    public void With_one_server_bindings_naming_none_are_its_own_and_not_offered()
    {
        bool shown = true;
        Run(async p =>
        {
            Bound(p.Document, "ST10/Speed", SwivelSpeed);
            await Task.Yield();
            p.Plugin.RefreshDocumentServers();
            shown = p.Plugin.AssignLink.Visibility == Visibility.Visible;
        });

        Assert.False(shown);
    }

    // Review 2026-11-28 (C1): a server not answering made every binding "only on" the other one.
    [Fact]
    public void Assign_bindings_chooses_nothing_while_a_server_does_not_answer()
    {
        int? choice = -1;
        Run(async p =>
        {
            var speed = Bound(p.Document, "ST10/Speed", SwivelSpeed);
            await p.AddSecondAsync();
            await p.Second.DisposeAsync();
            p.Plugin.ShowAssignBindings = w => { choice = w.ChoiceOf(speed); return false; };
            await p.Plugin.AssignBindingsAsync();
        });

        Assert.Null(choice);
    }

    // Review 2026-11-28 (I1): another server at a remembered address was connected as the one the document names.
    [Fact]
    public void Connect_all_does_not_take_another_server_at_a_remembered_address()
    {
        (int Connections, string Status) after = default;
        Run(async p =>
        {
            p.Plugin.Settings.KnownServers.Add(new KnownServer { ServerUri = "urn:plc:ST30", Url = p.Second.EndpointUrl, Secure = false });
            await p.Plugin.ConnectAllAsync();
            after = (p.Plugin.Connections.Count, p.Plugin.StatusText.Text);
        }, doc => Bound(doc, "ST30/Speed", SwivelSpeed with { ServerUri = "urn:plc:ST30" }));

        Assert.Equal(1, after.Connections);
        Assert.Contains("not urn:plc:ST30", after.Status);
    }

    // Review 2026-11-28 (I5): a server named by hand while the servers were asked was overwritten.
    [Fact]
    public void A_binding_named_by_hand_meanwhile_keeps_its_server()
    {
        string? uri = null;
        Run(async p =>
        {
            var speed = Bound(p.Document, "ST10/Speed", SwivelSpeed);
            await p.AddSecondAsync();
            p.Plugin.ShowAssignBindings = w =>
            {
                AnnexANodeId.Write(speed, SwivelSpeed with { ServerUri = "urn:by:hand" });
                return true;
            };
            await p.Plugin.AssignBindingsAsync();
            uri = AnnexANodeId.Of(speed)!.ServerUri;
        });

        Assert.Equal("urn:by:hand", uri);
    }

    // Review 2026-11-28 (M3): Assign bindings opened right after adding a server failed.
    [Fact]
    public void Assign_bindings_does_not_open_after_adding_a_server_failed()
    {
        var opened = 0;
        Run(async p =>
        {
            await p.AddSecondAsync();
            Bound(p.Document, "ST10/Speed", SwivelSpeed);
            p.Plugin.ShowAssignBindings = _ => { opened++; return false; };
            p.Plugin.ShowAddServer = w =>
            {
                w.Address.Text = "opc.tcp://localhost:1";
                w.Secure.IsChecked = false;
                return true;
            };
            await p.Plugin.AddServerAsync();
        });

        Assert.Equal(0, opened);
    }

    // Review 2026-11-28 (I2): BPR data variables without an address dropped out with several servers, and nothing said so.
    [Fact]
    public void Data_variables_whose_source_has_no_address_are_named_with_several_servers()
    {
        string status = "";
        Run(async p =>
        {
            await p.AddSecondAsync();
            status = p.Plugin.StatusText.Text;
        }, doc =>
        {
            var line = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!;
            var source = line.InternalElement.Append("PLC");
            source.Attribute.Append("NameSpaceTable").Attribute.Append("1").Value = Mps500;
            var motor = line.InternalElement.Append("Motor");
            var dv = motor.Attribute.Append("Speed");
            dv.Attribute.Append("NodeId").Value = "ns=1;i=1074";
            dv.Attribute.Append("RefDataSource").Value = source.ID;
        });

        Assert.Contains("data source has no address", status);
    }
}
