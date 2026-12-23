using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>主控台页（InitializeComponent + 纯视觉行为：机器人三维模块高度联动与表格滚轮转发，业务在 ViewModel——开发规范 3.3）。</summary>
public partial class ConsolePage : UserControl
{
    /// <summary>机器人三维监控模块高度占页面可视区（PageRoot）的比例：整屏（原顶行四列模块与归档计数并入后占满可视区）。</summary>
    private const double RobotModuleHeightRatio = 1.0;

    public ConsolePage()
    {
        InitializeComponent();

        // 模块高度随可视区尺寸联动（用户需求：模块高度 = 可视区 100%，占满原模块行）。页面为纵向滚动布局，
        // 卡片处于无限高度测量环境，须按可视区（而非滚动内容）取高；首帧布局即触发 SizeChanged，
        // 之后窗口缩放 / UI 缩放档位切换都会重算（PageRoot 与卡片同处缩放树内，比例不受档位影响）
        PageRoot.SizeChanged += (_, _) => RobotCard.Height = Math.Max(0, PageRoot.ActualHeight * RobotModuleHeightRatio);
    }

    /// <summary>
    /// 运行日志表格滚轮转发：DataGrid 内部 ScrollViewer 即使无可滚动内容也会把滚轮事件标记为已处理，
    /// 导致外层页面 ScrollViewer 收不到、页面无法滚动。在隧道阶段捕获后在父元素重新引发同参事件，
    /// 交由整页 ScrollViewer 处理（表格每页 ≤10 行、高度随内容自适应，页面级滚动即唯一滚动需求）。
    /// </summary>
    private void ProductionGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        };
        ((UIElement)((Control)sender).Parent).RaiseEvent(forwarded);
    }
}
