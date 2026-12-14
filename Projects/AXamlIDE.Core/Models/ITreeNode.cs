using System.Collections;
using System.ComponentModel;

namespace AXamlIDE.Models;

/// <summary>
/// A node <see cref="FlatTreeRows"/> can show: its children (a list that raises CollectionChanged, such as an
/// ObservableCollection) and whether it's expanded (raising PropertyChanged for <see cref="IsExpanded"/>).
/// </summary>
public interface ITreeNode : INotifyPropertyChanged
{
    IList TreeChildren { get; }

    bool IsExpanded { get; set; }
}
