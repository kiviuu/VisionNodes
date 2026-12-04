using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// A Python node's ports as a list (ParamKind.Ports): a row per input and output - name, type, optional - with
/// + Input / + Output. Stored as before, as ONE text (the Signature), so projects, saved nodes and the export do not
/// change; the list only writes that text.
/// </summary>
/// <remarks>
/// <para>
/// Every change is applied at once (a type picked, a row added or removed; a name when its box loses focus). A list
/// that is not a valid signature yet (an empty or duplicate name) is NOT written: the panel says why and keeps what was
/// typed, so it can be fixed.
/// </para>
/// <para>
/// A Python node's code follows the inputs' names (<see cref="PythonNode.ChangePorts"/>). New ports rebuild the node's
/// ViewModel - this one included - so after a change the panel shows fresh rows read from the node.
/// </para>
/// </remarks>
public sealed partial class PortsParameterViewModel : ParameterViewModel
{
    public PortsParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
        : base(node, descriptor, changed)
    {
        Load();
    }

    /// <summary>The types a port can have - the drop-down of every row.</summary>
    public static IReadOnlyList<PythonPortType> Types { get; } = Enum.GetValues<PythonPortType>();

    /// <summary>What each type means in the code (the drop-down's tooltip).</summary>
    public const string TypesToolTip =
        "Image: colour (H x W x 3, RGB) or grey (H x W), uint8\n" +
        "Gray: a grey image, H x W, uint8\n" +
        "Mask: in: bool (True = object); out: non-zero is the object\n" +
        "Labels: H x W int32, 0 = background\n" +
        "Number: a Python float";

    public ObservableCollection<PortRowViewModel> Inputs { get; } = new();

    public ObservableCollection<PortRowViewModel> Outputs { get; } = new();

    public bool HasNoInputs => Inputs.Count == 0;

    /// <summary>Why the list is not applied (a mistake in it), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; set; }

    public bool HasProblem => Problem is not null;

    private bool CanAddInput => Inputs.Count < PythonSignature.MaxPorts;

    private bool CanAddOutput => Outputs.Count < PythonSignature.MaxPorts;

    [RelayCommand(CanExecute = nameof(CanAddInput))]
    private void AddInput()
    {
        Inputs.Add(new PortRowViewModel(this, isInput: true, FreeName("image"), PythonPortType.Image, optional: false));
        Apply();
    }

    [RelayCommand(CanExecute = nameof(CanAddOutput))]
    private void AddOutput()
    {
        Outputs.Add(new PortRowViewModel(this, isInput: false, FreeName("result"), PythonPortType.Image, optional: false));
        Apply();
    }

    /// <summary>Every output can go but the last one: process() must return something.</summary>
    internal bool CanRemove(PortRowViewModel row) => row.IsInput || Outputs.Count > 1;

    internal void Remove(PortRowViewModel row)
    {
        (row.IsInput ? Inputs : Outputs).Remove(row);
        Apply();
    }

    /// <summary>
    /// For the code editor's examples, which bring ports AND matching code: writes the ports as they are, without
    /// touching the code.
    /// </summary>
    public void Replace(string signature)
    {
        SetValue(signature, nameof(Inputs));
        Load();
    }

    /// <summary>Reset (the arrow): the default ports - through the same path as an edit, so the code follows them too.</summary>
    protected override bool ResetValue()
    {
        if (Descriptor.DefaultValue is not string text || text == (string?)GetValue())
        {
            return false;
        }
        Inputs.Clear();
        Outputs.Clear();
        PythonSignature signature = PythonSignature.Parse(text);
        foreach (PythonPort port in signature.Inputs)
        {
            Inputs.Add(new PortRowViewModel(this, isInput: true, port.Name, port.Type, port.Optional));
        }
        foreach (PythonPort port in signature.Outputs)
        {
            Outputs.Add(new PortRowViewModel(this, isInput: false, port.Name, port.Type, optional: false));
        }
        Apply();
        return true;
    }

    /// <summary>The rows changed: write them into the node - or say what is wrong with them.</summary>
    internal void Apply()
    {
        Refresh();
        if (Inputs.Concat(Outputs).FirstOrDefault(row => !PythonSignature.IsPortName(row.Name.Trim())) is { } wrong)
        {
            Problem = wrong.Name.Trim().Length == 0
                ? "Every port needs a name."
                : $"'{wrong.Name.Trim()}' cannot be a port's name: letters, digits and _, starting with a letter (it becomes a name in the code).";
            return;
        }
        PythonSignature signature;
        try
        {
            signature = PythonSignature.Parse(
                $"{string.Join(", ", Inputs.Select(row => row.Text))} -> {string.Join(", ", Outputs.Select(row => row.Text))}");
        }
        catch (FormatException ex)
        {
            Problem = ex.Message; // e.g. two inputs with one name
            return;
        }
        Problem = null;
        if (signature.ToString() == (string?)GetValue())
        {
            return;
        }
        if (Node is not PythonNode python)
        {
            SetValue(signature.ToString(), nameof(Inputs));
            return;
        }
        try
        {
            python.ChangePorts(signature); // the code's process() follows the inputs
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"The ports were not changed: the approval of the changed code could not be saved ({ex.Message}).";
            return;
        }
        OnPropertyChanged(nameof(IsDefault));
        NotifyChanged(); // undo step, new ports on the canvas, computed again
    }

    /// <summary>Reads the rows from the node's signature.</summary>
    private void Load()
    {
        Inputs.Clear();
        Outputs.Clear();
        try
        {
            PythonSignature signature = PythonSignature.Parse((string?)GetValue());
            foreach (PythonPort port in signature.Inputs)
            {
                Inputs.Add(new PortRowViewModel(this, isInput: true, port.Name, port.Type, port.Optional));
            }
            foreach (PythonPort port in signature.Outputs)
            {
                Outputs.Add(new PortRowViewModel(this, isInput: false, port.Name, port.Type, optional: false));
            }
            Problem = null;
        }
        catch (FormatException ex)
        {
            // Written by hand in an older version or in the file: the list cannot show it. Reset (the arrow) starts over.
            Problem = $"The saved ports have a mistake ({ex.Message}) - reset them with the arrow next to the name.";
        }
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasNoInputs));
        AddInputCommand.NotifyCanExecuteChanged();
        AddOutputCommand.NotifyCanExecuteChanged();
        foreach (PortRowViewModel row in Inputs.Concat(Outputs))
        {
            row.RemoveCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>"image", else "image2", "image3"... - not used by any port yet (inputs and outputs alike, less confusing).</summary>
    private string FreeName(string stem)
    {
        HashSet<string> used = Inputs.Concat(Outputs).Select(row => row.Name.Trim()).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(stem))
        {
            return stem;
        }
        int number = 2;
        while (used.Contains($"{stem}{number}"))
        {
            number++;
        }
        return $"{stem}{number}";
    }

    protected override void ReloadValue() => Load();
}

/// <summary>One port in the list: its name, type and - for an input - whether it may stay unconnected.</summary>
public sealed partial class PortRowViewModel : ObservableObject
{
    private readonly PortsParameterViewModel? _owner;

    public PortRowViewModel(PortsParameterViewModel owner, bool isInput, string name, PythonPortType type, bool optional)
    {
        IsInput = isInput;
        Name = name;
        Type = type;
        Optional = optional;
        _owner = owner; // set last: the values above are the start, not edits to apply
    }

    public bool IsInput { get; }

    /// <summary>Bound with UpdateSourceTrigger=LostFocus: applied when the box is left, not after every letter.</summary>
    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial PythonPortType Type { get; set; }

    /// <summary>Inputs only: the node runs also without a wire here, and the code gets None.</summary>
    [ObservableProperty]
    public partial bool Optional { get; set; }

    /// <summary>The row in the signature's words: "mask: Mask?".</summary>
    public string Text => $"{Name.Trim()}: {Type}{(IsInput && Optional ? "?" : "")}";

    partial void OnNameChanged(string value) => _owner?.Apply();

    partial void OnTypeChanged(PythonPortType value) => _owner?.Apply();

    partial void OnOptionalChanged(bool value) => _owner?.Apply();

    private bool CanRemove => _owner?.CanRemove(this) == true;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove() => _owner?.Remove(this);
}
