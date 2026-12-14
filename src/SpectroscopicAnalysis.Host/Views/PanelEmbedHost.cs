using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 视觉面板窗口嵌入宿主（纯视觉行为，开发规范 3.3）：
/// 创建占位 Win32 子窗口，把视觉面板进程（net48 WPF，承载 VmRenderControl）的窗口
/// SetParent 为本占位窗口子窗口并随布局同步尺寸；宿主退出时解除嵌入不销毁面板窗口。
/// </summary>
public sealed class PanelEmbedHost : HwndHost
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int newLong);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private IntPtr _placeholder;
    private IntPtr _panelHwnd;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // 占位窗口：供面板窗口 SetParent 挂靠（HwndHost 要求 BuildWindowCore 返回自建子窗口）
        _placeholder = CreateWindowEx(0, "STATIC", string.Empty, WsChild | WsVisible,
            0, 0, 0, 0, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiScaleX = dpi.DpiScaleX;
        _dpiScaleY = dpi.DpiScaleY;
        return new HandleRef(this, _placeholder);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachPanel();
        DestroyWindow(_placeholder);
        _placeholder = IntPtr.Zero;
    }

    /// <summary>把视觉面板窗口挂到本占位窗口下（幂等；面板句柄来自桥接服务 ready 事件）。</summary>
    public void AttachPanel(IntPtr panelHwnd)
    {
        if (_placeholder == IntPtr.Zero || panelHwnd == IntPtr.Zero || panelHwnd == _panelHwnd)
        {
            return;
        }

        _panelHwnd = panelHwnd;

        // 顶层窗口样式 → 子窗口样式（去边框/弹窗属性，禁用激活抢焦点）
        var style = GetWindowLong(panelHwnd, GwlStyle);
        style &= ~(WsPopup | WsCaption | WsThickFrame);
        style |= WsChild | WsVisible;
        SetWindowLong(panelHwnd, GwlStyle, style);
        var exStyle = GetWindowLong(panelHwnd, GwlExStyle);
        SetWindowLong(panelHwnd, GwlExStyle, exStyle | WsExNoActivate);

        SetParent(panelHwnd, _placeholder);
        ShowWindow(panelHwnd, 5 /* SW_SHOW */);
        ResizePanelToPlaceholder();
    }

    /// <summary>宿主卸载/切页重建时解除嵌入（面板窗口还原为顶层，由桥接服务统一管理生命周期）。</summary>
    public void DetachPanel()
    {
        if (_panelHwnd != IntPtr.Zero)
        {
            SetParent(_panelHwnd, IntPtr.Zero);
            _panelHwnd = IntPtr.Zero;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiScaleX = dpi.DpiScaleX;
        _dpiScaleY = dpi.DpiScaleY;
        var result = base.ArrangeOverride(finalSize);
        ResizePanelToPlaceholder();
        return result;
    }

    /// <summary>按占位窗口客户区尺寸同步面板窗口（设备像素）。</summary>
    private void ResizePanelToPlaceholder()
    {
        if (_placeholder == IntPtr.Zero || _panelHwnd == IntPtr.Zero)
        {
            return;
        }

        if (GetClientRect(_placeholder, out var rect))
        {
            MoveWindow(_panelHwnd, 0, 0, rect.Right - rect.Left, rect.Bottom - rect.Top, true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr hwndParent, IntPtr hMenu, IntPtr hInstance, object? lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);
}
