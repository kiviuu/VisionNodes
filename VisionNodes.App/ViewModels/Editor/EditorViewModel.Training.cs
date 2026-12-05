using System;
using System.IO;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Segmentation;

namespace VisionNodes.App.ViewModels.Editor;

// Training a YOLO model on a Dataset node's data set, and putting the result into a YOLO detector / segmentation /
// classifier node.
public partial class EditorViewModel
{
    private readonly ITrainingWindowService _training;

    /// <summary>
    /// The node menu's "Train model...": the training window for the selected Dataset node. One window at a time -
    /// asking again brings the open one forward.
    /// </summary>
    [RelayCommand]
    private void TrainContextDataset()
    {
        if (_training.IsOpen)
        {
            _training.Activate();
            return;
        }
        if (SelectedNode is not { Node: DatasetNode dataset })
        {
            return;
        }
        // The pretrained weights Ultralytics downloads land in Python's working folder: one per user, kept for later runs.
        string weights = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "Ultralytics");
        _training.Show(new TrainingViewModel(dataset, PythonNode.Runtime, weights, _dialogs, UseTrainedModel,
            () => _pythonSettings.Show("ultralytics")));
    }

    /// <summary>
    /// The trained model into the graph, as ONE undo step: the node for its task (YOLO detector, YOLO segmentation or
    /// YOLO classifier) already on this level gets it; without one, a new node is added below the Dataset node and
    /// wired to the same picture the Dataset node gets.
    /// </summary>
    public void UseTrainedModel(string onnxPath, Guid datasetId)
    {
        string task = TryReadTask(onnxPath) ?? "detect";
        string title = task switch
        {
            "segment" => "YOLO segmentation",
            "classify" => "YOLO classifier",
            _ => "YOLO detector"
        };
        Edit("Use trained model", () =>
        {
            NodeViewModel? target = Nodes.FirstOrDefault(n => IsFor(n.Node, task));
            if (target is null)
            {
                NodeViewModel? dataset = Nodes.FirstOrDefault(n => n.Node.Id == datasetId);
                Point location = dataset is null ? ViewportLocation + new Point(240, 80) : dataset.Location + new Point(0, 320);
                target = AddNode(task switch
                {
                    "segment" => new YoloSegmentationNode(),
                    "classify" => new YoloClassifierNode(),
                    _ => new YoloDetectorNode()
                }, location);
                // The same picture as the data set's: the wire that enters the Dataset node's Image input.
                if (dataset is not null && _graph.GetInputConnection(datasetId, DatasetNode.ImagePort) is { } wire
                    && Nodes.FirstOrDefault(n => n.Node.Id == wire.SourceNodeId)?.Outputs.FirstOrDefault(c => c.Port.Id == wire.SourcePortId) is { } source)
                {
                    ConnectCore(source, target.Inputs.First(c => c.Port.Id == YoloDetectorNode.ImagePort)); // all three: "image"
                }
            }
            switch (target.Node)
            {
                case YoloSegmentationNode segmenter: segmenter.ModelPath = onnxPath; break;
                case YoloClassifierNode classifier: classifier.ModelPath = onnxPath; break;
                case YoloDetectorNode detector: detector.ModelPath = onnxPath; break;
            }
            target.ReloadParameters(); // the path was set behind the panel's back
            SelectedItems.Clear();
            SelectedItems.Add(target);
            RequestRefresh();
        });
        StatusText = $"The {title} node uses {Path.GetFileName(onnxPath)} (Ctrl+Z undoes it).";
    }

    /// <summary>Is this the node that runs models of the task?</summary>
    private static bool IsFor(Node node, string task) => task switch
    {
        "segment" => node is YoloSegmentationNode,
        "classify" => node is YoloClassifierNode,
        _ => node is YoloDetectorNode
    };

    /// <summary>The model's task from its metadata ("detect", "segment", "classify"); null when the file cannot be read.</summary>
    private static string? TryReadTask(string onnxPath)
    {
        try
        {
            return OnnxModelInfo.Read(onnxPath).Task;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
