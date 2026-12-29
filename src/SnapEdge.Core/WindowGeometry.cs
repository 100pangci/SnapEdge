namespace SnapEdge.Core;

/// <summary>All coordinates are physical pixels. Unrelated rectangles with the same aspect ratio are unsafe.</summary>
public static class WindowGeometry
{
    public static CropRectangle MapClient(int width, int height, CropRectangle client,
        CropRectangle? extendedFrame, CropRectangle? window)
    {
        bool FitsFrame(CropRectangle rect) =>
            !rect.IsEmpty && Math.Abs(rect.Width - width) <= 1 && Math.Abs(rect.Height - height) <= 1;

        if (width <= 0 || height <= 0 || client.IsEmpty)
            throw new InvalidOperationException("窗口没有可用的客户区。");
        if (FitsFrame(client))
            return CropRectangle.Full(width, height);

        // Prefer the DWM bounds. GetWindowRect can include invisible resize borders.
        var frame = extendedFrame is { } extended && FitsFrame(extended) ? extended :
            window is { } bounds && FitsFrame(bounds) ? bounds :
            throw new InvalidOperationException("无法将窗口边界与截图尺寸对应，请检查窗口和缩放设置。");

        int x = checked(client.X - frame.X);
        int y = checked(client.Y - frame.Y);
        if (x < 0 || y < 0 || x > width - client.Width || y > height - client.Height)
            throw new InvalidOperationException("窗口客户区超出截图范围，请重试。");
        return new(x, y, client.Width, client.Height);
    }
}
