using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// The variables a Python node's code declares ("sigma: float = 2.0  # 0..10"), as editors in the parameter panel -
/// like the public fields of a script in Unity's inspector. ONE parameter of the node (its VariableValues text), shown
/// as one editor per variable.
/// </summary>
/// <remarks>
/// <para>
/// Every edit goes through the parameter's normal path (SetValue with the node's new VariableValues text): undo,
/// re-evaluation and the reset button work as for any parameter.
/// </para>
/// <para>
/// The editors are rebuilt only when the DECLARATIONS change (a new variable, another range...) - not when a value
/// changes: rebuilding them under a slider that is being dragged would drop the drag.
/// </para>
/// </remarks>
public sealed class CodeVariablesParameterViewModel : ParameterViewModel
{
    private IReadOnlyList<PythonVariable> _built = [];

    public CodeVariablesParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
        : base(node, descriptor, changed)
    {
        Refresh();
    }

    public ObservableCollection<CodeVariableViewModel> Variables { get; } = new();

    public bool HasVariables => Variables.Count > 0;

    public bool HasNoVariables => Variables.Count == 0;

    private PythonNode? Python => Node as PythonNode;

    /// <summary>The code may have changed: new editors for new declarations, else just the current values.</summary>
    public void Refresh()
    {
        IReadOnlyList<PythonVariable> current = Python?.Variables ?? [];
        if (current.SequenceEqual(_built))
        {
            foreach (CodeVariableViewModel variable in Variables)
            {
                variable.Reload();
            }
            return;
        }
        _built = current;
        Variables.Clear();
        foreach (PythonVariable variable in current)
        {
            Variables.Add(new CodeVariableViewModel(variable, this));
        }
        OnPropertyChanged(nameof(HasVariables));
        OnPropertyChanged(nameof(HasNoVariables));
    }

    internal object ValueOf(PythonVariable variable) => Python?.ValueOf(variable) ?? variable.Default;

    /// <summary>One variable changed (null: back to the code's value).</summary>
    internal void Write(PythonVariable variable, object? value)
    {
        if (Python is { } python)
        {
            SetValue(python.WithVariable(variable.Name, value), nameof(Variables));
        }
    }

    protected override void ReloadValue() => Refresh();
}

/// <summary>One variable of the code in the panel: a slider + number box, a check box, a drop-down or a text box.</summary>
public sealed partial class CodeVariableViewModel : ObservableObject
{
    private readonly CodeVariablesParameterViewModel _owner;

    public CodeVariableViewModel(PythonVariable variable, CodeVariablesParameterViewModel owner)
    {
        Variable = variable;
        _owner = owner;
        Minimum = variable.HasRange ? variable.Min : 0;
        Maximum = variable.HasRange ? variable.Max : 1;
        Increment = IsInteger ? 1m : variable.HasRange ? (decimal)Math.Max((variable.Max - variable.Min) / 100, 0.001) : 0.1m;
    }

    public PythonVariable Variable { get; }

    public string Name => Variable.Name;

    /// <summary>The comment's text, and where the variable is declared.</summary>
    public string ToolTip => Variable.Description is { } text ? $"{text}\n(line {Variable.Line} of the code)" : $"Line {Variable.Line} of the code";

    public bool IsNumber => Variable.Type is PythonVariableType.Float or PythonVariableType.Int;
    public bool IsInteger => Variable.Type == PythonVariableType.Int;
    public bool IsBool => Variable.Type == PythonVariableType.Bool;
    public bool IsChoice => Variable.Type == PythonVariableType.Str && Variable.Choices.Count > 0;
    public bool IsText => Variable.Type == PythonVariableType.Str && Variable.Choices.Count == 0;

    // ---- numbers ----

    public bool HasRange => Variable.HasRange;
    public double Minimum { get; }
    public double Maximum { get; }
    public decimal Increment { get; }
    public string FormatString => IsInteger ? "0" : "0.###";

    /// <summary>The value as a double (the slider's and the number box's view of a float or an int).</summary>
    public double Number
    {
        get => IsNumber ? Convert.ToDouble(_owner.ValueOf(Variable)) : 0;
        set => Write(IsInteger ? (long)Math.Round(value) : value);
    }

    /// <summary>
    /// The slider's view of <see cref="Number"/>. Without a range the slider is hidden but still bound, with the
    /// stand-in limits 0 / 1: Avalonia would clamp the value (50 -> 1, -3 -> 0) and write it back into the code
    /// as soon as the node is selected. Such a slider writes nothing.
    /// </summary>
    public double SliderNumber
    {
        get => Number;
        set
        {
            if (HasRange)
            {
                Number = value;
            }
        }
    }

    /// <summary>NumericUpDown works with decimal?; null = the box was cleared (ignored).</summary>
    public decimal? NumberBox
    {
        get => IsNumber ? (decimal)Number : null;
        set
        {
            if (value is { } number)
            {
                Number = (double)number;
            }
        }
    }

    // ---- bool, choices, text ----

    public bool IsChecked
    {
        get => IsBool && (bool)_owner.ValueOf(Variable);
        set => Write(value);
    }

    public IReadOnlyList<string> Choices => Variable.Choices;

    public string? Choice
    {
        get => IsChoice ? (string)_owner.ValueOf(Variable) : null;
        set
        {
            if (value is not null)
            {
                Write(value);
            }
        }
    }

    public string? Text
    {
        get => IsText ? (string)_owner.ValueOf(Variable) : null;
        set => Write(value ?? "");
    }

    /// <summary>The panel's value differs from the code's: the variable's own reset button shows.</summary>
    public bool IsChanged => !Equals(_owner.ValueOf(Variable), Variable.Default);

    /// <summary>Back to the value written in the code.</summary>
    [RelayCommand]
    private void Reset() => Write(null);

    private void Write(object? value)
    {
        _owner.Write(Variable, value);
        Reload(); // the value may have been clamped to the range: show what the node really has
    }

    /// <summary>Re-reads the value from the node (after an edit, undo, a reset of the whole parameter).</summary>
    public void Reload()
    {
        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(SliderNumber));
        OnPropertyChanged(nameof(NumberBox));
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(Choice));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsChanged));
    }
}
