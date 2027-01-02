using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Park.App.Controls;

internal static class ScrollAnchoring
{
    // 初次布局时偏移和可滚动距离都可能为零，此时不能吸附到底部。
    private static bool AtBottom(ScrollViewer scroll) =>
        scroll.VerticalOffset > 0 && scroll.ScrollableHeight - scroll.VerticalOffset <= 1;

    // 同一页内的分组会分批更新。用户向上滚动后立即解除锚定。
    internal static void FollowBottom(ScrollViewer scroll)
    {
        scroll.ViewChanged += (_, _) => scroll.VerticalAnchorRatio = AtBottom(scroll) ? 1 : 0;
    }

    // 详情页仅在自动填充占位时保持下沿，后续手动展开或翻页仍从新增内容开头阅读。
    internal static void PreserveBottomForLayout(FrameworkElement section)
    {
        for (var parent = VisualTreeHelper.GetParent(section); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer scroll) continue;
            if (scroll.VerticalAnchorRatio == 1 || !AtBottom(scroll)) return;

            var previous = scroll.VerticalAnchorRatio;
            scroll.VerticalAnchorRatio = 1;
            scroll.LayoutUpdated += Restore;
            void Restore(object? sender, object args)
            {
                scroll.LayoutUpdated -= Restore;
                scroll.VerticalAnchorRatio = previous;
            }
            return;
        }
    }
}
