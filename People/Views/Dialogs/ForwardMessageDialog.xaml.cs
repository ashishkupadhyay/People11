using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.Core.Models;

namespace People.Views.Dialogs;

/// <summary>
/// Forward picker. B3 (UI/UX audit 2026-12-15, UX-CHAT-42): nothing is selected when it opens, so
/// Enter can't forward to whichever chat is first, and Forward is enabled only once a chat is
/// chosen. A double-click no longer forwards. Choosing up to 5 chats is plan-09 work.
/// </summary>
public sealed partial class ForwardMessageDialog : ContentDialog
{
    private readonly IReadOnlyList<Chat> _allChats;
    private Chat? _selected;
    private bool _refilling;

    public ObservableCollection<Chat> FilteredChats { get; }
    public double DialogWidth { get; }
    public Chat? SelectedChat => _selected;

    public ForwardMessageDialog(IReadOnlyList<Chat> targetChats, double dialogWidth)
    {
        _allChats = targetChats;
        FilteredChats = new ObservableCollection<Chat>(targetChats);
        DialogWidth = dialogWidth;
        InitializeComponent();

        EmptyText.Visibility = FilteredChats.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        IsPrimaryButtonEnabled = false;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var query = sender.Text?.Trim() ?? string.Empty;
        IEnumerable<Chat> matches = string.IsNullOrEmpty(query)
            ? _allChats
            : _allChats.Where(c => c.Title != null && c.Title.Contains(query, StringComparison.OrdinalIgnoreCase));

        // Refilling the list clears the ListView's selection: the chosen chat is selected again if
        // the search still shows it. If it doesn't, nothing is chosen, so Forward never sends to a
        // chat the user can't see.
        _refilling = true;
        try
        {
            FilteredChats.Clear();
            foreach (var match in matches)
            {
                FilteredChats.Add(match);
            }
            if (_selected != null && !FilteredChats.Contains(_selected)) _selected = null;
            ChatsListView.SelectedItem = _selected;
        }
        finally
        {
            _refilling = false;
        }

        EmptyText.Visibility = FilteredChats.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        IsPrimaryButtonEnabled = _selected != null;
    }

    private void ChatsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refilling) return;
        _selected = ChatsListView.SelectedItem as Chat;
        IsPrimaryButtonEnabled = _selected != null;
    }
}