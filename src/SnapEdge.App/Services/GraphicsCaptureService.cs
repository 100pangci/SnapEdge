using System.Runtime.InteropServices;
using SnapEdge.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace SnapEdge.App.Services;

/// <summary>Captures one HWND frame through Windows.Graphics.Capture and reads it back as tightly packed BGRA8.</summary>
public sealed class GraphicsCaptureService(WindowTracker tracker) : IWindowCaptureSource, IDisposable
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Direct3D11Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private readonly Lock _deviceGate = new();
    private ID3D11Device? _device;
    private bool _disposed;

    // Only the hardware device is kept warm. There is no capture item, session or frame until a press.
    public Task WarmUpAsync() => Task.Run(() =>
    {
        try { using var device = AcquireDevice(); }
        catch (Exception) { /* A real request retries initialization and reports any failure. */ }
    });

    private ID3D11Device AcquireDevice()
    {
        lock (_deviceGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_device is null || _device.DeviceRemovedReason.Failure)
            {
                _device?.Dispose();
                _device = null;
                using var device = D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport);
                using var context = device.ImmediateContext;
                using var protection = context.QueryInterface<ID3D11Multithread>();
                protection.SetMultithreadProtected(true);
                _device = device.QueryInterface<ID3D11Device>();
            }
            // Each request owns its own COM reference, including across device loss or shutdown.
            return _device.QueryInterface<ID3D11Device>();
        }
    }

    public void Dispose()
    {
        lock (_deviceGate)
        {
            _disposed = true;
            _device?.Dispose();
            _device = null;
        }
    }

    public async Task<CapturedFrame> CaptureAsync(
        WindowTarget target, bool cropClient, Action<int, int> reserve, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GraphicsCaptureSession.IsSupported())
            throw new NotSupportedException("当前设备无法使用 Windows Graphics Capture。");

        EnsureAvailable(target);
        var item = CreateCaptureItem(target.Handle);
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
            throw new InvalidOperationException("目标窗口没有可捕获的内容。");
        reserve(size.Width, size.Height);

        using var d3dDevice = AcquireDevice();
        using var dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
        using var winrtDevice = CreateWinRtDevice(dxgiDevice.NativePointer);
        cancellationToken.ThrowIfCancellationRequested();
        using var framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            1,
            size);
        using var session = framePool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;

        CropRectangle? GetClientCrop() => cropClient
            ? ClientAreaCropper.GetCropRectangle(target.Handle, size.Width, size.Height) : null;
        var initialCrop = GetClientCrop();
        var completion = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackLock = new object();
        bool finished = false;
        TypedEventHandler<Direct3D11CaptureFramePool, object> frameArrived = (sender, _) =>
        {
            // The worker owns the frame until readback and disposal are complete.
            // Cancellation and timeout join the same gate before disposing any D3D resources.
            lock (callbackLock)
            {
                if (finished)
                    return;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var frame = sender.TryGetNextFrame();
                    if (frame is null)
                        return;
                    finished = true;
                    var actual = frame.ContentSize;
                    if (actual.Width != size.Width || actual.Height != size.Height || GetClientCrop() != initialCrop)
                        throw new InvalidOperationException("取帧期间窗口布局已改变，请重试。");

                    EnsureAvailable(target);
                    using var surface = frame.Surface;
                    var pixels = ReadBgraFrame(surface, actual, d3dDevice);
                    completion.TrySetResult(new CapturedFrame(actual.Width, actual.Height, pixels, initialCrop));
                }
                catch (Exception exception)
                {
                    finished = true;
                    completion.TrySetException(exception);
                }
            }
        };

        framePool.FrameArrived += frameArrived;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAvailable(target);
            session.StartCapture();
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(6), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException("等待窗口画面超过 6 秒，请检查游戏是否可见或支持 WGC。", exception);
        }
        finally
        {
            lock (callbackLock)
                finished = true;
            framePool.FrameArrived -= frameArrived;
            // Observe any failure that raced with cancellation of the wait.
            _ = completion.Task.Exception;
        }
    }

    private void EnsureAvailable(WindowTarget target)
    {
        var state = tracker.Validate(target);
        if (state == WindowAvailability.Invalid)
            throw new InvalidOperationException("目标窗口已关闭或身份已变化。");
        if (state == WindowAvailability.Temporary)
            throw new InvalidOperationException("目标窗口不可见，请恢复后重试。");
    }

    private static GraphicsCaptureItem CreateCaptureItem(nint hWnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var itemIid = GraphicsCaptureItemIid;
        var result = interop.CreateForWindow(hWnd, ref itemIid, out var abiPointer);
        Marshal.ThrowExceptionForHR(result);
        try
        {
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(abiPointer);
        }
        finally
        {
            Marshal.Release(abiPointer);
        }
    }

    private static IDirect3DDevice CreateWinRtDevice(nint dxgiDevice)
    {
        var result = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var abiPointer);
        Marshal.ThrowExceptionForHR(result);
        try
        {
            return MarshalInspectable<IDirect3DDevice>.FromAbi(abiPointer);
        }
        finally
        {
            Marshal.Release(abiPointer);
        }
    }

    private static byte[] ReadBgraFrame(IDirect3DSurface surface, SizeInt32 contentSize, ID3D11Device device)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var textureIid = Direct3D11Texture2DIid;
        var result = access.GetInterface(ref textureIid, out var texturePointer);
        Marshal.ThrowExceptionForHR(result);
        if (texturePointer == 0)
            throw new InvalidOperationException("WGC 未返回可用的画面纹理。");

        ID3D11Texture2D source;
        try
        {
            source = new ID3D11Texture2D(texturePointer);
            texturePointer = 0;
        }
        finally
        {
            if (texturePointer != 0)
                Marshal.Release(texturePointer);
        }

        using (source)
        {
            var sourceDescription = source.Description;
            if (sourceDescription.Format != Format.B8G8R8A8_UNorm)
                throw new NotSupportedException($"不支持当前纹理格式 {sourceDescription.Format}。");
            if (contentSize.Width <= 0 || contentSize.Height <= 0 || contentSize.Width != sourceDescription.Width || contentSize.Height != sourceDescription.Height)
                throw new InvalidOperationException("取帧尺寸与画面纹理不一致。");

            var width = contentSize.Width;
            var height = contentSize.Height;
            var stagingDescription = new Texture2DDescription
            {
                Width = sourceDescription.Width,
                Height = sourceDescription.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = sourceDescription.Format,
                SampleDescription = { Count = 1, Quality = 0 },
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None,
            };
            using var staging = device.CreateTexture2D(stagingDescription);
            using var context = device.ImmediateContext;
            context.CopyResource(staging, source);
            var mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var rowBytes = checked(width * 4);
                if (mapped.RowPitch < rowBytes)
                    throw new InvalidOperationException("画面纹理的行宽异常。");
                var pixels = new byte[checked(rowBytes * height)];
                for (var y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(y * mapped.RowPitch))), pixels, y * rowBytes, rowBytes);
                return pixels;
            }
            finally
            {
                context.Unmap(staging, 0);
            }
        }
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(nint window, ref Guid iid, out nint result);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig]
        int GetInterface(ref Guid iid, out nint result);
    }

    [DllImport("d3d11.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
