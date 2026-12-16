namespace Veltrix.Core.Capabilities.Windows;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

using System.Runtime.InteropServices;

/// <summary>
/// Windows implementation of power policy management using Power Management APIs.
/// </summary>
public sealed class WindowsPowerPolicyCapability : IPowerPolicyCapability
{
    private readonly ILogger<WindowsPowerPolicyCapability> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;
    private readonly Dictionary<PowerPolicy, Guid> _policyGuids = new()
    {
        [PowerPolicy.PowerSaver] = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"),
        [PowerPolicy.Balanced] = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
        [PowerPolicy.HighPerformance] = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"),
        [PowerPolicy.UltimatePerformance] = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61"), // May not exist on all systems
    };

    private static readonly IReadOnlyDictionary<PowerPolicy, Guid> PowerModes = new Dictionary<PowerPolicy, Guid>
    {
        [PowerPolicy.PowerSaver] = new("961cc777-2547-4f9d-8174-7d86181b8a7a"),
        [PowerPolicy.Balanced] = Guid.Empty,
        [PowerPolicy.HighPerformance] = new("ded574b5-45a0-4f42-8737-46345c09c238")
    };

    public string Id => nameof(IPowerPolicyCapability);
    public string Name => "Windows Power Policy Management";
    public CapabilityAvailability Availability => _availability;

    public WindowsPowerPolicyCapability(ILogger<WindowsPowerPolicyCapability> logger)
    {
        _logger = logger;
    }

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        try
        {
            // Test if we can read the active scheme
            var activeGuid = GetActivePowerScheme();
            if (activeGuid.HasValue)
            {
                _availability = CapabilityAvailability.Supported;
                _logger.LogInformation("Power policy capability available");
            }
            else
            {
                _availability = CapabilityAvailability.Unavailable;
                _logger.LogWarning("Could not read active power scheme");
            }
        }
        catch (Exception ex)
        {
            _availability = CapabilityAvailability.Unavailable;
            _logger.LogWarning(ex, "Power policy capability unavailable");
        }
    }

    public async Task<PowerPolicy> GetActivePolicyAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var activeGuid = GetActivePowerScheme();
        if (!activeGuid.HasValue) return PowerPolicy.Balanced;

        return _policyGuids.FirstOrDefault(kvp => kvp.Value == activeGuid.Value).Key;
    }

    public async Task<CapabilityResult> SetActivePolicyAsync(
        PowerPolicy policy,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (!_policyGuids.TryGetValue(policy, out var guid))
        {
            return CapabilityResult.InvalidParameter;
        }

        return SetActiveScheme(guid, cancellationToken);
    }

    public CapabilityResult SetActiveScheme(Guid guid, CancellationToken cancellationToken = default)
        => SetActiveScheme(guid, out _, cancellationToken);

    public CapabilityResult SetActiveScheme(Guid guid, out uint? nativeCode, CancellationToken cancellationToken = default,
        Func<bool>? canWrite = null)
    {
        nativeCode = null;
        if (!EnumerateSchemes(cancellationToken).Contains(guid))
        {
            _logger.LogWarning("Power scheme {Guid} not found on this system", guid);
            return CapabilityResult.NotSupported;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (canWrite?.Invoke() == false) return CapabilityResult.UnknownError;
            var result = PowerSetActiveScheme(IntPtr.Zero, ref guid);
            nativeCode = result;
            if (result == 0) // ERROR_SUCCESS
            {
                return GetActivePowerScheme() == guid ? CapabilityResult.Success : CapabilityResult.UnknownError;
            }
            else
            {
                _logger.LogError("Failed to set power scheme {Guid}, error: {Error}", guid, result);
                return result switch
                {
                    5 or 1260 => CapabilityResult.AccessDenied, // ERROR_ACCESS_DENIED
                    _ => CapabilityResult.UnknownError
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Exception setting power scheme {Guid}", guid);
            return CapabilityResult.UnknownError;
        }
    }

    public Task<IReadOnlyList<PowerPolicy>> GetAvailablePoliciesAsync(CancellationToken cancellationToken = default)
    {
        var schemes = EnumerateSchemes(cancellationToken);
        return Task.FromResult<IReadOnlyList<PowerPolicy>>(
            _policyGuids.Where(pair => schemes.Contains(pair.Value)).Select(pair => pair.Key).ToArray());
    }

    public bool IsPolicySupported(PowerPolicy policy) =>
        HasScheme(policy) || (PowerModes.ContainsKey(policy) && IsBalancedSchemeActive &&
            (ReadPowerMode(PowerSource.AC).HasValue || ReadPowerMode(PowerSource.Battery).HasValue));

    public bool IsBalancedSchemeActive => GetActivePowerScheme() == _policyGuids[PowerPolicy.Balanced];

    public bool HasScheme(PowerPolicy policy) =>
        _policyGuids.TryGetValue(policy, out var guid) && EnumerateSchemes().Contains(guid);

    public bool TryGetModeId(PowerPolicy policy, out Guid id) => PowerModes.TryGetValue(policy, out id);

    public Guid? ReadPowerMode(PowerSource source)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || source == PowerSource.Unknown)
            return null;

        try
        {
            Guid id;
            var result = source == PowerSource.AC
                ? PowerGetUserConfiguredACPowerMode(out id)
                : PowerGetUserConfiguredDCPowerMode(out id);
            return result == 0 ? id : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public CapabilityResult SetPowerMode(PowerSource source, Guid mode)
        => SetPowerMode(source, mode, out _);

    public CapabilityResult SetPowerMode(PowerSource source, Guid mode, out uint? nativeCode)
    {
        nativeCode = null;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || source == PowerSource.Unknown)
            return CapabilityResult.NotSupported;

        try
        {
            var result = source == PowerSource.AC
                ? PowerSetUserConfiguredACPowerMode(ref mode)
                : PowerSetUserConfiguredDCPowerMode(ref mode);
            nativeCode = result;
            return result switch
            {
                0 => ReadPowerMode(source) == mode ? CapabilityResult.Success : CapabilityResult.UnknownError,
                5 or 1260 => CapabilityResult.AccessDenied,
                50 or 87 or 120 or 1168 => CapabilityResult.NotSupported,
                _ => CapabilityResult.UnknownError
            };
        }
        catch (EntryPointNotFoundException)
        {
            return CapabilityResult.NotSupported;
        }
    }

    public string DescribeActivePower(PowerSource source)
    {
        if (GetActivePowerScheme() is not Guid scheme) return "Unavailable";

        if (scheme == _policyGuids[PowerPolicy.Balanced] && ReadPowerMode(source) is Guid mode)
            return DescribeMode(mode);

        foreach (var (policy, id) in _policyGuids)
            if (id == scheme) return $"{DescribePolicy(policy)} scheme";
        return "Custom power scheme";
    }

    public static string DescribePolicy(PowerPolicy policy) => policy switch
    {
        PowerPolicy.PowerSaver => "Power Saver",
        PowerPolicy.HighPerformance => "High Performance",
        PowerPolicy.UltimatePerformance => "Ultimate Performance",
        _ => "Balanced"
    };

    public static string DescribeMode(Guid id) =>
        id == PowerModes[PowerPolicy.PowerSaver] ? "Best power efficiency mode" :
        id == PowerModes[PowerPolicy.HighPerformance] ? "Best performance mode" :
        id == Guid.Empty ? "Balanced power mode" : "Custom power mode";

    public bool TryGetSchemeId(PowerPolicy policy, out Guid schemeId) => _policyGuids.TryGetValue(policy, out schemeId);

    public Guid? GetActivePowerScheme()
    {
        try
        {
            IntPtr schemePtr = IntPtr.Zero;
            var result = PowerGetActiveScheme(IntPtr.Zero, out schemePtr);
            if (result == 0 && schemePtr != IntPtr.Zero)
            {
                var guid = Marshal.PtrToStructure<Guid>(schemePtr);
                LocalFree(schemePtr);
                return guid;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to get active power scheme");
        }
        return null;
    }

    public static HashSet<Guid> EnumerateSchemes(CancellationToken cancellationToken = default)
    {
        const uint accessScheme = 16;
        var schemes = new HashSet<Guid>();
        for (uint index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint size = 16;
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, accessScheme, index, out var guid, ref size) != 0)
                return schemes;
            schemes.Add(guid);
        }
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Windows Power Management APIs (PowerGetActiveScheme, PowerSetActiveScheme)",
            new Dictionary<string, object>
            {
                ["policies"] = GetAvailablePoliciesAsync().GetAwaiter().GetResult().Select(p => p.ToString()).ToArray(),
                ["api"] = "powrprof.dll"
            });
    }

    // P/Invoke
    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootKey, IntPtr scheme, IntPtr subgroup,
        uint accessor, uint index, out Guid buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
