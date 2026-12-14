using System.Windows.Controls;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>视觉页（仅 InitializeComponent，业务逻辑全在 VisionViewModel——开发规范 3.3）。</summary>
public partial class VisionPage : UserControl
{
    public VisionPage() => InitializeComponent();
}
