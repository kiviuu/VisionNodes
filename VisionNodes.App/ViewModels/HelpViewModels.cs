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
        var topics = new List<HelpTopicViewModel> { HelpTopicViewModel.Overview() };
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
}

/// <summary>One row of the topic list: a category header or a page (a node, or the overview).</summary>
public sealed class HelpTopicViewModel
{
    private HelpTopicViewModel(string title, bool isHeader, NodeDescriptor? descriptor, IReadOnlyList<HelpBlock> blocks)
    {
        Title = title;
        IsHeader = isHeader;
        Descriptor = descriptor;
        Blocks = blocks;
        if (descriptor is not null)
        {
            // The palette entry already knows how to describe the ports (coloured dots + texts): reuse it.
            Ports = new PaletteItemViewModel(descriptor);
            Node defaults = descriptor.Create(); // a throwaway instance, to read the default values
            Parameters = descriptor.Parameters.Select(p => HelpParameterViewModel.From(p, defaults)).ToList();
        }
    }

    public static HelpTopicViewModel Overview() =>
        new("Getting started", isHeader: false, descriptor: null, HelpPage.Find(HelpPage.OverviewId) ?? []);

    public static HelpTopicViewModel Header(string category) => new(category, isHeader: true, null, []);

    public static HelpTopicViewModel ForNode(NodeDescriptor node) =>
        new(node.DisplayName, isHeader: false, node,
            // Every built-in node has a page (a contract test checks it); this fallback is for future nodes.
            HelpPage.Find(node.TypeId) ?? [new HelpHeading(1, node.DisplayName), new HelpParagraph(node.Description ?? "")]);

    public string Title { get; }

    public bool IsHeader { get; }

    public NodeDescriptor? Descriptor { get; }

    public string? Category => Descriptor?.Category;

    /// <summary>The page itself (from the .md file).</summary>
    public IReadOnlyList<HelpBlock> Blocks { get; }

    /// <summary>Inputs and outputs with their type dots; null for the overview.</summary>
    public PaletteItemViewModel? Ports { get; }

    public bool HasInputs => Ports?.Inputs.Count > 0;

    public bool HasOutputs => Ports?.Outputs.Count > 0;

    /// <summary>Generated from [Param] attributes, so the page can never disagree with the code.</summary>
    public IReadOnlyList<HelpParameterViewModel> Parameters { get; } = [];

    public bool HasParameters => Parameters.Count > 0;
}

/// <summary>One parameter in the help: name, kind and range, default, description, and the choices.</summary>
public sealed record HelpParameterViewModel(string Name, string Details, string? Description,
    IReadOnlyList<ChoiceDescriptor> Choices)
{
    public bool HasChoices => Choices.Count > 0;

    public static HelpParameterViewModel From(ParameterDescriptor parameter, Node defaults)
    {
        string details = Kind(parameter);
        if (DefaultText(parameter, parameter.GetValue(defaults)) is { } defaultText)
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
            return kind + range + (parameter.IsLogarithmic ? " (logarithmic slider)" : "");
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
