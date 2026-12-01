using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>bool parameter: a CheckBox.</summary>
public sealed class BoolParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    : ParameterViewModel(node, descriptor, changed)
{
    /// <summary>bool? because CheckBox.IsChecked is bool? (a CheckBox can have a third, "unknown" state).</summary>
    public bool? IsChecked
    {
        get => (bool)GetValue()!;
        set => SetValue(value ?? false);
    }

    public override void Reload() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>enum parameter: a ComboBox with all enum values.</summary>
public sealed class ChoiceParameterViewModel : ParameterViewModel
{
    public ChoiceParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
        : base(node, descriptor, changed)
    {
        Options = Enum.GetValues(descriptor.ValueType).Cast<object>().ToList();
    }

    /// <summary>Boxed enum values; the ComboBox shows them with ToString(), i.e. the member name.</summary>
    public IReadOnlyList<object> Options { get; }

    public object? SelectedOption
    {
        get => GetValue();
        set
        {
            if (value is not null) // ComboBox briefly reports null while its items are being replaced
            {
                SetValue(value);
            }
        }
    }

    public override void Reload() => OnPropertyChanged(nameof(SelectedOption));
}

/// <summary>Free-text string parameter: a TextBox (multi-line with a fixed-width font for kernels).</summary>
public sealed class TextParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    : ParameterViewModel(node, descriptor, changed)
{
    public string? Text
    {
        get => (string?)GetValue();
        set => SetValue(value);
    }

    /// <summary>A matrix typed row by row (ParamKind.Kernel): the view switches the TextBox to multi-line.</summary>
    public bool IsKernel => Descriptor.Kind == ParamKind.Kernel;

    public override void Reload() => OnPropertyChanged(nameof(Text));
}

/// <summary>File or folder path: a TextBox plus a "..." button opening the right dialog.</summary>
public sealed partial class PathParameterViewModel(Node node, ParameterDescriptor descriptor,
    IFileDialogService dialogs, Action changed) : ParameterViewModel(node, descriptor, changed)
{
    public string? Path
    {
        get => (string?)GetValue();
        set => SetValue(string.IsNullOrWhiteSpace(value) ? null : value);
    }

    public bool IsFolder => Descriptor.Kind == ParamKind.FolderPath;

    // Generates BrowseCommand (an AsyncRelayCommand) - see [RelayCommand] in MainViewModel.
    [RelayCommand]
    private async Task BrowseAsync()
    {
        // Only image files are picked today (the one FilePath parameter is LoadImageNode.FilePath).
        // A generic file filter can be added to [Param] when a node needs other files.
        string? selected = IsFolder ? await dialogs.PickFolderAsync() : await dialogs.OpenImageAsync();
        if (selected is not null)
        {
            Path = selected;
        }
    }

    public override void Reload() => OnPropertyChanged(nameof(Path));
}
