using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using People.Core.Engine;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views.Dialogs;

/// <summary>One of the forward picker's lists, with its heading.</summary>
public sealed partial class ForwardSection(string title, IEnumerable<ChatItemViewModel> chats) : List<ChatItemViewModel>(chats)
{
    public string Title { get; } = title;
}

/// <summary>
/// The forward picker of the new core (plan-09 D5c, UX-CHAT-42), laid out as the phone's (fix 5):
/// "Forward to…" with how many are chosen under it, "Frequently contacted" and then "Recent chats",
/// the chosen names above Send. Nothing is chosen when it opens; Send is enabled for 1 to
/// <see cref="Forwarding.MostChats"/> chats (one for a message forwarded many times); a check over
/// that is undone and the InfoBar says why, in the dialog. A search keeps what was chosen. Double-
/// clicking a chat only checks it. Choosing chats is the view's own work; the forward itself is the
/// view model's.
/// </summary>
public sealed partial class EngineForwardDialog : ContentDialog
{
    private readonly IReadOnlyList<ChatItemViewModel> _frequent;
    private readonly IReadOnlyList<ChatItemViewModel> _recent;
    private readonly int _most;
    private readonly List<ChatItemViewModel> _chosen = [];
    private readonly CollectionViewSource _sections = new() { IsSourceGrouped = true };
    private bool _refilling;

    /// <summary>The chats chosen, in the order they were checked.</summary>
    public IReadOnlyList<ChatItemViewModel> Chosen => _chosen;

    public EngineForwardDialog(ForwardTargets targets, int most)
    {
        (_frequent, _recent) = Forwarding.Sections(targets.Chats, targets.Frequent, chat => chat.Id);
        _most = most;
        InitializeComponent();
        TitleText.Text = AppStrings.Get(Forwarding.Title);
        AutomationProperties.SetName(this, TitleText.Text);
        PrimaryButtonText = AppStrings.Get(Forwarding.ForwardButton);
        CloseButtonText = AppStrings.Get(Forwarding.CancelButton);
        SearchBox.PlaceholderText = AppStrings.Get(Forwarding.Search);
        AutomationProperties.SetName(SearchBox, SearchBox.PlaceholderText);
        AutomationProperties.SetName(ChatsList, TitleText.Text);
        LimitBar.Message = AppStrings.Get(most == 1 ? Forwarding.OnlyOne : Forwarding.TooMany);
        EmptyText.Text = AppStrings.Get(Forwarding.NoMatch);
        Fill(string.Empty);
        Refresh();
        DialogWidth.Keep(this, Body);
    }

    /// <summary>Both lists with what matches <paramref name="query"/>; an empty one isn't shown.</summary>
    private void Fill(string query)
    {
        var sections = new List<ForwardSection>(2);
        void Add(string title, IEnumerable<ChatItemViewModel> chats)
        {
            var shown = chats.Where(chat => Forwarding.Matches(chat.Row, chat.Title, query)).ToList();
            if (shown.Count > 0) sections.Add(new ForwardSection(AppStrings.Get(title), shown));
        }
        Add(Forwarding.Frequent, _frequent);
        Add(Forwarding.Recent, _recent);
        _sections.Source = sections;
        ChatsList.ItemsSource = _sections.View;
        EmptyText.Visibility = sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Refilling clears the list's checks: those still shown are checked again.
        foreach (var chat in _chosen.Where(chat => sections.Any(section => section.Contains(chat)))) ChatsList.SelectedItems.Add(chat);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _refilling = true;
        try
        {
            Fill(sender.Text ?? string.Empty);
        }
        finally
        {
            _refilling = false;
        }
        Refresh();
    }

    private void ChatsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refilling) return;
        foreach (var chat in e.RemovedItems.OfType<ChatItemViewModel>()) _chosen.Remove(chat);
        var over = false;
        foreach (var chat in e.AddedItems.OfType<ChatItemViewModel>())
        {
            if (_chosen.Contains(chat)) continue;
            if (_chosen.Count < _most)
            {
                _chosen.Add(chat);
                continue;
            }
            over = true;
            _refilling = true;
            try
            {
                ChatsList.SelectedItems.Remove(chat);
            }
            finally
            {
                _refilling = false;
            }
        }
        LimitBar.IsOpen = over;
        Refresh();
    }

    private void ChatsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ChatItemViewModel chat) chat.Shown();
    }

    private void Refresh()
    {
        IsPrimaryButtonEnabled = _chosen.Count is > 0 && _chosen.Count <= _most;
        ChosenText.Text = string.Join(", ", _chosen.Select(chat => chat.Title));
        CountText.Text = string.Format(CultureInfo.CurrentCulture, AppStrings.Get(Forwarding.Selected), _chosen.Count);
        CountText.Visibility = _chosen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_chosen.Count < _most) LimitBar.IsOpen = false;
    }
}
