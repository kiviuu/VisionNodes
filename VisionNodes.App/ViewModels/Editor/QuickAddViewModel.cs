using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Controls;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// "Quick add": the search box that opens on the canvas (Space / Tab, the canvas menu, or a wire dropped on
/// empty canvas). Type a few letters, pick a node with the arrows, Enter adds it where the box was opened.
/// </summary>
/// <remarks>
/// <para>
/// The ViewModel only knows WHAT is listed and WHERE (in canvas coordinates) the node goes. The view binds a
/// Popup to <see cref="IsOpen"/> and <see cref="Anchor"/>, and forwards the arrow keys and Enter.
/// </para>
/// <para>
/// Opened from a dragged wire (<see cref="Source"/> is set), only node types with a port that fits the wire
/// are listed, and the new node gets connected to it.
/// </para>
/// <para>
/// Besides the node types it lists the user's saved Python nodes (My Python nodes), read again at every opening -
/// they change when one is saved or deleted. A saved node fits a wire by its own ports (its signature).
/// </para>
/// </remarks>
public partial class QuickAddViewModel : ViewModelBase
{
    // How many nodes added by quick add are offered first while the box is still empty.
    private const int RecentCount = 5;

    private readonly IReadOnlyList<PaletteItemViewModel> _types;
    private readonly Func<IEnumerable<PaletteItemViewModel>> _saved;
    private readonly Action<PaletteItemViewModel, Point, ConnectorViewModel?> _add;
    private readonly List<string> _recent = new(); // PaletteItemViewModel.Key: survives re-reading the saved nodes

    // The candidates for the current opening: everything, or what fits the dragged wire.
    private IReadOnlyList<PaletteItemViewModel> _candidates = [];

    /// <param name="saved">The palette entries of the user's saved Python nodes, as they are now.</param>
    /// <param name="add">Adds the chosen entry's node at a canvas point, connected to the wire if there is one.</param>
    public QuickAddViewModel(NodeRegistry registry, Func<IEnumerable<PaletteItemViewModel>> saved,
        Action<PaletteItemViewModel, Point, ConnectorViewModel?> add)
    {
        _saved = saved;
        _add = add;
        // One palette item (with its throwaway sample node) per type, made once: the search runs on every key.
        _types = registry.Nodes
            .Where(d => d.NodeType != typeof(OutputNode) && !d.IsHidden) // Output and groups: created by the editor
            .Select(d => new PaletteItemViewModel(d))
            .ToList();
    }

    /// <summary>Bound two-way to Popup.IsOpen: a click outside the box closes it (light dismiss).</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    /// <summary>The matching node types, best first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PaletteItemViewModel> Results { get; private set; } = [];

    /// <summary>The highlighted entry: what Enter adds.</summary>
    [ObservableProperty]
    public partial PaletteItemViewModel? Selected { get; set; }

    /// <summary>One-line hint above the box ("connects to: Mask (binary mask)" when opened from a wire).</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = "";

    /// <summary>"No node fits" etc.; empty when there are results.</summary>
    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    /// <summary>Where the popup appears, in the CANVAS VIEW's coordinates (a 1 x 1 rectangle at the mouse).</summary>
    [ObservableProperty]
    public partial Rect Anchor { get; private set; }

    /// <summary>Where the node will be created, in canvas (graph) coordinates.</summary>
    public Point Location { get; private set; }

    /// <summary>The connector the wire was dragged from, or null when opened without a wire.</summary>
    public ConnectorViewModel? Source { get; private set; }

    /// <param name="location">Canvas coordinates of the new node.</param>
    /// <param name="anchor">Where to show the box, in the canvas view's coordinates.</param>
    /// <param name="source">The dragged wire's connector, or null.</param>
    /// <param name="sourceType">
    /// The wire's data type: for an output its CURRENT type (Gaussian blur fed with colour gives colour), for an
    /// input its declared type.
    /// </param>
    public void Open(Point location, Rect anchor, ConnectorViewModel? source, PortType? sourceType)
    {
        Location = location;
        Anchor = anchor;
        Source = source;
        // The node types, then the saved Python nodes (at the end: with an empty box the types come first).
        List<PaletteItemViewModel> all = _types.Concat(_saved()).ToList();

        if (source is null || sourceType is not { } type)
        {
            _candidates = all;
            Header = "Add node";
        }
        else
        {
            // Dragged from an OUTPUT: nodes with an input that takes this data. From an INPUT (wire dragged
            // backwards): nodes with an output that can feed it.
            _candidates = all
                .Where(item => source.IsInput
                    ? PortMatching.OutputsFeeding(item.Sample, type).Count > 0
                    : PortMatching.InputsAccepting(item.Sample, type).Count > 0)
                .ToList();
            Header = $"Add node {(source.IsInput ? "feeding" : "fed by")} '{source.Title}' ({PortTypeStyle.DisplayName(type)})";
        }

        // Setting Query to "" raises no change when it already was "" (so OnQueryChanged would not run, and the
        // list would stay the one of the previous opening): Update is called explicitly.
        Query = "";
        Update();
        IsOpen = true;
    }

    /// <summary>Moves the highlight by <paramref name="delta"/> entries (arrow keys), wrapping around the ends.</summary>
    public void MoveSelection(int delta)
    {
        if (Results.Count == 0)
        {
            return;
        }
        int index = Selected is null ? -1 : IndexOf(Selected);
        int next = ((index + delta) % Results.Count + Results.Count) % Results.Count; // modulo that works for -1
        Selected = Results[next];
    }

    /// <summary>Adds the given entry (a click) or the highlighted one (Enter), then closes.</summary>
    [RelayCommand]
    private void Confirm(PaletteItemViewModel? item)
    {
        item ??= Selected;
        if (item is null)
        {
            return;
        }
        // Close BEFORE adding: the popup is gone when the new node appears and the canvas takes the focus back.
        ConnectorViewModel? source = Source;
        Close();
        Remember(item.Key);
        _add(item, Location, source);
    }

    /// <summary>Escape, or a click outside the box.</summary>
    public void Close()
    {
        IsOpen = false;
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            Source = null; // do not keep a node of the old graph alive
        }
    }

    partial void OnQueryChanged(string value) => Update();

    private void Update()
    {
        // Ranked as palette entries, not descriptors: every saved Python node has the Python node's descriptor.
        IEnumerable<PaletteItemViewModel> items = NodeSearch.Rank(_candidates, c => c.SearchEntry, Query);

        // Nothing typed yet: the last few added this way first - adding the same kinds again is common.
        if (string.IsNullOrWhiteSpace(Query))
        {
            Dictionary<string, PaletteItemViewModel> byKey = _candidates.ToDictionary(c => c.Key);
            List<PaletteItemViewModel> recent = _recent.Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
            items = recent.Concat(items.Except(recent));
        }

        Results = items.ToList();
        Selected = Results.FirstOrDefault();
        EmptyText = Results.Count > 0 ? ""
            : _candidates.Count == 0 ? "No node type has a port that fits this wire."
            : "No node matches. Try fewer letters, or initials (\"cc\" = Connected components).";
    }

    private void Remember(string key)
    {
        _recent.Remove(key);
        _recent.Insert(0, key);
        if (_recent.Count > RecentCount)
        {
            _recent.RemoveAt(_recent.Count - 1);
        }
    }

    private int IndexOf(PaletteItemViewModel item)
    {
        for (int i = 0; i < Results.Count; i++)
        {
            if (Results[i] == item)
            {
                return i;
            }
        }
        return -1;
    }
}
