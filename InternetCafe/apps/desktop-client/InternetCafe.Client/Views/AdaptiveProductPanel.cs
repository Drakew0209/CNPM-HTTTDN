using System;
using System.Windows;
using System.Windows.Controls;

namespace InternetCafe.Client;

// Divide the available row into equal product slots instead of leaving a fixed-width gap.
public sealed class AdaptiveProductPanel : WrapPanel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width) && availableSize.Width > 0)
        {
            var columns = Math.Max(1, (int)Math.Floor(availableSize.Width / 226));
            ItemWidth = availableSize.Width / columns;
        }
        return base.MeasureOverride(availableSize);
    }
}
