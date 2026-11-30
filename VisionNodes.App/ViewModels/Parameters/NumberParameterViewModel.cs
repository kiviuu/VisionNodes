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
        Minimum = HasRange ? descriptor.Min : 0;
        Maximum = HasRange ? descriptor.Max : 1;

        // NumericUpDown works with decimal (exact base-10 numbers, no 0.1 + 0.2 surprises).
        // Infinite limits cannot be converted to decimal, so "no limit" becomes decimal's own range.
        UpDownMinimum = double.IsFinite(descriptor.Min) ? (decimal)descriptor.Min : decimal.MinValue;
        UpDownMaximum = double.IsFinite(descriptor.Max) ? (decimal)descriptor.Max : decimal.MaxValue;

        Increment = IsInteger ? 1m : HasRange ? (decimal)Math.Max((Maximum - Minimum) / 100, 0.001) : 0.1m;
        FormatString = IsInteger ? "0" : "0.###";
    }

    public bool IsInteger { get; }

    /// <summary>The slider is shown only when both limits are known.</summary>
    public bool HasRange { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    public decimal UpDownMinimum { get; }

    public decimal UpDownMaximum { get; }

    public decimal Increment { get; }

    public string FormatString { get; }

    /// <summary>Bound to the Slider (which uses double).</summary>
    public double Value
    {
        get => Convert.ToDouble(GetValue());
        set
        {
            // Box as the parameter's real type: SetValue on an int property with a double would throw.
            // The cast to object must be INSIDE the branch. The conditional operator needs one result
            // type; for "int : double" the compiler picks double and silently converts the int back,
            // so "IsInteger ? (int)x : x" would still box a double.
            object typed = IsInteger ? (object)(int)Math.Round(value) : value;
            if (SetValue(typed))
            {
                // The same value is shown by two controls; tell the other one too.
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

    public override void Reload()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(UpDownValue));
    }
}
