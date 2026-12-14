using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;

namespace FairiesLocalGui.Avalonia;

/// <summary>把审查状态字符串按前缀映射为状态列背景色；未知状态返回透明。深色主题使用更暗的底色。</summary>
public sealed class ReviewStateBrushConverter : IValueConverter
{
    private static readonly IBrush RunningLightBrush = new SolidColorBrush(Color.Parse("#DCEBFF"));
    private static readonly IBrush RunningDarkBrush = new SolidColorBrush(Color.Parse("#2B3A55"));
    private static readonly IBrush SuccessLightBrush = new SolidColorBrush(Color.Parse("#DDF4DD"));
    private static readonly IBrush SuccessDarkBrush = new SolidColorBrush(Color.Parse("#24422A"));
    private static readonly IBrush FailureLightBrush = new SolidColorBrush(Color.Parse("#FBE0E0"));
    private static readonly IBrush FailureDarkBrush = new SolidColorBrush(Color.Parse("#4A2626"));
    private static readonly IBrush CancelledLightBrush = new SolidColorBrush(Color.Parse("#EEEEEE"));
    private static readonly IBrush CancelledDarkBrush = new SolidColorBrush(Color.Parse("#333333"));

    private static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static IBrush RunningBrush => IsDark ? RunningDarkBrush : RunningLightBrush;
    private static IBrush SuccessBrush => IsDark ? SuccessDarkBrush : SuccessLightBrush;
    private static IBrush FailureBrush => IsDark ? FailureDarkBrush : FailureLightBrush;
    private static IBrush CancelledBrush => IsDark ? CancelledDarkBrush : CancelledLightBrush;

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