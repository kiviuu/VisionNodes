using System;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// double or int parameter: a slider (when Min/Max are known) plus a numeric box for exact values.
/// </summary>
public sealed class NumberParameterViewModel : ParameterViewModel
{
    public NumberParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
        : base(node, descriptor, changed)
    {
        IsInteger = descriptor.ValueType == typeof(int);
        HasRange = double.IsFinite(descriptor.Min) && double.IsFinite(descriptor.Max);
        IsLogarithmic = descriptor.IsLogarithmic; // the registry guarantees 0 < Min <= Max < infinity
        Minimum = HasRange ? descriptor.Min : 0;
        Maximum = HasRange ? descriptor.Max : 1;

        // A logarithmic slider simply works on ln(value): moving it by a fixed distance multiplies
        // the value by a fixed factor. The slider never sees the real value, only its logarithm.
        SliderMinimum = IsLogarithmic ? Math.Log(Minimum) : Minimum;
        SliderMaximum = IsLogarithmic ? Math.Log(Maximum) : Maximum;

        // NumericUpDown works with decimal (exact base-10 numbers, no 0.1 + 0.2 surprises).
        // Infinite limits cannot be converted to decimal, so "no limit" becomes decimal's own range.
        UpDownMinimum = double.IsFinite(descriptor.Min) ? (decimal)descriptor.Min : decimal.MinValue;
        UpDownMaximum = double.IsFinite(descriptor.Max) ? (decimal)descriptor.Max : decimal.MaxValue;

        Step = descriptor.Step; // the registry guarantees: linear, finite Min, whole for an int
        _stepFrom = descriptor.Min;
        _stepTo = descriptor.Max;
        Increment = Step > 0 ? (decimal)Step
            : IsInteger ? 1m : HasRange ? (decimal)Math.Max((Maximum - Minimum) / 100, 0.001) : 0.1m;
        FormatString = IsInteger ? "0" : "0.###";
    }

    private readonly double _stepFrom;
    private readonly double _stepTo;

    public bool IsInteger { get; }

    /// <summary>The slider is shown only when both limits are known.</summary>
    public bool HasRange { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    public bool IsLogarithmic { get; }

    /// <summary>Ticks make sense only for whole numbers or a declared step, on a linear slider.</summary>
    public bool SnapToTicks => (IsInteger || Step > 0) && !IsLogarithmic;

    /// <summary>[Param(Step = ...)]: the value moves in these steps from Minimum; 0 = no steps.</summary>
    public double Step { get; }

    /// <summary>The slider's ticks: the step, or 1 (whole numbers).</summary>
    public double TickFrequency => Step > 0 ? Step : 1;

    public double SliderMinimum { get; }

    public double SliderMaximum { get; }

    /// <summary>Bound to the Slider: the value itself, or its natural logarithm on a logarithmic scale.</summary>
    public double SliderValue
    {
        get => IsLogarithmic ? Math.Log(Value) : Value;
        set
        {
            // Without a range the slider is hidden, but it still exists, bound two-way, with the stand-in
            // limits 0 / 1: Avalonia clamps the value it is given (Crop X = 50 -> 1) and writes the clamped
            // value back - merely selecting the node changed its parameters. Such a slider writes nothing.
            if (!HasRange)
            {
                return;
            }
            Value = IsLogarithmic ? Math.Exp(value) : value;
        }
    }

    public decimal UpDownMinimum { get; }

    public decimal UpDownMaximum { get; }

    public decimal Increment { get; }

    public string FormatString { get; }

    /// <summary>The real parameter value (double view of a double or int parameter).</summary>
    public double Value
    {
        get => Convert.ToDouble(GetValue());
        set
        {
            // Box as the parameter's real type: SetValue on an int property with a double would throw.
            // The cast to object must be INSIDE the branch. The conditional operator needs one result
            // type; for "int : double" the compiler picks double and silently converts the int back,
            // so "IsInteger ? (int)x : x" would still box a double.
            if (Step > 0)
            {
                // The number box accepts any typed value (23); the parameter keeps only the steps (25).
                // Counted from Min, so Min = 1, Step = 2 gives 1, 3, 5...; then kept inside the range again. The
                // descriptor's limits, not Minimum / Maximum: those are 0 / 1 for the slider when Max is open.
                value = Math.Clamp(_stepFrom + Math.Round((value - _stepFrom) / Step) * Step, _stepFrom, _stepTo);
            }
            object typed = IsInteger ? (object)(int)Math.Round(value) : value;
            if (SetValue(typed))
            {
                // The same value is shown by two controls; tell both of them.
                OnPropertyChanged(nameof(SliderValue));
                OnPropertyChanged(nameof(UpDownValue));
            }
        }
    }

    /// <summary>Bound to the NumericUpDown (which uses decimal?; null = box cleared).</summary>
    public decimal? UpDownValue
    {
        get => (decimal)Value;
        set
        {
            if (value is { } number)
            {
                Value = (double)number;
            }
        }
    }

    protected override void ReloadValue()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(SliderValue));
        OnPropertyChanged(nameof(UpDownValue));
    }
}
