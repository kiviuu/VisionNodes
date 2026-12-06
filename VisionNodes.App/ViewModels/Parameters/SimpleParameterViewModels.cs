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

    protected override void ReloadValue() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>enum parameter: a ComboBox with all enum values, and the meaning of the selected one below it.</summary>
public sealed class ChoiceParameterViewModel : ParameterViewModel
{
    public ChoiceParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
        : base(node, descriptor, changed)
    {
        Options = descriptor.Choices;
    }

    /// <summary>Value + name + description of every enum member (read by the registry from [Description]).</summary>
    public IReadOnlyList<ChoiceDescriptor> Options { get; }

    public ChoiceDescriptor? SelectedOption
    {
        // The SAME instance from Options, so the ComboBox recognises it as one of its items.
        get => Options.FirstOrDefault(option => Equals(option.Value, GetValue()));
        set
        {
            // ComboBox briefly reports null while its items are being replaced.
            if (value is not null && SetValue(value.Value))
            {
                OnPropertyChanged(nameof(SelectedDescription));
            }
        }
    }

    /// <summary>"What does this option do?" - shown under the ComboBox, so nobody has to guess "AndNot".</summary>
    public string? SelectedDescription => SelectedOption?.Description;

    protected override void ReloadValue()
    {
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(SelectedDescription));
    }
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

    protected override void ReloadValue() => OnPropertyChanged(nameof(Text));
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
        // [Param(Files = ...)] says which files: images (Load image), videos (Video) or models (YOLO detector).
        string? selected = IsFolder ? await dialogs.PickFolderAsync()
            : Descriptor.Files == FileKind.Video ? await dialogs.OpenVideoAsync()
            : Descriptor.Files == FileKind.OnnxModel ? await dialogs.OpenModelAsync()
            : await dialogs.OpenImageAsync();
        if (selected is not null)
        {
            Path = selected;
        }
    }

    protected override void ReloadValue() => OnPropertyChanged(nameof(Path));
}
