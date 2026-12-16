namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

public interface IPanelBrightnessProvider
{
    PanelBrightness? Read(string? instanceId = null);
    CapabilityResult Write(string instanceId, byte brightness);
}

public sealed record PanelBrightness(string InstanceId, byte Current, IReadOnlyList<byte> Levels);
