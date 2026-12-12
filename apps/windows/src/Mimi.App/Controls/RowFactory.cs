using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mimi.App.Controls;

/// <summary>
/// Makes the row for one item of an <see cref="ItemsRepeater"/> in code. The repeater only asks for the rows that
/// are on screen, so a list of hundreds (every tool of the core) costs a screenful, not hundreds of controls.
/// </summary>
public sealed class RowFactory : IElementFactory
{
    private readonly Func<object, UIElement> make;

    public RowFactory(Func<object, UIElement> make) => this.make = make;

    public UIElement GetElement(ElementFactoryGetArgs args) => make(args.Data);

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
    }
}
