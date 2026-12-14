namespace SpectroscopicAnalysis.Host.Ui;

/// <summary>
/// 确认弹窗抽象（开发规范 3.3：VM 禁止引用 WPF 类型，弹窗经此接口解耦；
/// 实现层使用 HandyControl MessageBox，测试可替换为 Fake）。
/// </summary>
public interface IDialogService
{
    /// <summary>弹出确认对话框；返回 true 表示用户确认。</summary>
    bool Confirm(string title, string message);

    /// <summary>弹出提示对话框（仅告知信息，无分支）。</summary>
    void Alert(string title, string message);

    /// <summary>
    /// 弹出样品注册表单对话框（模态）；用户确认入库成功（Confirmed=true）后返回 true，取消返回 false。
    /// 表单校验/错误提示在表单 VM 与注册服务内完成，弹窗内就地红字展示。
    /// </summary>
    bool ShowSampleRegister(ViewModels.SampleRegisterFormViewModel form);

    /// <summary>弹出标准详情对话框（模态；展示判定该牌号的各项标准限值，用户点击关闭即关窗）。</summary>
    void ShowStandardDetail(ViewModels.StandardDetailViewModel detail);

    /// <summary>弹出新增判定标准对话框（模态）；确认保存成功返回 true，取消返回 false。</summary>
    bool ShowAddGradingStandard(ViewModels.GradingStandardFormViewModel form);

    /// <summary>弹出编辑/补录认证标准值对话框（模态）；确认保存成功返回 true，取消返回 false。</summary>
    bool ShowEditCertifiedValues(ViewModels.CertifiedValueFormViewModel form);

    /// <summary>弹出文件选择对话框；用户选中文件返回绝对路径，取消返回 null。</summary>
    string? OpenFile(string title, string filter, string? initialDirectory = null);
}
