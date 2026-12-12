using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>
/// Catalog words in XAML: <c>tr:Tr.Text="chat.send"</c> (also Content, Header, Placeholder, Tip and Name, the
/// automation name). The value is a key, never words. It follows a change of language while the element is on
/// screen, or the next time it is shown — except where code has since put other words there.
/// </summary>
public static class Tr
{
    private enum Slot { Text, Content, Header, Placeholder, Tip, Name, OnContent, OffContent }

    public static readonly DependencyProperty TextProperty = Register(Slot.Text);
    public static readonly DependencyProperty ContentProperty = Register(Slot.Content);
    public static readonly DependencyProperty HeaderProperty = Register(Slot.Header);
    public static readonly DependencyProperty PlaceholderProperty = Register(Slot.Placeholder);
    public static readonly DependencyProperty TipProperty = Register(Slot.Tip);
    public static readonly DependencyProperty NameProperty = Register(Slot.Name);
    public static readonly DependencyProperty OnContentProperty = Register(Slot.OnContent);
    public static readonly DependencyProperty OffContentProperty = Register(Slot.OffContent);

    private static readonly DependencyProperty WordsProperty =
        DependencyProperty.RegisterAttached("Words", typeof(object), typeof(Tr), new PropertyMetadata(null));

    public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string key) => element.SetValue(TextProperty, key);
    public static string GetContent(DependencyObject element) => (string)element.GetValue(ContentProperty);
    public static void SetContent(DependencyObject element, string key) => element.SetValue(ContentProperty, key);
    public static string GetHeader(DependencyObject element) => (string)element.GetValue(HeaderProperty);
    public static void SetHeader(DependencyObject element, string key) => element.SetValue(HeaderProperty, key);
    public static string GetPlaceholder(DependencyObject element) => (string)element.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject element, string key) => element.SetValue(PlaceholderProperty, key);
    public static string GetTip(DependencyObject element) => (string)element.GetValue(TipProperty);
    public static void SetTip(DependencyObject element, string key) => element.SetValue(TipProperty, key);
    public static string GetName(DependencyObject element) => (string)element.GetValue(NameProperty);
    public static void SetName(DependencyObject element, string key) => element.SetValue(NameProperty, key);
    public static string GetOnContent(DependencyObject element) => (string)element.GetValue(OnContentProperty);
    public static void SetOnContent(DependencyObject element, string key) => element.SetValue(OnContentProperty, key);
    public static string GetOffContent(DependencyObject element) => (string)element.GetValue(OffContentProperty);
    public static void SetOffContent(DependencyObject element, string key) => element.SetValue(OffContentProperty, key);

    private static DependencyProperty Register(Slot slot) =>
        DependencyProperty.RegisterAttached(slot.ToString(), typeof(string), typeof(Tr),
            new PropertyMetadata(null, (element, change) => Attach((FrameworkElement)element, slot, (string)change.NewValue)));

    /// <summary>What one element says from the catalog, and what was last written there.</summary>
    private sealed class Words
    {
        public Dictionary<Slot, (string Key, string Written)> Slots { get; } = [];
    }

    private static void Attach(FrameworkElement element, Slot slot, string key)
    {
        if (element.GetValue(WordsProperty) is not Words words)
        {
            words = new Words();
            element.SetValue(WordsProperty, words);
            Follow(element, words);
        }
        var text = Loc.T(key);
        Write(element, slot, text);
        words.Slots[slot] = (key, text);
    }

    // Listening only while loaded: Loc.Changed outlives the elements, and list rows come and go.
    private static void Follow(FrameworkElement element, Words words)
    {
        var listening = false;
        void Changed() => element.DispatcherQueue.TryEnqueue(() => Refresh(element, words));
        element.Loaded += (_, _) =>
        {
            if (!listening) Loc.Changed += Changed;
            listening = true;
            Refresh(element, words);
        };
        element.Unloaded += (_, _) =>
        {
            if (listening) Loc.Changed -= Changed;
            listening = false;
        };
    }

    private static void Refresh(FrameworkElement element, Words words)
    {
        foreach (var (slot, (key, written)) in words.Slots.ToList())
        {
            if (Read(element, slot) != written) continue; // the code has put other words there since
            var text = Loc.T(key);
            if (text == written) continue;
            Write(element, slot, text);
            words.Slots[slot] = (key, text);
        }
    }

    private static string? Read(FrameworkElement element, Slot slot) => slot switch
    {
        Slot.Text => element switch { TextBlock block => block.Text, MenuFlyoutItem item => item.Text, _ => null },
        Slot.Content => (element as ContentControl)?.Content as string,
        Slot.Header => element switch { ToggleSwitch toggle => toggle.Header as string, ComboBox box => box.Header as string, TextBox field => field.Header as string, _ => null },
        Slot.Placeholder => element switch { TextBox field => field.PlaceholderText, PasswordBox secret => secret.PlaceholderText, ComboBox box => box.PlaceholderText, _ => null },
        Slot.OnContent => (element as ToggleSwitch)?.OnContent as string,
        Slot.OffContent => (element as ToggleSwitch)?.OffContent as string,
        Slot.Tip => HelpTip.WordsOf(element),
        _ => AutomationProperties.GetName(element),
    };

    private static void Write(FrameworkElement element, Slot slot, string text)
    {
        switch (slot, element)
        {
            case (Slot.Text, TextBlock block): block.Text = text; break;
            case (Slot.Text, MenuFlyoutItem item): item.Text = text; break;
            case (Slot.Content, ContentControl control): control.Content = text; break;
            case (Slot.Header, ToggleSwitch toggle): toggle.Header = text; break;
            case (Slot.Header, ComboBox box): box.Header = text; break;
            case (Slot.Header, TextBox field): field.Header = text; break;
            case (Slot.Placeholder, TextBox field): field.PlaceholderText = text; break;
            case (Slot.Placeholder, PasswordBox secret): secret.PlaceholderText = text; break;
            case (Slot.Placeholder, ComboBox box): box.PlaceholderText = text; break;
            case (Slot.OnContent, ToggleSwitch toggle): toggle.OnContent = text; break;
            case (Slot.OffContent, ToggleSwitch toggle): toggle.OffContent = text; break;
            case (Slot.Tip, _): HelpTip.Set(element, text); break; // the app's custom tooltip (Controls/HelpTip.cs)
            case (Slot.Name, _): AutomationProperties.SetName(element, text); break;
            default: throw new InvalidOperationException($"Tr.{slot} does not fit a {element.GetType().Name}");
        }
    }
}
