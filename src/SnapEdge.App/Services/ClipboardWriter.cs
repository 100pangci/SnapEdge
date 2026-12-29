using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

internal static class ClipboardWriter
{
    // Called serially by the writer. Only create an STA when a copy is requested.
    public static Task CopyAsync(CapturedFrame frame)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32,
                    null, frame.BgraPixels, checked(frame.Width * 4));
                bitmap.Freeze();
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        System.Windows.Clipboard.SetImage(bitmap);
                        completion.SetResult();
                        return;
                    }
                    catch (ExternalException) when (attempt < 2) { Thread.Sleep(40); }
                }
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true, Name = "SnapEdge Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
