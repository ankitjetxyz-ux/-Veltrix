namespace Veltrix.Service.Hosting;

internal static class EnergySaverShellDiagnostics
{
    public static async Task<int> RunAsync(string[] command, EnergySaverShellController controller)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) =>
        {
            args.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            if (command[1] is "on" or "off" or "toggle")
            {
                var current = await controller.ReadAsync();
                if (current.Enabled is not bool known)
                {
                    Console.Error.WriteLine("Windows did not report the current Energy Saver state.");
                    return 1;
                }
                var requested = command[1] == "toggle" ? !known : command[1] == "on";
                var result = await controller.SetEnergySaverAsync(requested, known, current.Source, stop.Token);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
                return result.VerifiedTransition || result.Status == "Already applied" ? 0 : 1;
            }
            var capability = await controller.InspectAsync(stop.Token);
            if (!capability.CanSwitch && command[1] == "probe-shell")
            {
                Console.WriteLine("Waiting up to 45 seconds for the Energy Saver tile to be visible in Quick Settings.");
                var wait = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    await Task.Delay(300, stop.Token);
                    var observed = await controller.InspectAsync(stop.Token);
                    if (observed != capability) Console.WriteLine(observed);
                    capability = observed;
                }
                while (!capability.CanSwitch && wait.Elapsed < TimeSpan.FromSeconds(45));
            }
            Console.WriteLine(capability);
            if (!capability.CanSwitch) return 1;
            if (command[1] == "inspect-shell") return 0;

            if (await controller.ReadAsync() is not { Enabled: false, BatteryPercent: >= 15 } initial)
            {
                Console.Error.WriteLine("The repeatability probe requires Energy Saver off and at least 15% charge.");
                return 1;
            }

            var durations = new List<double>();
            var lastOwned = false;
            var restored = false;
            var recovery = Path.Combine(Path.GetTempPath(), $"Veltrix-energy-shell-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(recovery, $"Initial Energy Saver state: Off. Power source: {initial.Source}.");
            Console.WriteLine($"Restoration record: {recovery}");
            try
            {
                for (var index = 1; index <= 10; index++)
                {
                    var desired = index % 2 != 0;
                    var result = await controller.SetEnergySaverAsync(desired, lastOwned, initial.Source, stop.Token);
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
                    if (!result.VerifiedTransition) break;
                    durations.Add(result.Milliseconds);
                    lastOwned = desired;
                    if (index < 10) await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
                }
            }
            finally
            {
                if (lastOwned)
                {
                    var now = await controller.ReadAsync();
                    if (now.Enabled == true && now.Source == initial.Source)
                        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(
                            await controller.SetEnergySaverAsync(false, true, initial.Source, CancellationToken.None)));
                }
                restored = (await controller.ReadAsync()).Enabled == false;
                Console.WriteLine($"Original Energy Saver state confirmed: {restored}.");
                if (restored) File.Delete(recovery);
            }
            Console.WriteLine($"Verified transitions: {durations.Count}/10.");
            if (durations.Count > 0)
                Console.WriteLine($"Mean: {durations.Average():F0} ms. Maximum: {durations.Max():F0} ms.");
            return durations.Count == 10 && restored ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }
}
