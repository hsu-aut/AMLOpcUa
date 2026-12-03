using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace PluginTests;

/// <summary>Industry round P2b: a structure is shown field by field, and writing one says plainly that it cannot be.</summary>
public class StructureTextTests
{
    [Fact]
    public void Writing_a_structure_says_to_write_its_fields()
    {
        var ex = Assert.Throws<ValueEntryException>(() => ValueEntry.Parse("ExtensionObject", -1, "{}"));
        var german = L.German;
        try
        {
            L.German = false;
            Assert.Equal("A structure cannot be written as a whole: write its fields one by one, where the server has them as variables of their own.",
                ValueTexts.Describe(ex));
            L.German = true;
            Assert.Equal("Eine Struktur lässt sich nicht als Ganzes schreiben: schreib ihre Felder einzeln, wo der Server sie als eigene Variablen hat.",
                ValueTexts.Describe(ex));
        }
        finally { L.German = german; }
    }
}
