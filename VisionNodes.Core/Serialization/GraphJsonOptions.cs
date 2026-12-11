using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionNodes.Core.Serialization;

/// <summary>
/// Shared <see cref="JsonSerializerOptions"/> for graph files and node states.
/// </summary>
public static class GraphJsonOptions
{
    // One cached instance: JsonSerializerOptions caches type metadata internally,
    // so creating a new instance per call would be noticeably slower.
    public static JsonSerializerOptions Instance { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        // Enums as names ("Ellipse") instead of numbers: files stay readable and
        // survive reordering of enum members.
        options.Converters.Add(new JsonStringEnumConverter());

        // Frozen: the instance is shared and public, so no caller may change it.
        options.MakeReadOnly(populateMissingResolver: true);

        return options;
    }
}
