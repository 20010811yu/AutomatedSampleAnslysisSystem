using CommunityToolkit.Mvvm.ComponentModel;
using SpectroscopicAnalysis.Host.Ui;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel（主控台机器人监控卡子 VM，模式同 LaserMarkingViewModel 嵌套单例）。
/// 只暴露 POCO 关节角数组，不持任何 3D/WPF 类型（开发规范 3.3）；渲染在 Robot3DViewport（纯视觉）。
/// 动作/动画功能已移除：机器人固定保持原点姿态（全零关节角），仅静态三维展示。
/// </summary>
public sealed partial class RobotAnimationViewModel : ObservableObject, IPageLifecycle
{
    /// <summary>当前关节角（J1–J6，度；固定原点姿态，仅供电击后首次场景刷新）。</summary>
    [ObservableProperty]
    private double[] _jointAngles = [0, 0, 0, 0, 0, 0];

    /// <summary>导航进入（保留接口与主控台子 VM 模式一致）。</summary>
    public void OnNavigatedTo()
    {
    }
}
