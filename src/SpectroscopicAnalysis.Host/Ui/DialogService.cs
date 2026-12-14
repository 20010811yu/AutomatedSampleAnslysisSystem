using System.Windows; // MessageBoxButton/MessageBoxImage/MessageBoxResult（System.Windows 枚举，仅实现层引用）
using HandyControl.Controls;

namespace SpectroscopicAnalysis.Host.Ui;

/// <summary>确认弹窗实现：HandyControl MessageBox（危险操作二次确认用）。</summary>
public sealed class DialogService : IDialogService
{
    /// <inheritdoc />
    public bool Confirm(string title, string message)
    {
        var result = HandyControl.Controls.MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        return result == MessageBoxResult.OK;
    }

    /// <inheritdoc />
    public void Alert(string title, string message)
    {
        HandyControl.Controls.MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <inheritdoc />
    public bool ShowSampleRegister(ViewModels.SampleRegisterFormViewModel form)
    {
        var window = new Views.RegisterSampleDialogWindow
        {
            Owner = Application.Current.MainWindow,
            DataContext = form,
        };
        window.ShowDialog();
        return form.Confirmed;
    }

    /// <inheritdoc />
    public void ShowStandardDetail(ViewModels.StandardDetailViewModel detail)
    {
        var window = new Views.StandardDetailDialogWindow
        {
            Owner = Application.Current.MainWindow,
            DataContext = detail,
        };
        window.ShowDialog();
    }

    /// <inheritdoc />
    public bool ShowAddGradingStandard(ViewModels.GradingStandardFormViewModel form)
    {
        var window = new Views.AddGradingStandardDialogWindow
        {
            Owner = Application.Current.MainWindow,
            DataContext = form,
        };
        window.ShowDialog();
        return form.Confirmed;
    }

    /// <inheritdoc />
    public bool ShowEditCertifiedValues(ViewModels.CertifiedValueFormViewModel form)
    {
        var window = new Views.EditCertifiedValuesDialogWindow
        {
            Owner = Application.Current.MainWindow,
            DataContext = form,
        };
        window.ShowDialog();
        return form.Confirmed;
    }

    /// <inheritdoc />
    public string? OpenFile(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false,
        };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && System.IO.Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }
}
