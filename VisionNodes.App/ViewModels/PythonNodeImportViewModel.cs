using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The "Import Python nodes" window: what a pack holds, before anything is saved - every node with its ports, its code
/// to read, whether that code is approved on this computer, and what to do when its name is taken.
/// </summary>
/// <remarks>
/// Importing approves nothing. The window says so per node: code nobody approved here runs only after the user has
/// read and approved it in the node, like code from a project somebody sent (see "Python nodes: security and risks").
/// </remarks>
public sealed partial class PythonNodeImportViewModel : ViewModelBase
{
    /// <param name="existing">The user's saved nodes, to find name conflicts and identical nodes.</param>
    /// <param name="isApproved">Is exactly this code approved on this computer (PythonNode.IsApproved)?</param>
    public PythonNodeImportViewModel(string fileName, PythonNodePackContent content, IReadOnlyList<SavedPythonNode> existing,
        Func<string, bool> isApproved)
    {
        FileName = fileName;
        Warnings = string.Join("\n", content.Warnings);
        Items = content.Nodes.Select(node =>
        {
            SavedPythonNode? mine = existing.FirstOrDefault(e => string.Equals(e.Name, node.Name, StringComparison.OrdinalIgnoreCase));
            return new PythonNodeImportItem(node, mine, isApproved(node.Code));
        }).ToList();
        foreach (PythonNodeImportItem item in Items)
        {
            item.PropertyChanged += OnItemChanged;
        }
    }

    public string FileName { get; }

    public IReadOnlyList<PythonNodeImportItem> Items { get; }

    /// <summary>Nodes of the pack that were left out (broken, duplicate names) - one per line.</summary>
    public string Warnings { get; }

    public bool HasWarnings => Warnings.Length > 0;

    public int ImportCount => Items.Count(i => i.Include);

    public bool CanImport => ImportCount > 0;

    public string ImportText => ImportCount == 1 ? "Import 1 node" : $"Import {ImportCount} nodes";

    /// <summary>How many of the checked nodes still need a review - said once more before importing.</summary>
    public string ReviewNote
    {
        get
        {
            if (ImportCount == 0)
            {
                return "Nothing checked - nothing will be imported.";
            }
            int unreviewed = Items.Count(i => i.Include && !i.IsApproved);
            return unreviewed == 0
                ? "The code of every checked node is already approved on this computer."
                : $"{unreviewed} of them {(unreviewed == 1 ? "has" : "have")} code not approved here: it runs only after you read and approve it in the node.";
        }
    }

    /// <summary>What the user chose: the checked nodes and what happens to a taken name.</summary>
    public IReadOnlyList<(SavedPythonNode Node, ImportChoice Choice)> Selection =>
        Items.Where(i => i.Include).Select(i => (i.Node, i.Choice)).ToList();

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PythonNodeImportItem.Include))
        {
            OnPropertyChanged(nameof(ImportCount));
            OnPropertyChanged(nameof(CanImport));
            OnPropertyChanged(nameof(ImportText));
            OnPropertyChanged(nameof(ReviewNote));
        }
    }
}

/// <summary>One node of a pack in the import window.</summary>
public sealed partial class PythonNodeImportItem : ObservableObject
{
    /// <param name="mine">The user's saved node of the same name, or null.</param>
    public PythonNodeImportItem(SavedPythonNode node, SavedPythonNode? mine, bool isApproved)
    {
        Node = node;
        HasConflict = mine is not null;
        // Exactly what the user has already (name aside): importing it would only make a copy.
        IsIdentical = mine is not null && mine with { Name = node.Name } == node;
        IsApproved = isApproved;
        Include = !IsIdentical;
    }

    public SavedPythonNode Node { get; }

    /// <summary>Import this one (unchecked = skipped).</summary>
    [ObservableProperty]
    public partial bool Include { get; set; }

    /// <summary>A saved node of this name exists (ignoring case).</summary>
    public bool HasConflict { get; }

    /// <summary>...and it is the very same node.</summary>
    public bool IsIdentical { get; }

    public bool IsApproved { get; }

    public string ApprovalText => IsApproved
        ? "Code approved on this computer before."
        : "Code not reviewed here yet: it runs only after you read and approve it in the node.";

    /// <summary>When the name is taken: 0 = keep both ("Name (2)"), 1 = replace mine. Bound to a ComboBox.</summary>
    [ObservableProperty]
    public partial int ConflictIndex { get; set; }

    public ImportChoice Choice => !HasConflict ? ImportChoice.KeepBoth
        : ConflictIndex == 1 ? ImportChoice.Replace
        : ImportChoice.KeepBoth;

    public string ConflictText => IsIdentical
        ? $"You have exactly this node already ('{Node.Name}')."
        : $"You have a Python node named '{Node.Name}':";

    public string CodeHeader
    {
        get
        {
            int lines = Node.Code.Count(c => c == '\n') + 1;
            return $"Code ({lines} line{(lines == 1 ? "" : "s")})";
        }
    }
}
