using System.Text.Json.Nodes;
using DisplayUnplug.Core.Displays;

namespace DisplayUnplug.Core.Diagnostics;

public static class DisplayLogData
{
    public static JsonObject From(DisplaySnapshot snapshot) => new()
    {
        ["displays"] = new JsonArray(snapshot.Displays.Select(d => (JsonNode)new JsonObject
        {
            ["id"] = Redactor.DevicePath(d.DevicePath),
            ["name"] = d.Name,
            ["connector"] = d.Connector,
            ["active"] = d.IsActive,
            ["primary"] = d.IsPrimary,
            ["position"] = d.Mode is { } p ? $"{p.X},{p.Y}" : null,
            ["size"] = d.Mode is { } s ? $"{s.Width}x{s.Height}" : null,
            ["refresh"] = d.Mode is { } r ? $"{r.Refresh.Numerator}/{r.Refresh.Denominator}" : null,
            ["rotation"] = d.Mode?.Rotation.ToString(),
            ["hdr"] = d.Hdr is { } h ? (h.Enabled ? "on" : h.Supported ? "off" : "unsupported") : null,
            ["dolbyVision"] = d.DolbyVision,
        }).ToArray()),
    };
}
