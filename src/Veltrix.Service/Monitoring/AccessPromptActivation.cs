namespace Veltrix.Service.Monitoring;

internal sealed class AccessPromptActivation
{
    private nint _lastWindow;

    public bool Observe(nint window, bool transient = false) =>
        window != 0 && !transient && Interlocked.Exchange(ref _lastWindow, window) != window;
}
