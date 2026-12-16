namespace Veltrix.Service.Monitoring;

using System.ComponentModel;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Microsoft.Win32.SafeHandles;
using static Veltrix.Core.Models.SystemControlIds;

internal sealed class WindowsProcessControls(WindowsApplications applications) : IApplicationControlProvider
{
    private const uint ReadAccess = 0x1000;
    private const uint WriteAccess = 0x0200;
    private const uint ExecutionSpeed = 1;
    private const int ProcessPowerThrottling = 4;
    private static readonly Dictionary<string, uint> Priorities = new()
    {
        ["idle"] = 0x40, ["belowNormal"] = 0x4000, ["normal"] = 0x20, ["aboveNormal"] = 0x8000
    };

    public bool Handles(string id) => id is ProcessPriority or ProcessEfficiency;

    public IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground)
    {
        if (app is null || !applications.CanConfigure(app)) yield break;
        var availability = ControlAvailability.Waiting;
        string? priority = null, efficiency = null;
        if (foreground is not null)
        {
            using var process = OpenProcess(ReadAccess | WriteAccess, false, foreground.ProcessId);
            if (process.IsInvalid) availability = ControlAvailability.AuthorizationRequired;
            else
            {
                priority = Read(ProcessPriority, foreground, PowerSource.Unknown)?.Value;
                efficiency = Read(ProcessEfficiency, foreground, PowerSource.Unknown)?.Value;
                availability = ControlAvailability.Available;
            }
        }
        yield return new(ProcessPriority, "Process priority", "Performance and graphics", ControlKind.Choice,
            ControlScope.Application, "Windows process scheduling", "Read the matching process priority class", availability, priority,
            [new("idle", "Low"), new("belowNormal", "Below normal"), new("normal", "Normal"), new("aboveNormal", "Above normal")],
            Relevant: false, Permission: "Write access to the application process");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
            (foreground is null || efficiency is not null || availability == ControlAvailability.AuthorizationRequired))
            yield return new(ProcessEfficiency, "Process efficiency (EcoQoS)", "Performance and graphics", ControlKind.Choice,
                ControlScope.Application, "Windows process power throttling", "Read back the matching process throttling policy", availability,
                efficiency, [new("true", "EcoQoS"), new("system", "Windows-managed QoS")], Relevant: false,
                Permission: "Write access to the application process");
    }

    public ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source)
    {
        using var process = OpenProcess(ReadAccess, false, target.ProcessId);
        if (!Owns(process, target)) return null;
        return Read(id, process, target);
    }

    private static ControlReading? Read(string id, SafeProcessHandle process, WindowsApplications.Foreground target)
    {
        var identity = $"{target.ProcessId}/{target.ProcessStart}";
        if (id == ProcessPriority)
        {
            var value = GetPriorityClass(process);
            if (value == 0) return null;
            return new(Priorities.FirstOrDefault(priority => priority.Value == value).Key, identity, value);
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        var state = new Throttling(1, 0, 0);
        if (!GetProcessInformation(process, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<Throttling>())) return null;
        return new((state.Control & ExecutionSpeed) == 0 ? "system" : (state.State & ExecutionSpeed) == 0 ? "false" : "true",
            identity, state);
    }

    public void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
        PowerSource source, Func<bool> current)
    {
        using var process = OpenProcess(ReadAccess | WriteAccess, false, target.ProcessId);
        if (process.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!Owns(process, target) || !current() || Read(id, process, target) != expected) return;
        if (id == ProcessPriority)
        {
            if (!Priorities.TryGetValue(value, out var priority) || !SetPriorityClass(process, priority))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return;
        }
        if (expected.Native is not Throttling previous) return;
        var state = previous with
        {
            Control = value == "system" ? previous.Control & ~ExecutionSpeed : previous.Control | ExecutionSpeed,
            State = value == "true" ? previous.State | ExecutionSpeed : previous.State & ~ExecutionSpeed
        };
        if (!SetProcessInformation(process, ProcessPowerThrottling, state, (uint)Marshal.SizeOf<Throttling>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private bool Owns(SafeProcessHandle process, WindowsApplications.Foreground target) => !process.IsInvalid &&
        applications.CanConfigure(target.App) && target.ProcessStart > 0 &&
        GetProcessTimes(process, out var created, out _, out _, out _) &&
        created == target.ProcessStart;

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Throttling(uint Version, uint Control, uint State);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation,
        out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetPriorityClass(SafeProcessHandle process, uint priority);
    [DllImport("kernel32.dll")] private static extern bool GetProcessInformation(SafeProcessHandle process, int informationClass,
        ref Throttling information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessInformation(SafeProcessHandle process, int informationClass,
        in Throttling information, uint size);
}

