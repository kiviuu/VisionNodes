using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Help;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The help window: a list of topics on the left (Getting started + every node, grouped by category)
/// and the selected page on the right.
/// </summary>
public sealed partial class HelpViewModel : ViewModelBase
{
    public HelpViewModel(NodeRegistry registry)
    {
        var topics = new List<HelpTopicViewModel> { HelpTopicViewModel.Overview(), HelpTopicViewModel.Settings(), HelpTopicViewModel.PythonSecurity() };
        // The registry is already sorted by category; every category gets a header row, then its nodes.
        foreach (IGrouping<string, NodeDescriptor> category in registry.Nodes.GroupBy(node => node.Category))
        {
            topics.Add(HelpTopicViewModel.Header(category.Key));
            topics.AddRange(category.Select(HelpTopicViewModel.ForNode));
        }
        Topics = topics;
        SelectedTopic = topics[0];
    }

    /// <summary>One flat list: category headers (not selectable) and pages.</summary>
    public IReadOnlyList<HelpTopicViewModel> Topics { get; }

    [ObservableProperty]
    public partial HelpTopicViewModel? SelectedTopic { get; set; }

    /// <summary>Shows the page of <paramref name="node"/>, or "Getting started" for null.</summary>
    public void Show(NodeDescriptor? node) =>
        SelectedTopic = Topics.FirstOrDefault(t => !t.IsHeader && t.Descriptor == node) ?? Topics[0];

    /// <summary>Shows a page that is not a node's (e.g. <see cref="HelpPage.PythonSecurityId"/>).</summary>
    public void ShowPage(string pageId) =>
        SelectedTopic = Topics.FirstOrDefault(t => t.PageId == pageId) ?? Topics[0];
}

/// <summary>One row of the topic list: a category header or a page (a node, or the overview).</summary>
public sealed class HelpTopicViewModel
{
    private HelpTopicViewModel(string title, bool isHeader, NodeDescriptor? descriptor, IReadOnlyList<HelpBlock> blocks,
        string? pageId = null)
    {
        PageId = pageId ?? descriptor?.TypeId;
        Title = title;
        IsHeader = isHeader;
        Descriptor = descriptor;
        Blocks = blocks;
        if (descriptor is not null)
        {
            // The palette entry already knows how to describe the ports (coloured dots + texts): reuse it.
            Ports = new PaletteItemViewModel(descriptor);
            Parameters = descriptor.Parameters.Select(HelpParameterViewModel.From).ToList();
        }
    }

    public static HelpTopicViewModel Overview() =>
        new("Getting started", isHeader: false, descriptor: null, HelpPage.Find(HelpPage.OverviewId) ?? [], HelpPage.OverviewId);

    public static HelpTopicViewModel PythonSecurity() =>
        new("Python nodes: security", isHeader: false, descriptor: null, HelpPage.Find(HelpPage.PythonSecurityId) ?? [],
            HelpPage.PythonSecurityId);

    public static HelpTopicViewModel Settings() =>
        new("Settings", isHeader: false, descriptor: null, HelpPage.Find(HelpPage.SettingsId) ?? [], HelpPage.SettingsId);

    public static HelpTopicViewModel Header(string category) => new(category, isHeader: true, null, []);

    public static HelpTopicViewModel ForNode(NodeDescriptor node) =>
        new(node.DisplayName, isHeader: false, node,
            // Every built-in node has a page (a contract test checks it); this fallback is for future nodes.
            HelpPage.Find(node.TypeId) ?? [new HelpHeading(1, node.DisplayName), new HelpParagraph(node.Description ?? "")]);

    public string Title { get; }

    /// <summary>The help page's id (a node's type id, or a general page's); null for headers.</summary>
    public string? PageId { get; }

    public bool IsHeader { get; }

    public NodeDescriptor? Descriptor { get; }

    public string? Category => Descriptor?.Category;

    /// <summary>The page itself (from the .md file).</summary>
    public IReadOnlyList<HelpBlock> Blocks { get; }

    /// <summary>Inputs and outputs with their type dots; null for the overview.</summary>
    public PaletteItemViewModel? Ports { get; }

    // A node with configurable ports: the sample's ports are only a new node's defaults - not listed as the node's.
    public bool HasInputs => !HasConfigurablePorts && Ports?.Inputs.Count > 0;

    public bool HasOutputs => !HasConfigurablePorts && Ports?.Outputs.Count > 0;

    /// <summary>Each node declares its own ports (a Python node: its Ports list): the page says so instead of listing them.</summary>
    public bool HasConfigurablePorts => Descriptor?.HasConfigurablePorts == true;

    /// <summary>Generated from [Param] attributes, so the page can never disagree with the code.</summary>
    public IReadOnlyList<HelpParameterViewModel> Parameters { get; } = [];

    public bool HasParameters => Parameters.Count > 0;
}

/// <summary>One parameter in the help: name, kind and range, default, description, and the choices.</summary>
public sealed record HelpParameterViewModel(string Name, string Details, string? Description,
    IReadOnlyList<ChoiceDescriptor> Choices)
{
    public bool HasChoices => Choices.Count > 0;

    public static HelpParameterViewModel From(ParameterDescriptor parameter)
    {
        string details = Kind(parameter);
        if (DefaultText(parameter, parameter.DefaultValue) is { } defaultText)
        {
            details += $" · default {defaultText}";
        }
        return new HelpParameterViewModel(parameter.DisplayName, details, parameter.Description, parameter.Choices);
    }

    /// <summary>"whole number 0 - 255", "number 0.1 - 20 (logarithmic slider)", "on / off", "folder"...</summary>
    private static string Kind(ParameterDescriptor parameter)
    {
        if (parameter.IsNumeric)
        {
            string kind = parameter.ValueType == typeof(int) ? "whole number" : "number";
            string range = (double.IsFinite(parameter.Min), double.IsFinite(parameter.Max)) switch
            {
                (true, true) => $" {Format(parameter.Min)} - {Format(parameter.Max)}",
                (true, false) => $" from {Format(parameter.Min)}",
                (false, true) => $" up to {Format(parameter.Max)}",
                _ => ""
            };
            string step = parameter.Step > 0 ? $" in steps of {Format(parameter.Step)}" : "";
            return kind + range + step + (parameter.IsLogarithmic ? " (logarithmic slider)" : "");
        }
        if (parameter.ValueType == typeof(bool))
        {
            return "on / off";
        }
        if (parameter.ValueType.IsEnum)
        {
            return "choice";
        }
        return parameter.Kind switch
        {
            ParamKind.FilePath => "file",
            ParamKind.FolderPath => "folder",
            ParamKind.Kernel => "matrix, one row per line",
            ParamKind.Ports => "list of inputs and outputs",
            ParamKind.AnnotationCorrections => "made in the review window",
            _ => "text"
        };
    }

    private static string? DefaultText(ParameterDescriptor parameter, object? value) => value switch
    {
        null => null,
        bool b => b ? "on" : "off",
        double d => Format(d),
        string s when parameter.Kind == ParamKind.Kernel || s.Length == 0 => null, // nothing useful in one line
        string s => $"\"{s}\"",
        _ => value.ToString()
    };

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
