using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using static VisionNodes.Core.Export.Python.PythonCode;

namespace VisionNodes.Core.Export.Python;

/// <summary>
/// Turns a selection of nodes into a Python script: <c>def pipeline(inputs) -> dict of results</c>, groups as
/// functions of their own, the helper functions it needs, and a command line that runs it on a file or a folder.
/// </summary>
/// <remarks>
/// <para>
/// The shape of the script follows the graph: one block of statements per node, in the order the app evaluates
/// them, each under a "# Node title" comment. Wires that ENTER the selection become the parameters of pipeline()
/// (a Load image / Image folder node in the selection too); wires that LEAVE it - or, without such wires, the
/// outputs nobody inside uses - become the results.
/// </para>
/// <para>
/// The app's rules are kept: a node with an unconnected input is skipped (its outputs are None), a bypassed node
/// passes its input on. Errors are not swallowed: where the app shows a red node, the script raises.
/// </para>
/// </remarks>
public static class PythonExporter
{
    /// <summary>Node types whose script result may differ from the app's, with the reason (highlighted for the user).</summary>
    public static IReadOnlyDictionary<Type, string> MayDiffer => PythonEmitters.MayDiffer;

    /// <summary>
    /// Node types with a Python translation. Load image, Image folder, Output and groups are handled by the exporter
    /// itself (parameters, results, functions).
    /// </summary>
    public static IReadOnlyCollection<Type> TranslatedNodeTypes => PythonEmitters.NodeTypes;

    /// <param name="root">The main graph (types are resolved in it, groups included).</param>
    /// <param name="level">The graph the selection lies in: the main graph or the content of an open group.</param>
    /// <param name="nodeIds">The selected nodes of <paramref name="level"/>; empty = all of them.</param>
    /// <exception cref="ArgumentException">Nothing to export.</exception>
    public static PythonExportResult Export(Graph root, Graph level, IReadOnlyCollection<Guid> nodeIds, NodeRegistry registry,
        PythonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(nodeIds);
        ArgumentNullException.ThrowIfNull(registry);
        return new Exporter(root, level, registry, options ?? new PythonExportOptions()).Run(nodeIds);
    }

    /// <summary>One export: the state collected while the script is written.</summary>
    private sealed class Exporter(Graph root, Graph level, NodeRegistry registry, PythonExportOptions options)
    {
        private readonly GraphSnapshot _snapshot = root.CreateSnapshot();
        private readonly ScriptParts _parts = new();
        private readonly Dictionary<Guid, string> _functionNames = new();
        private readonly List<(GroupNode Group, CodeWriter Code)> _functions = new();
        private readonly List<PendingNote> _notes = new();
        private readonly HashSet<string> _moduleNames = new(StringComparer.Ordinal);

        public PythonExportResult Run(IReadOnlyCollection<Guid> nodeIds)
        {
            List<Node> members = level.Nodes
                .Where(n => n is not (GroupInputNode or GroupOutputNode))
                .Where(n => nodeIds.Count == 0 || nodeIds.Contains(n.Id))
                .ToList();
            if (members.Count == 0)
            {
                throw new ArgumentException("Nothing to export: select at least one node.", nameof(nodeIds));
            }

            // Group functions first get their names: no variable anywhere may shadow them.
            foreach (GroupNode group in Groups(members))
            {
                _functionNames[group.Id] = TakeModuleName(group.Name);
            }

            Pipeline pipeline = WritePipeline(members);
            CodeWriter? main = options.IncludeCommandLine ? WriteMain(pipeline) : null;
            return Assemble(pipeline, main, members.Count);
        }

        // ---- the pipeline function ----

        private sealed record Parameter(string Name, OutputRef Source, PortType Type, string? DefaultPath, string? Filter)
        {
            /// <summary>Set when the parameter comes from a Video node (its image, frame or time output).</summary>
            public VideoNode? Video { get; init; }

            /// <summary>Set when the parameter is a Camera node's picture: the command line then runs live.</summary>
            public CameraNode? Camera { get; init; }

            /// <summary>How the source node turns 16-bit images into 8 bits (Load image, Image folder).</summary>
            public DeepImageConversion DeepImages { get; init; }

            /// <summary>Set when the parameter is a Ground truth node's objects: the command line reads them per image.</summary>
            public GroundTruthNode? GroundTruth { get; init; }

            /// <summary>
            /// A Video / Camera node's Moving objects or Background: computed by the command line from the frames
            /// (background subtraction), not read from a file of its own.
            /// </summary>
            public bool IsBackgroundOutput => (Video is not null || Camera is not null) &&
                                              Source.PortId is VideoNode.MovingPort or VideoNode.BackgroundPort;
        }

        /// <summary>The background model's constructor call for the script.</summary>
        private string BackgroundModel(BackgroundSettings settings)
        {
            _parts.UseHelper("_background_model");
            return $"_background_model({String(settings.Method.ToString())}, {Int(settings.History)}, {Float(settings.Threshold)}, " +
                   $"{Bool(settings.Shadows == ShadowHandling.Ignored)})";
        }

        /// <summary>", \"full\"" for _read_image's 16-bit argument; nothing for the default (the script stays short).</summary>
        private static string DeepArgument(DeepImageConversion deep) => deep switch
        {
            DeepImageConversion.FullRange => ", \"full\"",
            DeepImageConversion.Divide => ", \"divide\"",
            _ => ""
        };

        // Nodes that READ the data the pipeline works on: in pipeline() they become its parameters.
        private static bool IsSource(Node node) => node is LoadImageNode or ImageFolderNode or VideoNode or CameraNode or GroundTruthNode;

        private sealed record Result(string Name, string Expression, PortType Type, OutputNode? Output)
        {
            /// <summary>Set for the "dataset" result: (image, [labels per class]) - what the Dataset node writes.</summary>
            public DatasetNode? Dataset { get; init; }
        }

        private sealed record Pipeline(CodeWriter Code, List<Parameter> Parameters, List<Result> Results);

        private Pipeline WritePipeline(List<Node> members)
        {
            var body = new CodeWriter { Indent = 1 };
            PythonNames names = ScopeNames();
            var parameters = new List<Parameter>();
            var parameterOf = new Dictionary<OutputRef, string>();

            // A wire from outside the selection (or a selected Load image / Image folder): a parameter of pipeline().
            string ParameterFor(OutputRef source, Node sourceNode)
            {
                if (parameterOf.TryGetValue(source, out string? existing))
                {
                    return existing;
                }
                // Moving objects / Background come from the frames: the frame itself is the pipeline's first parameter
                // (the command line reads it), even when only the mask is used.
                if (sourceNode is VideoNode or CameraNode && source.PortId is VideoNode.MovingPort or VideoNode.BackgroundPort)
                {
                    ParameterFor(new OutputRef(sourceNode.Id, VideoNode.OutputPort), sourceNode);
                }
                string wanted = sourceNode switch
                {
                    LoadImageNode or ImageFolderNode => "image",
                    CameraNode => source.PortId switch { CameraNode.MovingPort => "moving", CameraNode.BackgroundPort => "background", _ => "image" },
                    GroundTruthNode => "truth",
                    VideoNode => source.PortId switch
                    {
                        VideoNode.FramePort => "frame", VideoNode.TimePort => "time", VideoNode.MovingPort => "moving",
                        VideoNode.BackgroundPort => "background", _ => "image"
                    },
                    GroupInputNode => sourceNode.FindOutput(source.PortId)!.DisplayName,
                    _ => OutputName(sourceNode, source.PortId)
                };
                string name = names.Take(wanted);
                parameterOf[source] = name;
                parameters.Add(new Parameter(name, source, TypeOf(source),
                    sourceNode switch
                    {
                        LoadImageNode load => load.FilePath,
                        ImageFolderNode folder => folder.Folder,
                        VideoNode video => video.FilePath,
                        GroundTruthNode truth => truth.Folder,
                        _ => null
                    },
                    (sourceNode as ImageFolderNode)?.Filter)
                {
                    Video = sourceNode as VideoNode,
                    Camera = sourceNode as CameraNode,
                    GroundTruth = sourceNode as GroundTruthNode,
                    DeepImages = sourceNode switch
                    {
                        LoadImageNode load => load.DeepImages,
                        ImageFolderNode folder => folder.DeepImages,
                        _ => DeepImageConversion.Stretch
                    }
                });
                return name;
            }

            var scope = new Scope(level, members, names, body,
                Outside: wire => ParameterFor(new OutputRef(wire.SourceNodeId, wire.SourcePortId), level.FindNode(wire.SourceNodeId)!),
                // A Ground truth node's mask is its objects > 0: ONE parameter (the objects) serves both outputs.
                Source: (node, port) => node is GroundTruthNode && port == GroundTruthNode.MaskPort
                    ? $"((({ParameterFor(new OutputRef(node.Id, GroundTruthNode.LabelsPort), node)}) > 0).astype(np.uint8) * 255)"
                    : ParameterFor(new OutputRef(node.Id, port), node),
                IsPipeline: true);
            Dictionary<OutputRef, string?> values = WriteScope(scope);

            List<Result> results = Results(members, values, scope.OutputNodes);
            if (scope.DatasetNodes.Count == 1)
            {
                (DatasetNode node, string? image, List<string?> labels) = scope.DatasetNodes[0];
                results.Add(new Result("dataset", $"({image ?? "None"}, [{string.Join(", ", labels.Select(l => l ?? "None"))}])",
                    PortType.Table, null) { Dataset = node });
            }
            else if (scope.DatasetNodes.Count > 1)
            {
                _notes.Add(new PendingNote(PythonNoteKind.Warning,
                    "Several Dataset nodes: the command line writes no data set (the app's batch run also needs exactly one).",
                    body, 1, 1));
            }
            return new Pipeline(body, parameters, results);
        }

        /// <summary>
        /// What pipeline() returns. With an Output node: its image plus every number and table (like the app's batch
        /// run, which saves the image and writes the numbers into measurements.csv). Without one: what leaves the
        /// selection through wires - or, when nothing does, every output nobody inside uses.
        /// </summary>
        private List<Result> Results(List<Node> members, Dictionary<OutputRef, string?> values, List<(OutputNode Node, string? Expression)> outputs)
        {
            var memberIds = members.Select(n => n.Id).ToHashSet();
            var leaving = level.Connections
                .Where(c => memberIds.Contains(c.SourceNodeId) && !memberIds.Contains(c.TargetNodeId))
                .Select(c => new OutputRef(c.SourceNodeId, c.SourcePortId))
                .ToHashSet();
            var used = level.Connections
                .Where(c => memberIds.Contains(c.SourceNodeId) && memberIds.Contains(c.TargetNodeId))
                .Select(c => new OutputRef(c.SourceNodeId, c.SourcePortId))
                .ToHashSet();

            var results = new List<Result>();
            bool withOutput = outputs.Count > 0, anyLeaving = leaving.Count > 0;
            foreach (Node node in members.Where(n => !IsSource(n) && n is not (OutputNode or RerouteNode)))
            {
                foreach (PortDefinition port in node.Outputs)
                {
                    var output = new OutputRef(node.Id, port.Id);
                    bool wanted = withOutput ? port.Type is PortType.Number or PortType.Table
                        : anyLeaving ? leaving.Contains(output)
                        : !used.Contains(output);
                    if (wanted)
                    {
                        string? expression = values.GetValueOrDefault(output);
                        results.Add(new Result(expression ?? Identifier(OutputName(node, port.Id)), expression ?? "None",
                            TypeOf(output), null));
                    }
                }
            }
            foreach ((OutputNode node, string? expression) in outputs)
            {
                Connection? feeding = level.GetInputConnection(node.Id, OutputNode.InputPort);
                PortType type = feeding is null ? PortType.Image : TypeOf(new OutputRef(feeding.SourceNodeId, feeding.SourcePortId));
                results.Add(new Result(outputs.Count == 1 ? "output" : $"output_{results.Count(r => r.Output is not null) + 1}",
                    expression ?? "None", type, node));
            }
            return results.OrderBy(r => r.Output is null).ToList(); // the Output's image first (a stable sort)
        }

        // ---- one graph level: the pipeline or a group's content ----

        /// <param name="Outside">The Python expression of a wire coming from outside this scope.</param>
        /// <param name="Source">
        /// For a source node (Load image, Image folder, Video) in the pipeline: the parameter one of its outputs becomes.
        /// </param>
        private sealed record Scope(Graph Graph, List<Node> Members, PythonNames Names, CodeWriter Code,
            Func<Connection, string?> Outside, Func<Node, string, string> Source, bool IsPipeline)
        {
            public List<(OutputNode Node, string? Expression)> OutputNodes { get; } = new();

            /// <summary>Active Dataset nodes of the pipeline with the Python expressions of their inputs.</summary>
            public List<(DatasetNode Node, string? Image, List<string?> Labels)> DatasetNodes { get; } = new();
        }

        /// <summary>
        /// Writes the statements of every member node, in the app's evaluation order. Returns the Python variable of
        /// every output (null = None: the app would have no value there).
        /// </summary>
        private Dictionary<OutputRef, string?> WriteScope(Scope scope)
        {
            var values = new Dictionary<OutputRef, string?>();
            var memberIds = scope.Members.Select(n => n.Id).ToHashSet();
            List<Connection> inside = scope.Graph.Connections
                .Where(c => memberIds.Contains(c.SourceNodeId) && memberIds.Contains(c.TargetNodeId))
                .ToList();

            string? InputOf(Node node, PortDefinition input)
            {
                Connection? wire = scope.Graph.GetInputConnection(node.Id, input.Id);
                if (wire is null)
                {
                    return null;
                }
                if (!memberIds.Contains(wire.SourceNodeId))
                {
                    return scope.Outside(wire);
                }
                // A source node in the pipeline: the output in use becomes a parameter - only when something uses it,
                // so a video's frame number appears in pipeline() only if the graph needs it.
                Node source = scope.Graph.FindNode(wire.SourceNodeId)!;
                return scope.IsPipeline && IsSource(source)
                    ? scope.Source(source, wire.SourcePortId)
                    : values[new OutputRef(wire.SourceNodeId, wire.SourcePortId)];
            }

            bool first = true;
            foreach (Node node in TopologicalSort.Layers(scope.Members, inside).SelectMany(layer => layer))
            {
                if (node is RerouteNode reroute)
                {
                    // Only a point on a wire: its output IS its input - no statement at all.
                    values[new OutputRef(reroute.Id, RerouteNode.OutputPort)] = InputOf(reroute, reroute.Inputs[0]);
                    continue;
                }
                if (IsSource(node) && scope.IsPipeline)
                {
                    continue; // parameters of pipeline(), created when used (InputOf): nothing to compute
                }
                if (!first)
                {
                    scope.Code.Line();
                }
                first = false;
                int start = scope.Code.Count + 1;
                WriteNode(scope, node, port => InputOf(node, port), values);
                int end = scope.Code.Count;

                if (node is not GroupNode && !node.IsBypassed && PythonEmitters.Find(node)?.MayDiffer is { } reason)
                {
                    _notes.Add(new PendingNote(PythonNoteKind.MayDiffer, $"{TitleOf(node)}: {reason}", scope.Code, start, end));
                }
            }
            return values;
        }

        private void WriteNode(Scope scope, Node node, Func<PortDefinition, string?> inputOf, Dictionary<OutputRef, string?> values)
        {
            CodeWriter code = scope.Code;
            string title = TitleOf(node);
            Dictionary<string, string> outputs = node.Outputs.ToDictionary(p => p.Id, p => scope.Names.Take(OutputName(node, p.Id)));
            void SetAll(string? expression)
            {
                foreach (PortDefinition port in node.Outputs)
                {
                    values[new OutputRef(node.Id, port.Id)] = expression is null ? null : outputs[port.Id];
                }
            }
            // Video / Camera with Background None: their Moving objects / Background have no value.
            void NoBackgroundOutputs()
            {
                values[new OutputRef(node.Id, VideoNode.MovingPort)] = null;
                values[new OutputRef(node.Id, VideoNode.BackgroundPort)] = null;
            }

            switch (node)
            {
                case OutputNode output when scope.IsPipeline:
                    scope.OutputNodes.Add((output, inputOf(output.Inputs[0])));
                    code.Line($"# {CommentText(title)}: returned as \"output\"");
                    return;

                case OutputNode:
                    code.Line("# Output (inside a group: only the main graph's Output counts - left out)");
                    return;

                case DatasetNode dataset when scope.IsPipeline && !dataset.IsBypassed:
                    // Its inputs are also returned by pipeline(): the command line writes the data set from them.
                    // (No return: the node's own outputs - preview, count - are translated below as usual.)
                    scope.DatasetNodes.Add((dataset, inputOf(dataset.FindInput(DatasetNode.ImagePort)!),
                        dataset.ClassInputs.Select(inputOf).ToList()));
                    break;

                case LoadImageNode load:
                    code.Line($"# {CommentText(title)}");
                    _parts.UseHelper("_read_image");
                    code.Line($"{outputs[LoadImageNode.OutputPort]} = _read_image({String(load.FilePath)}{DeepArgument(load.DeepImages)})");
                    SetAll("read");
                    return;

                case VideoNode video:
                    code.Line($"# {CommentText(title)} (inside a group: the frame the app previews)");
                    if (video.BackgroundSettings.IsOn)
                    {
                        _parts.UseHelper("_read_video_frame_background");
                        code.Line($"{outputs[VideoNode.OutputPort]}, {outputs[VideoNode.TimePort]}, {outputs[VideoNode.MovingPort]}, " +
                                  $"{outputs[VideoNode.BackgroundPort]} = _read_video_frame_background({String(video.FilePath)}, " +
                                  $"{Int(video.PreviewFrame)}, {BackgroundModel(video.BackgroundSettings)}, {Int(video.WarmUp)})");
                    }
                    else
                    {
                        _parts.UseHelper("_read_video_frame");
                        code.Line($"{outputs[VideoNode.OutputPort]}, {outputs[VideoNode.TimePort]} = " +
                                  $"_read_video_frame({String(video.FilePath)}, {Int(video.PreviewFrame)})");
                    }
                    code.Line($"{outputs[VideoNode.FramePort]} = {Float(video.PreviewFrame)}");
                    SetAll("read");
                    if (!video.BackgroundSettings.IsOn)
                    {
                        NoBackgroundOutputs(); // as in the app: nothing there
                    }
                    return;

                case CameraNode camera:
                    code.Line($"# {CommentText(title)} (inside a group: one frame of the camera)");
                    _parts.UseHelper("_read_camera_frame");
                    code.Line($"{outputs[CameraNode.OutputPort]} = _read_camera_frame({Int(camera.Device)}, {Int(camera.Width)}, {Int(camera.Height)})");
                    if (camera.BackgroundSettings.IsOn)
                    {
                        // One frame has no history: the model sees only it (the app's model has watched the camera).
                        _parts.UseHelper("_background_apply");
                        code.Line($"{outputs[CameraNode.MovingPort]}, {outputs[CameraNode.BackgroundPort]} = " +
                                  $"_background_apply({BackgroundModel(camera.BackgroundSettings)}, {outputs[CameraNode.OutputPort]})");
                    }
                    SetAll("read");
                    if (!camera.BackgroundSettings.IsOn)
                    {
                        NoBackgroundOutputs();
                    }
                    return;

                case ImageFolderNode folder:
                    code.Line($"# {CommentText(title)} (inside a group: the image the app previews)");
                    _parts.UseHelper("_read_image");
                    _parts.UseHelper("_image_files");
                    code.Line($"{outputs[ImageFolderNode.OutputPort]} = _read_image(_image_files({String(folder.Folder)}, " +
                              $"{String(folder.Filter)})[{Int(folder.PreviewIndex - 1)}]{DeepArgument(folder.DeepImages)})");
                    SetAll("read");
                    return;
            }

            if (node.IsBypassed)
            {
                code.Line($"# {CommentText(title)} - bypassed: passes its input on unchanged");
                foreach (PortDefinition port in node.Outputs)
                {
                    PortDefinition? through = node.GetBypassInput(port);
                    string? source = through is null ? null : inputOf(through);
                    code.Line($"{outputs[port.Id]} = {source ?? "None"}");
                    values[new OutputRef(node.Id, port.Id)] = source is null ? null : outputs[port.Id];
                }
                return;
            }

            // A group is not skipped as a whole: in the app only the nodes inside that use the missing input are.
            if (node is GroupNode group)
            {
                foreach (PortDefinition input in group.Inputs.Where(input => inputOf(input) is null))
                {
                    _notes.Add(new PendingNote(PythonNoteKind.Warning,
                        $"{title}: input '{input.DisplayName}' has no value - the call passes None, and nodes inside that use it " +
                        "fail in Python (the app skips them).", code, code.Count + 1, code.Count + 2));
                }
                WriteGroupCall(scope, group, inputOf, outputs);
                SetAll("called");
                return;
            }

            // An input without a value: the app skips the node - so does the script.
            // An OPTIONAL input left unconnected is fine (the node gets None there); connected but without a value is not.
            PortDefinition? missing = node.Inputs.FirstOrDefault(input => inputOf(input) is null
                && !(input.Optional && scope.Graph.GetInputConnection(node.Id, input.Id) is null));
            if (missing is not null)
            {
                code.Line($"# {CommentText(title)} - skipped: input '{CommentText(missing.DisplayName)}' has no value");
                code.Line($"{string.Join(" = ", node.Outputs.Select(p => outputs[p.Id]))} = None");
                SetAll(null);
                _notes.Add(new PendingNote(PythonNoteKind.Warning,
                    $"{title}: input '{missing.DisplayName}' has no value (not connected), so the node is skipped - its outputs are None.",
                    code, code.Count - 1, code.Count));
                return;
            }

            code.Line($"# {CommentText(title)}");
            PythonEmitter? emitter = PythonEmitters.Find(node);
            if (emitter is null)
            {
                code.Line($"raise NotImplementedError({String($"'{title}' has no Python translation yet.")})");
                _notes.Add(new PendingNote(PythonNoteKind.Warning, $"{title}: no Python translation - the script raises there.",
                    code, code.Count, code.Count));
                SetAll(null);
                return;
            }
            var context = new NodeEmitContext(node, port => inputOf(node.FindInput(port)!) ?? "None", port => outputs[port], _parts, scope.Names);
            emitter.Emit(context, node);
            // Said in the code too, not only in the window: the script may be read long after it was exported.
            if ((emitter.MayDiffer ?? context.MayDifferReason) is { } differs)
            {
                code.Line($"# NOTE: the result may differ slightly from the app's: {CommentText(differs)}");
            }
            code.AddLines(context.Lines);
            SetAll("computed");
            if (context.MayDifferReason is { } why && emitter.MayDiffer is null)
            {
                _notes.Add(new PendingNote(PythonNoteKind.MayDiffer, $"{title}: {why}", code, code.Count - context.Lines.Count + 1, code.Count));
            }
            if (node is DatasetNode datasetNode)
            {
                // The command line writes the data set from pipeline()'s "dataset" result - only when it is part of
                // the script and this is the one active Dataset node of the pipeline (several: a warning of its own).
                bool written = options.IncludeCommandLine && scope.IsPipeline && !datasetNode.IsBypassed
                               && scope.Members.Count(m => m is DatasetNode { IsBypassed: false }) == 1;
                _notes.Add(written
                    ? new PendingNote(PythonNoteKind.Info,
                        $"{title}: the command line writes the data set (--dataset) like the app's batch run; pipeline() returns what it needs.",
                        code, code.Count - context.Lines.Count + 1, code.Count)
                    : new PendingNote(PythonNoteKind.Warning,
                        $"{title}: this script only counts the objects - the data set (YOLO / COCO files) is written by the " +
                        "command line (export with it) or by the app's batch run.",
                        code, code.Count - context.Lines.Count + 1, code.Count));
            }
        }

        // ---- groups ----

        private void WriteGroupCall(Scope scope, GroupNode group, Func<PortDefinition, string?> inputOf, Dictionary<string, string> outputs)
        {
            string function = FunctionOf(group);
            var arguments = new List<string>();
            foreach (PortDefinition input in group.Inputs)
            {
                string? value = inputOf(input);
                arguments.Add(value ?? "None");
            }
            string call = $"{function}({string.Join(", ", arguments)})";
            scope.Code.Line($"# {CommentText(group.Name)} (group)");
            scope.Code.Line(group.Outputs.Count == 0
                ? call
                : $"{string.Join(", ", group.Outputs.Select(p => outputs[p.Id]))} = {call}");
        }

        /// <summary>The function of a group - written the first time it is needed (its inner groups before it).</summary>
        private string FunctionOf(GroupNode group)
        {
            string name = _functionNames[group.Id];
            if (_functions.Any(f => f.Group.Id == group.Id))
            {
                return name;
            }

            var body = new CodeWriter { Indent = 1 };
            PythonNames names = ScopeNames();
            Dictionary<string, string> parameters = group.Inputs.ToDictionary(p => p.Id, p => names.Take(p.DisplayName));
            List<Node> members = group.Inner.Nodes.Where(n => n is not (GroupInputNode or GroupOutputNode)).ToList();
            var scope = new Scope(group.Inner, members, names, body,
                Outside: wire => wire.SourceNodeId == group.InputNode.Id ? parameters[wire.SourcePortId] : null,
                Source: (_, _) => throw new InvalidOperationException("Not in the pipeline."),
                IsPipeline: false);
            Dictionary<OutputRef, string?> values = WriteScope(scope);

            List<string> returned = group.Outputs.Select(port =>
            {
                Connection? wire = group.Inner.GetInputConnection(group.OutputNode.Id, port.Id);
                return wire is null ? "None"
                    : wire.SourceNodeId == group.InputNode.Id ? parameters[wire.SourcePortId]
                    : values.GetValueOrDefault(new OutputRef(wire.SourceNodeId, wire.SourcePortId)) ?? "None";
            }).ToList();

            var function = new CodeWriter();
            function.Line($"def {name}({string.Join(", ", parameters.Values)}):");
            function.Indent = 1;
            var doc = new List<string> { $"Group '{CommentText(group.Name)}' of the VisionNodes graph ({members.Count} node{(members.Count == 1 ? "" : "s")})." };
            if (group.Inputs.Count > 0)
            {
                doc.Add("");
                doc.Add("Args:");
                doc.AddRange(group.Inputs.Select(p =>
                    $"    {parameters[p.Id]}: {TypeText(p.Type)} - the group's input '{CommentText(p.DisplayName)}'."));
            }
            if (group.Outputs.Count > 0)
            {
                doc.Add("");
                doc.Add(group.Outputs.Count == 1 ? "Returns:" : "Returns, in this order:");
                doc.AddRange(group.Outputs.Select(p => $"    {CommentText(p.DisplayName)}: {TypeText(TypeOf(new OutputRef(group.Id, p.Id)))}."));
            }
            function.Docstring(doc);
            foreach (string line in body.Lines)
            {
                AppendRaw(function, line);
            }
            if (returned.Count > 0)
            {
                function.Line();
                function.Line(returned.Count == 1 ? $"return {returned[0]}" : $"return {string.Join(", ", returned)}");
            }
            // Notes recorded against the body: move them to the function (the body starts after def + docstring).
            int offset = function.Count - body.Count - (returned.Count > 0 ? 2 : 0);
            for (int i = 0; i < _notes.Count; i++)
            {
                if (_notes[i].Code == body)
                {
                    _notes[i] = _notes[i] with { Code = function, First = _notes[i].First + offset, Last = _notes[i].Last + offset };
                }
            }
            _functions.Add((group, function));
            return name;
        }

        // ---- the command line ----

        private CodeWriter WriteMain(Pipeline pipeline)
        {
            var code = new CodeWriter();
            code.Line("def main():");
            code.Indent = 1;
            // The images the command line READS (a file, a folder, a video, a camera); a video's or camera's Moving
            // objects / Background are computed from those frames, not read.
            List<Parameter> images = pipeline.Parameters.Where(p => p.Type.IsImageChain() && !p.IsBackgroundOutput).ToList();
            List<Parameter> computed = pipeline.Parameters.Where(p => p.IsBackgroundOutput).ToList();
            // Ground truth: read by the command line for every image (named after it), like the images themselves.
            List<Parameter> truths = pipeline.Parameters.Where(p => p.GroundTruth is not null).ToList();
            List<Parameter> numbers = pipeline.Parameters.Where(p => !p.Type.IsImageChain() && p.GroundTruth is null).ToList();
            // A video's frame / time are numbers the command line knows (it reads the frames); other numbers it does not.
            List<Parameter> unknown = numbers.Where(p => p.Video is null).ToList();
            if (unknown.Count > 0)
            {
                code.Line($"raise SystemExit({String(
                    $"pipeline() also needs {string.Join(", ", unknown.Select(p => $"'{p.Name}' ({TypeText(p.Type)})"))}, " +
                    "which cannot be read from an image file - call pipeline() from your own code.")})");
                return code;
            }
            // Moving objects / Background wired, but the source's Background is None: the app says "no value" there.
            if (computed.FirstOrDefault(p => !(p.Video?.BackgroundSettings ?? p.Camera!.BackgroundSettings).IsOn) is { } off)
            {
                code.Line($"raise SystemExit({String($"pipeline() needs '{off.Name}', but the source's Background is None - " +
                                                    "choose MOG2 or KNN in the app and export again.")})");
                return code;
            }
            _parts.Import("import argparse");
            if (images.FirstOrDefault()?.Camera is { } camera)
            {
                WriteLiveMain(code, pipeline, images, camera);
                return code;
            }
            _parts.Import("from pathlib import Path");
            _parts.UseHelper("_write_image");

            Parameter? batch = images.FirstOrDefault();
            VideoNode? video = batch?.Video;
            OutputNode? outputNode = pipeline.Results.FirstOrDefault(r => r.Output is not null)?.Output;
            DatasetNode? dataset = pipeline.Results.FirstOrDefault(r => r.Dataset is not null)?.Dataset;
            // Like the app: with a Dataset node and no folder on the Output node, only the data set is written.
            bool resultsOptional = dataset is not null && string.IsNullOrWhiteSpace(outputNode?.Folder);
            code.Line(video is null
                ? "parser = argparse.ArgumentParser(description=\"Runs the exported VisionNodes pipeline on one image \""
                : "parser = argparse.ArgumentParser(description=\"Runs the exported VisionNodes pipeline on frames of a video \"");
            code.Line(video is null
                ? "                                              \"or on every image of a folder.\")"
                : "                                              \"(as the app's batch run does).\")");
            if (batch is not null)
            {
                code.Line($"parser.add_argument(\"{batch.Name}\", nargs=\"?\", default={String(batch.DefaultPath)},");
                code.Line(video is null
                    ? "                    help=\"an image file, or a folder of images\")"
                    : "                    help=\"a video file\")");
            }
            if (video is not null)
            {
                code.Line($"parser.add_argument(\"--step\", type=int, default={Int(video.Step)}, help=\"every n-th frame\")");
                code.Line($"parser.add_argument(\"--first\", type=int, default={Int(video.First)}, help=\"the first frame\")");
                code.Line($"parser.add_argument(\"--last\", type=int, default={Int(video.Last)}, help=\"the last frame (0 = to the end)\")");
            }
            foreach (Parameter extra in images.Skip(1))
            {
                code.Line($"parser.add_argument(\"--{extra.Name}\", default={String(extra.DefaultPath)},");
                code.Line($"                    help=\"image file for '{extra.Name}' (the same for every image)\")");
            }
            foreach (Parameter truth in truths)
            {
                code.Line($"parser.add_argument(\"--{truth.Name}\", default={String(truth.DefaultPath)},");
                code.Line($"                    help=\"folder of the ground truth (files named {truth.GroundTruth!.FileName.Replace("%", "%%")} after the images)\")");
            }
            if (resultsOptional)
            {
                code.Line("parser.add_argument(\"-o\", \"--output\", default=None,");
                code.Line("                    help=\"folder for the result images (default: none - only the data set is written)\")");
            }
            else
            {
                code.Line($"parser.add_argument(\"-o\", \"--output\", default={String(outputNode?.Folder ?? "results")},");
                code.Line("                    help=\"folder for the results (created when missing)\")");
            }
            if (dataset is not null)
            {
                code.Line($"parser.add_argument(\"--dataset\", default={String(dataset.Folder)},");
                code.Line("                    help=\"folder of the training data set (images/, labels/ or annotations/)\")");
            }
            code.Line("args = parser.parse_args()");
            foreach (Parameter parameter in images)
            {
                code.Line($"if args.{parameter.Name} is None:");
                code.Line($"    parser.error(\"give {(parameter.Video is null ? "an image" : "a video")} for '{parameter.Name}'\")");
            }
            foreach (Parameter truth in truths)
            {
                code.Line($"if args.{truth.Name} is None:");
                code.Line($"    parser.error(\"give the ground truth folder (--{truth.Name})\")");
            }

            // The items to process: (name stem, extension, label for messages, image, frame number, time, moving
            // objects, background) each - the last two only from a video with background subtraction.
            if (video is not null)
            {
                _parts.UseHelper("_video_plan");
                code.Line($"video = Path(args.{batch!.Name})");
                code.Line("frames, fps = _video_plan(video, args.first, args.last, args.step)");
                code.Line("frame_digits = len(str(frames[-1]))");
                code.Line("count = len(frames)");
                code.Line("items = ((f\"{video.stem}_{str(f).zfill(frame_digits)}\", video.suffix.lstrip(\".\"), f\"{video.name} #{f}\",");
                if (video.BackgroundSettings.IsOn)
                {
                    // The model learns from every frame in order, from Warm-up frames before the first - as the app's reader.
                    _parts.UseHelper("_video_frames_background");
                    code.Line("          image, f, f / fps if fps > 0 else 0.0, moving, background)");
                    code.Line($"         for f, image, moving, background in _video_frames_background(video, frames, " +
                              $"{BackgroundModel(video.BackgroundSettings)}, {Int(video.WarmUp)}))");
                }
                else
                {
                    _parts.UseHelper("_video_frames");
                    code.Line("          image, f, f / fps if fps > 0 else 0.0, None, None) for f, image in _video_frames(video, frames))");
                }
            }
            else if (batch is not null)
            {
                _parts.UseHelper("_read_image");
                _parts.UseHelper("_image_files");
                code.Line($"files = _image_files(args.{batch.Name}, {String(batch.Filter ?? "")})");
                code.Line("if not files:");
                code.Line("    parser.error(\"no images found\")");
                code.Line("count = len(files)");
                code.Line("items = ((path.stem, path.suffix.lstrip(\".\"), path.name, " +
                          $"_read_image(path{DeepArgument(batch.DeepImages)}), None, None, None, None) for path in files)");
            }
            else
            {
                code.Line("count = 1  # nothing to read: the pipeline runs once");
                code.Line("items = [(\"result\", \"\", \"result\", None, None, None, None, None)]");
            }
            foreach (Parameter extra in images.Skip(1))
            {
                _parts.UseHelper("_read_image");
                code.Line($"{extra.Name} = _read_image(args.{extra.Name}{DeepArgument(extra.DeepImages)})");
            }
            if (dataset is not null)
            {
                code.Line("if args.dataset is None:");
                code.Line("    parser.error(\"give a folder for the data set (--dataset)\")");
            }
            // Without result images the CSV goes with the data set, as in the app.
            code.Line(resultsOptional ? "folder = Path(args.output) if args.output else Path(args.dataset)" : "folder = Path(args.output)");
            code.Line(resultsOptional ? "save_results = args.output is not None" : "save_results = True");
            code.Line("digits = len(str(count))");
            code.Line("measurements = []");
            if (dataset is not null)
            {
                WriteDatasetSetup(code, dataset, batch);
            }
            VideoFormat? videoResult = outputNode is null ? null : ResultFormats.ToVideoFormat(outputNode.Format);
            if (videoResult is { } videoFormat)
            {
                WriteVideoResultSetup(code, outputNode!, videoFormat, batch, video);
            }
            code.Line("for index, (stem, ext, label, image, frame, time, moving, background) in enumerate(items, start=1):");
            code.Indent = 2;
            string Argument(Parameter p, int i)
            {
                if (p.GroundTruth is { } truth)
                {
                    _parts.UseHelper("_read_ground_truth");
                    // Named after the SOURCE file: for a video its own name ({frame} = the number), not "clip_0120".
                    string stem = video is not null ? "video.stem" : "stem";
                    string ext = video is not null ? "video.suffix.lstrip(\".\")" : "ext";
                    return $"_read_ground_truth(args.{p.Name}, {String(truth.FileName)}, {stem}, {ext}, frame, " +
                           $"{Bool(truth.Objects == GroundTruthObjects.Regions)})";
                }
                return p.Video is not null
                    ? p.Source.PortId switch
                    {
                        VideoNode.FramePort => "float(frame)", VideoNode.TimePort => "time", VideoNode.MovingPort => "moving",
                        VideoNode.BackgroundPort => "background", _ => "image"
                    }
                    : i == 0 ? "image" : p.Name;
            }
            code.Line($"results = pipeline({string.Join(", ", pipeline.Parameters.Select((p, i) => Argument(p, images.IndexOf(p))))})");
            // The name of this item's files: the Output node's pattern, as in the app (the data set uses it too).
            string pattern = outputNode?.FileName ?? "{name}";
            code.Line($"file_stem = ({String(pattern)}.replace(\"{{name}}\", stem).replace(\"{{ext}}\", ext)");
            code.Line("             .replace(\"{index}\", str(index).zfill(digits))");
            code.Line(video is null
                ? "             .replace(\"{frame}\", \"\"))"
                : "             .replace(\"{frame}\", str(frame).zfill(frame_digits)))");
            if (dataset is not null)
            {
                code.Line("data = results.pop(\"dataset\", None)");
                code.Line("if data is not None and data[0] is not None:");
                code.Line("    dataset.write(index - 1, file_stem, data[0], data[1], \"val\" if in_validation[index - 1] else \"train\")");
                code.Line("elif data is not None:");
                code.Line("    print(f\"{label}: the Dataset node received no image - not written\")");
            }
            code.Line("numbers = {\"file\": label}");
            code.Line("for name, value in results.items():");
            code.Indent = 3;
            code.Line("if value is None:");
            code.Line("    continue");
            if (outputNode is not null)
            {
                // The Output node's batch settings: file name pattern and format, as the app's batch run.
                code.Line("if name == \"output\":");
                if (videoResult is null)
                {
                    string extension = Batch.BatchPlan.ExtensionOf(ResultFormats.ToImageFormat(outputNode.Format)!.Value);
                    code.Line("    if save_results:");
                    code.Line($"        _write_image(folder / (file_stem + {String(extension)}), value)");
                }
                else
                {
                    code.Line("    if result_video is not None:");
                    code.Line("        result_video.write(value)");
                }
                code.Line("elif isinstance(value, np.ndarray):");
            }
            else
            {
                code.Line("if isinstance(value, np.ndarray):");
            }
            code.Line("    if save_results:");
            code.Line("        _write_image(folder / f\"{stem}_{name}.png\", value)");
            if (_parts.Helpers.Any(h => h.Name == "Table"))
            {
                _parts.UseHelper("_write_table");
                code.Line("elif isinstance(value, Table):");
                code.Line("    if save_results:");
                code.Line("        _write_table(folder / f\"{stem}_{name}.csv\", value)");
            }
            code.Line("else:");
            code.Line("    numbers[name] = value");
            code.Indent = 2;
            code.Line("if len(numbers) > 1:");
            code.Line("    measurements.append(numbers)");
            code.Line("print(f\"{index}/{count}: {label}\")");
            code.Indent = 1;
            if (dataset is not null)
            {
                code.Line("dataset.finish()");
            }
            if (videoResult is not null)
            {
                code.Line("if result_video is not None:");
                code.Line("    result_video.close()  # finishes the file: a video that is not closed may not play");
            }
            code.Line("if measurements:");
            _parts.Import("import csv");
            code.Line("    folder.mkdir(parents=True, exist_ok=True)");
            code.Line("    with open(folder / \"measurements.csv\", \"w\", newline=\"\", encoding=\"utf-8\") as file:");
            // The columns: every Number result, always, in the pipeline's order - as the app's batch run. A number
            // without a value for an image (an optional output: no Hausdorff distance to an empty truth) is an empty
            // cell; taking the columns from the first row would lose such a column, or fail on a later row that has it.
            string columns = string.Join(", ", new[] { "file" }.Concat(pipeline.Results.Where(r => r.Type == PortType.Number)
                .Select(r => r.Name)).Select(String));
            code.Line($"        writer = csv.DictWriter(file, fieldnames=[{columns}], restval=\"\")");
            code.Line("        writer.writeheader()");
            code.Line("        writer.writerows(measurements)");
            return code;
        }

        /// <summary>
        /// A video format on the Output node: the results go into one video, named and timed as the app's batch run does
        /// it (BatchPlan.PlanVideo) - {name} = the source's name, the frame rate from the node or the source.
        /// </summary>
        private void WriteVideoResultSetup(CodeWriter code, OutputNode output, VideoFormat format, Parameter? batch, VideoNode? video)
        {
            _parts.UseHelper("_VideoResult");
            code.Line("# The results as one video, in order (the Output node's format), as the app's batch run writes it.");
            if (batch is null)
            {
                code.Line("source_stem, source_ext = \"result\", \"\"");
            }
            else
            {
                code.Line($"source = Path(args.{batch.Name})");
                code.Line("source_stem = source.stem if source.is_file() else source.name");
                code.Line("source_ext = source.suffix.lstrip(\".\") if source.is_file() else \"\"");
            }
            code.Line($"video_name = ({String(output.FileName)}.replace(\"{{name}}\", source_stem).replace(\"{{ext}}\", source_ext)");
            code.Line("              .replace(\"{index}\", \"\").replace(\"{frame}\", \"\").strip())");
            string fps = output.FrameRate > 0
                ? Int(output.FrameRate)
                : video is not null
                    ? "(fps if fps > 0 else 25) / args.step"
                    : Float(Batch.BatchPlan.ImageFolderFrameRate);
            if (output.FrameRate <= 0 && video is not null)
            {
                code.Line("# The frame rate keeps the real speed: the video's own, divided by --step (every n-th frame kept).");
            }
            code.Line($"result_video = _VideoResult(folder / (video_name + {String(VideoFormats.Extension(format))}), " +
                      $"{String(VideoFormats.FourCCText(format))}, {fps}) if save_results else None");
        }

        /// <summary>
        /// The data set writer of the command line: the same split as the app (its random generator ported 1:1), the
        /// same files; augmented copies are produced the same way but marked "may differ" (see the note).
        /// </summary>
        private void WriteDatasetSetup(CodeWriter code, DatasetNode dataset, Parameter? batch)
        {
            _parts.UseHelper("_plan_split");
            _parts.UseHelper("_DatasetWriter");
            code.Line("# The data set, as the app's batch run writes it: the same train / val split (same seed), the same files.");
            code.Line($"in_validation = _plan_split(count, {Int(dataset.ValidationPercent)}, {Int(dataset.KeepTogether)}, {Int(dataset.Seed)})");
            string augment = "None";
            if (dataset.AugmentCopies > 0)
            {
                AugmentSettings s = dataset.AugmentSettings();
                augment = $"{{\"flip\": {Bool(s.Flip)}, \"rotate\": {Float(s.RotateDegrees)}, \"zoom\": {Float(s.ScalePercent)}, " +
                          $"\"shift\": {Float(s.ShiftPercent)}, \"brightness\": {Float(s.Brightness)}, \"contrast\": {Float(s.ContrastPercent)}, " +
                          $"\"saturation\": {Float(s.SaturationPercent)}, \"hue\": {Float(s.HueDegrees)}, \"blur\": {Float(s.BlurSigma)}, " +
                          $"\"noise\": {Float(s.NoiseSigma)}, \"min_visible\": {Float(s.MinVisiblePercent)}}}";
                code.Line("# NOTE: the augmented copies may differ slightly from the app's: they are drawn the same way, but");
                code.Line("# rounding inside OpenCV's warps and colour conversions is not guaranteed to match on every machine.");
                int line = code.Count + 1;
                code.Line($"augment = {augment}");
                _notes.Add(new PendingNote(PythonNoteKind.MayDiffer,
                    "Dataset: the augmented copies may differ slightly from the app's (the same draws and OpenCV calls, but " +
                    "rounding inside warps and colour conversions is not guaranteed to match).", code, line, line));
                augment = "augment";
            }
            // The review window's corrections, as data: per file name the edited objects (class, box, removed, new
            // class, new box), the drawn ones (class, box) and whether the image is left out. Only what changes the
            // data set - "reviewed" alone is the window's bookkeeping.
            List<ItemCorrection> corrected = dataset.ParsedCorrections.Items
                .Where(i => i.ChangesObjects || i.Excluded)
                .OrderBy(i => i.Item, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string correctionsArgument = "";
            if (corrected.Count > 0)
            {
                string Box(AnnotationBox b) => $"({Int(b.X)}, {Int(b.Y)}, {Int(b.Width)}, {Int(b.Height)})"; // invariant: no culture minus sign
                code.Line("# The corrections made in the app's review window, by file name: edited objects (class, box, removed,");
                code.Line("# new class, new box), drawn ones (class, box), images left out. Applied like the app's batch run does.");
                code.Line("corrections = {");
                foreach (ItemCorrection item in corrected)
                {
                    string edits = string.Join(", ", item.Edits.Select(e =>
                        $"({Int(e.Class)}, {Box(e.Box)}, {Bool(e.Removed)}, {(e.NewClass is { } c ? Int(c) : "None")}, " +
                        $"{(e.NewBox is { } nb ? Box(nb) : "None")})"));
                    string added = string.Join(", ", item.Added.Select(a => $"({Int(a.Class)}, {Box(a.Box)})"));
                    code.Line($"    {String(item.Item)}: {{\"excluded\": {Bool(item.Excluded)}, \"edits\": [{edits}], \"added\": [{added}]}},");
                }
                code.Line("}");
                correctionsArgument = ", corrections=corrections";
            }
            string classes = $"[{string.Join(", ", dataset.Classes.Select(String))}]";
            code.Line($"dataset = _DatasetWriter(args.dataset, {Bool(dataset.Format == DatasetFormat.Coco)}, " +
                      $"{Bool(dataset.Shapes == AnnotationShape.Polygons)}, {classes}, {String(Batch.BatchPlan.ExtensionOf(dataset.ImageFormat))}, " +
                      $"{Int(dataset.AugmentCopies)}, {augment}, {Int(dataset.Seed)}" +
                      (dataset.Format == DatasetFormat.Classification
                          ? $", classification=True, background={String(DatasetNode.BackgroundOf(dataset.BackgroundClass))}"
                          : "") +
                      correctionsArgument + (batch is null ? "" : $", source=args.{batch.Name}") + ")");
        }

        /// <summary>
        /// A camera source: the command line shows the result live in a window (Esc or q quits) - the counterpart of
        /// the editor's live preview. Nothing is saved: a camera has no "every image" to run a batch over.
        /// </summary>
        /// <remarks>
        /// --fps is the node's Frame rate (0 = one frame, shown until a key is pressed). Between two frames the loop
        /// keeps GRABBING the camera's frames without using them: a camera delivers ~30 per second whatever we ask for,
        /// and the frames not taken wait in the driver's queue - read() would then give a picture seconds old. The
        /// editor avoids that with a reader thread that keeps only the newest frame; grab() is the simple equivalent
        /// (it takes a frame without decoding it, so it costs little).
        /// </remarks>
        private void WriteLiveMain(CodeWriter code, Pipeline pipeline, List<Parameter> images, CameraNode camera)
        {
            Parameter live = images[0];
            code.Line("parser = argparse.ArgumentParser(description=\"Runs the exported VisionNodes pipeline live on a camera \"");
            code.Line("                                              \"and shows the result (Esc or q quits).\")");
            code.Line($"parser.add_argument(\"--camera\", type=int, default={Int(camera.Device)}, help=\"camera index (0 = the first)\")");
            code.Line($"parser.add_argument(\"--width\", type=int, default={Int(camera.Width)}, help=\"wished width (0 = default)\")");
            code.Line($"parser.add_argument(\"--height\", type=int, default={Int(camera.Height)}, help=\"wished height (0 = default)\")");
            code.Line($"parser.add_argument(\"--fps\", type=int, default={Int(camera.FrameRate)},");
            code.Line("                    help=\"most frames per second (0 = one frame, shown until a key is pressed)\")");
            foreach (Parameter extra in images.Skip(1))
            {
                code.Line($"parser.add_argument(\"--{extra.Name}\", default={String(extra.DefaultPath)},");
                code.Line($"                    help=\"image file for '{extra.Name}' (the same for every frame)\")");
            }
            code.Line("args = parser.parse_args()");
            code.Line("if args.fps < 0:");
            code.Line("    parser.error(\"--fps cannot be negative\")");
            foreach (Parameter extra in images.Skip(1))
            {
                _parts.UseHelper("_read_image");
                code.Line($"if args.{extra.Name} is None:");
                code.Line($"    parser.error(\"give an image for '{extra.Name}'\")");
                code.Line($"{extra.Name} = _read_image(args.{extra.Name}{DeepArgument(extra.DeepImages)})");
            }
            _parts.UseHelper("_open_camera");
            _parts.Import("import time");
            code.Line("capture = _open_camera(args.camera, args.width, args.height)");
            bool background = camera.BackgroundSettings.IsOn;
            if (background)
            {
                // The model learns from EVERY frame - also those dropped between two pipeline runs (as the app's camera thread).
                _parts.UseHelper("_background_apply");
                code.Line($"model = {BackgroundModel(camera.BackgroundSettings)}");
            }
            code.Line("next_frame = time.monotonic()");
            code.Line("try:");
            code.Line("    while True:");
            code.Line("        ok, image = capture.read()");
            code.Line("        if not ok or image is None:");
            code.Line("            raise SystemExit(\"The camera stopped delivering pictures.\")");
            if (background)
            {
                code.Line("        moving, background = _background_apply(model, image)");
            }
            string Argument(Parameter p) => p == live ? "image"
                : p.IsBackgroundOutput ? (p.Source.PortId == CameraNode.MovingPort ? "moving" : "background")
                : p.Name;
            code.Line($"        results = pipeline({string.Join(", ", pipeline.Parameters.Select(Argument))})");
            // What to show: the Output node's image, else the first image result (a label map is not displayable).
            code.Line("        shown = results.get(\"output\")");
            code.Line("        if shown is None:");
            code.Line("            shown = next((v for v in results.values() if isinstance(v, np.ndarray) and v.dtype == np.uint8), image)");
            code.Line("        cv2.imshow(\"VisionNodes\", shown)");
            code.Line("        if args.fps == 0:");
            code.Line("            cv2.waitKey(0)  # one frame: shown until a key is pressed");
            code.Line("            break");
            code.Line("        # Until the next frame is due: grab (and drop) the camera's frames, so that the next read()");
            code.Line("        # gives a fresh picture, not an old one from the driver's queue; the window stays responsive.");
            // max(..., now): after a frame slower than the interval the next one is due at once - no catching up.
            code.Line("        next_frame = max(next_frame + 1.0 / args.fps, time.monotonic())");
            code.Line("        key = cv2.waitKey(1) & 0xFF");
            code.Line("        while key not in (27, ord(\"q\")) and time.monotonic() < next_frame:");
            if (background)
            {
                code.Line("            ok, skipped = capture.read()");
                code.Line("            if ok and skipped is not None:");
                code.Line("                model.apply(skipped)");
            }
            else
            {
                code.Line("            capture.grab()");
            }
            code.Line("            key = cv2.waitKey(1) & 0xFF");
            code.Line("        if key in (27, ord(\"q\")):");
            code.Line("            break");
            code.Line("finally:");
            code.Line("    capture.release()");
            code.Line("    cv2.destroyAllWindows()");
        }

        // ---- putting the script together ----

        private PythonExportResult Assemble(Pipeline pipeline, CodeWriter? main, int nodeCount)
        {
            var script = new CodeWriter();
            script.Docstring(Header(pipeline, nodeCount));
            script.Line();

            // Imports: the standard library first, then the libraries (PEP 8 order).
            // ("import x" before "from x import y", each alphabetically - the order isort and most style guides use)
            string[] standard = _parts.Imports.Where(i => !i.Contains("cv2") && !i.Contains("numpy"))
                .OrderBy(i => i.StartsWith("from ", StringComparison.Ordinal)).ThenBy(i => i, StringComparer.Ordinal).ToArray();
            script.AddLines(standard);
            if (standard.Length > 0)
            {
                script.Line();
            }
            script.AddLines(_parts.Imports.Where(i => i.Contains("cv2") || i.Contains("numpy")));

            var offsets = new Dictionary<CodeWriter, int>();
            foreach (PythonHelper helper in _parts.Helpers)
            {
                script.Line();
                script.Line();
                script.Block(helper.Code);
            }
            // Constants (the code of Python nodes): after the helpers, before the functions that use them. Indent is 0
            // here, so the lines go in exactly as given - a multi-line string keeps its content.
            foreach (IReadOnlyList<string> constant in _parts.Constants)
            {
                script.Line();
                script.Line();
                script.AddLines(constant);
            }
            foreach ((GroupNode _, CodeWriter function) in _functions)
            {
                script.Line();
                script.Line();
                offsets[function] = script.Count;
                foreach (string line in function.Lines)
                {
                    AppendRaw(script, line);
                }
            }

            script.Line();
            script.Line();
            script.Line($"def pipeline({string.Join(", ", pipeline.Parameters.Select(p => p.Name))}):");
            script.Indent = 1;
            script.Docstring(PipelineDoc(pipeline));
            offsets[pipeline.Code] = script.Count;
            foreach (string line in pipeline.Code.Lines)
            {
                AppendRaw(script, line);
            }
            script.Line();
            if (pipeline.Results.Count == 0)
            {
                script.Line("return {}");
            }
            else
            {
                script.Line("return {");
                foreach (Result result in pipeline.Results)
                {
                    script.Line($"    {String(result.Name)}: {result.Expression},");
                }
                script.Line("}");
            }
            script.Indent = 0;

            if (main is not null)
            {
                script.Line();
                script.Line();
                offsets[main] = script.Count;
                foreach (string line in main.Lines)
                {
                    AppendRaw(script, line);
                }
                script.Line();
                script.Line();
                script.Line("if __name__ == \"__main__\":");
                script.Line("    main()");
            }

            var notes = new List<PythonExportNote>
            {
                new(PythonNoteKind.Info,
                    $"pipeline({string.Join(", ", pipeline.Parameters.Select(p => p.Name))}) returns " +
                    (pipeline.Results.Count == 0 ? "nothing." : string.Join(", ", pipeline.Results.Select(r => $"\"{r.Name}\"")) + "."),
                    [])
            };
            notes.AddRange(_notes.Select(n => new PythonExportNote(n.Kind, n.Message,
                offsets.TryGetValue(n.Code, out int offset) ? [(n.First + offset, n.Last + offset)] : [])));
            if (_parts.Helpers.Any(h => h.Code.Contains("cv2.ximgproc") || h.Code.Contains("cv2.saliency") || h.Code.Contains("cv2.quality")
                                             || h.Code.Contains("cv2.xphoto"))
                || pipeline.Code.Lines.Concat(_functions.SelectMany(f => f.Code.Lines)).Any(l => l.Contains("cv2.ximgproc")))
            {
                notes.Add(new PythonExportNote(PythonNoteKind.Info,
                    "Needs opencv-contrib-python (the extra modules), not only opencv-python.", []));
            }
            return new PythonExportResult(string.Join("\n", script.Lines) + "\n", notes);
        }

        private List<string> Header(Pipeline pipeline, int nodeCount)
        {
            var lines = new List<string>
            {
                $"VisionNodes pipeline ({nodeCount} node{(nodeCount == 1 ? "" : "s")}), exported on {DateTime.Now:yyyy-MM-dd}.",
                "",
                "Requires Python 3.9+, numpy and opencv-contrib-python (pip install numpy opencv-contrib-python).",
                $"Written and tested with {PythonExportVersions.TestedWith} - the same OpenCV",
                "version as the app, so the results are the same pixels (except where a comment says otherwise)."
            };
            if (options.IncludeCommandLine)
            {
                string input = pipeline.Parameters.Any(p => p.Type.IsImageChain()) ? " photos/" : "";
                lines.Add("");
                lines.Add("Command line:");
                lines.Add($"    python script.py{input} -o results");
                lines.Add("From your own code:");
                lines.Add($"    results = pipeline({string.Join(", ", pipeline.Parameters.Select(p => p.Name))})");
            }
            return lines;
        }

        private List<string> PipelineDoc(Pipeline pipeline)
        {
            var doc = new List<string> { "The exported part of the VisionNodes graph." };
            if (pipeline.Parameters.Count > 0)
            {
                doc.Add("");
                doc.Add("Args:");
                doc.AddRange(pipeline.Parameters.Select(p => $"    {p.Name}: {TypeText(p.Type)}."));
            }
            doc.Add("");
            doc.Add("Returns:");
            doc.Add(pipeline.Results.Count == 0 ? "    An empty dict." : "    A dict:");
            doc.AddRange(pipeline.Results.Select(r => r.Dataset is not null
                ? $"    \"{r.Name}\": (image, [labels per class]) - what the Dataset node writes into the data set."
                : $"    \"{r.Name}\": {TypeText(r.Type)}" + (r.Output is not null ? " - what the Output node shows." : ".")));
            doc.Add("    A value is None where the app has none (a skipped node).");
            return doc;
        }

        // ---- names and types ----

        private string TitleOf(Node node) =>
            node is GroupNode group ? group.Name
            : registry.Nodes.FirstOrDefault(d => d.NodeType == node.GetType())?.DisplayName ?? node.GetType().Name;

        /// <summary>"gaussian_blur" for a node with one output, "otsu_threshold_mask" for one with several.</summary>
        private string OutputName(Node node, string portId)
        {
            string title = TitleOf(node);
            return node.Outputs.Count == 1 && node is not GroupNode
                ? title
                : $"{title} {node.FindOutput(portId)!.DisplayName}";
        }

        /// <summary>The type that really flows there, from the expanded main graph.</summary>
        private PortType TypeOf(OutputRef output)
        {
            OutputRef real = _snapshot.ResolveAlias(output);
            if (_snapshot.Nodes.Any(n => n.Id == real.NodeId))
            {
                return _snapshot.GetOutputType(real.NodeId, real.PortId);
            }
            Graph? graph = GraphContaining(root, output.NodeId);
            return graph?.GetOutputType(output.NodeId, output.PortId) ?? PortType.Image;
        }

        private static Graph? GraphContaining(Graph graph, Guid nodeId) =>
            graph.FindNode(nodeId) is not null
                ? graph
                : graph.Nodes.OfType<GroupNode>().Select(g => GraphContaining(g.Inner, nodeId)).FirstOrDefault(found => found is not null);

        private static string TypeText(PortType type) => type switch
        {
            PortType.Image => "image (uint8; H x W x 3 BGR colour, or H x W gray)",
            PortType.GrayImage => "gray image (uint8, H x W)",
            PortType.BinaryMask => "mask (uint8, H x W, 0 or 255)",
            PortType.Labels => "label map (int32, H x W; 0 = background)",
            PortType.Number => "number (float)",
            _ => "table (Table: columns, rows)"
        };

        /// <summary>A fresh scope's names: nothing may shadow the module's functions.</summary>
        private PythonNames ScopeNames()
        {
            var names = new PythonNames();
            foreach (string name in _moduleNames)
            {
                names.Reserve(name);
            }
            return names;
        }

        private string TakeModuleName(string wanted)
        {
            var names = new PythonNames();
            foreach (string used in _moduleNames)
            {
                names.Reserve(used);
            }
            string name = names.Take(wanted);
            _moduleNames.Add(name);
            return name;
        }

        private static IEnumerable<GroupNode> Groups(IEnumerable<Node> nodes) =>
            nodes.OfType<GroupNode>().SelectMany(g => Groups(g.Inner.Nodes).Prepend(g));

        // A line that already carries its indentation (copied from another writer) - written as it is.
        private static void AppendRaw(CodeWriter target, string line)
        {
            int indent = target.Indent;
            target.Indent = 0;
            target.Line(line);
            target.Indent = indent;
        }
    }

    /// <summary>A note whose lines are known relative to one writer until the script is put together.</summary>
    private sealed record PendingNote(PythonNoteKind Kind, string Message, CodeWriter Code, int First, int Last);
}
