// What the "?" buttons say: a few sentences per part of the plugin, the terms
// they use, the lesson of the tutorial that walks through it and the section
// of the manual that tells the rest. For people who know OPC UA and the plugin
// and are unsure about one thing; the tutorial is for those who start. The
// glossary explains OPC UA terms to AutomationML engineers and AutomationML
// terms to OPC UA developers.

using Aml.Editor.Plugin.OpcUa.Localization;

namespace Aml.Editor.Plugin.OpcUa.Guide;

/// <param name="Manual">The section of the user manual, as the anchor GitHub gives its heading.</param>
/// <param name="AlsoLesson">A second lesson the topic offers, after <paramref name="Lesson"/>.</param>
internal sealed record HelpTopic(string Title, string Text, string[] Terms, string? Lesson = null, string? Manual = null, string? AlsoLesson = null);

internal static class HelpTopics
{
    public static readonly IReadOnlyDictionary<string, HelpTopic> All = new Dictionary<string, HelpTopic>
    {
        ["namespaces"] = new(
            L.T("Namespaces in this document"),
            L.T("Each OPC UA model imported into the document, with its version and publication date. An import turns a NodeSet into AutomationML libraries by Annex A: attribute types (ATL_), interface classes (ICL_), role classes (RCL_) and system unit classes (SUC_) per namespace, together with the models it requires. Select a namespace to see what it brings, what it builds on and which elements use its types; Documentation… writes all of it as one HTML page with diagrams."),
            new[] { "NodeSet", "Namespace", "Annex A", "Companion specification", "SystemUnitClass", "RoleClass", "InterfaceClass", "AttributeType" },
            "models", "bringing-opc-ua-models-into-a-document"),
        ["namespaces.commands"] = new(
            L.T("Import, export and more"),
            L.T("Import NodeSet, Companion specs (the OPC Foundation's published NodeSets, no account) and Cloud Library bring models in; a second import of a namespace updates it, an older version never replaces a newer one. Export writes the document as a NodeSet by the AML-UA-XSLT rules, or one imported model back as the nodes it was. New instance creates an instance of a UA type; Check compares instances with their types; Link VDI 3682 ties process elements to OPC UA objects and methods. Ctrl+Z in the editor does not undo the plugin's changes; save before. UAFX Descriptor saves the document as a signed Descriptor for OPC UA FX offline engineering (OPC 10000-83), or checks one you received. Companion specs, Cloud Library, the UAFX Descriptor commands and Link VDI 3682 are behind More."),
            new[] { "Annex A", "AML-UA-XSLT", "Cloud Library", "VDI 3682", "CAEX", "InstanceHierarchy" },
            "models", "the-tabs"),
        ["check"] = new(
            L.T("Check"),
            L.T("Compares each instance in the instance hierarchies with its UA type: every Mandatory child present, every MandatoryPlaceholder filled, types known and not abstract, reference links only between the interfaces Annex A allows. Double click or Enter selects the element of a finding. Add missing Mandatory children brings instances up to date after a newer version of their types was imported; it shows what it adds first. A UAFX Descriptor checked from the Namespaces tab lists its findings here too; Trust signer trusts its signer once you compared the fingerprint with the sender."),
            new[] { "ModellingRule", "Placeholder", "Abstract type", "InstanceHierarchy", "ExternalInterface", "InternalLink" },
            "instances", "checking-instances"),
        ["server.connection"] = new(
            L.T("Connecting"),
            L.T("The endpoint URL of a running server, such as opc.tcp://host:4840. With Secure ticked only secured endpoints are taken, the most secure the server offers: signed, and encrypted where offered. A server certificate this computer does not know is shown with its fingerprint before you trust it; trusted, exactly that one is kept. User and password are only sent over a secured connection; empty means anonymous. No server at hand? Practice plant starts the MPS 500 learning factory on this computer, with simulated values."),
            new[] { "Server", "Client", "Endpoint", "Security mode", "Security policy", "Certificate" },
            "plant", "connect"),
        ["server.commands"] = new(
            L.T("What to do with the server"),
            L.T("Types of the server imports the types of one of its namespaces. Take into document creates elements for the checked nodes, with their NodeIds, UA types and values; Count nodes says how many first. Bind to element gives an element of yours a node's address; Bind model does it for every value of a model of yours at once. Read values into document reads the values of the bound elements once, Write model values to the plant writes theirs into the plant after a table that compares both, Keep document values live writes every change into them, Watch only shows values in the list below. Write value and Call method act on the running server, after asking. Count nodes, Check server, Check security, Bind model, Read values into document, Write model values to the plant, Save values, Write value and Call method are behind More."),
            new[] { "Node", "Variable", "NodeId", "Binding", "Subscription", "Address space", "InternalElement", "Attribute" },
            "plant", "working-with-a-running-server", AlsoLesson: "bind"),
        ["server.take"] = new(
            L.T("What to take"),
            L.T("Check nodes in the address space; right click for how much below each: the node only, with its children, or everything below. Depth limits the levels of 'everything below', at most limits the number of nodes, nodes into names the InstanceHierarchy. The filters leave out properties, variables or other namespaces. Instances of a type checks every instance of a type below a node. What was taken keeps its selection; Load kept selection brings it back."),
            new[] { "Node", "BrowseName", "Address space", "Property", "View", "InstanceHierarchy" },
            "plant", "take-nodes-into-the-document"),
        ["server.serve"] = new(
            L.T("This document as a server"),
            L.T("Serves the document's instance hierarchies as an OPC UA server, to try clients before the plant exists. Values follow the document; added elements need a restart. With 'simulate values' numbers swing around the document's values and booleans toggle, as in a running plant. Only this computer can connect, unless 'to the network' is ticked: then other computers may, over secured connections and only with a certificate you trusted under Clients…. Copy without server addresses saves a copy of the document without where its servers are reached (endpoints, server URIs, the ServerInstanceUri of every NodeId), to pass it on; the log names every place a host name still appears."),
            new[] { "Endpoint", "Certificate", "InstanceHierarchy" },
            "server", "serving-the-document-as-an-opc-ua-server"),
        ["diagram"] = new(
            L.T("Diagram"),
            L.T("A UA type or instance in the notation of OPC 10000-3. Shapes: rectangle Object, rounded rectangle Variable, ellipse Method; types are shaded. Lines: one stroke HasComponent, two strokes HasProperty, two filled heads HasTypeDefinition, two hollow heads HasSubtype, an open head other hierarchical references, a filled head the others. Letters give the ModellingRule: M Mandatory, O Optional, MP and OP placeholders, E ExposesItsArray."),
            new[] { "Object", "Variable", "Method", "ReferenceType", "ModellingRule", "Placeholder" },
            "models", "diagrams"),
        ["modeler"] = new(
            L.T("Modeler"),
            L.T("Edits NodeSets, not the document. Edit opens the NodeSet a namespace was imported from, New model starts an empty one, Open NodeSet file any other. The modeler's Apply to document imports the result like any NodeSet; its Save NodeSet writes the file. 'Modeler *' on the tab means changes neither applied nor saved; the plugin asks before it drops them."),
            new[] { "NodeSet", "Namespace", "ModellingRule" },
            "modeler", "the-modeler-tab"),
    };

    /// <summary>Term (as topics name it) to the name shown and its explanation.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, string Text)> Glossary = new Dictionary<string, (string Name, string Text)>
    {
        ["NodeSet"] = (L.T("NodeSet"), L.T("An OPC UA information model as an XML file (UANodeSet): its types, instances and the models it requires.")),
        ["Namespace"] = (L.T("Namespace"), L.T("The URI that owns a set of nodes, such as http://opcfoundation.org/UA/DI/ for Device Integration. Every model has one, and every NodeId names it.")),
        ["Companion specification"] = (L.T("Companion specification"), L.T("An information model for a domain, published by the OPC Foundation with a partner organisation: DI, Machinery, Robotics and many more.")),
        ["Annex A"] = (L.T("Annex A"), L.T("OPC 10000-83 Annex A: how an OPC UA model becomes AutomationML libraries. The plugin imports by it, with Opc2Aml, the OPC Foundation's implementation.")),
        ["AML-UA-XSLT"] = (L.T("AML-UA-XSLT"), L.T("The rules of the joint AutomationML and OPC Foundation working group for the other direction, from AML to OPC UA; the successor of OPC 30040. Export uses them.")),
        ["Cloud Library"] = (L.T("Cloud Library"), L.T("The OPC Foundation's online catalogue of information models (uacloudlibrary.opcfoundation.org). Searching it needs an account or an API key.")),
        ["VDI 3682"] = (L.T("VDI 3682"), L.T("Formalised process description: products, energy and information, process operators and technical resources. Link VDI 3682 ties them to OPC UA objects and methods.")),
        ["ModellingRule"] = (L.T("ModellingRule"), L.T("Says whether a child declared by a type appears in each instance: Mandatory always, Optional when chosen, placeholders as often as you name children for them.")),
        ["Placeholder"] = (L.T("Placeholder"), L.T("A child declaration in angle brackets, such as <DeviceName>: it stands for any number of children of its type. A MandatoryPlaceholder needs at least one.")),
        ["Abstract type"] = (L.T("Abstract type"), L.T("A type meant only to be derived from. OPC UA creates no instances of it; pick a concrete subtype.")),
        ["Server"] = (L.T("Server"), L.T("A program that offers nodes to clients, such as a PLC or a gateway. It is known by its ApplicationUri, which the plugin keeps as ServerUri and ServerInstanceUri.")),
        ["Client"] = (L.T("Client"), L.T("A program that connects to a server to browse its nodes, read them and subscribe to them, such as UaExpert. On the Server tab the plugin is a client.")),
        ["Endpoint"] = (L.T("Endpoint"), L.T("Where and how a server is reached: URL, security mode and security policy. A server usually offers several.")),
        ["Security mode"] = (L.T("Security mode"), L.T("None sends everything plainly, Sign protects against tampering, SignAndEncrypt also keeps it secret; the security policy names the algorithms for it. Secure in the plugin takes only Sign and SignAndEncrypt.")),
        ["Security policy"] = (L.T("Security policy"), L.T("The algorithms an endpoint signs and encrypts with, such as Basic256Sha256; newer ones are stronger. With the security mode it says how an endpoint is secured.")),
        ["Certificate"] = (L.T("Certificate"), L.T("The identity of a server or client. Trusting a server's certificate says: this is the server I mean. The plugin keeps exactly the one you trusted.")),
        ["Node"] = (L.T("Node"), L.T("Everything a server offers is a node: an object, a variable, a method, a type. Each has a NodeId and is joined to other nodes by references. In the document a node becomes an element or a class.")),
        ["Object"] = (L.T("Object"), L.T("A node that stands for a thing: a device, a module, a folder. It holds variables, methods and other objects. Annex A makes it an InternalElement.")),
        ["Variable"] = (L.T("Variable"), L.T("A node that holds a value with a data type, such as a speed or a counter. Annex A makes it an InternalElement of its own, with the value in its attribute Value; Bind to element… binds such an element.")),
        ["Method"] = (L.T("Method"), L.T("A function of an object that a client can call, with input and output arguments. Annex A makes it an InternalElement of the class UaMethodNodeClass. The plugin does not call methods.")),
        ["NodeId"] = (L.T("NodeId"), L.T("The address of a node on a server: its namespace and an identifier (a number, a string, a GUID or bytes). In the document the attribute NodeId (Annex A) holds it.")),
        ["BrowseName"] = (L.T("BrowseName"), L.T("A node's name together with the namespace that defines it. In the document the element's name holds the name, and the attribute BrowseName the namespace.")),
        ["Binding"] = (L.T("Binding"), L.T("An element of the document that points at a node of a server: its NodeId attribute holds the node's address (Annex A), and for a variable its Value attribute holds the value. Take into document makes such elements; Bind to element…, or dragging an element of yours onto a node, makes it one. Read values into document and Keep document values live fill in their values. Lesson 4 of the tutorial shows it.")),
        ["Subscription"] = (L.T("Subscription"), L.T("A request to a server to report changes of values instead of being asked again and again. Keep document values live and Watch use one; Read values into document reads once.")),
        ["Address space"] = (L.T("Address space"), L.T("All nodes a server offers, reached from its Objects folder along references.")),
        ["ReferenceType"] = (L.T("ReferenceType"), L.T("The kind of link between two nodes, such as HasComponent, HasProperty, Organizes or HasTypeDefinition.")),
        ["Property"] = (L.T("Property"), L.T("A small variable that describes its parent, held by HasProperty: engineering units, a range, a serial number.")),
        ["View"] = (L.T("View"), L.T("A part of the address space a server defines for a purpose, browsed on its own.")),
        ["CAEX"] = (L.T("CAEX"), L.T("The XML format of AutomationML (IEC 62424). A document holds instance hierarchies, which describe the plant, and libraries of classes: system units, roles, interfaces and attribute types.")),
        ["InstanceHierarchy"] = (L.T("InstanceHierarchy"), L.T("The top of a plant in an AutomationML document: a tree of InternalElements. New instances, nodes taken from a server and the document server all live in instance hierarchies. Nearest in OPC UA: a folder of objects below the Objects folder, as which the document server serves it.")),
        ["InternalElement"] = (L.T("InternalElement"), L.T("An element of the plant in an AutomationML document, with attributes and children. Annex A makes every object, variable and method an InternalElement; a variable keeps its value in the element's attribute Value. Nearest in OPC UA: a node.")),
        ["Attribute"] = (L.T("Attribute"), L.T("A named value of an element, with a data type. The NodeId, the Value and the ModellingRule of a node are attributes of its element; a UA variable itself is an element, not an attribute.")),
        ["SystemUnitClass"] = (L.T("SystemUnitClass"), L.T("A class in a library that InternalElements are made from. An import makes every ObjectType and VariableType a SystemUnitClass in the library SUC_ of its namespace; a method becomes an InternalElement inside the class that holds it. Nearest in OPC UA: a type.")),
        ["RoleClass"] = (L.T("RoleClass"), L.T("Says what an element is, apart from how it is built. An import makes every InterfaceType a RoleClass in the library RCL_ of its namespace, besides its SystemUnitClass.")),
        ["InterfaceClass"] = (L.T("InterfaceClass"), L.T("A kind of connection point between elements. An import makes every ReferenceType an InterfaceClass in the library ICL_ of its namespace, a pair for a reference that is not symmetric.")),
        ["AttributeType"] = (L.T("AttributeType"), L.T("A data type in a library. An import makes every DataType an AttributeType in the library ATL_ of its namespace.")),
        ["ExternalInterface"] = (L.T("ExternalInterface"), L.T("A connection point of an element, of an InterfaceClass. Two of them joined by an InternalLink stand for a reference between two nodes.")),
        ["InternalLink"] = (L.T("InternalLink"), L.T("Joins two ExternalInterfaces. Annex A writes a reference between the children of a type this way; Check makes sure only the pairs Annex A allows are joined. Nearest in OPC UA: a reference.")),
    };
}
