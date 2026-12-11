using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ATOMCamViewer.App;

/// <summary>ウィンドウの大きさを、映像の部分（ツールバーの下）が 16:9 になるように制限する。</summary>
public partial class MainWindow
{
    private const double Aspect = 16.0 / 9.0;
    private const int WM_SIZING = 0x0214;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);

    private void InitAspect()
    {
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(AspectHook);
        };
        // 最初の大きさも合わせる（ツールバーの高さが決まってから）
        Loaded += (_, _) => FitHeightToWidth();
        StateChanged += (_, _) => { if (WindowState == WindowState.Normal) Dispatcher.BeginInvoke(FitHeightToWidth); };
    }

    /// <summary>今の幅に合わせて高さを決め直す。</summary>
    private void FitHeightToWidth()
    {
        if (WindowState != WindowState.Normal || _fullScreen) return;
        var (ncW, ncH, toolbar) = Extras();
        var dpi = VisualTreeHelper.GetDpi(this);
        double clientW = Width * dpi.DpiScaleX - ncW;
        Height = (clientW / Aspect + toolbar + ncH) / dpi.DpiScaleY;
    }

    /// <summary>枠の幅・高さ（画素）と、ツールバーの高さ（画素）。</summary>
    private (int NcW, int NcH, int Toolbar) Extras()
    {
        var h = new WindowInteropHelper(this).Handle;
        GetWindowRect(h, out var w);
        GetClientRect(h, out var c);
        var dpi = VisualTreeHelper.GetDpi(this);
        int tb = ToolBar.Visibility == Visibility.Visible ? (int)Math.Round(ToolBar.ActualHeight * dpi.DpiScaleY) : 0;
        return (w.Right - w.Left - c.Right, w.Bottom - w.Top - c.Bottom, tb);
    }

    private IntPtr AspectHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_SIZING || _fullScreen) return IntPtr.Zero;
        var r = Marshal.PtrToStructure<RECT>(lParam);
        var (ncW, ncH, toolbar) = Extras();
        int edge = wParam.ToInt32();
        int w = r.Right - r.Left, h = r.Bottom - r.Top;

        if (edge is 3 or 6)
        {
            // 上下の辺：高さから幅を決める（右へ伸ばす）
            int clientH = Math.Max(1, h - ncH - toolbar);
            r.Right = r.Left + (int)Math.Round(clientH * Aspect) + ncW;
        }
        else
        {
            // 左右の辺・角：幅から高さを決める
            int clientW = Math.Max(1, w - ncW);
            int newH = (int)Math.Round(clientW / Aspect) + toolbar + ncH;
            if (edge is 3 or 4 or 5) r.Top = r.Bottom - newH;   // 上側の角は上へ
            else r.Bottom = r.Top + newH;
        }
        Marshal.StructureToPtr(r, lParam, false);
        handled = true;
        return (IntPtr)1;
    }
}
