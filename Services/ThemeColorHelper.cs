using System;

namespace NetSpeedWidget.Services;

/// <summary>Shared color conversion helpers for UI and native rendering.</summary>
internal static class ThemeColorHelper
{
    public static Windows.UI.Color ToColor(string hexColor)
    {
        var color = hexColor.TrimStart('#');

        return Windows.UI.Color.FromArgb(
            255,
            Convert.ToByte(color.Substring(0, 2), 16),
            Convert.ToByte(color.Substring(2, 2), 16),
            Convert.ToByte(color.Substring(4, 2), 16));
    }
}
