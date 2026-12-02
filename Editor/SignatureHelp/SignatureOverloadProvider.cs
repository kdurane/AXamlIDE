using System;
using System.Collections.Generic;
using System.ComponentModel;
using AvaloniaEdit.CodeCompletion;
using AXamlIDE.Models;

namespace AXamlIDE.Editor.SignatureHelp;

public sealed class SignatureOverloadProvider : IOverloadProvider
{
    private readonly IReadOnlyList<SignatureInsightItem> _items;
    private readonly Func<SignatureInsightItem, object>? _createHeader;
    private readonly Dictionary<int, object> _headers = [];
    private int _selectedIndex;

    /// <param name="createHeader">Makes the header shown for an item (coloured text); null shows the plain label.
    /// Called once per item: a control can only be shown in one place.</param>
    public SignatureOverloadProvider(
        IReadOnlyList<SignatureInsightItem> items,
        int selectedIndex = 0,
        Func<SignatureInsightItem, object>? createHeader = null)
    {
        _items = items;
        _createHeader = createHeader;
        SelectedIndex = selectedIndex;
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var index = Math.Clamp(value, 0, Count - 1);
            if (_selectedIndex == index)
                return;

            _selectedIndex = index;
            OnPropertyChanged(nameof(SelectedIndex));
            OnPropertyChanged(nameof(CurrentHeader));
            OnPropertyChanged(nameof(CurrentContent));
            OnPropertyChanged(nameof(CurrentIndexText));
        }
    }

    public int Count => _items.Count;

    public string CurrentIndexText =>
        $"{SelectedIndex + 1} of {Count}";

    public object CurrentHeader
    {
        get
        {
            if (_createHeader is null)
                return _items[SelectedIndex].Header;
            if (!_headers.TryGetValue(SelectedIndex, out var header))
                _headers[SelectedIndex] = header = _createHeader(_items[SelectedIndex]);
            return header;
        }
    }

    public object CurrentContent =>
        _items[SelectedIndex].Content;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(
        [System.Runtime.CompilerServices.CallerMemberName]
              string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this, new PropertyChangedEventArgs(propertyName));
    }
}
