namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Capability for managing display settings.
/// </summary>
public interface IDisplayCapability : ICapability
{
    /// <summary>Gets the current display profile.</summary>
    Task<DisplayProfile> GetCurrentProfileAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets the display profile.</summary>
    Task<CapabilityResult> SetProfileAsync(
        DisplayProfile profile,
        int? brightnessPercent = null,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the current brightness percentage (0-100).</summary>
    Task<int?> GetBrightnessAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets the brightness percentage (0-100).</summary>
    Task<CapabilityResult> SetBrightnessAsync(
        int brightnessPercent,
        CancellationToken cancellationToken = default);

    /// <summary>Checks if a display profile is supported.</summary>
    bool IsProfileSupported(DisplayProfile profile);

    /// <summary>Checks if brightness control is supported.</summary>
    bool IsBrightnessSupported { get; }
}

/// <summary>
/// Display capability information.
/// </summary>
public sealed record DisplayInfo(
    bool BrightnessSupported,
    IReadOnlyList<DisplayProfile> SupportedProfiles,
    int? CurrentBrightness,
    DisplayProfile CurrentProfile
);