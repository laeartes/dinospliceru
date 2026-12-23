using FFMpegCore;

namespace DinoSplicer.Api.Services;

public static class FFMpegArgumentProcessorExtensions
{
    public static async Task<bool> ProcessCancellablyAsync(
        this FFMpegArgumentProcessor processor,
        CancellationToken cancellationToken,
        int timeout = 0
    )
    {
        ArgumentNullException.ThrowIfNull(processor);
        cancellationToken.ThrowIfCancellationRequested();

        processor.CancellableThrough(out Action cancel, timeout);

        using CancellationTokenRegistration registration = RegisterSafeCancel(cancellationToken, cancel);
        return await processor.ProcessAsynchronously();
    }

    public static CancellationTokenRegistration RegisterSafeCancel(
        CancellationToken cancellationToken,
        Action cancel
    )
    {
        ArgumentNullException.ThrowIfNull(cancel);

        return cancellationToken.Register(() =>
        {
            try
            {
                cancel();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Ignore races when ffmpeg has already exited or closed stdin before cancellation writes 'q'
            }
        });
    }
}
