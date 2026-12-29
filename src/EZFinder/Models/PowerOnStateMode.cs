using System.Text.Json;

namespace EZFinder.Models;

public enum PowerOnStateMode
{
    KeepCurrent = -1,
    Off = 0,
    On = 1,
    LastSaved = 3
}

public static class PowerOnStateHelper
{
    public static string FormatShortLabel(int? rawState) => rawState switch
    {
        0 => "Power-On: OFF (0)",
        1 => "Power-On: ON (1)",
        2 => "Power-On: Toggle (2)",
        3 => "Power-On: Last Saved (3)",
        4 => "Power-On: Always ON (4)",
        5 => "Power-On: Pulse ON (5)",
        _ => string.Empty
    };

    public static string FormatBadgeText(int? rawState) => rawState switch
    {
        0 => "OFF (0)",
        1 => "ON (1)",
        2 => "Toggle (2)",
        3 => "Last (3)",
        4 => "Always ON",
        5 => "Pulse ON",
        _ => string.Empty
    };

    public static string FormatCategory(int? rawState) => rawState switch
    {
        0 => "Off",
        1 or 4 => "On",
        3 => "Last",
        _ => "Other"
    };

    public static string FormatTargetName(PowerOnStateMode mode) => mode switch
    {
        PowerOnStateMode.KeepCurrent => "Keep Current",
        PowerOnStateMode.Off => "OFF after outage (0)",
        PowerOnStateMode.LastSaved => "Last Saved State (3)",
        PowerOnStateMode.On => "ON after outage (1)",
        _ => "Keep Current"
    };

    public static bool TryParsePowerOnStateResponse(string? json, out int actualState)
    {
        actualState = -1;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals("PowerOnState", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out actualState))
                    return true;

                if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out actualState))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
