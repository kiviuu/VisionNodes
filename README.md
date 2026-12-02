# VisionNodes

> **Status: in development.** The core features work and are covered by tests, but the app is not released yet - expect changes.

VisionNodes is a cross-platform desktop app (Windows / macOS / Linux) for **image processing and analysis as a node graph**. You build a pipeline from nodes - load an image, filter it, threshold, apply morphology, segment and measure objects - and see the result of every step live.

## Highlights

- **Node editor** with live preview, undo/redo, groups (sub-graphs), templates, bypass, reroute points and a minimap
- **60+ operations** built on OpenCV: filters, edges, thresholding, morphology, skeletonization, segmentation (watershed, connected components, contours), geometry, color, histograms, feature detection (Hough lines / circles, corners, template matching) and object measurements
- **Batch processing** of a whole image folder or of video frames, in parallel, with progress, cancellation and CSV measurements
- **Export to Python**: the selected nodes or the whole graph become a standalone OpenCV script (function + CLI), checked against the app by golden tests
- Built-in help page for every node

## Tech stack

- **C# / .NET 10**
- **Avalonia 12** (MVVM, compiled bindings) + **CommunityToolkit.Mvvm**
- **Nodify.Avalonia** for the graph canvas
- **OpenCvSharp4** (OpenCV 4.14)
- **xUnit** - 1000+ tests of the engine and the nodes
- `System.Text.Json` for saving projects

The graph engine (`VisionNodes.Core`) does not depend on the UI: it evaluates the graph topologically, in parallel, with result caching, cancellation and progress reporting.

## Build and run

Requires the .NET 10 SDK.

```
dotnet build
dotnet test
dotnet run --project VisionNodes.App
```
