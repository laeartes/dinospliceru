using System.Net.Sockets;

using DinoSplicer.Api.Services;

using FFMpegCore;

using FluentAssertions;

namespace DinoSplicer.Api.Tests.Services;

public class FFMpegArgumentProcessorExtensionsTests
{
    [Fact]
    public void RegisterSafeCancel_WhenTokenCancelled_InvokesCancelAction()
    {
        using CancellationTokenSource cts = new();
        bool invoked = false;

        using CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => invoked = true
        );

        cts.Cancel();

        invoked.Should().BeTrue();
    }

    [Fact]
    public void RegisterSafeCancel_WhenDisposedBeforeCancellation_DoesNotInvokeCancelAction()
    {
        using CancellationTokenSource cts = new();
        bool invoked = false;

        CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => invoked = true
        );
        registration.Dispose();

        cts.Cancel();

        invoked.Should().BeFalse();
    }

    [Fact]
    public void RegisterSafeCancel_WhenCancelThrowsBrokenPipeIOException_DoesNotThrow()
    {
        using CancellationTokenSource cts = new();

        using CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => throw new IOException("Broken pipe", new SocketException((int)SocketError.Shutdown))
        );

        Action act = () => cts.Cancel();

        act.Should().NotThrow();
    }

    [Fact]
    public void RegisterSafeCancel_WhenCancelThrowsObjectDisposedException_DoesNotThrow()
    {
        using CancellationTokenSource cts = new();

        using CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => throw new ObjectDisposedException("stdin")
        );

        Action act = () => cts.Cancel();

        act.Should().NotThrow();
    }

    [Fact]
    public void RegisterSafeCancel_WhenCancelThrowsInvalidOperationException_DoesNotThrow()
    {
        using CancellationTokenSource cts = new();

        using CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => throw new InvalidOperationException("Process has already exited.")
        );

        Action act = () => cts.Cancel();

        act.Should().NotThrow();
    }

    [Fact]
    public void RegisterSafeCancel_WhenCancelThrowsUnexpectedException_PropagatesInAggregateException()
    {
        using CancellationTokenSource cts = new();

        using CancellationTokenRegistration registration = FFMpegArgumentProcessorExtensions.RegisterSafeCancel(
            cts.Token,
            () => throw new NotSupportedException("Unexpected failure")
        );

        Action act = () => cts.Cancel();

        act.Should().Throw<AggregateException>()
            .WithInnerException<NotSupportedException>()
            .WithMessage("Unexpected failure");
    }

    [Fact]
    public void RegisterSafeCancel_NullCancelAction_ThrowsArgumentNullException()
    {
        Action act = () => FFMpegArgumentProcessorExtensions.RegisterSafeCancel(CancellationToken.None, null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task ProcessCancellablyAsync_NullProcessor_ThrowsArgumentNullException()
    {
        FFMpegArgumentProcessor processor = null!;

        Func<Task> act = () => processor.ProcessCancellablyAsync(CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ProcessCancellablyAsync_PreCancelledToken_ThrowsOperationCanceledException()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        FFMpegArgumentProcessor processor = FFMpegArguments
            .FromFileInput("nonexistent.mp4", verifyExists: false)
            .OutputToFile("out.mp4", overwrite: true);

        Func<Task> act = () => processor.ProcessCancellablyAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
