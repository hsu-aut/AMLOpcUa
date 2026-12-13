// uaaml: the command line face of OpcUaAml.Core. Most of what the plugin does
// can be done here too, so it can be scripted and tested without the editor;
// binding, keeping values live and removing a namespace are the plugin's alone.

using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Checks;
using OpcUaAml.Compare;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.ModelDesign;
using OpcUaAml.NodeSets;
using OpcUaAml.Types;

namespace OpcUaAml.Tool;

public static class Program
{
    private const string Usage = """
        uaaml: OPC UA and AutomationML

        uaaml info <NodeSet.xml> [--search <dir>]...
            Model, version and required models of a NodeSet, and which of them
            cannot be found.

        uaaml import <NodeSet.xml> [--search <dir>]... [--into <doc.aml>] [-o <out.aml>] [--keep]
            Convert the NodeSet according to OPC 10000-83 Annex A and write its
            AML libraries. With --into, the libraries are merged into that document
            (a CAEX 2.15 document is converted to CAEX 3.0 first), which is
            overwritten unless -o names another file. Without --into, -o is
            required and receives a new document.
            --keep   keep libraries the document already has instead of replacing them

        uaaml convert <NodeSet.xml> [--search <dir>]... [--annex-a-extension <name>]... -o <out.aml>
            Convert the NodeSet according to OPC 10000-83 Annex A into a document
            of its own, and describe the result in <out.aml>.json (models loaded,
            warnings). The AutomationML Editor plugin converts this way, in a
            process of its own.
            --annex-a-extension  also write an addition to Annex A, carried in the
                       CAEX AdditionalInformation of each element of a node (of the
                       model's library for what no element stands for); not a
                       standard. Names, repeated or separated by commas:
                       documentation (the Documentation of a node),
                       type-dictionaries (the type dictionaries of a model),
                       encodings (the encodings of a DataType, on its
                       AttributeType), value-states (the Value of a Variable or
                       VariableType where the AML attribute holds none of it:
                       empty, white space only, a matrix), descriptions (the
                       Descriptions of a node where the AML does not hold them:
                       a DataType, a ReferenceType, an empty one, one taken from
                       the class; the descriptions of option set bits).

        uaaml types <doc.aml> [--filter <text>] [--abstract]
            The UA types (SystemUnitClasses of SUC_ libraries) in a document.

        uaaml instantiate <doc.aml> --type <name|path> --name <name> [--hierarchy <name>]
                          [--optional <a,b/c|all>] [--fill <placeholder>=<name>[:<type>],...]...
                          [--allow-abstract] [-o <out.aml>]
            Create an instance with every Mandatory child and the chosen Optional
            children (paths relative to the instance) in the instance hierarchy
            (created if missing, default "OpcUaInstances"). --fill creates concrete
            children for a placeholder, of its type or of the given one, e.g.
            --fill "<ObjectIdentifier>=ModuleA,Firmware:SoftwareVersionType".

        uaaml check <doc.aml>
            Check the instance hierarchies against their UA types. Exits with 1
            when there are errors.

        uaaml check-server <endpoint> [--below <node>] [--limit <n>] [--insecure] [--accept[=<sha256>]] [--user <name>]
            Check a running server against the types its instances claim: for
            each Object and Variable below the node (the Objects folder unless
            given, the server's own nodes left out), the Mandatory children its
            type and the type's supertypes declare, their NodeClass, type and
            data type (a subtype is fine), abstract types, MandatoryPlaceholders
            without a child. At most --limit nodes (20000). Exits with 1 when
            there are errors.

        uaaml descriptor create <doc.aml|amlx> -o <out.amlx> --id <uri> --cert <signer.pfx> [--version <1.0.0.0>]
                                [--fx-version <v>] [--attach <file>]... [--chain <file|folder>]...
            Write the document as a UAFX Descriptor (OPC 10000-83): an AML
            container with the document as its Root AML file, the manifest
            (--id, --version, and the OPC UA FX version, read from the document's
            FX libraries unless --fx-version gives it), the files attached, and
            a signature made with the certificate in the .pfx (--chain adds the
            certificates of its chain). An attached file that is a Descriptor is
            embedded as one. Of an .amlx only the root document is taken. The
            password of the .pfx comes from AMLOPCUA_CERT_PASSWORD or is asked for.

        uaaml descriptor check <file.amlx> [--trust <file|folder>]... [--issuers <file|folder>]...
            Check a Descriptor: the manifest (Annex J), the Root AML files, the
            relationships, the content types, every signature (each file signed
            and unchanged, the UAFX Offline Security Policies of OPC 10000-84,
            the certificate's use and validity) and embedded Descriptors.
            A signer is trusted when it or a certificate of its chain is among
            --trust (.der, .cer, .crt, .pem); --issuers adds certificates for
            building chains. Revocation lists are not looked up. Exits with 1
            when there are errors.

        uaaml descriptor certificate <name> -o <signer.pfx> [--years <n>] [--ecc]
            Make a self-signed certificate to sign Descriptors with (RSA 2048,
            or ECC P-256 with --ecc), and its public part beside it (.cer) to
            give to those who check them. The password comes from
            AMLOPCUA_CERT_PASSWORD or is asked for twice.

        uaaml export <doc.aml|amlx> -o <out.xml> [--date <yyyy-mm-dd>] [--xslt-compatible]
                     [--annex-a-inverse [--namespace <uri>] [--annex-a-extension <name>]...]
            Convert the document (CAEX 2.15 or 3.0) into a UANodeSet by the rules
            of the AutomationML/OPC Foundation working group (AML-UA-XSLT).
            --date             PublicationDate of the generated models (default: now)
            --xslt-compatible  reproduce the XSLT output exactly, bugs included
            --annex-a-inverse  instead write back the OPC UA model that OPC 10000-83
                               Annex A put into the document: its types, DataTypes,
                               ReferenceTypes, methods and objects as the nodes they
                               were. Not a standard. --namespace names the model when
                               the document holds several. --annex-a-extension reads
                               an addition back where the document carries it (see
                               convert).

        uaaml browse <endpoint> [<nsu=...;s=...>] [--insecure] [--accept[=<sha256>]] [--user <name>]
            Children of a node of a running server (Objects when omitted).
            Connections to servers are secured; a server without a secured
            endpoint is refused unless --insecure. --accept=<sha256> trusts the
            server certificate with that SHA-256 fingerprint for this run, the
            one the error of a first try (or the plugin's trust dialog) shows,
            colons optional; compare it with the one the server's administrator
            gives. It forgives only that the certificate is unknown (or its
            issuer missing): one that is expired, names another host, or whose
            revocation cannot be checked is still refused. --accept alone trusts any certificate the server shows, and
            is refused together with --user. --user logs in as that user (every
            command that connects takes it); the password comes from the
            environment variable AMLOPCUA_PASSWORD or is asked for, never from
            the command line, and never goes over an unsecured connection.

        uaaml read <endpoint> <node>... [--insecure] [--accept[=<sha256>]] [--user <name>]
            The current value of each node. A node is a NodeId, or a path of
            BrowseNames from the Objects folder when it starts with a slash
            ("/MPS500/ST30_Processing/ParameterSet/Ready"). A step matches a
            child's BrowseName without its namespace, or its DisplayName; when
            several match, the first the server lists is taken. A step with the
            namespace index of its BrowseName ("2:Pump1") matches that one only.

        uaaml bind <endpoint> <doc.aml> [--model <hierarchy[/element...]>] [--below <node>] [--report <out.csv>]
                   [--apply] [-o <out.aml>] [--insecure] [--accept[=<sha256>]] [--user <name>]
            Propose a variable of the server for each value of a model of one's
            own (an element without elements below it, or one with a Value),
            by the words of both paths, as Bind model... in the plugin does: each
            value with its variable and how sure the match is (sure, likely,
            check, none found). --model names the model (the first hierarchy
            with elements of one's own unless given), --below the part of the
            server to search (the Objects folder unless given). --report writes
            the proposals and the variables no value got as CSV. --apply binds
            the sure and likely ones (NodeId and Value, as Bind to element...)
            and saves the document (or -o); without it nothing changes.

        uaaml watch <endpoint> <node>... [--for <seconds>] [--insecure] [--accept[=<sha256>]] [--user <name>]
            Each value as it changes, one line with the time, until Ctrl+C or
            Enter (or for the seconds given). A node the server does not have
            is named once with its status.

        uaaml mirror <endpoint> [<node>...] <doc.aml> [--scope node|children|subtree] [--instances-of <type>] [--view <view>]
                     [--depth <n>] [--skip-properties] [--objects-only] [--namespace <uri>]... [--show-server] [--exclude <node>]...
                     [--hierarchy <name>] [--copy] [--preview] [--plan <hierarchy>] [--no-link] [--max-nodes <n>]
                     [--vanished report|mark|remove] [--insecure] [--accept[=<sha256>]] [--user <name>] [-o <out.aml>]
            Take the nodes into the document below an element for the server, each
            with the way to it from the Objects (or Views) folder, with NodeIds, UA
            types (where the document holds them) and current values. --scope says
            how much below each node (default subtree, --depth levels, 0 for all);
            --instances-of takes every instance of the type below each node; --view
            browses a View. Filters leave out properties, variables, other
            namespaces; the Server object is left out unless --show-server.
            Without nodes, the selection kept in the hierarchy is mirrored again.
            A part mirrored before is updated in place, or with --copy mirrored
            into a new hierarchy; nodes the server no longer has are reported, and
            with --vanished marked (attribute NotOnServer) or removed. At most
            --max-nodes nodes are taken (default 2000).
            --preview only counts. A node the document already models (same NodeId,
            in --plan or anywhere) is linked to that planned element with
            refBaseObj, unless --no-link.

        uaaml nodeset <endpoint> [<namespace-uri>] [-o <out.xml>] [--into <doc.aml>] [--instances] [--browse] [--search <dir>]... [--insecure] [--accept[=<sha256>]] [--user <name>]
            The server's namespaces, or the NodeSet of one of them: the file the
            server publishes for it, else rebuilt by browsing its types (with
            --instances also its objects; --browse ignores a published file).
            -o writes it. --into imports its types into a document (Annex A,
            saved to -o or in place; a CAEX 2.15 document is converted to CAEX
            3.0 first), with the models it requires that neither --search nor
            the bundled NodeSets provide, fetched from the server too. An import
            takes no objects, also with --instances; 'mirror' takes them.

        uaaml aas [<endpoint>] <doc.aml> --element <path> [--per-station] [--aimc 1.0|2.0] [--insecure] [--accept[=<sha256>]] [--user <name>] -o <out.aasx|out.json>
            Write the bindings below the element as Asset Administration Shells, as
            the plugin's window does (docs/aas.md): an Asset Interfaces Description
            (IDTA 02017 1.1), the values, and an Asset Interfaces Mapping
            Configuration (IDTA 02027, 1.0 unless --aimc 2.0). --per-station writes
            a shell for each element below that holds bindings. With an endpoint the
            values are read from that server now and the interface names it;
            without, the document's values are written. .json writes the AAS
            environment, anything else an AASX package.

        uaaml snapshot [<endpoint>] <doc.aml> [--insecure] [--accept[=<sha256>]] [--user <name>] [-o <out.aml>]
            Read the current value of every bound element and DataVariable. Without
            an endpoint, from every server the document names as a data source
            (--accept and --user then need an endpoint: the servers a document
            names are not trusted blindly, nor sent a password). A server the
            document describes as unsecured (MessageSecurityMode or
            SecurityPolicy None) is connected to only with --insecure.

        uaaml serve --nodeset <file|model uri>... [--port <n>] [--network] [--simulate] [--no-publish] [--search <dir>]... [--for <seconds>]
            Serve a NodeSet with its types as an OPC UA server until Ctrl+C or
            Enter (or for the seconds given), on the port OPC UA is registered for (4840): the
            plant that does not exist yet, or a companion specification to try a
            client against. The models it requires are loaded first, from the
            bundled NodeSets and the folders searched. Each model is offered as
            the NamespaceFile of its namespace metadata, so a client can fetch
            the NodeSet from the server ('uaaml nodeset'); --no-publish leaves
            that out, and the client rebuilds it by browsing.
            [--like s7 [--limit <name>=<n>]... [--sensor-faults]] [--application-uri <uri>] [--control <file>]
            --like s7 behaves as a small S7-1500 does: at most 10 sessions, 1000
            monitored items, 5 browse continuation points per session and the
            like (--limit MaxSessions=3 changes one), data blocks with
            structures (UDT, DTL); --sensor-faults with --simulate breaks a
            sensor every two minutes. --application-uri takes a PLC's own.
            --control follows a file: each line appended is done (status <node>
            bad-sensor|uncertain-last|uncertain-eu|good, namespace <uri>
            [<variable>], quit).

        uaaml serve <doc.aml> [--port <n>] [--network] [--simulate] [--types [--search <dir>]...] [--for <seconds>]
            Serve the document's instance hierarchies as an OPC UA server on port
            48400 (or --port) until Ctrl+C or Enter (or for the seconds given),
            to this computer only. An
            input at its end (a script, a scheduled task) does not stop it. --network offers it to other computers: secured
            endpoints only, and only to clients whose certificate is trusted.
            --simulate lets numbers swing around the document's values and
            booleans toggle, as in a running plant. --types serves an element
            that is an instance of a UA type as an instance of that type, with
            the types from the NodeSets of their models (the bundled ones and
            the folders searched), without the instances those declare.

        uaaml clients [--nodeset] [--trust <thumbprint>] [--distrust <thumbprint>]
            The client certificates the document server refused and those it
            trusts; --trust admits a refused one, --distrust removes a trusted one
            (the first characters of the thumbprint are enough when they name one).
            --nodeset: those of the NodeSet server ('serve --nodeset'), which
            keeps its own.

        uaaml doc <doc.aml> [--namespace <uri>] -o <out.html>
            Documentation of an imported OPC UA model as one HTML file: its types with
            their declarations and diagrams, its DataTypes and ReferenceTypes.
            --namespace names the model when the document holds several.

        uaaml diagram <doc.aml> (--type <name|path> | --instance <name|id>) [--depth <n>] [--state-chart] -o <out.svg>
            Draw a UA type or an instance as SVG. --state-chart draws a finite
            state machine as its states and transitions instead of the tree of
            what the type holds.

        uaaml upgrade <doc.aml> [-o <out.aml>]
            Add the Mandatory children that updated types now declare.

        uaaml strip-addresses <doc.aml|amlx> [-o <out.aml>]
            Write a copy without the addresses of servers (endpoint, server URI,
            the ServerInstanceUri of every NodeId, EndpointURL, DiscoveryURL), to
            pass the document on. The copy is <name>-without-addresses unless -o
            names another file; the hosts found, and every place a host name
            still appears, are listed.

        uaaml link <doc.aml> --from <element> --to <element> [-o <out.aml>]
            Link a VDI 3682 TechnicalResource to a UA object or a ProcessOperator
            to a UA method (elements by name or ID).

        uaaml opcf search <keywords...> [--refresh]
        uaaml opcf download <model-uri> [-o <folder>]
            The NodeSets the OPC Foundation publishes on GitHub (OPCFoundation/UA-Nodeset),
            without an account: search by name ("Device Integration" or "DI") or namespace, or download a model with
            the models it requires. The list is kept in %LOCALAPPDATA%\AMLOpcUa\opcfoundation
            and asked of GitHub at most once a day.

        uaaml cloud search <keywords...> [--user <u>]
        uaaml cloud download <id> <folder> [--user <u>]
        uaaml cloud upload <NodeSet.xml> --title <t> --description <d> --copyright <c>
                           [--license MIT|ApacheLicense20|Custom] [--keywords <a,b>] [--doc-url <url>] [--overwrite] [--user <u>]
            Search the UA Cloud Library, download a model with the models it requires,
            or publish one (the OPC Foundation reviews it before it is listed;
            --overwrite replaces your earlier upload of the same model).
            The password comes from UACLOUD_PASSWORD or is asked for; an API key
            from UACLOUD_API_KEY instead.

        uaaml design export <NodeSet.xml|doc.aml> -o <design.xml> [--namespace <uri>] [--name <n>] [--search <dir>]...
        uaaml design compile <design.xml> [-o <folder>] [--include <file>]... [--search <dir>]... [--version v105] [--compiler <exe>]
        uaaml design import <design.xml> [--include <file>]... [--into <doc.aml>] [-o <out.aml>] [--search <dir>]... [--keep] [--compiler <exe>]
            ModelDesign, the form the OPC Foundation's ModelCompiler reads and
            writes. export writes a model as a design (its types, declarations,
            fields and references, with the NodeIds kept): from a NodeSet, or
            from a document, whose model is first written back as the nodes
            Annex A made of it (--namespace names it when the document holds
            several); compile
            runs the ModelCompiler over a design and reports the NodeSet it wrote,
            giving it the NodeSets of the models the design requires (bundled
            ones such as DI, those in --search folders) unless --include does;
            import compiles it and puts the model into a document (Annex A) in one
            go. The ModelCompiler is not part of uaaml; install it with
            "dotnet tool install --global OPCFoundation.Opc.Ua.ModelCompiler.Tool"
            or name it with --compiler or the environment variable
            AMLOPCUA_MODELCOMPILER. compile leaves everything the compiler
            writes in the folder, its C# sources for the .NET stack included;
            uaaml itself uses only the NodeSet.

        uaaml roundtrip <file>... [--search <dir>]... [--inverse | --null] [-o <report.md>]
                        [--extended] [--twice] [--load-check [--xsd <UANodeSet.xsd>] [--model-compiler <exe>] [--load-check-original]]
                        [--no-bundled-encodings] [--annex-a-extension <name>]...
            Run each file through both mappings and back and report what survives:
            a NodeSet (.xml) UA -> AML (Annex A) -> UA (AML-UA-XSLT rules),
            an AML document (.aml) AML -> UA (AML-UA-XSLT rules) -> AML (Annex A).
            --inverse  a NodeSet goes back through the inverse of Annex A instead,
                       compared node by node with the original. Without it no
                       Methods, DataTypes or ReferenceTypes survive: the two
                       standards do not form a pair (docs/roundtrip.md).
            --null     the null round trip: each NodeSet written again by the
                       writer of the inverse without AML, compared the same way.
            Measurement checks, beside the criteria (--inverse or --null; written
            to <report>.checks.md and <report>.checks.csv, the report itself
            stays as it is):
            --extended     node and node class apart, the attributes of Annex A
                           Tables A.5 to A.7, all facts as serialization
                           artefacts or model content
            --twice        chain C again on its result, against that result
            --load-check   the written NodeSet against UANodeSet.xsd (--xsd, else
                           the one shipped) and loaded by the OPC UA .NET stack
                           after the models it requires; with --model-compiler
                           also compiled by the OPC Foundation's ModelCompiler
                           (with -o, its whole output per file in <report>.modelcompiler/)
            --load-check-original  the same checks on the original NodeSet, so that
                           what does not load as published is told apart
            --no-bundled-encodings  take no encodings from the bundled UA and DI
                           NodeSets (for UA and DI themselves)
            --annex-a-extension  with --inverse: the converter writes the addition
                           and the inverse reads it back (see convert)

        uaaml compare <left.aml|amlx> <right.aml|amlx> [--skeleton] [--limit <n>]
            Structural difference of the class libraries of two documents.
            --skeleton   libraries, classes, derivation and child elements only
            Given two NodeSets, compares them as graphs: namespaces, aliases,
            models, nodes and references.

        The UA base model and DI ship with uaaml; --search adds folders with
        further NodeSets, which win over the bundled ones when newer.

        Exit codes
            0   done; lines starting with "note:" on the error output are notes, not failures
            1   an error, or what the command looks for was found: info a required
                model it cannot find, check an error in an instance, descriptor
                check an error in the Descriptor, compare a difference, roundtrip
                a chain that broke off
            2   no command given
        """;

    public static int Main(string[] args)
    {
        try
        {
            // The administrator's lock binds uaaml as it binds the plugin; a file it cannot read locks everything.
            if (OpcUaAml.Server.AdminPolicy.Machine.Problem is { } policyProblem) Console.Error.WriteLine("note: " + policyProblem);
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }

            var rest = args.Skip(1).ToList();
            return args[0] switch
            {
                "info" => Info(rest),
                "import" => Import(rest),
                "convert" => Convert(rest),
                "export" => ExportCommand(rest),
                "compare" => CompareCommand(rest),
                "types" => TypesCommand(rest),
                "instantiate" => InstantiateCommand(rest),
                "check" => CheckCommand(rest),
                "check-server" => Run(CheckServerCommand(rest)),
                "descriptor" => DescriptorCommand(rest),
                "roundtrip" => RoundtripCommand(rest),
                "browse" => Run(BrowseCommand(rest)),
                "read" => Run(ReadCommand(rest)),
                "bind" => Run(BindCommand(rest)),
                "watch" => Run(WatchCommand(rest)),
                "mirror" => Run(MirrorCommand(rest)),
                "snapshot" => Run(SnapshotCommand(rest)),
                "aas" => Run(AasCommand(rest)),
                "nodeset" => Run(NodeSetCommand(rest)),
                "serve" => Run(ServeCommand(rest)),
                "clients" => ClientsCommand(rest),
                "diagram" => DiagramCommand(rest),
                "doc" => DocCommand(rest),
                "upgrade" => UpgradeCommand(rest),
                "link" => LinkCommand(rest),
                "strip-addresses" => StripAddressesCommand(rest),
                "cloud" => Run(CloudCommand(rest)),
                "opcf" => Run(OpcfCommand(rest)),
                "design" => Run(DesignCommand(rest)),
                _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (ImportException ex)
        {
            return Fail(ex.Message);
        }
        catch (InstantiationException ex)
        {
            return Fail(ex.Message);
        }
        catch (OpcUaAml.Server.UaConnectionException ex) when (ex.UntrustedCertificate is { } shown)
        {
            // The fingerprint to compare and to pin, never trusted unseen.
            return Fail($"{ex.Message} It shows {shown.Subject}, SHA-256 {shown.Sha256}. Compare it with the one the server's " +
                        "administrator gives, then give --accept=<that fingerprint> to trust exactly this certificate for this run.");
        }
        catch (Exception ex) when (ex is OpcUaAml.Server.UaConnectionException or OpcUaAml.Links.LinkException
                                   or OpcUaAml.NodeSets.CloudLibraryException or OpcUaAml.NodeSets.OpcFoundationNodeSetsException
                                   or OpcUaAml.Addressing.AddressingException or ModelCompilerException or InvalidDataException)
        {
            return Fail(ex.Message);
        }
        catch (OpcUaAml.Server.PolicyLockedException ex)
        {
            return Fail(ex.Message);
        }
        catch (OpcUaAml.Server.PortInUseException ex)
        {
            // The core's sentence, with the option that chooses another port.
            return Fail(ex.Message.TrimEnd('.') + " (--port).");
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // A certificate or key that cannot be used: its sentence.
            return Fail(ex.Message);
        }
        catch (Opc.Ua.ServiceResultException ex)
        {
            // What the OPC UA stack refuses (a certificate it cannot use, for one): its sentence, not a stack trace.
            return Fail(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message + "\n\n" + Usage);
        }
        catch (FormatException ex)
        {
            // A NodeId or a node path that does not parse: a sentence, not a stack trace.
            return Fail(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // A file that is missing, locked or not XML: a sentence, not a stack trace.
            return Fail(ex.Message);
        }
    }

    private static int Info(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "--search" }, flags: Array.Empty<string>());
        var file = options.SinglePositional("NodeSet file");
        var catalog = NodeSetCatalog.Create(options.All("--search"));
        var info = NodeSetInfo.TryRead(file) ?? throw new ImportException($"'{file}' is not an OPC UA NodeSet.");

        foreach (var model in info.Models)
        {
            Console.WriteLine($"Model     {model.Model.ModelUri}");
            Console.WriteLine($"Version   {model.Model.Version ?? "-"}");
            Console.WriteLine($"Published {model.Model.PublicationDate?.ToString("yyyy-MM-dd") ?? "-"}");
            foreach (var req in model.RequiredModels)
            {
                var provider = catalog.Find(req.ModelUri);
                var where = provider == null ? "MISSING" : provider.FilePath;
                Console.WriteLine($"Requires  {req.ModelUri} {req.Version} -> {where}");
            }
        }
        var missing = catalog.MissingDependencies(info);
        foreach (var w in catalog.Warnings) Console.WriteLine($"Note      {w}");
        if (missing.Count == 0) return 0;
        Console.WriteLine($"Missing (transitively): {string.Join(", ", missing.Select(m => m.ModelUri))}");
        return 1;
    }

    /// <summary>The folder of a document, where the files of its ExternalReferences lie.</summary>
    private static string? FolderOf(string? document) =>
        document == null ? null : Path.GetDirectoryName(Path.GetFullPath(document));

    private static int Import(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "--search", "--into", "-o" }, flags: new[] { "--keep" });
        var file = options.SinglePositional("NodeSet file");
        var into = options.One("--into");
        var output = options.One("-o") ?? into
            ?? throw new ArgumentException("Give -o <out.aml>, or --into <doc.aml> to merge into a document.");

        var catalog = NodeSetCatalog.Create(options.All("--search"));
        foreach (var w in catalog.Warnings) Console.Error.WriteLine($"note: {w}");

        var target = into != null ? Documents.Load(into) : CAEXDocument.New_CAEXDocument();
        if (CaexUpgrade.IsNeeded(target))
        {
            Console.Error.WriteLine($"note: {into} is CAEX {target.CAEXFile.SchemaVersion}; converted to CAEX 3.0 for the OPC UA libraries.");
            target = CaexUpgrade.ToCaex3(target);
        }
        var result = OpcUaImport.ImportInto(target, file, catalog,
            new MergeOptions { ReplaceGeneratedLibraries = !options.Has("--keep"), DocumentFolder = FolderOf(into), Warn = w => Console.Error.WriteLine($"warning: {w}") });

        foreach (var w in result.Warnings) Console.Error.WriteLine($"warning: {w}");
        foreach (var c in result.Merge.Changes) Console.WriteLine($"{c.Action,-8} {c.Kind,-18} {c.Name}" + (c.Note != null ? $"  ({c.Note})" : ""));
        Documents.Save(target, output);
        Console.WriteLine(result.Summary);
        Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static int Convert(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "--search", "-o", "--annex-a-extension" }, flags: Array.Empty<string>());
        var file = options.SinglePositional("NodeSet file");
        var output = options.One("-o") ?? throw new ArgumentException("Give -o <out.aml>.");
        var extensions = AnnexAExtensionNames.Parse(options.All("--annex-a-extension"));
        var catalog = NodeSetCatalog.Create(options.All("--search"));
        var result = NodeSetImporter.Convert(file, catalog, extensions);
        ConversionTransfer.Write(result, catalog.Warnings, output);
        Console.WriteLine($"Converted {Path.GetFileName(file)} in {result.Duration.TotalSeconds:F1} s{(result.FromCache ? " (cache)" : "")}.");
        Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static int ExportCommand(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "-o", "--date", "--namespace", "--annex-a-extension" }, flags: new[] { "--xslt-compatible", "--annex-a-inverse" });
        var extensions = AnnexAExtensionNames.Parse(options.All("--annex-a-extension"));
        if (extensions != MarkdownProcessor.AnnexAExtensions.None && !options.Has("--annex-a-inverse"))
            throw new ArgumentException("--annex-a-extension belongs to --annex-a-inverse; the AML-UA-XSLT rules read no additions.");
        var file = options.SinglePositional("document");
        var output = options.One("-o") ?? throw new ArgumentException("Give -o <out.xml>.");
        if (!File.Exists(file)) throw new ImportException($"'{file}' does not exist.");
        DateTime? date = null;
        if (options.One("--date") is { } d)
        {
            if (!DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                throw new ArgumentException($"--date: '{d}' is not a date.");
            date = parsed;
        }
        var nodeSet = NodeSetExporter.ExportFile(file, new NodeSetExportOptions
        {
            PublicationDate = date,
            XsltCompatibility = options.Has("--xslt-compatible"),
            Mode = options.Has("--annex-a-inverse") ? ExportMode.AnnexAInverse : ExportMode.AmlUaXslt,
            NamespaceUri = options.One("--namespace"),
            AnnexAExtensions = extensions,
        });
        NodeSetExporter.Save(nodeSet, output);
        foreach (var note in NodeSetExporter.NotesOf(nodeSet)) Console.Error.WriteLine("note: " + note);
        Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static int CompareCommand(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "--limit" }, flags: new[] { "--skeleton" });
        if (options.Positional.Count != 2) throw new ArgumentException("compare needs two documents.");
        var limit = int.TryParse(options.One("--limit"), out var n) ? n : 200;
        if (IsNodeSet(options.Positional[0]) && IsNodeSet(options.Positional[1]))
        {
            var nodeSetDiffs = new NodeSetComparer().Compare(options.Positional[0], options.Positional[1]);
            foreach (var d in nodeSetDiffs.Take(limit)) Console.WriteLine(d);
            if (nodeSetDiffs.Count > limit) Console.WriteLine($"... {nodeSetDiffs.Count - limit} more");
            Console.WriteLine($"{nodeSetDiffs.Count} difference(s).");
            return nodeSetDiffs.Count == 0 ? 0 : 1;
        }

        var comparer = new LibraryComparer { CompareFacets = !options.Has("--skeleton") };
        var diffs = comparer.Compare(Documents.Load(options.Positional[0]), Documents.Load(options.Positional[1]));

        foreach (var d in diffs.Take(limit)) Console.WriteLine(d);
        if (diffs.Count > limit) Console.WriteLine($"... {diffs.Count - limit} more");
        Console.WriteLine();
        foreach (var (key, count, _) in LibraryComparer.Summarize(diffs).Take(30))
            Console.WriteLine($"{count,7}  {key}");
        Console.WriteLine($"{diffs.Count} difference(s).");
        return diffs.Count == 0 ? 0 : 1;
    }

    private static bool IsNodeSet(string path) =>
        File.Exists(path) && Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)
        && NodeSetInfo.TryRead(path) != null;

    private static int TypesCommand(List<string> args)
    {
        var options = Options.Parse(args, valued: new[] { "--filter" }, flags: new[] { "--abstract" });
        var doc = Documents.Load(options.SinglePositional("document"));
        var filter = options.One("--filter");
        var count = 0;
        foreach (var (path, type) in UaTypes.AllTypes(doc))
        {
            var isAbstract = UaTypes.IsAbstract(type);
            if (isAbstract && !options.Has("--abstract")) continue;
            if (filter != null && !path.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            Console.WriteLine((isAbstract ? "(abstract) " : "") + path);
            count++;
        }
        Console.WriteLine($"{count} type(s).");
        return 0;
    }

    private static int InstantiateCommand(List<string> args)
    {
        var options = Options.Parse(args,
            valued: new[] { "--type", "--name", "--hierarchy", "--optional", "--fill", "-o" },
            flags: new[] { "--allow-abstract" });
        var file = options.SinglePositional("document");
        var doc = Documents.Load(file);
        var typeArg = options.One("--type") ?? throw new ArgumentException("--type is required.");
        var name = options.One("--name") ?? throw new ArgumentException("--name is required.");

        var type = ResolveType(doc, typeArg);
        var optional = options.One("--optional");
        var chosen = optional == null ? new HashSet<string>()
            : optional.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var fills = new Dictionary<string, List<PlaceholderFill>>(StringComparer.Ordinal);
        foreach (var fill in options.All("--fill"))
        {
            var eq = fill.IndexOf('=');
            if (eq <= 0) throw new ArgumentException($"--fill '{fill}': give <placeholder>=<name>[:<type>],...");
            var list = fills.TryGetValue(fill[..eq].Trim(), out var known) ? known : fills[fill[..eq].Trim()] = new List<PlaceholderFill>();
            foreach (var entry in fill[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // The type may be a path with colons of its own; the name ends at the first one.
                var colon = entry.IndexOf(':');
                list.Add(colon < 0 ? new PlaceholderFill(entry) : new PlaceholderFill(entry[..colon], ResolveType(doc, entry[(colon + 1)..])));
            }
        }
        var asked = new HashSet<string>(StringComparer.Ordinal);
        var result = TypeInstantiator.Instantiate(type, name, new InstantiationOptions
        {
            IncludeOptional = p => optional == "all" || chosen.Contains(p),
            FillPlaceholder = p => { asked.Add(p); return fills.TryGetValue(p, out var list) ? list : Array.Empty<PlaceholderFill>(); },
            AllowAbstract = options.Has("--allow-abstract"),
        });
        foreach (var unused in fills.Keys.Where(k => !asked.Contains(k)))
            Console.WriteLine($"The type has no placeholder '{unused}'; it has: {string.Join(", ", asked)}");

        var hierarchyName = options.One("--hierarchy") ?? "OpcUaInstances";
        var ih = doc.CAEXFile.InstanceHierarchy[hierarchyName] ?? doc.CAEXFile.InstanceHierarchy.Append(hierarchyName);
        ih.InternalElement.Insert(result.Instance, asFirst: false);

        Console.WriteLine($"Created '{name}' of {type.Name} in '{hierarchyName}': {result.Included.Count} children.");
        if (result.OmittedOptional.Count > 0)
            Console.WriteLine($"Optional, not created: {string.Join(", ", result.OmittedOptional)}");
        if (result.Filled.Count > 0)
            Console.WriteLine($"For placeholders: {string.Join(", ", result.Filled)}");
        if (result.OmittedPlaceholders.Count > 0)
            Console.WriteLine($"Placeholders, fill with --fill as needed: {string.Join(", ", result.OmittedPlaceholders)}");
        var output = options.One("-o") ?? file;
        Documents.Save(doc, output);
        Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static SystemUnitFamilyType ResolveType(Aml.Engine.CAEX.CAEXDocument doc, string typeArg)
    {
        if (UaTypes.Resolve(doc, typeArg) is { } byPath) return byPath;
        var matches = UaTypes.AllTypes(doc).Where(t => t.Type.Name == typeArg).ToList();
        return matches.Count switch
        {
            1 => matches[0].Type,
            0 => throw new ArgumentException($"No UA type named '{typeArg}' in the document."),
            _ => throw new ArgumentException($"'{typeArg}' is ambiguous; give the path: {string.Join(", ", matches.Select(m => m.Path))}"),
        };
    }

    private static int CheckCommand(List<string> args)
    {
        var options = Options.Parse(args, valued: Array.Empty<string>(), flags: Array.Empty<string>());
        var doc = Documents.Load(options.SinglePositional("document"));
        var findings = AnnexAChecker.Check(doc);
        foreach (var f in findings) Console.WriteLine(f);
        var errors = findings.Count(f => f.Severity == Severity.Error);
        Console.WriteLine($"{errors} error(s), {findings.Count - errors} warning(s).");
        return errors == 0 ? 0 : 1;
    }

    private static async Task<int> CheckServerCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user", "--below", "--limit" }, flags: new[] { "--secure", "--insecure", "--accept" });
        if (o.Positional.Count != 1) throw new ArgumentException("check-server needs an endpoint.");
        var limit = 20000;
        if (o.One("--limit") is { } given && (!int.TryParse(given, out limit) || limit < 1))
            throw new ArgumentException("--limit needs a whole number of at least 1.");
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var below = o.One("--below") is { } node ? await client.ResolveAsync(node) : null;
        var result = await ServerChecker.CheckAsync(client, below, limit);
        foreach (var f in result.Findings) Console.WriteLine(f);
        var errors = result.Findings.Count(f => f.Severity == Severity.Error);
        Console.WriteLine($"{result.Checked} node(s) checked: {errors} error(s), {result.Findings.Count - errors} warning(s).");
        if (result.Truncated) Console.Error.WriteLine($"The check stopped after {limit} nodes; name a part of the server with --below, or raise --limit.");
        return errors == 0 ? 0 : 1;
    }

    private static int Run(Task<int> task) => task.GetAwaiter().GetResult();

    /// <summary>Where the password of a .pfx comes from; never the command line.</summary>
    private const string CertificatePasswordVariable = "AMLOPCUA_CERT_PASSWORD";

    private static int DescriptorCommand(List<string> args)
    {
        if (args.Count == 0) throw new ArgumentException("descriptor needs create, check or certificate.");
        var rest = args.Skip(1).ToList();
        return args[0] switch
        {
            "create" => DescriptorCreate(rest),
            "check" => DescriptorCheck(rest),
            "certificate" => DescriptorCertificate(rest),
            _ => throw new ArgumentException($"Unknown descriptor command '{args[0]}'."),
        };
    }

    private static int DescriptorCertificate(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--years" }, flags: new[] { "--ecc" });
        var name = o.SinglePositional("name");
        var output = o.One("-o") ?? throw new ArgumentException("-o names the .pfx file to write.");
        var years = 3;
        if (o.One("--years") is { } y && (!int.TryParse(y, out years) || years < 1))
            throw new ArgumentException("--years needs a whole number of at least 1.");
        var password = Environment.GetEnvironmentVariable(CertificatePasswordVariable);
        if (password == null)
        {
            password = ReadSecret($"Password for {Path.GetFileName(output)}: ");
            if (ReadSecret("The same password again: ") != password) return Fail("The two passwords differ; nothing was written.");
        }
        // Without one the private key would lie in the file for anyone who can read it.
        if (string.IsNullOrEmpty(password)) return Fail("A key file needs a password; nothing was written.");
        using var certificate = OpcUaAml.Descriptors.DescriptorCertificates.CreateSelfSigned(name, DateTimeOffset.Now, years, o.Has("--ecc"));
        File.WriteAllBytes(output, certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, password));
        var cer = Path.ChangeExtension(output, ".cer");
        File.WriteAllBytes(cer, certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Cert));
        Console.WriteLine($"{certificate.Subject}, valid until {certificate.NotAfter:yyyy-MM-dd}, thumbprint {certificate.Thumbprint}");
        Console.WriteLine($"Key and certificate: {Path.GetFullPath(output)}");
        Console.WriteLine($"Public part, for those who check: {Path.GetFullPath(cer)}");
        return 0;
    }

    private static int DescriptorCreate(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--id", "--version", "--fx-version", "--cert", "--chain", "--attach" },
            flags: Array.Empty<string>());
        var file = o.SinglePositional("document");
        var output = o.One("-o") ?? throw new ArgumentException("-o names the Descriptor (.amlx) to write.");
        var id = o.One("--id") ?? throw new ArgumentException("--id gives the Descriptor's identifier, a URI such as urn:company:plant:component.");
        if (!Uri.TryCreate(id, UriKind.Absolute, out _)) throw new ArgumentException($"--id '{id}' is not an absolute URI.");
        if (!OpcUaAml.Descriptors.DescriptorVersion.TryParse(o.One("--version") ?? "1.0.0.0", out var version))
            throw new ArgumentException("--version takes up to four numbers separated by points, such as 1.0.0.0.");
        var certificateFile = o.One("--cert") ?? throw new ArgumentException("--cert names the .pfx to sign with ('uaaml descriptor certificate' makes one).");
        var attachments = o.All("--attach").Select(a => new OpcUaAml.Descriptors.DescriptorFile(Path.GetFileName(a), File.ReadAllBytes(a))).ToList();
        var chain = OpcUaAml.Descriptors.DescriptorTrust.Load(o.All("--chain"));

        var root = OpcUaAml.Descriptors.DescriptorCertificates.RootDocumentOf(file);
        var fx = o.One("--fx-version") ?? OpcUaAml.Descriptors.DescriptorWriter.FxVersionOf(root)
                 ?? throw new ArgumentException("The document has no OPC UA FX AML library to read the OPC UA FX version from; give it with --fx-version.");

        var password = Environment.GetEnvironmentVariable(CertificatePasswordVariable) ?? ReadSecret($"Password for {Path.GetFileName(certificateFile)}: ");
        System.Security.Cryptography.X509Certificates.X509Certificate2 signer;
        try
        {
            signer = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificateFile, password,
                System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            return Fail($"{certificateFile} does not open with this password, or holds no certificate with a key: {ex.Message.Trim()}");
        }
        using (signer)
        {
            var info = new OpcUaAml.Descriptors.DescriptorInfo(id, version, fx);
            OpcUaAml.Descriptors.DescriptorWriter.Write(output, new OpcUaAml.Descriptors.DescriptorContent
            {
                Info = info,
                Root = new OpcUaAml.Descriptors.DescriptorFile(Path.GetFileNameWithoutExtension(file) + ".aml", root),
                Attachments = attachments,
            }, signer, DateTimeOffset.Now, chain);
            Console.WriteLine($"Descriptor {id} {version}, OPC UA FX {fx}, {attachments.Count} attachment(s), signed by {signer.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false)}");
            Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        }
        return 0;
    }

    private static int DescriptorCheck(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--trust", "--issuers" }, flags: Array.Empty<string>());
        var file = o.SinglePositional("Descriptor");
        var trust = new OpcUaAml.Descriptors.DescriptorTrust(
            OpcUaAml.Descriptors.DescriptorTrust.Load(o.All("--trust")), OpcUaAml.Descriptors.DescriptorTrust.Load(o.All("--issuers")));
        var report = OpcUaAml.Descriptors.DescriptorChecker.Check(file, trust);
        PrintDescriptor(report, "");
        foreach (var f in report.Findings) Console.WriteLine(f);
        var errors = report.Findings.Count(f => f.Severity == Severity.Error);
        Console.WriteLine($"{errors} error(s), {report.Findings.Count - errors} warning(s).");
        return errors == 0 ? 0 : 1;
    }

    private static void PrintDescriptor(OpcUaAml.Descriptors.DescriptorReport report, string indent)
    {
        void Line(string label, string value) => Console.WriteLine($"{indent}{label,-12}{value}");
        Line("Descriptor", report.Info?.Identifier ?? "(no manifest)");
        if (report.Info is { } info)
        {
            Line("Version", info.Version.ToString());
            Line("OPC UA FX", info.OpcUaFxVersion);
        }
        foreach (var root in report.RootFiles) Line("Root", root);
        foreach (var library in report.Libraries) Line("Library", library);
        foreach (var attachment in report.Attachments) Line("Attachment", attachment);
        foreach (var verdict in report.Signatures)
        {
            var s = verdict.Signature;
            var state = !s.ValueValid || s.ChangedParts.Count > 0 || s.MissingParts.Count > 0 ? "does not verify"
                : !verdict.Valid ? "not valid, see the findings"
                : !verdict.ChainComplete ? "valid, chain incomplete"
                : verdict.Trusted ? "valid, trusted" : "valid, not trusted";
            var when = s.Time is { } t ? $" on {t:yyyy-MM-dd HH:mm zzz}" : "";
            Line("Signed by", $"{verdict.SignerName}{when}: {state}; {s.SignedParts.Count} file(s)");
        }
        foreach (var embedded in report.Embedded)
        {
            Line("Embedded", embedded.Name);
            PrintDescriptor(embedded, indent + "  ");
        }
    }

    /// <summary>
    /// The folder below which the certificates and trust lists are kept; null
    /// keeps the folders the plugin uses as well (%LOCALAPPDATA%\AMLOpcUa).
    /// The tests set it, so they never touch the user's certificates.
    /// </summary>
    internal static string? PkiFolder { get; set; }

    private static string ClientPki =>
        PkiFolder != null ? Path.Combine(PkiFolder, "pki") : new OpcUaAml.Server.UaConnectOptions { EndpointUrl = "" }.PkiRoot;

    private static string DocumentServerPki =>
        PkiFolder != null ? Path.Combine(PkiFolder, "pki-server") : new OpcUaAml.Server.AmlServerOptions().PkiRoot;

    private static string NodeSetServerPki =>
        PkiFolder != null ? Path.Combine(PkiFolder, "pki-nodeset-server") : new OpcUaAml.Server.NodeSetServerOptions().PkiRoot;

    /// <summary>A line typed without echo.</summary>
    private static string ReadSecret(string prompt)
    {
        Console.Error.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var text = new System.Text.StringBuilder();
        for (var key = Console.ReadKey(true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(true))
        {
            if (key.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; }
            else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return text.ToString();
    }

    /// <summary>Where the password for --user comes from; never the command line, which the process list and the shell history show.</summary>
    private const string PasswordVariable = "AMLOPCUA_PASSWORD";

    /// <summary>
    /// The certificate --accept=&lt;sha256&gt; pins, as 64 hex digits; null for --accept alone or none.
    /// --accept alone trusts whatever the server shows, so not together with --user: the password
    /// would go to any server that answers at the address.
    /// </summary>
    private static string? Pinned(Options o)
    {
        var pin = o.One("--accept");
        if (o.Has("--accept") && pin == null && o.One("--user") != null)
            throw new ArgumentException("--accept trusts any certificate the server shows, and --user would send the password to it. " +
                                        "Give the server's fingerprint instead: --accept=<sha256> (run once without --accept to see it).");
        return pin == null ? null : OpcUaAml.Server.UaClient.Fingerprint(pin);
    }

    private static OpcUaAml.Server.UaConnectOptions Connect(Options o, string endpoint)
    {
        var user = o.One("--user");
        var pin = Pinned(o);
        return new()
        {
            EndpointUrl = endpoint,
            UseSecurity = !o.Has("--insecure"),
            AcceptUntrustedServerCertificates = o.Has("--accept") && pin == null,
            AcceptCertificateSha256 = pin,
            PkiRoot = ClientPki,
            UserName = user,
            Password = user == null ? null : Environment.GetEnvironmentVariable(PasswordVariable) ?? ReadSecret($"Password for {user}: "),
        };
    }

    /// <summary>
    /// How to connect to a server a document names: secured unless its
    /// description says None, and then only with --insecure, as for an
    /// endpoint given on the command line. Checked before anything connects.
    /// </summary>
    private static OpcUaAml.Server.UaConnectOptions FromDocument(OpcUaAml.Addressing.DataSource source, Options o)
    {
        var pin = Pinned(o);
        var options = WithClientPki(source.ToConnectOptions(o.Has("--accept") && pin == null), pin);
        if (!options.UseSecurity && !o.Has("--insecure"))
            throw new OpcUaAml.Server.UaConnectionException(
                $"The document asks for an unsecured connection to '{source.Element.Name}' ({source.Url}). Give --insecure to allow it.");
        return options;
    }

    /// <summary>Options made elsewhere (from a document's data source), with the client's certificate folder.</summary>
    private static OpcUaAml.Server.UaConnectOptions WithClientPki(OpcUaAml.Server.UaConnectOptions options, string? pin = null) => new()
    {
        AcceptCertificateSha256 = pin,
        EndpointUrl = options.EndpointUrl,
        UseSecurity = options.UseSecurity,
        UserName = options.UserName,
        Password = options.Password,
        AcceptUntrustedServerCertificates = options.AcceptUntrustedServerCertificates,
        OperationTimeoutMs = options.OperationTimeoutMs,
        PkiRoot = ClientPki,
    };

    private static async Task<int> ReadCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user" }, flags: new[] { "--secure", "--insecure", "--accept" });
        if (o.Positional.Count < 2) throw new ArgumentException("read needs an endpoint and at least one node.");
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var wanted = o.Positional.Skip(1).ToList();
        var nodes = new List<OpcUaAml.Addressing.UaNodeAddress>();
        foreach (var name in wanted) nodes.Add(await client.ResolveAsync(name));

        var results = await client.ReadManyAsync(nodes);
        var width = wanted.Max(w => w.Length);
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            Console.WriteLine($"{wanted[i].PadRight(width)}  {ValueLine(r)}");
        }
        return 0;
    }

    /// <summary>A model of one's own bound to the server's variables by the words of both paths.</summary>
    private static async Task<int> BindCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user", "--model", "--below", "--report", "-o" },
            flags: new[] { "--secure", "--insecure", "--accept", "--apply" });
        if (o.Positional.Count != 2) throw new ArgumentException("bind needs an endpoint and a document.");
        var docPath = o.Positional[1];
        var doc = Documents.Load(docPath);
        var model = BindModelOf(doc, o.One("--model"));
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var below = o.One("--below") is { } node ? await client.ResolveAsync(node) : null;
        var found = await OpcUaAml.Binding.ServerVariables.CollectAsync(client, below);
        if (found.Truncated)
            Console.Error.WriteLine($"The search stopped after {found.Variables.Count} variables; name a part of the server with --below.");
        if (found.Unbrowsed > 0)
            Console.Error.WriteLine($"{found.Unbrowsed} node(s) could not be browsed; the variables below them are missing from the proposals.");
        var resolved = await OpcUaAml.Binding.ModelBinder.ResolveIndirectAsync(doc, client);
        var plan = OpcUaAml.Binding.ModelBinder.Propose(OpcUaAml.Binding.ModelBinder.OwnSignals(model, resolved), found.Variables);

        foreach (var d in plan.Differing)
            Console.WriteLine($"{d.Element} does not seem to be {d.Object}: each name has a word the other lacks, so its values are left to check.");
        var width = plan.Proposals.Select(p => p.Signal.PathText.Length).DefaultIfEmpty(0).Max();
        var right = plan.Proposals.Select(p => (p.Variable?.PathText ?? "(none)").Length).DefaultIfEmpty(0).Max();
        foreach (var p in plan.Proposals)
            Console.WriteLine($"{p.Signal.PathText.PadRight(width)}  ->  {(p.Variable?.PathText ?? "(none)").PadRight(right)}  {OpcUaAml.Binding.ModelBinder.MatchWord(p.Confidence)}");
        var kept = plan.Proposals.Count(p => p.Keep);
        var check = plan.Proposals.Count(p => p.Confidence == OpcUaAml.Binding.BindingConfidence.Check);
        var none = plan.Proposals.Count(p => p.Confidence == OpcUaAml.Binding.BindingConfidence.None);
        Console.WriteLine($"{kept} of {plan.Proposals.Count} value(s) sure or likely, {check} to check, {none} without a variable; "
                          + $"{plan.WithoutValue.Count} variable(s) of the server without a value of the model.");
        if (o.One("--report") is { } report)
        {
            File.WriteAllText(report, OpcUaAml.Binding.ModelBinder.Report(plan), new System.Text.UTF8Encoding(true));
            Console.WriteLine($"Report written to {Path.GetFullPath(report)}.");
        }
        if (!o.Has("--apply"))
        {
            Console.WriteLine("Nothing bound: --apply binds the sure and likely ones.");
            return 0;
        }
        // Variables below a node that could not be browsed are missing: the proposals are not sure enough to write.
        if (found.Unbrowsed > 0) return Fail("Nothing bound: some nodes could not be browsed, so the proposals rest on part of the server.");
        var bound = OpcUaAml.Binding.ModelBinder.Apply(plan.Proposals.Where(p => p.Keep), client.ServerUri);
        var output = o.One("-o") ?? docPath;
        Documents.Save(doc, output);
        Console.WriteLine($"Bound {bound} value(s); saved to {Path.GetFullPath(output)}.");
        return 0;
    }

    /// <summary>The model named (a hierarchy, then element names below it), or the first of one's own.</summary>
    private static CAEXObject BindModelOf(CAEXDocument doc, string? name)
    {
        if (name == null)
            return OpcUaAml.Binding.ModelBinder.Models(doc).FirstOrDefault()
                   ?? throw new ArgumentException("The document has no model of its own to bind: an InstanceHierarchy with an element for each value.");
        var steps = name.Split('/');
        CAEXObject current = doc.CAEXFile.InstanceHierarchy[steps[0]] ?? throw new ArgumentException($"The document has no InstanceHierarchy '{steps[0]}'.");
        foreach (var step in steps.Skip(1))
        {
            var children = current is InstanceHierarchyType ih ? ih.InternalElement : ((InternalElementType)current).InternalElement;
            current = children[step] ?? throw new ArgumentException($"'{name}' does not name an element: no '{step}'.");
        }
        return current;
    }

    /// <summary>The values of nodes as they change, one line each, until Ctrl+C, Enter or --for.</summary>
    private static async Task<int> WatchCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user", "--for" }, flags: new[] { "--secure", "--insecure", "--accept" });
        if (o.Positional.Count < 2) throw new ArgumentException("watch needs an endpoint and at least one node.");
        var limit = Seconds(o, "--for");
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var wanted = o.Positional.Skip(1).ToList();
        var nodes = new List<OpcUaAml.Addressing.UaNodeAddress>();
        var names = new Dictionary<OpcUaAml.Addressing.UaNodeAddress, string>();
        foreach (var name in wanted)
        {
            var node = await client.ResolveAsync(name);
            nodes.Add(node);
            names.TryAdd(node, name);
        }
        var width = wanted.Max(w => w.Length);
        var gate = new object();
        // Changes arrive on threads of the stack; a node the server lacks once, as a bad status.
        void Print(OpcUaAml.Server.UaReadResult r)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff}  {names.GetValueOrDefault(r.Address, r.Address.ToString()).PadRight(width)}  "
                       + ValueLine(r);
            lock (gate) Console.WriteLine(line);
        }
        // A connection lost and restored is said on the error stream, so the values stay on their own. One not restored
        // ends the watch, not with success: no value will come (whole-branch review, M4).
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += state =>
        {
            if (ConnectionLine(state) is { } line) lock (gate) Console.Error.WriteLine(line);
            if (state.Kind == OpcUaAml.Server.UaConnectionKind.Refused) refused.TrySetResult();
        };
        await using (await client.WatchAsync(nodes, Print))
        {
            Console.Error.WriteLine(limit != null
                ? $"Watching {nodes.Count} node(s) for {limit.Value.TotalSeconds:0} s; Ctrl+C stops."
                : $"Watching {nodes.Count} node(s); Ctrl+C stops.");
            await UntilStoppedAsync(limit, refused.Task);
        }
        if (refused.Task.IsCompleted)
        {
            Console.Error.WriteLine("The watch ended: the connection was not restored. Connect again.");
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// A value as read and watch print it: Good with its type; Uncertain as a value too, marked with its status and the
    /// source's time (whole-branch review, M3: such values were printed as their status alone); Bad as its status.
    /// </summary>
    internal static string ValueLine(OpcUaAml.Server.UaReadResult r) => r.Quality switch
    {
        OpcUaAml.Server.UaQuality.Good => r.ValueText + (r.DataType is { } type ? $"  ({type})" : ""),
        OpcUaAml.Server.UaQuality.Uncertain => r.ValueText + (r.DataType is { } t ? $"  ({t})" : "") + $"  uncertain ({r.Status}"
            + (r.SourceTimestamp is { } at ? ", source " + at.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture) : "") + ")",
        _ => r.Status,
    };

    /// <summary>What `watch` says on the error stream when the connection changes: lost, each attempt, back, or refused.</summary>
    internal static string? ConnectionLine(OpcUaAml.Server.UaConnectionState state)
    {
        var at = state.SinceUtc.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return state.Kind switch
        {
            OpcUaAml.Server.UaConnectionKind.Reconnecting when state.Attempt <= 1 => $"{at}  connection lost ({state.Reason}); reconnecting",
            OpcUaAml.Server.UaConnectionKind.Reconnecting => $"{at}  still reconnecting, attempt {state.Attempt} ({state.Reason})",
            OpcUaAml.Server.UaConnectionKind.Restored =>
                $"{at}  connection restored after {state.Outage.TotalSeconds:0} s ({(state.NewSession ? "new session" : "session kept")}); values go on",
            OpcUaAml.Server.UaConnectionKind.Refused => $"{at}  connection not restored ({state.Refusal}: {state.Reason}); connect again",
            _ => null,
        };
    }

    private static async Task<int> BrowseCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user" }, flags: new[] { "--secure", "--insecure", "--accept" });
        if (o.Positional.Count is < 1 or > 2) throw new ArgumentException("browse needs an endpoint and optionally a node.");
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var node = o.Positional.Count == 2 ? OpcUaAml.Addressing.UaNodeAddress.Parse(o.Positional[1], client.NamespaceTable) : null;
        foreach (var item in await client.BrowseAsync(node))
            Console.WriteLine($"{item.NodeClass,-9} {item.BrowseName,-30} {item.Address}");
        return 0;
    }

    private static async Task<int> MirrorCommand(List<string> args)
    {
        var o = Options.Parse(args,
            valued: new[] { "--hierarchy", "--plan", "--depth", "-o", "--scope", "--instances-of", "--view", "--namespace", "--exclude", "--max-nodes", "--vanished", "--user" },
            flags: new[] { "--secure", "--insecure", "--accept", "--no-link", "--skip-properties", "--objects-only", "--show-server", "--copy", "--preview" });
        if (o.Positional.Count < 2) throw new ArgumentException("mirror needs an endpoint and a document, and the nodes to take.");
        var docPath = o.Positional[^1];
        var doc = Documents.Load(docPath);
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        var table = client.NamespaceTable;
        var ihName = o.One("--hierarchy") ?? "OpcUaServer";
        var ih = doc.CAEXFile.InstanceHierarchy[ihName];

        OpcUaAml.Server.MirrorSelection selection;
        var nodes = o.Positional.Skip(1).Take(o.Positional.Count - 2).ToList();
        if (nodes.Count == 0)
        {
            var server = ih == null ? null : OpcUaAml.Server.AddressSpaceMirror.MirroredServer(ih, client);
            selection = (server == null ? null : OpcUaAml.Server.MirrorSelection.ReadFrom(server))
                ?? throw new ArgumentException($"No nodes given, and '{ihName}' keeps no selection for this server.");
        }
        else
        {
            var view = o.One("--view") is { } v ? OpcUaAml.Addressing.UaNodeAddress.Parse(v, table) : null;
            var type = o.One("--instances-of") is { } t ? OpcUaAml.Addressing.UaNodeAddress.Parse(t, table) : null;
            var scope = type != null ? OpcUaAml.Server.MirrorScope.InstancesOf
                : Enum.Parse<OpcUaAml.Server.MirrorScope>(o.One("--scope") ?? "subtree", ignoreCase: true);
            selection = new OpcUaAml.Server.MirrorSelection
            {
                Items = nodes.Select(n => new OpcUaAml.Server.MirrorItem(OpcUaAml.Addressing.UaNodeAddress.Parse(n, table), scope, type, view)).ToList(),
                Depth = int.TryParse(o.One("--depth"), out var d) ? d : 3,
                Filter = new OpcUaAml.Server.MirrorFilter
                {
                    SkipProperties = o.Has("--skip-properties"),
                    ObjectsOnly = o.Has("--objects-only"),
                    HideServer = !o.Has("--show-server"),
                    Namespaces = o.All("--namespace").ToList(),
                },
                Excluded = o.All("--exclude").Select(x => OpcUaAml.Addressing.UaNodeAddress.Parse(x, table)).ToHashSet(),
            };
        }

        var maxNodes = o.One("--max-nodes") is { } m
            ? int.TryParse(m, out var max) && max > 0 ? max : throw new ArgumentException($"--max-nodes: '{m}' is not a positive number.")
            : OpcUaAml.Server.MirrorOptions.DefaultMaxNodes;
        var vanished = o.One("--vanished") is { } vn
            ? Enum.TryParse<OpcUaAml.Server.VanishedNodes>(vn, ignoreCase: true, out var mode) ? mode : throw new ArgumentException($"--vanished: give report, mark or remove, not '{vn}'.")
            : OpcUaAml.Server.VanishedNodes.Report;

        if (o.Has("--preview"))
        {
            var (count, truncated) = await OpcUaAml.Server.AddressSpaceMirror.PreviewAsync(client, selection, maxNodes);
            Console.WriteLine($"{count} element(s){(truncated ? ", stopped at the node limit" : "")}.");
            return 0;
        }

        if (ih != null && o.Has("--copy") && OpcUaAml.Server.AddressSpaceMirror.MirroredServer(ih, client) != null)
        {
            var n = 2;
            while (doc.CAEXFile.InstanceHierarchy[$"{ihName}_{n}"] != null) n++;
            ih = null;
            ihName = $"{ihName}_{n}";
        }
        ih ??= doc.CAEXFile.InstanceHierarchy.Append(ihName);
        var plan = o.One("--plan") is { } planName
            ? doc.CAEXFile.InstanceHierarchy[planName] ?? throw new ArgumentException($"No InstanceHierarchy '{planName}'.")
            : null;
        var result = await OpcUaAml.Server.AddressSpaceMirror.MirrorSelectionAsync(client, selection, ih,
            new OpcUaAml.Server.MirrorOptions { PlannedIn = plan, LinkToPlanned = !o.Has("--no-link"), MaxNodes = maxNodes, Vanished = vanished });
        foreach (var note in result.Notes) Console.Error.WriteLine("note: " + note);
        foreach (var gone in result.Vanished)
            Console.Error.WriteLine((vanished == OpcUaAml.Server.VanishedNodes.Remove ? "removed, not on the server: " : "not on the server: ") + gone);
        Documents.Save(doc, o.One("-o") ?? docPath);
        Console.WriteLine($"{ih.Name}: {result.Nodes} node(s), {result.Created} added, {result.Updated} updated, {result.Typed} typed, "
                          + $"{result.Linked} linked to the plan{(result.Truncated ? ", stopped at the node limit" : "")}.");
        return 0;
    }

    private static async Task<int> NodeSetCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--into", "--search", "--user" }, flags: new[] { "--secure", "--insecure", "--accept", "--instances", "--browse" });
        if (o.Positional.Count is < 1 or > 2) throw new ArgumentException("nodeset needs an endpoint and optionally a namespace URI.");
        await using var client = await ConnectClientAsync(Connect(o, o.Positional[0]));
        if (o.Positional.Count == 1)
        {
            foreach (var ns in await OpcUaAml.Server.ServerNodeSets.ListAsync(client))
                Console.WriteLine($"{ns.Index,3} {ns.Uri,-50} {ns.Version,-10} {ns.PublicationDate:yyyy-MM-dd} {(ns.HasFile ? "file" : "")}");
            return 0;
        }
        var uri = o.Positional[1];
        var options = new OpcUaAml.Server.ServerNodeSetOptions { IncludeInstances = o.Has("--instances"), PreferNamespaceFile = !o.Has("--browse") };
        var into = o.One("--into");
        var output = o.One("-o");
        if (into == null)
        {
            if (output == null) throw new ArgumentException("Give -o <out.xml>, or --into <doc.aml> to import the types.");
            var set = await OpcUaAml.Server.ServerNodeSets.FetchAsync(client, uri, options);
            foreach (var note in set.Notes) Console.Error.WriteLine("note: " + note);
            set.Document.Save(output);
            Console.WriteLine($"{set.NodeCount} node(s) from the {(set.Source == OpcUaAml.Server.ServerNodeSetSource.NamespaceFile ? "published file" : "server's address space")}, written to {Path.GetFullPath(output)}");
            return 0;
        }

        var catalog = NodeSetCatalog.Create(o.All("--search"));
        var folder = Directory.CreateTempSubdirectory("uaaml-nodesets-").FullName;
        try
        {
            var files = await OpcUaAml.Server.ServerNodeSets.FetchForImportAsync(client, uri, catalog, folder, options);
            foreach (var set in files.NodeSets)
            {
                foreach (var note in set.Notes) Console.Error.WriteLine($"note ({set.ModelUri}): {note}");
                Console.WriteLine($"{set.ModelUri}: {set.NodeCount} node(s) from the {(set.Source == OpcUaAml.Server.ServerNodeSetSource.NamespaceFile ? "published file" : "server's address space")}");
            }
            var doc = Documents.Load(into);
            if (CaexUpgrade.IsNeeded(doc))
            {
                // As import --into does: the OPC UA libraries need CAEX 3.0.
                Console.Error.WriteLine($"note: {into} is CAEX {doc.CAEXFile.SchemaVersion}; converted to CAEX 3.0 for the OPC UA libraries.");
                doc = CaexUpgrade.ToCaex3(doc);
            }
            var result = OpcUaImport.ImportInto(doc, files.Paths[0], catalog, new MergeOptions { DocumentFolder = FolderOf(into), Warn = w => Console.Error.WriteLine($"warning: {w}") });
            foreach (var w in result.Warnings) Console.Error.WriteLine($"warning: {w}");
            Documents.Save(doc, output ?? into);
            Console.WriteLine(result.Summary);
            return 0;
        }
        finally
        {
            // The fetched NodeSets are in the document now; the files are not needed.
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<int> SnapshotCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--user" }, flags: new[] { "--secure", "--insecure", "--accept" });
        if (o.Positional.Count is not (1 or 2)) throw new ArgumentException("snapshot needs a document, optionally after an endpoint.");
        var docPath = o.Positional[^1];
        var doc = Documents.Load(docPath);

        // Without an endpoint: every server the document names as a data
        // source, with the security its description asks for. A document from
        // elsewhere may name any server, so none is trusted blindly.
        if (o.Positional.Count == 1 && o.Has("--accept"))
            throw new ArgumentException("--accept needs an endpoint: the servers a document names are not trusted blindly.");
        if (o.Positional.Count == 1 && o.One("--user") != null)
            throw new ArgumentException("--user needs an endpoint: a password goes to the server named, not to every server a document names.");
        var connections = o.Positional.Count == 2
            ? new List<OpcUaAml.Server.UaConnectOptions> { Connect(o, o.Positional[0]) }
            : OpcUaAml.Addressing.BprDataVariable.SourcesIn(doc).Where(s => s.Url != null)
                .GroupBy(s => s.Url!.TrimEnd('/').ToLowerInvariant()).Select(g => FromDocument(g.First(), o)).ToList();
        if (connections.Count == 0) throw new ArgumentException("The document names no server with an EndpointURL or DiscoveryURL; give an endpoint.");

        var failed = 0;
        foreach (var connection in connections)
        {
            await using var client = await ConnectClientAsync(connection);
            var result = await OpcUaAml.Server.ValueSnapshot.ApplyAsync(doc, client);
            foreach (var p in result.Problems) Console.Error.WriteLine("warning: " + p);
            Console.WriteLine($"{connection.EndpointUrl}: {result}.");
            failed += result.Failed;
        }
        Documents.Save(doc, o.One("-o") ?? docPath);
        return failed == 0 ? 0 : 1;
    }

    /// <summary>uaaml aas: the shells of the bindings below an element, without the editor (2026-12-01).</summary>
    private static async Task<int> AasCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--element", "--aimc", "--user" }, flags: new[] { "--per-station", "--insecure", "--accept" });
        if (o.Positional.Count is not (1 or 2)) throw new ArgumentException("aas needs a document, optionally after an endpoint.");
        var output = o.One("-o") ?? throw new ArgumentException("Give -o <out.aasx> or -o <out.json>.");
        var path = o.One("--element") ?? throw new ArgumentException("Give --element <path>, the element whose bindings become shells (for example Plant/Station).");
        var aimc = o.One("--aimc") switch
        {
            null or "1.0" or "1" => OpcUaAml.Server.AimcVersion.V1_0,
            "2.0" or "2" => OpcUaAml.Server.AimcVersion.V2_0,
            var other => throw new ArgumentException($"--aimc takes 1.0 or 2.0, not '{other}'."),
        };
        if (o.Positional.Count == 1 && (o.Has("--accept") || o.Has("--insecure") || o.One("--user") != null))
            throw new ArgumentException("--insecure, --accept and --user need an endpoint: without one nothing connects.");
        var doc = Documents.Load(o.Positional[^1]);
        if (doc.FindByPath(path) is not Aml.Engine.CAEX.InternalElementType element)
            throw new ArgumentException($"'{path}' is no element in the document.");

        OpcUaAml.Server.BoundValueAnswer? values = null;
        var servers = new List<OpcUaAml.Server.AasServer>();
        OpcUaAml.Server.UaClient? client = null;
        try
        {
            if (o.Positional.Count == 2)
            {
                client = await ConnectClientAsync(Connect(o, o.Positional[0]));
                values = await OpcUaAml.Server.BoundValueQuery.ReadAsync(doc, [(client, client.EndpointUrl)],
                    new OpcUaAml.Server.BoundValueElement(element.ID, OpcUaAml.Server.StationProfile.PathOf(element)), int.MaxValue, () => DateTimeOffset.Now);
                if (values.Refused != null) return Fail("The values could not be read: " + string.Join(" ", values.Problems));
                servers.Add(new OpcUaAml.Server.AasServer(client.EndpointUrl, client.EndpointUrl, client.Secured, client.ServerUri)
                {
                    SecurityMode = client.ChannelMode, SecurityPolicy = client.SecurityPolicy, UserName = client.UserName, Namespaces = client.NamespaceTable,
                });
            }
            var result = OpcUaAml.Server.AasExport.Build(doc, element, o.Has("--per-station"), values, servers, aimc);
            foreach (var note in result.Notes) Console.Error.WriteLine("note: " + note.Text);
            if (result.Bindings == 0)
                return Fail(result.Notes.Count > 0
                    ? $"Nothing below {path} can be written: the notes above say why."
                    : $"No value below {path} is bound: there is no shell to write.");
            // Written beside it first: a write that fails leaves the file there as it was (review 2026-12-01).
            var writing = output + ".writing";
            try
            {
                if (output.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(writing, OpcUaAml.Server.AasExport.Json(result.Environment), new System.Text.UTF8Encoding(false));
                else
                    using (var file = File.Create(writing)) OpcUaAml.Server.AasExport.WriteAasx(result.Environment, file);
                File.Move(writing, output, overwrite: true);
            }
            finally
            {
                if (File.Exists(writing)) File.Delete(writing);
            }
            Console.WriteLine($"{result.Shells} shell(s), {result.Bindings} binding(s), AIMC {(aimc == OpcUaAml.Server.AimcVersion.V2_0 ? "2.0" : "1.0")}, written to {output}.");
            return 0;
        }
        finally
        {
            if (client != null) await client.DisposeAsync();
        }
    }

    private static async Task<int> ServeCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--port", "--nodeset", "--search", "--for", "--like", "--limit", "--application-uri", "--control" },
            flags: new[] { "--network", "--simulate", "--no-publish", "--types", "--sensor-faults" });
        var network = o.Has("--network");
        var nodeSets = o.All("--nodeset");
        // Options that would do nothing are refused, not passed over.
        if (nodeSets.Count > 0 && o.Has("--types"))
            throw new ArgumentException("--types serves a document with its types; a NodeSet given with --nodeset is served with its types anyway.");
        if (nodeSets.Count == 0 && o.All("--search").Count > 0 && !o.Has("--types"))
            throw new ArgumentException("--search names the folders --types takes NodeSets from; without --types nothing is searched.");
        foreach (var plcOption in new[] { "--like", "--limit", "--application-uri", "--control", "--sensor-faults" })
            if (nodeSets.Count == 0 && (o.Has(plcOption) || o.All(plcOption).Count > 0))
                throw new ArgumentException($"{plcOption} is for the practice plant, a NodeSet served with --nodeset.");
        var like = Like(o);
        int? givenPort = null;
        if (o.One("--port") is { } portText)
            givenPort = int.TryParse(portText, out var pp) && pp is >= 1 and <= 65535 ? pp
                : throw new ArgumentException("--port needs a port number from 1 to 65535.");
        var where = !network ? ", to this computer only."
            : nodeSets.Count > 0 ? " to the network, to trusted clients only (see 'uaaml clients --nodeset')."
            : " to the network, to trusted clients only (see 'uaaml clients').";
        var limit = Seconds(o, "--for");
        var stop = limit != null ? $" Stops after {limit.Value.TotalSeconds:0} s, or with Ctrl+C."
            : Console.IsInputRedirected ? " Press Ctrl+C to stop." : " Press Enter or Ctrl+C to stop.";

        if (nodeSets.Count > 0)
        {
            // A NodeSet is served with its types, so a client sees what a real
            // server of that model would show; the document server serves the
            // structure of an AML document.
            var options = new OpcUaAml.Server.NodeSetServerOptions
            {
                Port = givenPort ?? 4840,
                Network = network,
                Simulate = o.Has("--simulate"),
                PublishNodeSets = !o.Has("--no-publish"),
                Folders = o.All("--search"),
                PkiRoot = NodeSetServerPki,
                Like = like,
                ApplicationUri = o.One("--application-uri"),
            };
            await using var plant = await OpcUaAml.Server.NodeSetServerHost.StartAsync(nodeSets, options);
            // Followed before "Serving" is said: a line appended after it is never missed.
            using var stopFollowing = new CancellationTokenSource();
            var control = o.One("--control") is { } controlFile
                ? OpcUaAml.Server.PlantControl.FollowAsync(controlFile, plant, line => Console.WriteLine("control: " + line), ct: stopFollowing.Token)
                : null;
            Console.WriteLine($"Serving {plant.Nodes} node(s) of {string.Join(", ", plant.Served)} at {plant.EndpointUrl}"
                              + where
                              + (options.PublishNodeSets ? " Each model is offered as its NamespaceFile." : "")
                              + stop);
            if (like != null)
                Console.WriteLine($"Behaving like {like.Description}: {like.Limits}"
                                  + (like.Structures ? $"; data blocks with structures in {OpcUaAml.Server.PlcProfile.NamespaceUri}" : "")
                                  + (like.SensorFaultEvery is { } every ? $"; a sensor breaks every {every.TotalSeconds:0} s for {like.SensorFaultLasts.TotalSeconds:0} s" : "")
                                  + ".");
            if (control != null) Console.WriteLine($"Following the control file {o.One("--control")} (status, namespace, quit).");
            await UntilStoppedAsync(limit, control);
            stopFollowing.Cancel();
            return 0;
        }

        var doc = Documents.Load(o.SinglePositional("document"));
        var port = givenPort ?? 48400;
        await using var host = await OpcUaAml.Server.AmlServerHost.StartAsync(doc, new OpcUaAml.Server.AmlServerOptions
        {
            Port = port, Network = network, Simulate = o.Has("--simulate"), PkiRoot = DocumentServerPki,
            WithTypes = o.Has("--types"), Folders = o.All("--search"),
        });
        Console.WriteLine($"Serving {host.Nodes} node(s) at {host.EndpointUrl}" + where + stop);
        if (host.ServedTypes.Count > 0) Console.WriteLine($"With the types of {string.Join(", ", host.ServedTypes)}.");
        if (host.MissingTypes.Count > 0) Console.WriteLine($"No NodeSet found for {string.Join(", ", host.MissingTypes)}; instances of their types are served as plain objects. Give the folder that holds it with --search.");
        await UntilStoppedAsync(limit);
        return 0;
    }

    /// <summary>The PLC the practice plant is to behave as (--like), with the limits --limit changes.</summary>
    private static OpcUaAml.Server.PlcProfile? Like(Options o)
    {
        var name = o.One("--like");
        if (name == null)
        {
            if (o.All("--limit").Count > 0) throw new ArgumentException("--limit changes a limit of a PLC; name the PLC with --like.");
            if (o.Has("--sensor-faults")) throw new ArgumentException("--sensor-faults breaks sensors of a PLC; name the PLC with --like.");
            return null;
        }
        var like = OpcUaAml.Server.PlcProfile.Named(name) ?? throw new ArgumentException(
            $"--like knows {string.Join(", ", OpcUaAml.Server.PlcProfile.All.Select(p => p.Name))}, not '{name}'.");
        var limits = like.Limits;
        foreach (var limit in o.All("--limit"))
        {
            var parts = limit.Split('=', 2);
            if (parts.Length != 2 || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
                throw new ArgumentException($"--limit takes <name>=<number>, as MaxSessions=3, not '{limit}'.");
            limits = limits.With(parts[0], value);
        }
        if (o.Has("--sensor-faults") && !o.Has("--simulate"))
            throw new ArgumentException("--sensor-faults breaks sensors of the simulation; add --simulate.");
        return like with
        {
            Limits = limits,
            SensorFaultEvery = o.Has("--sensor-faults") ? TimeSpan.FromMinutes(2) : null,
        };
    }

    /// <summary>A number of seconds given with an option, or null without it.</summary>
    private static TimeSpan? Seconds(Options o, string option) => o.One(option) is not { } text ? null
        : int.TryParse(text, out var s) && s > 0 ? TimeSpan.FromSeconds(s)
        : throw new ArgumentException($"{option}: '{text}' is not a positive number of seconds.");

    /// <summary>
    /// Waits until the user stops: Ctrl+C, Enter, or the time given. An input
    /// at its end, as a script, a scheduled task or another program leaves it,
    /// stops nothing; it used to stop serve at once.
    /// </summary>
    private static async Task UntilStoppedAsync(TimeSpan? limit, Task? orUntil = null)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            // Ctrl+C ends the wait, so the server is stopped and disposed, not the process killed.
            e.Cancel = true;
            stopped.TrySetResult();
        }
        Console.CancelKeyPress += OnCancel;
        try
        {
            var input = Console.In;
            _ = Task.Run(() =>
            {
                try
                {
                    if (input.ReadLine() != null) stopped.TrySetResult();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* no input to read */ }
            });
            // The control file's quit; a control file that failed stops nothing.
            orUntil?.ContinueWith(t => { if (t.IsCompletedSuccessfully) stopped.TrySetResult(); }, TaskScheduler.Default);
            await (limit is { } l ? Task.WhenAny(stopped.Task, Task.Delay(l)) : stopped.Task);
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    private static int ClientsCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--trust", "--distrust" }, flags: new[] { "--nodeset" });
        static OpcUaAml.Server.ClientCertificate Find(IReadOnlyList<OpcUaAml.Server.ClientCertificate> list, string thumbprint)
        {
            var found = list.Where(c => c.Thumbprint.StartsWith(thumbprint, StringComparison.OrdinalIgnoreCase)).ToList();
            return found.Count == 1 ? found[0] : throw new ArgumentException($"No single certificate with thumbprint {thumbprint}.");
        }
        // The NodeSet server keeps its certificates apart from the document server's.
        var pki = o.Has("--nodeset") ? NodeSetServerPki : DocumentServerPki;
        if (o.One("--trust") is { } trust)
            OpcUaAml.Server.AmlServerHost.TrustClient(Find(OpcUaAml.Server.AmlServerHost.RejectedClients(pki), trust), pki);
        if (o.One("--distrust") is { } distrust)
            OpcUaAml.Server.AmlServerHost.DistrustClient(Find(OpcUaAml.Server.AmlServerHost.TrustedClients(pki), distrust));
        foreach (var c in OpcUaAml.Server.AmlServerHost.RejectedClients(pki))
            Console.WriteLine($"refused  {c.Thumbprint}  {c.Subject}  (valid until {c.NotAfter:yyyy-MM-dd})");
        foreach (var c in OpcUaAml.Server.AmlServerHost.TrustedClients(pki))
            Console.WriteLine($"trusted  {c.Thumbprint}  {c.Subject}  (valid until {c.NotAfter:yyyy-MM-dd})");
        return 0;
    }

    private static int DocCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o", "--namespace" }, flags: Array.Empty<string>());
        var doc = Documents.Load(o.SinglePositional("document"));
        var output = o.One("-o") ?? throw new ArgumentException("doc needs -o <out.html>.");
        var models = NamespaceOverview.Of(doc).Select(e => e.NamespaceUri).Where(u => u != "http://opcfoundation.org/UA/").ToList();
        var uri = o.One("--namespace") is { } given
            ? models.FirstOrDefault(u => u == given) ?? models.FirstOrDefault(u => u.Contains(given, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"The document holds no model '{given}'. It holds: {string.Join(", ", models)}.")
            : models.Count == 1 ? models[0]
            : throw new ArgumentException($"The document holds {models.Count} models; name one with --namespace: {string.Join(", ", models)}.");
        File.WriteAllText(output, OpcUaAml.Documentation.ModelDocumentation.Html(doc, uri));
        Console.WriteLine($"{uri} documented in {Path.GetFullPath(output)}");
        return 0;
    }

    private static int DiagramCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--type", "--instance", "--depth", "-o" }, flags: new[] { "--state-chart" });
        var doc = Documents.Load(o.SinglePositional("document"));
        SystemUnitClassType root = o.One("--instance") is { } inst
            ? FindElement(doc, inst)
            : ResolveType(doc, o.One("--type") ?? throw new ArgumentException("--type or --instance is required."));
        var depth = int.TryParse(o.One("--depth"), out var d) ? d : 3;
        var output = o.One("-o") ?? throw new ArgumentException("-o <out.svg> is required.");

        // A state machine as its states and transitions, not as the tree of
        // what the type holds.
        if (o.Has("--state-chart"))
        {
            if (root is not SystemUnitFamilyType type || !StateMachines.IsMachine(type))
                throw new ArgumentException($"'{root.Name}' is no finite state machine; --state-chart needs one.");
            var read = StateMachines.Read(type);
            File.WriteAllText(output, OpcUaAml.Diagram.StateChart.Svg(read));
            Console.WriteLine($"{read.States.Count} state(s) and {read.Transitions.Count} transition(s) written to {Path.GetFullPath(output)}");
            return 0;
        }
        var diagram = OpcUaAml.Diagram.DiagramLayout.Apply(OpcUaAml.Diagram.DiagramBuilder.Build(root, depth));
        File.WriteAllText(output, OpcUaAml.Diagram.SvgWriter.Write(diagram));
        Console.WriteLine($"{diagram.Nodes.Count} node(s) written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static int UpgradeCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o" }, flags: Array.Empty<string>());
        var file = o.SinglePositional("document");
        var doc = Documents.Load(file);
        var changes = InstanceUpgrader.UpgradeDocument(doc);
        foreach (var c in changes) Console.WriteLine($"Added {c.Added} to {c.ElementPath}");
        Documents.Save(doc, o.One("-o") ?? file);
        Console.WriteLine($"{changes.Count} child(ren) added.");
        return 0;
    }

    private static int StripAddressesCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o" }, flags: Array.Empty<string>());
        var file = o.SinglePositional("document");
        var output = o.One("-o") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!,
            Path.GetFileNameWithoutExtension(file) + "-without-addresses" + Path.GetExtension(file));
        var doc = Documents.Load(file);
        var report = OpcUaAml.Server.ServerAddresses.Strip(doc.CAEXFile.Node.Document!);
        Documents.Save(doc, output);
        Console.WriteLine(report);
        foreach (var place in report.Remaining) Console.WriteLine($"  still named: {place}");
        Console.WriteLine($"Written to {Path.GetFullPath(output)}");
        return 0;
    }

    private static int LinkCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--from", "--to", "-o" }, flags: Array.Empty<string>());
        var file = o.SinglePositional("document");
        var doc = Documents.Load(file);
        var from = FindElement(doc, o.One("--from") ?? throw new ArgumentException("--from is required."));
        var to = FindElement(doc, o.One("--to") ?? throw new ArgumentException("--to is required."));
        var kind = OpcUaAml.Links.Vdi3682Links.FpdElements(doc, OpcUaAml.Links.FpdKind.ProcessOperator).Any(e => e.ID == from.ID)
            ? OpcUaAml.Links.FpdKind.ProcessOperator : OpcUaAml.Links.FpdKind.TechnicalResource;
        var attr = OpcUaAml.Links.Vdi3682Links.Link(from, to, kind);
        Documents.Save(doc, o.One("-o") ?? file);
        Console.WriteLine($"{from.Name}.{attr.Name} = {to.Name}");
        return 0;
    }

    /// <summary>Where the OPC Foundation's NodeSets from GitHub are kept, the same folder the plugin uses.</summary>
    private static string OpcfFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "opcfoundation");

    private static async Task<int> OpcfCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "-o" }, flags: new[] { "--refresh" });
        if (o.Positional.Count < 1) throw new ArgumentException("opcf needs 'search <keywords>' or 'download <model-uri>'.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var source = new OpcFoundationNodeSets(http, OpcfFolder);
        var models = await source.ModelsAsync(o.Has("--refresh"));
        switch (o.Positional[0])
        {
            case "search":
                foreach (var m in OpcFoundationNodeSets.Search(models, o.Positional.Skip(1)))
                    Console.WriteLine($"{m.ModelUri,-60} {m.Version,-10} {m.PublicationDate:yyyy-MM-dd}  {m.Path}" + (m.Title is { } title ? $"  ({title})" : ""));
                return 0;
            case "download" when o.Positional.Count == 2:
                var model = OpcFoundationNodeSets.Find(models, o.Positional[1])
                    ?? throw new ArgumentException($"The OPC Foundation's repository has no model '{o.Positional[1]}'; 'opcf search' lists them.");
                var missing = new List<string>();
                var files = await source.DownloadWithDependenciesAsync(model, NodeSetCatalog.Create(Array.Empty<string>()), missing);
                var target = o.One("-o");
                if (target != null) Directory.CreateDirectory(target);
                foreach (var f in files)
                {
                    var written = target == null ? f : Path.Combine(target, Path.GetFileName(f));
                    if (target != null) File.Copy(f, written, overwrite: true);
                    Console.WriteLine(written);
                }
                foreach (var m in missing) Console.Error.WriteLine($"warning: the repository has no model {m}");
                return 0;
            default:
                throw new ArgumentException("opcf needs 'search <keywords>' or 'download <model-uri>'.");
        }
    }

    /// <summary>
    /// ModelDesign, the form the OPC Foundation's ModelCompiler reads: written
    /// from a NodeSet, or compiled back into one (and into a document).
    /// </summary>
    private static async Task<int> DesignCommand(List<string> args)
    {
        var o = Options.Parse(args,
            valued: new[] { "-o", "--namespace", "--name", "--include", "--into", "--search", "--compiler", "--version" },
            flags: new[] { "--keep" });
        if (o.Positional.Count < 1) throw new ArgumentException("design needs 'export', 'compile' or 'import'.");

        switch (o.Positional[0])
        {
            case "export" when o.Positional.Count == 2:
            {
                var output = o.One("-o") ?? throw new ArgumentException("design export needs -o <design.xml>.");
                // The NodeSets of the models it builds on name their nodes in the design.
                var options = new ModelDesignOptions
                {
                    NamespaceUri = o.One("--namespace"), ModelName = o.One("--name"), Catalog = NodeSetCatalog.Create(o.All("--search")),
                };
                // A document goes out as the nodes Annex A made of it (the
                // inverse export), a NodeSet is read as it is.
                var source = o.Positional[1];
                var result = Path.GetExtension(source).ToLowerInvariant() is ".aml" or ".amlx"
                    ? ModelDesignWriter.From(
                        NodeSetExporter.Export(Documents.Load(source), new NodeSetExportOptions
                        {
                            Mode = ExportMode.AnnexAInverse,
                            NamespaceUri = o.One("--namespace"),
                        }),
                        options)
                    : ModelDesignWriter.FromFile(source, options);
                var identifiers = result.Save(output);
                var root = result.Design.Root!;
                Console.WriteLine($"{(string?)root.Attribute("TargetNamespace")}: "
                    + $"{root.Elements().Count(e => e.Name.LocalName != "Namespaces")} design(s) written to {Path.GetFullPath(output)}");
                Console.WriteLine(identifiers != null
                    ? $"Identifiers: {Path.GetFullPath(identifiers)}"
                    : "No identifier file: the model has no numeric NodeId to keep, so the compiler hands out its own.");
                return 0;
            }

            case "compile" when o.Positional.Count == 2:
            {
                var folder = o.One("-o") ?? Path.Combine(Environment.CurrentDirectory, "compiled");
                var result = await Compile(o, o.Positional[1], folder);
                foreach (var f in result.Files) Console.WriteLine(f);
                Console.WriteLine($"NodeSet: {Path.GetFullPath(result.NodeSetPath)}");
                return 0;
            }

            case "import" when o.Positional.Count == 2:
            {
                var into = o.One("--into");
                var output = o.One("-o") ?? into
                    ?? throw new ArgumentException("Give -o <out.aml>, or --into <doc.aml> to merge into a document.");
                var folder = Directory.CreateTempSubdirectory("uaaml-design-").FullName;
                try
                {
                    var result = await Compile(o, o.Positional[1], folder);
                    Console.WriteLine($"Compiled into {Path.GetFileName(result.NodeSetPath)}");
                    var catalog = NodeSetCatalog.Create(o.All("--search").Append(folder));
                    foreach (var w in catalog.Warnings) Console.Error.WriteLine($"note: {w}");
                    var target = into != null ? Documents.Load(into) : CAEXDocument.New_CAEXDocument();
                    if (CaexUpgrade.IsNeeded(target)) target = CaexUpgrade.ToCaex3(target);
                    var imported = OpcUaImport.ImportInto(target, result.NodeSetPath, catalog,
                        new MergeOptions { ReplaceGeneratedLibraries = !o.Has("--keep"), DocumentFolder = FolderOf(into), Warn = w => Console.Error.WriteLine($"warning: {w}") });
                    foreach (var w in imported.Warnings) Console.Error.WriteLine($"warning: {w}");
                    Documents.Save(target, output);
                    Console.WriteLine(imported.Summary);
                    Console.WriteLine($"Written to {Path.GetFullPath(output)}");
                    return 0;
                }
                finally
                {
                    // The compiled NodeSet is in the document now.
                    try { Directory.Delete(folder, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            default:
                throw new ArgumentException("design needs 'export <NodeSet.xml>', 'compile <design.xml>' or 'import <design.xml>'.");
        }
    }

    private static async Task<CompileResult> Compile(Options o, string design, string folder)
    {
        if (ModelCompilerTool.Locate(o.One("--compiler")) is null) throw new ArgumentException(ModelCompilerTool.InstallHint);
        return await ModelCompilerTool.CompileAsync(design, folder, new CompileOptions
        {
            Executable = o.One("--compiler"),
            Included = o.All("--include"),
            // The models the design requires: from these folders and the bundled ones.
            Catalog = NodeSetCatalog.Create(o.All("--search")),
            SpecificationVersion = o.One("--version"),
        });
    }

    private static async Task<int> CloudCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--user", "--title", "--description", "--copyright", "--license", "--keywords", "--doc-url" },
            flags: new[] { "--overwrite" });
        if (o.Positional.Count < 2) throw new ArgumentException("cloud needs 'search <keywords>', 'download <id> <folder>' or 'upload <NodeSet.xml>'.");
        // Secrets never on the command line, where the process list and the shell history show them.
        var apiKey = Environment.GetEnvironmentVariable("UACLOUD_API_KEY");
        var user = o.One("--user");
        var password = Environment.GetEnvironmentVariable("UACLOUD_PASSWORD");
        if (user != null && password == null && apiKey == null) password = ReadSecret($"Password for {user}: ");
        var client = new CloudLibraryClient(CloudLibraryClient.CreateHttp(), user, password, apiKey);
        switch (o.Positional[0])
        {
            case "search":
                foreach (var m in await client.SearchAsync(o.Positional.Skip(1)))
                    Console.WriteLine($"{m.Identifier,8}  {m.NamespaceUri,-60} {m.Version} {m.PublicationDate:yyyy-MM-dd}  {m.Title}");
                return 0;
            case "download" when o.Positional.Count == 3 && int.TryParse(o.Positional[1], out var id):
                var folder = o.Positional[2];
                var catalog = NodeSetCatalog.Create(new[] { folder });
                foreach (var f in await client.DownloadWithDependenciesAsync(id, folder, catalog)) Console.WriteLine(f);
                return 0;
            case "upload" when o.Positional.Count == 2:
                var file = o.Positional[1];
                if (NodeSetInfo.TryRead(file) is not { } info) throw new ArgumentException($"'{file}' is not an OPC UA NodeSet.");
                var answer = await client.UploadAsync(File.ReadAllText(file), new CloudUpload(
                    o.One("--title") ?? throw new ArgumentException("upload needs --title."),
                    o.One("--description") ?? throw new ArgumentException("upload needs --description."),
                    o.One("--copyright") ?? throw new ArgumentException("upload needs --copyright."))
                {
                    License = o.One("--license") ?? "MIT",
                    Keywords = (o.One("--keywords") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    DocumentationUrl = o.One("--doc-url") is { } url ? new Uri(url) : null,
                }, o.Has("--overwrite"));
                Console.WriteLine($"{info.Models[0].Model.ModelUri}: {answer}");
                return 0;
            default:
                throw new ArgumentException("cloud needs 'search <keywords>', 'download <id> <folder>' or 'upload <NodeSet.xml>'.");
        }
    }

    private static InternalElementType FindElement(CAEXDocument doc, string nameOrId)
    {
        var all = doc.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()).ToList();
        var matches = all.Where(e => e.ID == nameOrId).ToList();
        if (matches.Count == 0) matches = all.Where(e => e.Name == nameOrId).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ArgumentException($"No element '{nameOrId}' in the instance hierarchies."),
            _ => throw new ArgumentException($"'{nameOrId}' is ambiguous; give the element's ID."),
        };
    }

    private static int RoundtripCommand(List<string> args)
    {
        var o = Options.Parse(args, valued: new[] { "--search", "-o", "--xsd", "--model-compiler", "--annex-a-extension" },
            flags: new[] { "--inverse", "--null", "--extended", "--twice", "--load-check", "--load-check-original", "--no-bundled-encodings" });
        if (o.Positional.Count == 0) throw new ArgumentException("roundtrip needs at least one file.");
        if (o.Has("--inverse") && o.Has("--null")) throw new ArgumentException("--inverse and --null are two chains; give one.");
        var measure = new OpcUaAml.Roundtrip.RoundtripOptions
        {
            Extended = o.Has("--extended"), Twice = o.Has("--twice"), LoadCheck = o.Has("--load-check"), LoadCheckOriginal = o.Has("--load-check-original"),
            Schema = o.One("--xsd"), UseBundledEncodings = !o.Has("--no-bundled-encodings"),
            ModelCompiler = o.One("--model-compiler"),
            // The whole output of each compile beside the report, the verdict on its first line.
            ModelCompilerLog = o.One("-o") is { } log && o.One("--model-compiler") != null
                ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log))!, Path.GetFileNameWithoutExtension(log) + ".modelcompiler")
                : null,
            Extensions = AnnexAExtensionNames.Parse(o.All("--annex-a-extension")),
        };
        if (measure.Extensions != MarkdownProcessor.AnnexAExtensions.None && !o.Has("--inverse"))
            throw new ArgumentException("--annex-a-extension belongs to --inverse: chain C converts with the addition and reads it back.");
        if (measure.ModelCompiler != null && !measure.LoadCheck) throw new ArgumentException("--model-compiler belongs to --load-check.");
        if (measure.LoadCheckOriginal && !measure.LoadCheck) throw new ArgumentException("--load-check-original belongs to --load-check.");
        if (measure.ModelCompiler != null && !File.Exists(measure.ModelCompiler)) throw new ArgumentException($"--model-compiler: '{measure.ModelCompiler}' does not exist.");
        if ((measure.Any || !measure.UseBundledEncodings) && !o.Has("--inverse") && !o.Has("--null"))
            throw new ArgumentException("--extended, --twice, --load-check and --no-bundled-encodings belong to --inverse or --null.");
        if (measure.Twice && o.Has("--null")) throw new ArgumentException("--twice repeats chain C; it does not go with --null.");
        if (o.One("--xsd") is { } xsd && !File.Exists(xsd)) throw new ArgumentException($"--xsd: '{xsd}' does not exist.");
        var report = new System.Text.StringBuilder();
        report.AppendLine("# Round trip report").AppendLine();
        var checks = new System.Text.StringBuilder();
        checks.AppendLine("# Round trip checks").AppendLine();
        var checksCsv = new List<string> { OpcUaAml.Roundtrip.RoundtripReport.ChecksCsvHeader };
        var failed = 0;
        if (!o.Has("--inverse") && !o.Has("--null") && o.Positional.Any(f => Path.GetExtension(f).Equals(".xml", StringComparison.OrdinalIgnoreCase)))
            // What chain A keeps is a finding about the two standards, not about the model: without this, its 0/23 Methods read like a broken file.
            Console.Error.WriteLine("note: a NodeSet goes back by the AML-UA-XSLT rules, which keep no Methods, DataTypes or ReferenceTypes; "
                                    + "--inverse goes back by the inverse of Annex A and compares node by node.");
        foreach (var file in o.Positional)
        {
            var catalog = NodeSetCatalog.Create(o.All("--search"));
            var isNodeSet = Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase);
            if ((o.Has("--inverse") || o.Has("--null")) && !isNodeSet) throw new ArgumentException("--inverse and --null take NodeSets (.xml).");
            var result = !isNodeSet ? OpcUaAml.Roundtrip.RoundtripRunner.AmlUaAml(file, catalog)
                : o.Has("--inverse") ? OpcUaAml.Roundtrip.RoundtripRunner.UaAmlUaInverse(file, catalog, measure)
                : o.Has("--null") ? OpcUaAml.Roundtrip.RoundtripRunner.Null(file, catalog, measure)
                : OpcUaAml.Roundtrip.RoundtripRunner.UaAmlUa(file, catalog);
            if (!result.Completed) failed++;
            Console.WriteLine($"{result.Subject}: " + (result.Completed
                ? string.Join(", ", result.Criteria.Where(c => c.Total > 0).Select(c => $"{c.Name} {c.Kept}/{c.Total}"))
                : $"stopped at {result.FailedStep}: {result.Error}"));
            foreach (var check in result.Checks ?? Array.Empty<OpcUaAml.Roundtrip.RoundtripCheck>())
                Console.WriteLine($"  {check.Name}: " + string.Join(", ",
                    check.Criteria.Where(c => c.Total > 0).Select(c => $"{c.Name} {c.Kept}/{c.Total}").Concat(check.Notes.Take(1))));
            report.AppendLine(result.ToMarkdown());
            checks.Append(result.ChecksToMarkdown());
            checksCsv.AddRange(result.ChecksToCsv());
        }
        if (o.One("-o") is { } output)
        {
            File.WriteAllText(output, report.ToString());
            Console.WriteLine($"Report written to {Path.GetFullPath(output)}");
            if (measure.Any)
            {
                var stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, Path.GetFileNameWithoutExtension(output));
                File.WriteAllText(stem + ".checks.md", checks.ToString());
                File.WriteAllLines(stem + ".checks.csv", checksCsv);
                Console.WriteLine($"Checks written to {stem}.checks.md and .checks.csv");
            }
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// Connects; a certificate agreed to (trusted, pinned, or signed by a trusted CA) that names another host than the
    /// one connected to is said on the error stream, as the plugin says it at every connect (review of P2b, M9).
    /// </summary>
    private static async Task<OpcUaAml.Server.UaClient> ConnectClientAsync(OpcUaAml.Server.UaConnectOptions options)
    {
        var client = await OpcUaAml.Server.UaClient.ConnectAsync(options);
        if (client.CertificateHostNames is { } names)
            Console.Error.WriteLine($"warning: the certificate of {options.EndpointUrl} was made for another host: it names {names}. " +
                                    "Connect by a name or address it names to be sure it is that machine.");
        return client;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("error: " + message);
        return 1;
    }
}

/// <summary>Loading and saving .aml and .amlx the same way.</summary>
public static class Documents
{
    /// <summary>
    /// A document of AutomationML Edition 2, or of Edition 1, which the commands that
    /// need CAEX 3.0 convert or refuse themselves; another edition is refused here,
    /// for every command (AmlEditions).
    /// </summary>
    public static CAEXDocument Load(string path)
    {
        var document = AmlFiles.Load(path);
        if (AmlEditions.Of(document).Edition == AmlEdition.Other) AmlEditions.Require(document);
        return document;
    }

    public static void Save(CAEXDocument doc, string path) => AmlFiles.Save(doc, path);
}

/// <summary>A small argument parser: positionals, valued options (repeatable) and flags.</summary>
public sealed class Options
{
    public List<string> Positional { get; } = new();
    private readonly Dictionary<string, List<string>> _values = new();
    private readonly HashSet<string> _flags = new();

    public static Options Parse(IReadOnlyList<string> args, string[] valued, string[] flags)
    {
        var o = new Options();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (valued.Contains(a))
            {
                if (i + 1 >= args.Count) throw new ArgumentException($"{a} needs a value.");
                if (!o._values.TryGetValue(a, out var list)) o._values[a] = list = new List<string>();
                list.Add(args[++i]);
            }
            else if (flags.Contains(a)) o._flags.Add(a);
            // A flag that may carry a value of its own: --accept=<sha256>.
            else if (a.IndexOf('=') is > 2 and var eq && flags.Contains(a[..eq]))
            {
                o._flags.Add(a[..eq]);
                if (!o._values.TryGetValue(a[..eq], out var list)) o._values[a[..eq]] = list = new List<string>();
                list.Add(a[(eq + 1)..]);
            }
            else if (a.StartsWith('-') && a.Length > 1) throw new ArgumentException($"Unknown option '{a}'.");
            else o.Positional.Add(a);
        }
        return o;
    }

    public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var v) ? v : Array.Empty<string>();

    public string? One(string name)
    {
        var all = All(name);
        if (all.Count > 1) throw new ArgumentException($"{name} may be given only once.");
        return all.Count == 1 ? all[0] : null;
    }

    public bool Has(string flag) => _flags.Contains(flag);

    public string SinglePositional(string what) =>
        Positional.Count == 1 ? Positional[0] : throw new ArgumentException($"Expected exactly one {what}.");
}
