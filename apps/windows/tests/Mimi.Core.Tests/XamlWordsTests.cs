using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace Mimi.Core.Tests;

/// <summary>
/// <c>Controls/Tr.cs</c> throws when an attribute does not fit its element, and only once the app starts: the
/// build does not see it. This checks every use against what Tr can write.
/// </summary>
public sealed class XamlWordsTests
{
    /// <summary>The elements each attribute can write to; null = any element.</summary>
    private static readonly Dictionary<string, string[]?> Fits = new()
    {
        ["Text"] = ["TextBlock", "MenuFlyoutItem", "ToggleMenuFlyoutItem"],
        ["Content"] = ["Button", "ToggleButton", "DropDownButton", "HyperlinkButton", "CheckBox", "RadioButton", "ComboBoxItem"],
        ["Header"] = ["ToggleSwitch", "ComboBox", "TextBox"],
        ["Placeholder"] = ["TextBox", "PasswordBox", "ComboBox"],
        ["Tip"] = null,
        ["Name"] = null,
        ["OnContent"] = ["ToggleSwitch"],
        ["OffContent"] = ["ToggleSwitch"],
    };

    private static string App([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Mimi.App"));

    [Fact]
    public void Every_catalog_attribute_in_xaml_fits_its_element()
    {
        XNamespace words = "using:Mimi.App.Controls";
        var uses = 0;
        var problems = new List<string>();
        foreach (var path in Directory.EnumerateFiles(App(), "*.xaml", SearchOption.AllDirectories))
        {
            if (path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            foreach (var element in XDocument.Load(path).Descendants())
            {
                foreach (var attribute in element.Attributes().Where(a => a.Name.Namespace == words && a.Name.LocalName.StartsWith("Tr.", StringComparison.Ordinal)))
                {
                    uses++;
                    var slot = attribute.Name.LocalName["Tr.".Length..];
                    if (!Fits.TryGetValue(slot, out var allowed) || (allowed is not null && !allowed.Contains(element.Name.LocalName)))
                    {
                        problems.Add($"{Path.GetFileName(path)}: tr:Tr.{slot} on {element.Name.LocalName}");
                    }
                }
            }
        }
        Assert.Empty(problems);
        Assert.True(uses >= 100, $"only {uses} uses found");
    }
}
