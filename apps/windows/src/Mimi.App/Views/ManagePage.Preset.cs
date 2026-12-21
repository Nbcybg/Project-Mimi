using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.Core.Hub;
using Mimi.Core;

namespace Mimi.App.Views;

/// <summary>
/// ฟอร์มแก้ preset ของกองโมเดล (app.js hubModels): preset ใหม่เห็นแค่ชื่อกับโมเดล — ค่าปรับละเอียด
/// (token ที่ตอบ ค่าลงโทษ ความคิดก่อนตอบ และ temperature / top_p / top_k เป็นสไลเดอร์พร้อมความหมาย)
/// อยู่หลัง Expander "ขั้นสูง" (งาน 6) ค่าที่บันทึกเหมือนเดิมทุกช่อง
/// </summary>
public sealed partial class ManagePage
{
    private FrameworkElement PresetExtras(JsonObject preset)
    {
        var body = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        // ช่องของ Catalog.Presets.Fields ที่ย้ายมารวมกับ temperature (ฟอร์มย่อยบน item เดิม แก้แล้วเก็บที่เดิม)
        body.Children.Add(new JsonForm(preset, Catalog.PresetAdvancedFields, lookups));
        body.Children.Add(Ui.Section(Loc.T("page.sampling")));
        body.Children.Add(Ui.Hint(Loc.T("page.temperature_top_p_top_k_empty")));
        body.Children.Add(Knob(preset, "temperature", "temperature", 0, 2, 0.05, 1, Loc.T("page.low_direct_high_creative"), "0.00"));
        body.Children.Add(Knob(preset, "topP", "top_p", 0, 1, 0.01, 1, Loc.T("page.picks_words_by_cumulative_probability"), "0.00"));
        body.Children.Add(Knob(preset, "topK", "top_k", 1, 1000, 1, 0, Loc.T("page.picks_from_the_k_closest_words"), "0"));
        var expander = new Expander
        {
            Header = Loc.T("page.advanced_temperature_top_p_top_k"),
            IsExpanded = false,
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(expander, "preset-extras");
        Motion.Accordion(expander);
        return expander;
    }

    private FrameworkElement Knob(JsonObject preset, string key, string label, double min, double max, double step, double fallback, string hint, string format)
    {
        var current = preset[key] is JsonValue value && value.TryGetValue<double>(out var number) ? number : fallback;
        var shown = new TextBlock
        {
            Text = preset[key] is null ? Loc.T("page.default") : current.ToString(format),
            FontSize = 11,
            Foreground = Brush("MimiMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = current };
        var resetting = false;
        var clear = new Button { Content = Loc.T("common.clear"), FontSize = 11, MinHeight = 0, Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(6, 0, 0, 0) };
        clear.Click += (_, _) =>
        {
            resetting = true;
            slider.Value = fallback;
            resetting = false;
            preset.Remove(key);
            shown.Text = Loc.T("page.default");
        };
        slider.ValueChanged += (_, args) =>
        {
            if (resetting) return;
            preset[key] = args.NewValue;
            shown.Text = args.NewValue.ToString(format);
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = label, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Brush("MimiInk2Brush"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(shown, 1);
        head.Children.Add(shown);
        Grid.SetColumn(clear, 2);
        head.Children.Add(clear);
        var box = new StackPanel { Spacing = 2 };
        box.Children.Add(head);
        box.Children.Add(slider);
        box.Children.Add(Ui.Hint(hint));
        return box;
    }
}
