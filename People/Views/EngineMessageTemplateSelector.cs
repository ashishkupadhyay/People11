using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// Picks the small template of an open chat's item (plan-09 C2): a date, the unread line, a notice,
/// or a bubble of the user's or someone else's. A template per kind keeps each one light and lets
/// the list recycle containers of one kind (PERF-LIST-04, PERF-LIST-05).
/// </summary>
public sealed partial class EngineMessageTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Date { get; set; }
    public DataTemplate? Unread { get; set; }
    public DataTemplate? Notice { get; set; }
    public DataTemplate? Encryption { get; set; }
    public DataTemplate? Timer { get; set; }
    public DataTemplate? Mine { get; set; }
    public DataTemplate? Theirs { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => (item as MessageItemViewModel)?.Template switch
    {
        "Date" => Date,
        "Unread" => Unread,
        "Notice" => Notice,
        "Encryption" => Encryption,
        "Timer" => Timer,
        "Mine" => Mine,
        _ => Theirs,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
