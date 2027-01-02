using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using WinXplorer.Models;

namespace WinXplorer.ViewModels
{
    /// <summary>The visible list. Many changes at once are announced as one: WPF handles every single insert slowly in a big list.</summary>
    public sealed class FileCollection : ObservableCollection<FileItem>
    {
        public FileCollection() { }
        public FileCollection(IEnumerable<FileItem> items) : base(items) { }

        /// <summary>Just before the whole list is replaced: the view notes which row is on top.</summary>
        public event Action Replacing;

        public void ReplaceAll(IEnumerable<FileItem> items)
        {
            CheckReentrancy();
            Replacing?.Invoke();
            Items.Clear();
            foreach (var i in items) Items.Add(i);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
