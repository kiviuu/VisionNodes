using System.Text.Json;

namespace VisionNodes.Core.Serialization;

/// <summary>
/// Reads and writes <see cref="GraphDocument"/> files.
/// Ported from SmartExchanger (Services/GraphPersistenceService.cs): only the part
/// that does not depend on the node model (file IO + structural validation).
/// Turning a document into a live graph will live next to the graph model.
/// </summary>
public static class GraphDocumentFile
{
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Saves atomically: writes to a temporary file first and then replaces the target,
    /// so a crash or cancellation mid-write never leaves a half-written project.
    /// </summary>
    public static async Task SaveAsync(string filePath, GraphDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(document);
        Validate(document);

        string fullFilePath = Path.GetFullPath(filePath);
        string directory = Path.GetDirectoryName(fullFilePath)
            ?? throw new InvalidOperationException("The project path does not contain a directory.");
        Directory.CreateDirectory(directory);

        string temporaryFilePath = fullFilePath + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryFilePath, FileMode.Create, FileAccess.Write,
                             FileShare.None, BufferSize, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, document, GraphJsonOptions.Instance, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryFilePath, fullFilePath, overwrite: true);
        }
        finally
        {
            // Only exists here if something above failed.
            if (File.Exists(temporaryFilePath))
            {
                File.Delete(temporaryFilePath);
            }
        }
    }

    /// <summary>
    /// Loads and structurally validates a document.
    /// Throws <see cref="InvalidDataException"/> for malformed content, so callers
    /// (UI / CLI) can catch a single exception type and show a friendly message.
    /// </summary>
    public static async Task<GraphDocument> LoadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        GraphDocument document;
        try
        {
            await using var stream = new FileStream(Path.GetFullPath(filePath), FileMode.Open, FileAccess.Read,
                FileShare.Read, BufferSize, useAsync: true);

            document = await JsonSerializer.DeserializeAsync<GraphDocument>(stream, GraphJsonOptions.Instance, cancellationToken)
                ?? throw new InvalidDataException("The selected project file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The selected file does not contain a valid VisionNodes project.", ex);
        }

        Validate(document);
        return document;
    }

    /// <summary>
    /// Checks the document's structure only (ids, required fields, version).
    /// Graph rules (port types, one connection per input, no cycles) belong to the
    /// graph model and are checked when the document is turned into a graph.
    /// </summary>
    public static void Validate(GraphDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.FormatVersion != GraphDocument.CurrentFormatVersion)
        {
            throw new NotSupportedException(
                $"Project format version '{document.FormatVersion}' is not supported. " +
                $"Supported version: {GraphDocument.CurrentFormatVersion}.");
        }

        // The JSON may contain "nodes": null, which overrides the initializer.
        if (document.Nodes is null)
        {
            throw new InvalidDataException("The project does not contain a node collection.");
        }
        if (document.Connections is null)
        {
            throw new InvalidDataException("The project does not contain a connection collection.");
        }

        var nodeIds = new HashSet<Guid>();
        foreach (NodeDocument node in document.Nodes)
        {
            if (node is null)
            {
                throw new InvalidDataException("The project contains an empty node entry.");
            }
            if (node.Id == Guid.Empty)
            {
                throw new InvalidDataException("The project contains a node with an empty identifier.");
            }
            if (!nodeIds.Add(node.Id))
            {
                throw new InvalidDataException($"The project contains duplicated node identifier '{node.Id}'.");
            }
            if (string.IsNullOrWhiteSpace(node.TypeId))
            {
                throw new InvalidDataException($"Node '{node.Id}' does not contain a type identifier.");
            }
            if (!double.IsFinite(node.X) || !double.IsFinite(node.Y))
            {
                throw new InvalidDataException($"Node '{node.Id}' contains an invalid location.");
            }
            if (node.State.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                throw new InvalidDataException($"Node '{node.Id}' does not contain a state object.");
            }
        }

        foreach (ConnectionDocument connection in document.Connections)
        {
            if (connection is null)
            {
                throw new InvalidDataException("The project contains an empty connection entry.");
            }
            if (connection.SourceNodeId == Guid.Empty || connection.TargetNodeId == Guid.Empty)
            {
                throw new InvalidDataException("The project contains a connection with an empty node identifier.");
            }
            if (string.IsNullOrWhiteSpace(connection.SourcePortId) || string.IsNullOrWhiteSpace(connection.TargetPortId))
            {
                throw new InvalidDataException("The project contains a connection with an empty port identifier.");
            }
            // New vs SmartExchanger: catch dangling references here, at the document level,
            // instead of later while building nodes.
            if (!nodeIds.Contains(connection.SourceNodeId) || !nodeIds.Contains(connection.TargetNodeId))
            {
                throw new InvalidDataException("The project contains a connection to a node that does not exist.");
            }
        }

        if (document.Frames is null)
        {
            throw new InvalidDataException("The project contains \"frames\": null instead of a list.");
        }
        var frameIds = new HashSet<Guid>();
        foreach (FrameDocument frame in document.Frames)
        {
            if (frame is null || frame.Id == Guid.Empty || !frameIds.Add(frame.Id))
            {
                throw new InvalidDataException("The project contains a frame without a unique identifier.");
            }
            if (!double.IsFinite(frame.X) || !double.IsFinite(frame.Y) ||
                !(frame.Width > 0 && double.IsFinite(frame.Width)) || !(frame.Height > 0 && double.IsFinite(frame.Height)))
            {
                throw new InvalidDataException($"Frame '{frame.Id}' has an invalid position or size.");
            }
        }
    }
}
