using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// 按 git 风格渲染单个文件的 unified diff：old/new 行号、增删标记与逐行底色。
/// 文件行数超过 <see cref="MaxRenderedLines"/> 时只渲染前 <see cref="MaxRenderedLines"/> 行，
/// 并追加一行 Meta 提示说明被截断。
/// </summary>
public sealed class DiffViewer : UserControl
{
    private const int MaxRenderedLines = 20000;
    private const int LineNumberWidth = 5;

    private static readonly IBrush AddBackground = new SolidColorBrush(Color.Parse("#E6FFEC"));
    private static readonly IBrush RemoveBackground = new SolidColorBrush(Color.Parse("#FFEBE9"));
    private static readonly IBrush HunkHeaderBackground = new SolidColorBrush(Color.Parse("#DCEBFF"));
    private static readonly IBrush MetaBackground = new SolidColorBrush(Color.Parse("#F2F2F2"));

    // 行号与标记靠等宽字体和 PadLeft 对齐；正文字体缺失时回落到系统等宽字体。
    private static readonly FontFamily MonospaceFont = FontFamily.Parse("Consolas, Courier New, monospace");

    private readonly ItemsControl _lines;

    public DiffViewer()
    {
        _lines = new ItemsControl
        {
            ItemsSource = Array.Empty<DiffLine>(),
            // 虚拟化：几千上万行的 PR 只实例化可见区域的行。
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<DiffLine>((line, _) => BuildRow(line), supportsRecycling: true),
        };

        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _lines,
        };
    }

    public void SetFile(DiffFile? file)
    {
        if (file is null)
        {
            _lines.ItemsSource = Array.Empty<DiffLine>();
            return;
        }

        var lines = file.Lines;
        if (lines.Count <= MaxRenderedLines)
        {
            _lines.ItemsSource = lines;
            return;
        }

        var truncated = new List<DiffLine>(MaxRenderedLines + 1);
        for (var i = 0; i < MaxRenderedLines; i++)
        {
            truncated.Add(lines[i]);
        }

        truncated.Add(new DiffLine
        {
            Kind = DiffLineKind.Meta,
            Text = $"… truncated: {MaxRenderedLines} of {lines.Count} diff lines shown",
        });
        _lines.ItemsSource = truncated;
    }

    private static Control BuildRow(DiffLine line)
    {
        var oldNumber = line.OldLine?.ToString().PadLeft(LineNumberWidth) ?? new string(' ', LineNumberWidth);
        var newNumber = line.NewLine?.ToString().PadLeft(LineNumberWidth) ?? new string(' ', LineNumberWidth);
        var text = oldNumber + newNumber + MarkerFor(line.Kind) + " " + ExpandTabs(line.Text);

        return new Border
        {
            Background = BackgroundFor(line.Kind),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = MonospaceFont,
                FontSize = 12,
                Foreground = Brushes.Black,
                TextWrapping = TextWrapping.NoWrap,
            },
        };
    }

    private static char MarkerFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Add => '+',
        DiffLineKind.Remove => '-',
        _ => ' ',
    };

    private static IBrush BackgroundFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Add => AddBackground,
        DiffLineKind.Remove => RemoveBackground,
        DiffLineKind.HunkHeader => HunkHeaderBackground,
        DiffLineKind.Meta => MetaBackground,
        _ => Brushes.Transparent,
    };

    // TextBlock 不展开制表符，直接显示会让 tab 缩进的 C/FFmpeg 代码挤在一起。
    private static string ExpandTabs(string text)
        => text.IndexOf('\t') < 0 ? text : text.Replace("\t", "    ");
}