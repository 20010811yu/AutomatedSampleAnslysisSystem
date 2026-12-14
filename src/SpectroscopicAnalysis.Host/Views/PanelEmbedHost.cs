using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 视觉面板窗口贴靠宿主（纯视觉行为，开发规范 3.3）：
/// 面板窗口保持**独立顶层窗口**，不 SetParent（跨进程 reparent 会破坏 VmRenderControl 的 D3D 渲染，
/// 实证：WPF 层小部件正常绘制、图像视图永远空白）——改为设置 GWL_HWNDPARENT 归属宿主主窗口
/// （owned window：随宿主最小化/关闭自动联动），并在布局与宿主移动时把窗口精确贴到视口卡屏幕位置。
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
    private const int GwlHwndParent = -8; // GWL_HWNDPARENT：设置属主窗口（非父子挂靠，不破坏渲染）
    private const int SwShowNa = 8; // 显示但不激活（不抢焦点）
    private const int SwHide = 0;
    private const int WmMove = 0x0003;
    private const int WmWindowPosChanged = 0x0047;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int newLong);

    // x64 下设置 GWL_HWNDPARENT 必须经 SetWindowLongPtr（句柄宽度随位数），x86 回退 SetWindowLong
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern IntPtr SetWindowLong32(IntPtr hWnd, int index, int newLong);

    private static IntPtr SetWindowLongPtrWrapper(IntPtr hWnd, int index, IntPtr newLong)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, index, newLong) : SetWindowLong32(hWnd, index, newLong.ToInt32());

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private IntPtr _placeholder;
    private IntPtr _panelHwnd;
    private IntPtr _pendingPanelHwnd;
    private IntPtr _ownerHwnd;
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // 占位窗口：仅作贴靠位置锚点（面板窗口不挂进来，按其屏幕矩形同步位置）
        _placeholder = CreateWindowEx(0, "STATIC", string.Empty, WsChild | WsVisible,
            0, 0, 0, 0, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        // 属主 = 宿主顶层窗口（BuildWindowCore 的 hwndParent 即宿主 HwndSource 根窗口）；
        // 监听宿主移动消息同步贴靠位置（拖动不触发 WPF 布局，必须走消息钩子；钩子须挂顶层窗口，
        // 自建子窗口没有 HwndSource，FromHwnd 返回 null）
        _ownerHwnd = hwndParent.Handle;
        if (HwndSource.FromHwnd(_ownerHwnd) is { } source)
        {
            source.AddHook(WndProcHook);
        }

        // 显式联动宿主窗口生命周期：最小化隐藏/还原显示/关闭解除贴靠
        // （GWL_HWNDPARENT 的隐式联动不可靠，必须显式管理）
        if (System.Windows.Window.GetWindow(this) is { } hostWindow)
        {
            _hostWindow = hostWindow;
            hostWindow.StateChanged += OnHostStateChanged;
            hostWindow.Closing += OnHostClosing;
        }

        // 挂接请求早于占位窗口构建（导航当帧 AttachPanel 会静默让位），构建完成后补挂
        if (_pendingPanelHwnd != IntPtr.Zero)
        {
            var pending = _pendingPanelHwnd;
            _pendingPanelHwnd = IntPtr.Zero;
            AttachPanel(pending);
        }
        return new HandleRef(this, _placeholder);
    }

    private Window? _hostWindow;

    /// <summary>宿主最小化时隐藏贴靠窗口，还原/最大化时重新显示并校准位置。</summary>
    private void OnHostStateChanged(object? sender, EventArgs e)
    {
        if (_panelHwnd == IntPtr.Zero)
        {
            return;
        }

        if (_hostWindow?.WindowState == WindowState.Minimized)
        {
            ShowWindow(_panelHwnd, SwHide);
        }
        else
        {
            ShowWindow(_panelHwnd, SwShowNa);
            ResizePanelToPlaceholder();
        }
    }

    /// <summary>宿主关闭时解除贴靠并隐藏面板窗口（面板进程由桥接服务随宿主退出回收）。</summary>
    private void OnHostClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        DetachPanel();
    }

    /// <summary>宿主窗口移动/布局变化时同步面板贴靠位置（宿主拖动不触发 WPF 布局，必须经消息钩子）。</summary>
    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMove || msg == WmWindowPosChanged)
        {
            ResizePanelToPlaceholder();
        }

        return IntPtr.Zero;
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachPanel();
        _pendingPanelHwnd = IntPtr.Zero;
        DestroyWindow(_placeholder);
        _placeholder = IntPtr.Zero;
    }

    /// <summary>把视觉面板窗口设为宿主属主并贴靠到本占位窗口的屏幕矩形（幂等）。</summary>
    public void AttachPanel(IntPtr panelHwnd)
    {
        if (panelHwnd == IntPtr.Zero || panelHwnd == _panelHwnd)
        {
            return;
        }

        if (_placeholder == IntPtr.Zero)
        {
            // HwndHost 尚未进入可视化树（BuildWindowCore 未执行），记录待挂句柄，构建完成后补挂
            _pendingPanelHwnd = panelHwnd;
            return;
        }

        _panelHwnd = panelHwnd;

        // 保持顶层窗口属性（去除弹窗/边框），设置属主并禁用激活抢焦点；绝不 SetParent（破坏 D3D 渲染）
        var style = GetWindowLong(panelHwnd, GwlStyle);
        style &= ~(WsPopup | WsCaption | WsThickFrame);
        SetWindowLong(panelHwnd, GwlStyle, style);
        var exStyle = GetWindowLong(panelHwnd, GwlExStyle);
        SetWindowLong(panelHwnd, GwlExStyle, exStyle | WsExNoActivate);
        SetWindowLongPtrWrapper(panelHwnd, GwlHwndParent, _ownerHwnd);

        ShowWindow(panelHwnd, SwShowNa);
        ResizePanelToPlaceholder();
    }

    /// <summary>宿主卸载/切页重建时解除贴靠（面板窗口隐藏，由桥接服务统一管理生命周期）。</summary>
    public void DetachPanel()
    {
        if (_panelHwnd != IntPtr.Zero)
        {
            SetWindowLongPtrWrapper(_panelHwnd, GwlHwndParent, IntPtr.Zero);
            ShowWindow(_panelHwnd, SwHide);
            _panelHwnd = IntPtr.Zero;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        ResizePanelToPlaceholder();
        return result;
    }

    /// <summary>按本控件在屏幕上的设备矩形同步面板窗口位置与尺寸（面板是顶层窗口，须用屏幕坐标）。
    /// 注意不能用占位锚点的 Win32 矩形——布局早期其尺寸退化（曾把面板贴成 2×2 像素）。</summary>
    private void ResizePanelToPlaceholder()
    {
        if (_placeholder == IntPtr.Zero || _panelHwnd == IntPtr.Zero)
        {
            return;
        }

        if (ActualWidth < 8 || ActualHeight < 8)
        {
            return; // 尚未完成有效布局，等 ArrangeOverride/移动消息再触发
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var topLeft = PointToScreen(new Point(0, 0)); // 设备像素
        MoveWindow(_panelHwnd, (int)topLeft.X, (int)topLeft.Y,
            (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY), true);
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
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr hwndParent, IntPtr hMenu, IntPtr hInstance, object? lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);
}
