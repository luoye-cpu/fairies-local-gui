using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FairiesLocalGui.Avalonia;

/// <summary>把审查状态字符串按前缀映射为状态列背景色；未知状态返回透明。</summary>
public sealed class ReviewStateBrushConverter : IValueConverter
{
    private static readonly IBrush RunningBrush = new SolidColorBrush(Color.Parse("#DCEBFF"));
    private static readonly IBrush SuccessBrush = new SolidColorBrush(Color.Parse("#DDF4DD"));
    private static readonly IBrush FailureBrush = new SolidColorBrush(Color.Parse("#FBE0E0"));
    private static readonly IBrush CancelledBrush = new SolidColorBrush(Color.Parse("#EEEEEE"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string state || state.Length == 0)
        {
            return Brushes.Transparent;
        }

        // 匹配顺序无关：各阶段前缀互不为前缀，但先判定运行态更贴合意图。
        if (state.StartsWith("审查中", StringComparison.Ordinal)
            || state.StartsWith("预筛", StringComparison.Ordinal)
            || state.StartsWith("综合", StringComparison.Ordinal)
            || state.StartsWith("复核", StringComparison.Ordinal)
            || state.StartsWith("准备中", StringComparison.Ordinal))
        {
            return RunningBrush;
        }

        if (state.StartsWith("完成", StringComparison.Ordinal)
            || state.StartsWith("已生成", StringComparison.Ordinal))
        {
            return SuccessBrush;
        }

        // partial（部分段失败）与完全失败同色，避免部分失败被读成正常结论。
        if (state.StartsWith("失败", StringComparison.Ordinal)
            || state.StartsWith("partial", StringComparison.Ordinal))
        {
            return FailureBrush;
        }

        if (state.StartsWith("已取消", StringComparison.Ordinal))
        {
            return CancelledBrush;
        }

        return Brushes.Transparent;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotImplementedException();
}