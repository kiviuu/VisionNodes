using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using Mat = OpenCvSharp.Mat;

namespace VisionNodes.App.ViewModels.Editor;

// Live comparison windows of Compare nodes: one window per node, refreshed after every evaluation.
public partial class EditorViewModel
{
    private readonly ICompareWindowService _compareWindows;
    private readonly List<CompareViewModel> _comparisons = new();

    // The Compare node the node menu was opened on (see PrepareContextMenu); null for other nodes.
    private NodeViewModel? _contextCompare;

    /// <summary>The node menu shows "Open comparison window" - only on Compare nodes.</summary>
    public bool HasContextCompare => _contextCompare is not null;

    /// <summary>
    /// Opens (or brings to the front) the comparison window of a Compare node - the button on the node passes
    /// the node itself; without a parameter, the selected node.
    /// </summary>
    [RelayCommand]
    private void OpenComparison(NodeViewModel? node)
    {
        node ??= SelectedNode;
        if (node?.Node is not CompareNode)
        {
            StatusText = "Select a Compare node first.";
            return;
        }
        CompareViewModel comparison = _comparisons.FirstOrDefault(c => c.NodeId == node.Node.Id) ?? CreateComparison(node);
        _compareWindows.ShowOrActivate(comparison);
        RequestRefresh(); // fill it right away
    }

    /// <summary>Node menu "Open comparison window" (on the node the menu was opened on).</summary>
    [RelayCommand]
    private void OpenContextComparison() => OpenComparison(_contextCompare);

    private CompareViewModel CreateComparison(NodeViewModel node)
    {
        var comparison = new CompareViewModel(node.Node.Id, $"Compare - {node.Title}");
        comparison.Closed += (_, _) =>
        {
            _comparisons.Remove(comparison); // no more refreshes...
            comparison.Dispose();            // ...and its images are freed
        };
        _comparisons.Add(comparison);
        return comparison;
    }

    /// <summary>What one open window needs from the next evaluation (collected BEFORE it starts).</summary>
    private sealed record ComparisonRequest(CompareViewModel View, bool NodeExists, OutputRef? A, OutputRef? B,
        PortType? TypeA, PortType? TypeB)
    {
        public IEnumerable<OutputRef> Sources => new[] { A, B }.OfType<OutputRef>();
    }

    /// <summary>For every open window: which outputs feed its node's A and B (they are added to the evaluation).</summary>
    private List<ComparisonRequest> ComparisonRequests() => _comparisons.Select(view =>
    {
        // The Compare node may lie on another level than the one shown (inside a group, or outside the open one).
        bool exists = GraphContaining(view.NodeId) is not null;
        OutputRef? a = exists ? InputSource(view.NodeId, CompareNode.InputA) : null;
        OutputRef? b = exists ? InputSource(view.NodeId, CompareNode.InputB) : null;
        return new ComparisonRequest(view, exists, a, b, TypeOf(a), TypeOf(b));
    }).ToList();

    private OutputRef? InputSource(Guid nodeId, string port) =>
        GraphContaining(nodeId)?.GetInputConnection(nodeId, port) is { } wire ? new OutputRef(wire.SourceNodeId, wire.SourcePortId) : null;

    private PortType? TypeOf(OutputRef? output) =>
        output is { } o ? ActualType(o) : null;

    /// <summary>
    /// Fills the open windows from a fresh report. The images are only BORROWED from the report (it lives until
    /// the end of RefreshAsync) and copied on the thread pool - the main preview may TAKE the same image later.
    /// </summary>
    private async Task UpdateComparisonsAsync(EvaluationReport report, IReadOnlyList<ComparisonRequest> requests, int generation)
    {
        if (requests.Count == 0)
        {
            return;
        }
        var inputs = requests.Select(r => (
            A: r.A is { } a ? report.GetFullResolution(a) : null,
            B: r.B is { } b ? report.GetFullResolution(b) : null,
            Metrics: MetricsText(report, r.View.NodeId),
            Message: ComparisonMessage(report, r))).ToList();

        // Copies, bitmaps and difference maps of full-size images: tens of ms each - not on the UI thread.
        List<ComparisonContent> contents = await Task.Run(() => inputs.Select(i => ComparisonContent.Create(i.A, i.B)).ToList());

        for (int i = 0; i < requests.Count; i++)
        {
            ComparisonRequest request = requests[i];
            ComparisonContent content = contents[i];
            // A newer refresh is on its way (its result will replace this one), or the window was closed meanwhile.
            if (generation != _refreshGeneration || !_comparisons.Contains(request.View))
            {
                content.Dispose();
                continue;
            }
            request.View.Update(content.A, request.TypeA, content.B, request.TypeB, content.BitmapA, content.BitmapB,
                content.DifferenceMap, content.Largest, inputs[i].Metrics, inputs[i].Message);
        }
    }

    /// <summary>The node's numbers in one line ("" when it produced none).</summary>
    private static string MetricsText(EvaluationReport report, Guid nodeId)
    {
        if (report.GetNumber(nodeId, CompareNode.PsnrPort) is not { } psnr)
        {
            return "";
        }
        double ssim = report.GetNumber(nodeId, CompareNode.SsimPort) ?? double.NaN;
        double mse = report.GetNumber(nodeId, CompareNode.MsePort) ?? double.NaN;
        double max = report.GetNumber(nodeId, CompareNode.MaxPort) ?? double.NaN;
        double changed = report.GetNumber(nodeId, CompareNode.ChangedPort) ?? double.NaN;
        // OpenCV gives ~361 dB for MSE 0: say what it means instead.
        string psnrText = mse == 0 ? "identical" : $"{psnr:0.00} dB";
        return $"PSNR {psnrText}   ·   SSIM {ssim:0.0000}   ·   MSE {mse:0.##}   ·   max difference {max:0}   ·   changed {changed:0.##} %";
    }

    private static string ComparisonMessage(EvaluationReport report, ComparisonRequest request)
    {
        if (!request.NodeExists)
        {
            return "This Compare node is no longer in the project (deleted, or a different project was opened).";
        }
        if (request.A is null || request.B is null)
        {
            return "Connect both inputs: A = the reference, B = what is compared with it.";
        }
        return report.GetOutcome(request.View.NodeId) is { Status: NodeStatus.Failed } outcome
            ? outcome.Message ?? "The Compare node failed."
            : "";
    }

    /// <summary>What a window gets: copies of A and B (for pixel values), their bitmaps and the difference map.</summary>
    private sealed class ComparisonContent : IDisposable
    {
        public Mat? A { get; private init; }
        public Mat? B { get; private init; }
        public Bitmap? BitmapA { get; private init; }
        public Bitmap? BitmapB { get; private init; }
        public Bitmap? DifferenceMap { get; private init; }
        public double Largest { get; private init; }

        /// <summary>Runs on the thread pool; the inputs are only read.</summary>
        public static ComparisonContent Create(Mat? a, Mat? b)
        {
            var created = new List<IDisposable>();
            try
            {
                Mat? copyA = Track(a?.Clone());
                Mat? copyB = Track(b?.Clone());
                Bitmap? bitmapA = Track(copyA is null ? null : MatBitmapConverter.ToBitmap(copyA));
                Bitmap? bitmapB = Track(copyB is null ? null : MatBitmapConverter.ToBitmap(copyB));
                double largest = 0;
                Bitmap? map = copyA is not null && copyB is not null && copyA.Size() == copyB.Size()
                    ? Track(MatBitmapConverter.ToDifferenceMap(copyA, copyB, out largest))
                    : null;
                return new ComparisonContent
                {
                    A = copyA, B = copyB, BitmapA = bitmapA, BitmapB = bitmapB, DifferenceMap = map, Largest = largest
                };
            }
            catch
            {
                // Nobody would ever get what was made so far: free it here.
                foreach (IDisposable item in created)
                {
                    item.Dispose();
                }
                throw;
            }

            T? Track<T>(T? item) where T : class, IDisposable
            {
                if (item is not null)
                {
                    created.Add(item);
                }
                return item;
            }
        }

        public void Dispose()
        {
            A?.Dispose();
            B?.Dispose();
            BitmapA?.Dispose();
            BitmapB?.Dispose();
            DifferenceMap?.Dispose();
        }
    }
}
