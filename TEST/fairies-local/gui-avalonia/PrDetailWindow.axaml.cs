using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Selection;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// PR 详情窗口：展示 PR 元信息、正文、文件列表与所选文件的 unified diff。
/// </summary>
public partial class PrDetailWindow : Window
{
    public PrDetailWindow()
    {
        InitializeComponent();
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
            DiffViewerControl.SetFile(null);
        }
    }

    private void OnFileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var file = (FileList.SelectedItem as ListBoxItem)?.Tag as DiffFile;
        DiffViewerControl.SetFile(file);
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