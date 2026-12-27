using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace People.Controls;

/// <summary>
/// The full reaction panel (plan-09 D2b, rebuilt after the D2b test: it crashed when measured closed,
/// took about 2.4 s to open and up to 2.3 s to change category). Every category is in one virtualising
/// grid with its name above it, and a tab jumps to its category; only the rows in view have cells, and
/// the cells are a GridView's own (keyboard, Narrator), each one TextBlock. The data is made once, off
/// the UI thread (<see cref="EmojiCatalog"/>). The size is fixed (<see cref="Size"/>), so the view places
/// the panel without measuring it. Measured in a test window: category switch 50 ms, open 0.3 to 0.4 s,
/// most of it Windows drawing the colour emoji (PERF-MEM-04).
/// </summary>
public sealed partial class EmojiReactionPicker : UserControl
{
    /// <summary>The panel's size, fixed, so that it can be placed before it shows.</summary>
    public static Size Size { get; } = new(340, 420);

    public event EventHandler<string>? EmojiSelected;
    public event EventHandler? BackRequested;

    private EmojiCatalog? _catalog;
    private CollectionViewSource? _groups;
    private ScrollViewer? _scroller;
    private ItemsWrapGrid? _panel;
    private bool _isUpdatingSelection;
    private bool _searching;
    /// <summary>A tab was clicked: the grid scrolls there, and the tabs don't follow until it has.</summary>
    private EmojiGroup? _jumpingTo;

    public EmojiReactionPicker()
    {
        InitializeComponent();
        _ = EmojiCatalog.LoadAsync();
        EmojiGrid.Loaded += (_, _) => FindScroller();
    }

    public void ApplySurfaceBrushes(Brush? background, Brush? border)
    {
        if (background != null) ContainerBorder.Background = background;
        else ContainerBorder.ClearValue(Border.BackgroundProperty);
        if (border != null) ContainerBorder.BorderBrush = border;
        else ContainerBorder.ClearValue(Border.BorderBrushProperty);
    }

    /// <summary>
    /// Before it opens: the first category at the top, no search. The grid keeps its cells between opens
    /// (measured: letting them go saved no memory, as Windows keeps the emoji it drew, and made every
    /// open refill). The data waits only on the very first open.
    /// </summary>
    public async void Reset()
    {
        _catalog ??= await EmojiCatalog.LoadAsync();
        if (CategorySelectorBar.Items.Count == 0) BuildCategoryTabs(_catalog.Groups);
        _groups ??= new CollectionViewSource { IsSourceGrouped = true, ItemsPath = new PropertyPath(nameof(EmojiGroup.Items)), Source = _catalog.Groups };
        _jumpingTo = null;
        if (SearchBox.Text.Length > 0) SearchBox.Text = string.Empty;
        ShowCategories();
        SelectTab(_catalog.Groups[0]);
        _scroller?.ChangeView(null, 0, null, true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SearchBox.Focus(FocusState.Programmatic));
    }

    private void ShowCategories()
    {
        _searching = false;
        CategoryScrollViewer.Visibility = Visibility.Visible;
        EmptySearchText.Visibility = Visibility.Collapsed;
        if (!ReferenceEquals(EmojiGrid.ItemsSource, _groups?.View)) EmojiGrid.ItemsSource = _groups?.View;
    }

    private void BuildCategoryTabs(IReadOnlyList<EmojiGroup> groups)
    {
        _isUpdatingSelection = true;
        try
        {
            var emojiFont = new FontFamily("Segoe UI Emoji");
            foreach (var group in groups)
            {
                var item = new SelectorBarItem
                {
                    Icon = new FontIcon { Glyph = group.Icon, FontFamily = emojiFont, FontSize = 15 },
                    Tag = group,
                    MinWidth = 34,
                    Padding = new Thickness(6, 4, 6, 4),
                };
                ToolTipService.SetToolTip(item, group.Name);
                AutomationProperties.SetName(item, group.Name);
                CategorySelectorBar.Items.Add(item);
            }
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private void SelectTab(EmojiGroup group)
    {
        if (ReferenceEquals((CategorySelectorBar.SelectedItem as SelectorBarItem)?.Tag, group)) return;
        _isUpdatingSelection = true;
        try
        {
            CategorySelectorBar.SelectedItem = CategorySelectorBar.Items.FirstOrDefault(item => ReferenceEquals(item.Tag, group));
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    /// <summary>A tab: the grid scrolls to its category's name.</summary>
    private void CategorySelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isUpdatingSelection || sender.SelectedItem?.Tag is not EmojiGroup group) return;
        if (_searching) SearchBox.Text = string.Empty;
        JumpTo(group);
    }

    private void JumpTo(EmojiGroup group)
    {
        if (group.Items.Count == 0) return;
        _jumpingTo = group;
        // Leading puts the first emoji at the top; the name above it is brought in once its header exists.
        EmojiGrid.ScrollIntoView(group.Items[0], ScrollIntoViewAlignment.Leading);
        EmojiGrid.UpdateLayout();
        if (_scroller is { } scroller && EmojiGrid.ContainerFromItem(group.Items[0]) is GridViewItem cell
            && EmojiGrid.GroupHeaderContainerFromItemContainer(cell) is FrameworkElement header)
        {
            var top = header.TransformToVisual(scroller).TransformPoint(new Point(0, 0)).Y;
            scroller.ChangeView(null, Math.Max(0, scroller.VerticalOffset + top), null, true);
        }
    }

    private void FindScroller()
    {
        if (_scroller is not null) return;
        _scroller = Descendant<ScrollViewer>(EmojiGrid);
        if (_scroller is not null) _scroller.ViewChanged += OnGridScrolled;
    }

    /// <summary>The tabs follow the scrolling: the category of the first row in view is selected.</summary>
    private void OnGridScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_searching || _catalog is null) return;
        if (_jumpingTo is { } target)
        {
            if (e.IsIntermediate) return;
            _jumpingTo = null;
            SelectTab(target);
            return;
        }
        _panel ??= EmojiGrid.ItemsPanelRoot as ItemsWrapGrid;
        if (_panel is null || _panel.FirstVisibleIndex < 0) return;
        if (EmojiGrid.Items.ElementAtOrDefault(_panel.FirstVisibleIndex) is not EmojiItem first) return;
        var group = _catalog.Groups.FirstOrDefault(g => g.Name == first.Category);
        if (group is not null) SelectTab(group);
    }

    private void EmojiGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not EmojiItem item) return;
        if (args.ItemContainer.ContentTemplateRoot is TextBlock text) text.Text = item.Emoji;
        AutomationProperties.SetName(args.ItemContainer, item.Name);
        args.Handled = true;
    }

    private void EmojiGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is EmojiItem item) EmojiSelected?.Invoke(this, item.Emoji);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The search runs as the user types: the whole catalogue in well under a millisecond.</summary>
    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_catalog is null || _groups is null) return;
        var query = sender.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            if (_searching) ShowCategories();
            return;
        }
        _searching = true;
        CategoryScrollViewer.Visibility = Visibility.Collapsed;
        var found = _catalog.Search(query);
        EmojiGrid.ItemsSource = found;
        EmptySearchText.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }
}
