namespace Veltrix.Core.Models;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;
using System;

// Converters moved to Core.Models - linked from UI project
// Activity type to color brush converter
public sealed class ActivityToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is ActivityType type)
        {
            return type switch
            {
                ActivityType.Reading => new SolidColorBrush(Colors.IndianRed),
                ActivityType.Video => new SolidColorBrush(Colors.CornflowerBlue),
                ActivityType.Social => new SolidColorBrush(Colors.MediumOrchid),
                ActivityType.Coding => new SolidColorBrush(Colors.MediumSeaGreen),
                ActivityType.Compilation => new SolidColorBrush(Colors.Goldenrod),
                ActivityType.AiInference => new SolidColorBrush(Colors.MediumVioletRed),
                ActivityType.Gaming => new SolidColorBrush(Colors.Orange),
                ActivityType.Idle => new SolidColorBrush(Colors.Gray),
                _ => new SolidColorBrush(Colors.DarkGray)
            };
        }
        return new SolidColorBrush(Colors.DarkGray);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// Activity type to display string converter
public sealed class ActivityToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is ActivityType type)
        {
            return type switch
            {
                ActivityType.Reading => "📖 Reading",
                ActivityType.Video => "🎬 Video",
                ActivityType.Social => "💬 Social",
                ActivityType.Coding => "💻 Coding",
                ActivityType.Compilation => "⚙️ Compiling",
                ActivityType.AiInference => "🤖 AI Inference",
                ActivityType.Gaming => "🎮 Gaming",
                ActivityType.Idle => "💤 Idle",
                _ => "❓ Unknown"
            };
        }
        return "❓ Unknown";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// Percentage to string converter
public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is double d)
        {
            return $"{d:F0}%";
        }
        if (value is int i)
        {
            return i < 0 ? "Unavailable" : $"{i}%";
        }
        return "—%";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// Thermal state to color brush converter
public sealed class ThermalToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is ThermalState state)
        {
            return state switch
            {
                ThermalState.Cool => new SolidColorBrush(Colors.Green),
                ThermalState.Warm => new SolidColorBrush(Colors.Orange),
                ThermalState.Hot => new SolidColorBrush(Colors.Red),
                ThermalState.Critical => new SolidColorBrush(Colors.DarkRed),
                _ => new SolidColorBrush(Colors.Gray)
            };
        }
        return new SolidColorBrush(Colors.Gray);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// Bool to brush converter (parameter: "trueColor;falseColor")
public sealed class BoolToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && parameter is string colors)
        {
            var parts = colors.Split(';');
            if (parts.Length == 2)
            {
                return new SolidColorBrush(ParseColor(parts[b ? 0 : 1]));
            }
        }
        return new SolidColorBrush(Colors.Gray);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }

    private static Windows.UI.Color ParseColor(string hex)
    {
        var digits = hex.AsSpan().Trim();
        if (digits.StartsWith("#", StringComparison.Ordinal))
            digits = digits[1..];

        return digits.Length == 6 && uint.TryParse(digits, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var rgb)
            ? Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : Colors.Gray;
    }
}

// Bool to string converter (parameter: "trueString;falseString")
public sealed class BoolToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b)
        {
            if (parameter is string strings)
            {
                var parts = strings.Split(';');
                if (parts.Length == 2)
                {
                    return b ? parts[0] : parts[1];
                }
            }
            return b ? "Yes" : "No";
        }
        return "No";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// Time ago converter
public sealed class TimeAgoConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is DateTimeOffset dto)
        {
            var diff = DateTimeOffset.UtcNow - dto;
            return diff.TotalMinutes < 1 ? "just now" :
                   diff.TotalMinutes < 60 ? $"{(int)diff.TotalMinutes}m ago" :
                   diff.TotalHours < 24 ? $"{(int)diff.TotalHours}h ago" :
                   $"{(int)diff.TotalDays}d ago";
        }
        return "—";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

// DateTime to string converter
public sealed class DateTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is DateTimeOffset dto)
        {
            return dto.ToLocalTime().ToString("MM/dd HH:mm:ss");
        }
        return "—";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}
