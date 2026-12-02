// Following changed bindings without walking the document every two seconds (industry round P3).
// Keeping values live, checking bindings and watching limits each looked every two seconds whether
// the document's bindings had changed, by reading every element of it on the UI thread: with 5000
// bindings that was most of the editor's time. The document's XML says when it changes; a change
// that only writes a value (what live values do several times a second) is no change of bindings.
// A follower looks again only when something else changed since it looked last.

using System.Xml.Linq;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>Counts the changes of the document that may change what is bound; another document counts too.</summary>
    private long _bindingChanges;

    /// <summary>What the followers of live values and of the binding check saw last; -1 looks at once.</summary>
    private long _liveSeen = -1, _checkSeen = -1;

    /// <summary>For tests: how often following read the document's bindings to compare.</summary>
    internal int BindingLooks { get; private set; }

    /// <summary>Called for every change of the watched XML (and with null for another document).</summary>
    private void NoteBindingChange(XObject? changed)
    {
        if (changed == null || ChangesBound(changed)) _bindingChanges++;
    }

    /// <summary>
    /// Whether a change of the document's XML may change a binding: anything but the text of an
    /// attribute's Value (a value written), its Unit or its data type, unless that Value belongs to a
    /// binding itself (a NodeId or an aml-opcua-variable and what is below them).
    /// </summary>
    internal static bool ChangesBound(XObject changed)
    {
        // Text replaced comes as the old text removed, without its parent by then, and the new text added under it.
        if (changed is XText { Parent: null }) return false;
        if (changed is XAttribute { Name.LocalName: "Unit" or "AttributeDataType" } a && a.Parent?.Name.LocalName == "Attribute") return false;
        var value = changed as XElement ?? changed.Parent;
        if (value?.Name.LocalName != "Value" || value.Parent?.Name.LocalName != "Attribute") return true;
        for (var e = value.Parent; e != null && e.Name.LocalName == "Attribute"; e = e.Parent)
            if ((string?)e.Attribute("Name") is "NodeId" or OpcUaAml.Addressing.LegacyOpcUaVariable.SubAttribute) return true;
        return false;
    }

    /// <summary>Whether the bindings may have changed since <paramref name="seen"/>; the count now to remember when the look succeeded.</summary>
    private bool BindingsMayHaveChanged(long seen, out long now)
    {
        now = _bindingChanges;
        if (now == seen) return false;
        BindingLooks++;
        return true;
    }
}
