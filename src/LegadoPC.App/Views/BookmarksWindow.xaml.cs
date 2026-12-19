using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;

namespace LegadoPC.App.Views;

public partial class BookmarksWindow : Window
{
    private readonly Book _book;
    public event Action<int, int>? JumpRequested;

    public sealed class Item
    {
        public Bookmark Bookmark { get; init; } = null!;
        public string ChapterTitle => Bookmark.chapterTitle;
        public string Meta => $"第 {Bookmark.chapterIndex + 1} 章 · 本章 {Bookmark.position / 10.0:0}% · {UiUtil.RelativeTime(Bookmark.createdAt)}";
        public string Excerpt => string.IsNullOrWhiteSpace(Bookmark.excerpt) ? "（无摘录）" : Bookmark.excerpt;
    }

    public BookmarksWindow(Book book)
    {
        InitializeComponent();
        _book = book;
        TitleText.Text = "书签 · " + book.name;
        Load();
    }

    private void Load()
    {
        var marks = AppServices.Store.GetBookmarks(_book.bookUrl);
        SubText.Text = marks.Count == 0 ? "暂无书签" : $"共 {marks.Count} 个书签";
        List.ItemsSource = marks.Select(b => new Item { Bookmark = b }).ToList();
        EmptyPanel.Visibility = marks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = marks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Item item)
        {
            JumpRequested?.Invoke(item.Bookmark.chapterIndex, item.Bookmark.position);
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Item item)
        {
            AppServices.Store.RemoveBookmark(item.Bookmark.id);
            Load();
        }
    }
}
