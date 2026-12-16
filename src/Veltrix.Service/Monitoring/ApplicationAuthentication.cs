namespace Veltrix.Service.Monitoring;

using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Security.Credentials.UI;

public sealed class ApplicationAuthentication
{
    private static bool IsSupported => Environment.UserInteractive && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal static async Task<bool> AvailableAsync()
    {
        if (!IsSupported) return false;
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception ex) when (ex is COMException or NotSupportedException or InvalidOperationException) { return false; }
    }

    internal Task<bool> VerifyAsync(string applicationName, Point anchor, CancellationToken token)
    {
        if (!IsSupported) return Task.FromResult(false);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { result.TrySetResult(await ShowAsync(applicationName, anchor, token)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { result.TrySetCanceled(token); }
                catch (Exception ex) { result.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Windows Hello" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static async Task<bool> ShowAsync(string applicationName, Point anchor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Only Windows renders a dialog. The transparent HWND provides a top-level owner in this process.
        using var owner = new HwndSource(new HwndSourceParameters("Veltrix Windows Hello", 1, 1)
        {
            PositionX = anchor.X,
            PositionY = anchor.Y,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x80, // WS_EX_TOOLWINDOW
            UsesPerPixelOpacity = true
        });
        const uint ShowWithoutActivation = 0x0040 | 0x0010 | 0x0002 | 0x0001;
        if (!SetWindowPos(owner.Handle, new nint(-1), 0, 0, 0, 0, ShowWithoutActivation))
            throw new InvalidOperationException("Windows could not show the verification owner.");
        token.ThrowIfCancellationRequested();
        _ = SetForegroundWindow(owner.Handle); // One request. Windows decides whether to grant focus.
        var operation = UserConsentVerifierInterop.RequestVerificationForWindowAsync(owner.Handle, $"Unlock {applicationName}");
        return await operation.AsTask(token) == UserConsentVerificationResult.Verified;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
