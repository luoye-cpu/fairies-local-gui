using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// PR 详情窗口：展示 PR 元信息、正文、文件列表与所选文件的 unified diff。
/// </summary>
public partial class PrDetailWindow : Window
{
    private DiffFile? _currentFile;

    public PrDetailWindow()
    {
        InitializeComponent();

        // 主题切换时 diff 行底色需按新主题重算；DiffViewer 在渲染时一次性取 ActualThemeVariant。
        if (Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += OnActualThemeVariantChanged;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (Application.Current is { } app)
        {
            app.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        }

        base.OnClosed(e);
    }

    public void ShowDetail(PrDetailModel model)
    {
        if (model is null)
        {
            return;
        }

        Title = $"PR #{model.Number} · {model.Title}";

        HeaderText.Text = $"#{model.Number} · {model.Title}";
        HeaderSubText.Text = $"{model.Author} · {model.BaseRef} → {model.HeadRef}";
        HeaderMetaText.Text =
            $"+{model.Additions} / -{model.Deletions} · {model.ChangedFiles} 个文件 · {BuildLabels(model.Labels)}";

        BodyBox.Text = model.Body;

        var items = new List<ListBoxItem>();
        foreach (var file in model.Files ?? new List<DiffFile>())
        {
            items.Add(new ListBoxItem
            {
                Content = $"{StatusPrefix(file.Status)} {file.Path}",
                Tag = file,
            });
        }

        FileList.Items.Clear();
        foreach (var item in items)
        {
            FileList.Items.Add(item);
        }

        if (items.Count > 0)
        {
            FileList.SelectedIndex = 0;
        }
        else
        {
            _currentFile = null;
            DiffViewerControl.SetFile(null);
        }
    }

    private void OnFileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _currentFile = (FileList.SelectedItem as ListBoxItem)?.Tag as DiffFile;
        DiffViewerControl.SetFile(_currentFile);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        // 延迟到主题落地后再强制重建 diff 行，确保读到新的 ActualThemeVariant 并重算底色。
        Dispatcher.UIThread.Post(() => DiffViewerControl.RefreshForTheme(), DispatcherPriority.Background);
    }

    private static string BuildLabels(List<string>? labels)
        => labels is { Count: > 0 } ? string.Join(" / ", labels) : "—";

    private static string StatusPrefix(DiffFileStatus status) => status switch
    {
        DiffFileStatus.Added => "[A]",
        DiffFileStatus.Deleted => "[D]",
        DiffFileStatus.Renamed => "[R]",
        DiffFileStatus.Binary => "[B]",
        _ => "[M]",
    };
}