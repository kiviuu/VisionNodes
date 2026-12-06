using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels;

/// <summary>One ready-made package set in Tools > Python nodes: ticked to install, with what is installed of it.</summary>
public sealed partial class PackageSetViewModel(PythonPackageSet set) : ObservableObject
{
    public PythonPackageSet Set { get; } = set;

    public string Name => Set.Name;

    public string Description => Set.Description;

    public string Packages => string.Join(", ", Set.Packages);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>"Installed", "Missing: pandas, matplotlib", "Checking..." or "" (no interpreter).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComplete))]
    public partial string Status { get; set; } = "";

    /// <summary>Every package of the set is installed.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Takes the installed versions (null = missing) and says what is missing.</summary>
    public void Show(IReadOnlyDictionary<string, string?> versions)
    {
        List<string> missing = Set.Packages.Where(p => versions.GetValueOrDefault(p) is null).ToList();
        IsComplete = missing.Count == 0;
        Status = IsComplete
            ? "Installed (" + string.Join(", ", Set.Packages.Select(p => $"{p} {versions[p]}")) + ")"
            : "Missing: " + string.Join(", ", missing);
    }
}
