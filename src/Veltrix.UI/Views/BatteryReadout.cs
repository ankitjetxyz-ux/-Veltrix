namespace Veltrix.UI.Views;

using System.Runtime.InteropServices;
using Windows.Devices.Power;

internal static class BatteryReadout
{
    public static string Read()
    {
        try
        {
            var report = Battery.AggregateBattery.GetReport();
            var readings = new List<string>(2);
            if (report.FullChargeCapacityInMilliwattHours is > 0 and var full &&
                report.DesignCapacityInMilliwattHours is > 0 and var design)
                readings.Add($"{100d * full / design:0}% of design capacity");
            if (report.ChargeRateInMilliwatts is { } rate && rate != int.MinValue)
                readings.Add(rate == 0 ? "0 W" : $"{Math.Abs(rate / 1000d):0.#} W {(rate > 0 ? "charging" : "discharging")}");
            return string.Join(" · ", readings);
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException or NotSupportedException)
        {
            return "";
        }
    }
}