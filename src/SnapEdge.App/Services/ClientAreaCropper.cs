using System.Runtime.InteropServices;
using SnapEdge.App.Interop;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

public static class ClientAreaCropper
{
    public static CropRectangle GetCropRectangle(nint hWnd, int frameWidth, int frameHeight)
    {
        if (!NativeMethods.GetClientRect(hWnd, out var client))
            throw new InvalidOperationException("无法读取目标窗口的客户区。");

        var origin = new NativeMethods.NativePoint(0, 0);
        if (!NativeMethods.ClientToScreen(hWnd, ref origin))
            throw new InvalidOperationException("无法确定目标窗口的客户区位置。");

        static CropRectangle Rect(NativeMethods.NativeRect r) => new(r.Left, r.Top, r.Width, r.Height);

        return WindowGeometry.MapClient(frameWidth, frameHeight,
            new(origin.X, origin.Y, client.Width, client.Height),
            NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DwmaExtendedFrameBounds,
                out NativeMethods.NativeRect extended, Marshal.SizeOf<NativeMethods.NativeRect>()) == 0 ? Rect(extended) : null,
            NativeMethods.GetWindowRect(hWnd, out var window) ? Rect(window) : null);
    }
}
