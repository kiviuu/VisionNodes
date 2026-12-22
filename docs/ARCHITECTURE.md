# VisionNodes architecture

This document describes how VisionNodes is built and why: the main parts, how data flows through them, and the
design decisions that shape the code. The README says *what* the app does; the code comments describe single classes.
This is the layer in between.

## Contents

1. [Solution layout](#1-solution-layout)
2. [The graph model](#2-the-graph-model)
3. [Nodes, attributes and the registry](#3-nodes-attributes-and-the-registry)
4. [Port types](#4-port-types)
5. [Evaluation](#5-evaluation)
6. [Native memory and ownership](#6-native-memory-and-ownership)
7. [Groups](#7-groups)
8. [Project files](#8-project-files)
9. [The editor (VisionNodes.App)](#9-the-editor-visionnodesapp)
10. [Batch runs](#10-batch-runs)
11. [Training data sets and YOLO models](#11-training-data-sets-and-yolo-models)
12. [Export to Python](#12-export-to-python)
13. [Python nodes and their isolation](#13-python-nodes-and-their-isolation)
14. [Settings, autosave, templates, help](#14-settings-autosave-templates-help)
15. [Tests and releases](#15-tests-and-releases)
16. [Decisions in short](#16-decisions-in-short)

---

## 1. Solution layout

```text
VisionNodes.Core        engine: graph model, nodes, evaluation, batch runs, data sets, Python export
VisionNodes.App         Avalonia UI: windows, view models, the node editor, previews
VisionNodes.Core.Tests  xUnit tests of the engine (no UI tests)
```

**The rule that shapes everything: Core does not know the UI.** It references OpenCvSharp and the .NET base library,
nothing from Avalonia. A node is a plain class with parameters; the App wraps it in a `NodeViewModel` that adds
position, title, thumbnails and `INotifyPropertyChanged`. Because of that a pipeline built in the editor runs the same
way in a batch run, in tests, and (planned) from a command line - and the exported Python script is generated from the
same model.

Core is organised by concern:

| Folder | What it holds |
|---|---|
| `Model/` | `Graph`, `Node`, `PortDefinition`, `Connection`, `PortType`, the snapshot, topological sort |
| `Registry/` | `NodeRegistry` and descriptors, built by reflection from the attributes |
| `Evaluation/` | evaluator, cache, background session, reports, thumbnails |
| `Groups/` | group nodes, grouping / ungrouping, flattening before evaluation |
| `Nodes/` | every node type, one folder per category |
| `Algorithms/` | own code where OpenCV has nothing (active contours, level sets, label picking, metrics...) |
| `Serialization/` | project document, JSON options, copy / paste fragments, autosave |
| `Batch/` | batch plan, runner, CSV writers, data set writer, parameter sweep |
| `Export/Python/` | the Python script generator |
| `Scripting/` | Python interpreters, worker processes, sandboxes, code trust |
| `Training/` | YOLO training through the user's Ultralytics |
| `IO/` | image / video files, camera, ONNX model info, project-relative paths |
| `Templates/`, `Settings/`, `Help/`, `History/`, `Layout/` | as named |

## 2. The graph model

`Graph` is the *definition* of a pipeline: nodes and the wires between them. It **enforces its rules on every change**,
so it is never invalid:

- a wire goes from an existing output to an existing input of a compatible type,
- an input has at most one incoming wire (an output may feed any number),
- there are no cycles,
- a new wire may not change a type further down so that an existing wire becomes invalid (see [4](#4-port-types)).

Two kinds of errors use two mechanisms. A wrong wire is an *expected* user situation, so `Graph.CanConnect` /
`Connect` return a `ConnectResult` (with a reason enum and a message) - the editor calls `CanConnect` on every mouse
move while a wire is dragged. Programmer errors (a node from another graph, a duplicate id, null) throw.

`Connection` is a record of four values (source node id + port id, target node id + port id). Ids instead of object
references keep it a plain value: equality is free, and saving is a 1:1 copy.

The graph is **not thread-safe** and does not need to be: it is edited on one thread (the UI thread). Everything that
runs in the background works on a `GraphSnapshot` (next section).

## 3. Nodes, attributes and the registry

A node is a class derived from `Node`:

```csharp
[Node("filter.gaussian-blur", "Gaussian blur", Category = "Filters")]
public sealed class GaussianBlurNode : Node
{
    public GaussianBlurNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Sigma", Min = 0.1, Max = 20, Logarithmic = true)]
    public double Sigma { get => _sigma; set => SetParameter(ref _sigma, value); }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken ct) { ... }
}
```

- **Ports** are declared in the constructor and form the node's fixed "shape". Port lists are copy-on-write: a change
  replaces the list instead of editing it. Only groups and nodes whose ports follow a parameter (Dataset classes,
  Python node signature) change ports later.
- **Parameters** are properties marked `[Param]`. The setter goes through `SetParameter`, which bumps `Node.Version`
  when the value really changes. That version is what the cache compares - nobody has to "mark a node dirty".
  Versions come from **one global counter**: undo and opening a project create new node instances with the same ids,
  and a per-node counter could hand out the same "version 3" for two different parameter values.
- **`Evaluate` contract**: input Mats are borrowed (never disposed, modified or passed on); every declared output is
  set; errors are thrown and become a *Failed* status; the node writes no fields (the same instance may run on many
  images at once); long loops check the cancellation token.

`NodeRegistry` reads all of it **once**, by reflection, into immutable descriptors: type id, display name, category,
ports, parameters with their ranges and editors, "pick on image" metadata. The palette, the parameter panel, the help
browser, the serializer and the Python export all work from the descriptors - adding a node is one class with
attributes plus its help page and Python emitter (contract tests check both). Mistakes in the attributes fail when the
registry is built, i.e. in the first test, not when a user opens a particular project.

The type id (`"filter.gaussian-blur"`) is stored in project files and never changes; the display name may.

## 4. Port types

```text
Image > GrayImage > BinaryMask      (an "is-a" chain: a mask is a gray image is an image)
Labels, Number, Table               (separate: connect only to themselves)
```

Types describe the **meaning** of the data, not only the memory layout: a `BinaryMask` and a `GrayImage` are both
`CV_8UC1`, but only a mask is guaranteed to hold 0 and 255 - and morphology, contours and connected components rely on
that. A more specific type goes wherever a more general one is expected, never the other way round (a gray image must
pass a threshold to become a mask).

**Outputs that follow inputs.** Many operations keep the format of what comes in: blur a colour image and you get
colour, blur a gray one and you get gray. Such an output declares `typeFrom: [input]`; its declared type is the most
specific it can have, and its *current* type is `Widen(declared, type arriving at the input)`, resolved through the
graph (`OutputTypes.Resolve`). Consequences:

- an unconnected input is treated optimistically (as the most specific type), so disconnecting and deleting can only
  make types narrower - always safe;
- only connecting can widen a type, and `Graph.Connect` re-checks every wire downstream before it accepts the wire;
- bypassing a node is checked the same way (a bypassed Grayscale passes *colour* on).

`PortValueValidator` checks at run time that a node really produced what its port promises (a cheap layout check -
scanning every mask pixel would be too expensive).

## 5. Evaluation

```text
UI thread                         background (thread pool)
---------                         ------------------------
graph -> GraphSnapshot  ------->  GraphEvaluator.Evaluate(snapshot, cache)
                                    topological order / dataflow, per-node cache check
EvaluationReport (copies) <-----  thumbnails + requested full-size outputs copied
```

**Snapshot.** `Graph.CreateSnapshot()` copies the graph on the UI thread: nodes are shallow copies with the same ids,
groups are already flattened ([7](#7-groups)). A snapshot is immutable, so any number of threads may read it without
locks, and the editor may go on editing the live graph.

**Cache.** `EvaluationCache` is the execution state, kept apart from the definition. One entry per node holds its
outcome, its output values, and *what it was computed from*: the node's version, per input the upstream entry's stamp
and, for a node that reads a file (`IFileSource`), that file's size and time. An entry is reused when the version is the
same, every input is wired to the same output holding the same result, and the file did not change; coming back to the
window asks for an evaluation, so an image saved in another program shows up by itself. A parameter change therefore recomputes exactly the node and what lies below it; independent branches keep
their results. Undo rebuilds the graph from a snapshot, and `GraphSerializer.KeepUnchangedVersions` gives every node
that did not change its old version back, so undo recomputes only what it changed.

**Scheduling.** Nodes run in topological order (Kahn's algorithm, deterministic). With parallelism > 1 the evaluator
works as a *dataflow*: one task per node, each awaiting the tasks of its inputs and a slot in a semaphore. A fast branch
does not wait for a slow one (layer-by-layer would put a barrier after every layer). The limit stays low on purpose:
OpenCV already splits big operations across threads inside one node, and every running node holds its images.

**Errors.** A failing node is *Failed*, everything downstream *Skipped*, independent branches still run - the editor
shows one red node and keeps the other previews. Only cancellation aborts a run, and it leaves the cache consistent
(finished nodes stay cached, the running one keeps its previous entry).

**Editor session.** `EvaluationSession` is "the latest request wins": dragging a slider sends many requests per second;
each cancels the previous one, only one run touches the cache at a time (an async lock), and a superseded run never
delivers its report - an old image can never overwrite a newer one. Being replaced is returned as `null`, not as an
exception.

**Report.** Every Mat in an `EvaluationReport` is a *copy* owned by the report (thumbnails at ~256 px, plus the outputs
the main viewer asked for in full size). The UI may draw from it as long as it likes while the next evaluation replaces
cache entries in the background. `MeasurementTable` is immutable and is shared instead of copied.

## 6. Native memory and ownership

A `Mat` is a small managed object pointing to a large native buffer; the garbage collector sees only the small object.
In a batch run of hundreds of photos, memory would run out long before the GC collects. So ownership is explicit:

| Where | Owner |
|---|---|
| a node's inputs (`NodeInputs`) | borrowed from the cache: read only |
| a node's outputs (`NodeOutputs.CreateImage`) | the cache, from the moment they are created - nothing leaks if the node throws |
| cache entries | the cache; replacing an entry disposes the old Mats |
| report copies | the report; the UI disposes the previous report when a new one arrives |
| bypassed nodes | get *copies*, so no Mat is ever in two entries (it would be freed twice) |

`NodeOutputs` refuses an input passed through as an output, and the same Mat under two ports, for the same reason.

## 7. Groups

A group is a real subgraph (its own `Graph`) with "Group input" / "Group output" connection points, not a visual frame.
It can be copied, saved as a template and nested.

**Groups never compute.** Before evaluation, `GraphFlattener` replaces every group with its content and routes the
wires straight through the connection points; the snapshot keeps aliases ("this group's output is that inner node's
output") so the editor can still ask for a group's output. The evaluator, the cache, the batch runner and the Python
export therefore needed no group logic, and a parameter changed inside a group recomputes only what follows it. Node
ids are unique in the whole file, groups included, because flattening puts every node into one graph.

A group's output type follows its content, so changes inside a group are also checked against the graph *around* it
(`Graph.Parent`).

## 8. Project files

`GraphDocument` is the on-disk form (JSON, `.vnproj`), deliberately separate from the runtime model, so the format can
stay stable while the classes change:

- a node is `{ id, type, x, y, state }`; `state` is raw JSON of its `[Param]` properties - no per-node code in the
  serializer;
- enums are stored by name; paths relative to the project file (moving a project folder keeps it working);
- optional fields (`bypassed`, `preview`, frames' `kind`) are left out when they have their default, so files without
  a feature look the same and older files load with defaults - no format version bump for additive changes;
- loading goes through `Graph.Connect`, so a hand-edited file gets exactly the checks a wire drawn in the editor gets;
  values are checked against the parameter's limits and enum values like the panel would;
- saving is atomic (temporary file, then replace);
- **network paths** (`\\server\...`) are found before a project is loaded and the user is asked first: on Windows,
  opening such a path signs in to that server with the user's account and hands it a password hash.

Copy / paste works on documents too (`GraphFragments`): a copy is serialized, gets new ids on paste, and goes through
the normal loading code.

## 9. The editor (VisionNodes.App)

MVVM with Avalonia 12, compiled bindings and CommunityToolkit.Mvvm; the canvas is Nodify.Avalonia.

- `EditorViewModel` (split into partial files by feature: clipboard, groups, layout, templates, quick add, profile...)
  owns the `Graph`, the `EvaluationSession` and the canvas items: `NodeViewModel`s, `FrameViewModel`s and
  `CommentViewModel`s (a comment is a frame with a kind that holds no nodes).
- The **parameter panel** is generated from the node's descriptors: sliders, check boxes, combo boxes, file pickers,
  matrix and code editors, all chosen by `ParamKind` and the property type.
- **Evaluation** is requested after every change; the report is applied on the UI thread. Thumbnails are handed over
  between ViewModels when the canvas is rebuilt (undo, entering a group), so previews do not blink.
- **Undo / redo** stores whole-graph JSON snapshots (`EditorHistory`): every edit is one `Edit("label", action)` step.
  Snapshots instead of per-operation inverse actions are simple and always correct for every kind of edit; the cache
  survives through the version carry-over described in [5](#5-evaluation).
- The UI never runs a node directly (`Node.Evaluate` is not visible outside Core).

## 10. Batch runs

`BatchPlan` decides what will run: source items (folder, video frames), output names, CSV files, the data set - and
reports every problem (missing model, overwritten sources, duplicate names) *before* the run starts.

`BatchRunner` is a producer - consumer pipeline:

```text
                +-- worker 1: evaluate graph -> save image --+
 plan.Items ----+-- worker 2: evaluate graph -> save image --+--> bounded Channel --> consumer: CSV rows, progress
                +-- worker N ...                           --+
```

- workers: `Parallel.ForEachAsync` with a limit (default: half the processors - OpenCV uses threads inside nodes);
- every image in progress has its own `EvaluationCache`; caches are pooled and reused, so branches that do not depend
  on the file are not computed again;
- each item gets its own snapshot in which only the source node is a fresh copy (`GraphSnapshot.WithChangedNode`) -
  every other node copy is shared, which is safe because evaluation only reads nodes;
- one consumer writes the CSV files in order, so no locks around files; the bounded channel gives back-pressure;
- a video is read by ONE reader in order (seeking in compressed video decodes the same stretches many times) into a
  small bounded channel; workers take frames from it.

`ParameterSweep` runs one graph over a grid of parameter values; it keeps one node copy per value, so the cache reuses
results across settings with the same value.

## 11. Training data sets and YOLO models

The Dataset node turns label maps into training data (YOLO boxes or polygons, COCO, or class folders), with a
train / validation split and optional augmentation; every random value comes from a seed, so a re-run and the exported
Python script produce the same files. A review window stores manual corrections as data (`AnnotationCorrections`),
matched to objects by position, not by label number.

Training runs Ultralytics in the user's own Python (outside the app process; the app reads progress lines from its
output) and exports ONNX. Inference uses OpenCV DNN (`ReadNetFromOnnx`), so no extra runtime is needed and the Python
export can use `cv2.dnn` too. A `Net` is not thread-safe, so networks are pooled per file. All YOLO nodes are marked
experimental.

## 12. Export to Python

`PythonExporter` turns the graph (or a selection) into a standalone script that needs only numpy and
opencv-contrib-python. Every node type has an *emitter* (`PythonEmitters`, a contract test enforces it); shared code
lives in `PythonHelpers`; groups become functions; an optional command line processes a file, folder or video like the
batch run.

Correctness is checked by **golden tests**: every node type and option is exported, run in a real Python, and compared
with the app's result pixel by pixel. That is why own algorithms are written with the same OpenCV calls and the same
arithmetic on both sides (integer math for ties, NumPy's rounding and percentile rules...). A step that can differ
slightly is marked in the export window and commented in the script.

## 13. Python nodes and their isolation

A Python node runs the user's own code (`def process(...)` with numpy / scikit-image). User code can do anything the
user's account can, and a shared project must never run code just by being opened, so the design is layered:

1. **Trust** - code from projects, templates, packs or the clipboard does not run until the user reviews and approves
   it (approval by SHA-256 of the code); batch runs refuse unapproved code.
2. **A separate worker process**, talking over stdin / stdout pipes only; a crash or a memory blow-up there is not the
   app's.
3. **Limits** - time (kill), memory (Job Object / setrlimit / a footprint watch on macOS), output size; cancelling
   kills the worker.
4. **A clean start** - `python -I -B`, an empty temporary working folder, a minimal environment.
5. **A guard inside Python** (audit hooks): no network, no new processes, no writes outside the work folder, no
   native libraries outside the installation. Defence in depth, not a boundary.
6. **The operating system's sandbox** - Windows Low Integrity or AppContainer, Linux bubblewrap, macOS sandbox-exec.

Workers are pooled (`PythonWorkerPool`) and thrown away after a crash, a timeout or a blocked action. The interpreter
is the user's own; the app finds interpreters by reading files, never by running them.

## 14. Settings, autosave, templates, help

- **Settings** (`settings.json`): limits with ranges that follow the computer (processors, memory, free disk).
- **Autosave** writes a *separate* backup of an unsaved project; the user's own file is only written by Save. Each app
  instance holds an open lock file, so a backup whose lock can be taken belongs to an instance that ended - that is
  what is offered for recovery.
- **Templates**: built-in ones are built in code (the compiler and `Graph.Connect` check them); user templates are
  JSON files without file paths.
- **Help**: one Markdown page per node, compiled into Core; a contract test checks that every node has one and that
  its first heading is the node's display name.

## 15. Tests and releases

`VisionNodes.Core.Tests` (xUnit) covers the model rules, every node, the evaluator and cache, batch runs, data sets,
project files, the Python export (golden tests, need `VISIONNODES_PYTHON`) and the Python isolation. Contract tests
walk the registry: every parameter bumps the version, every node has help and an emitter, table producers declare
their columns, and so on. CI runs on Windows, Linux and macOS (Apple Silicon and Intel).

Releases are built by `.github/workflows/release.yml` on a tag `v<version>`, each package on its own platform by a
script in `installer/` (runnable by hand too): an Inno Setup installer on Windows, an ad hoc signed app bundle in a
`.dmg` on macOS, an AppImage on Linux. The app is published self-contained, neither trimmed (nodes, parameters and
help are found by reflection) nor single-file (OpenCV is a native library next to the executable); the version
comes from the tag (`-p:Version`). The workflow creates a draft release with the packages, their checksums and the
notes from `docs/release-notes/`; publishing it stays a manual step.

## 16. Decisions in short

| Decision | Why |
|---|---|
| Core without UI dependencies | the same pipeline runs in the editor, batch runs, tests and the Python export |
| Nodes described by attributes, registry by reflection | adding a node is one class; UI and serializer are generic |
| Graph validated on every change | it can never be invalid; a wrong wire is a result, not an exception |
| Typed ports with "follows input" outputs | masks stay masks, colour stays colour, checked while wiring |
| Parameter versions from one global counter | the cache knows what changed without "dirty" flags, also across undo |
| Immutable snapshots for evaluation | background work without locks on the graph |
| Flattened groups | the evaluator, cache, batch and export needed no group logic |
| Copies in reports, explicit Mat ownership | the UI never shares a native buffer with a background thread; no leaks in batch runs |
| Dataflow scheduling with a small limit | parallel branches without barriers or CPU oversubscription |
| Producer - consumer batch with bounded channels | parallel images, ordered files, bounded memory |
| Whole-graph snapshots for undo | simple and always correct; cache kept by version carry-over |
| OpenCV first, own code only where OpenCV has nothing | fewer bugs, and the Python export can use the same calls |
| Golden tests against real Python | the exported script is proven to compute what the app does |
| Layered isolation for user Python code | opening a shared project must never be enough to run code |
| Self-contained, untrimmed packages; a draft release from a tag | nothing to install first; reflection keeps working; a person publishes |
