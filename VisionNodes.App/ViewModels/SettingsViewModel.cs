using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Help;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Settings;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// Tools > Settings: every limit of <see cref="AppLimits.All"/>, grouped, with its range on this computer. Nothing
/// changes until Save: then the whole set is put in force at once (<see cref="AppLimitsStore.Update"/>) - half a set
/// (more Python processes, the old memory limit) is never in force.
/// </summary>
/// <remarks>
/// The rows are generated from the definitions, like the parameter panel from [Param] attributes: a new limit needs
/// no XAML.
/// </remarks>
public sealed partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly AppLimitsStore _store;
    private readonly IHelpService _help;
    private readonly Workstation _workstation;

    /// <param name="workstation">
    /// The computer NOW (the free disk space changes): the ranges are computed for it, and so is what Save stores.
    /// </param>
    /// <param name="python">For the check of the Python limits; null = no check offered (tests).</param>
    public SettingsViewModel(AppLimitsStore store, IHelpService help, Workstation workstation, PythonRuntime? python = null)
    {
        _store = store;
        _help = help;
        _workstation = workstation;
        var current = new AppLimits(workstation, store.Current.Chosen);
        Groups = AppLimits.All
            .GroupBy(limit => limit.Group)
            .Select(group => new LimitGroupViewModel(group.Key,
                group.Select(limit => new LimitRowViewModel(limit, limit.RangeOn(workstation), current[limit], LimitChanged)).ToList(),
                // The Python section ends with its check - of the limits as the rows show them, before Save.
                group.Key == AppLimits.PythonGroup && python is not null ? new PythonLimitCheckViewModel(python, () => Edited) : null))
            .ToList();
        ComputerText = $"This computer: {workstation.ProcessorCount} logical processors, {AppLimits.Size(workstation.MemoryBytes)} of memory" +
                       (workstation.FreeTempBytes is { } free ? $", {AppLimits.Size(free)} free on the drive with the temporary folder." : ".");
        LimitChanged();
    }

    public IReadOnlyList<LimitGroupViewModel> Groups { get; }

    /// <summary>What the ranges are computed from.</summary>
    public string ComputerText { get; }

    /// <summary>Why the stored settings could not be read at start (the defaults are in force), or null.</summary>
    public string? LoadProblem => _store.LoadProblem;

    /// <summary>All Python processes at their memory limit would take most of the memory (see <see cref="AppLimits.PythonMemoryWarning"/>).</summary>
    [ObservableProperty]
    public partial string? MemoryWarning { get; set; }

    /// <summary>Why Save could not write the file, or null.</summary>
    [ObservableProperty]
    public partial string? Message { get; set; }

    private IEnumerable<LimitRowViewModel> Rows => Groups.SelectMany(group => group.Rows);

    private PythonLimitCheckViewModel? PythonCheck => Groups.Select(group => group.PythonCheck).OfType<PythonLimitCheckViewModel>().FirstOrDefault();

    /// <summary>The window closed: a check still running is stopped.</summary>
    public void Dispose() => PythonCheck?.Dispose();

    /// <summary>
    /// The limits as the window shows them. A value equal to the default is stored as "the default", not as a number:
    /// then it keeps following the computer (a bigger one later gets a bigger default).
    /// </summary>
    public AppLimits Edited => Rows.Aggregate(new AppLimits(_workstation),
        (limits, row) => limits.With(row.Limit, row.IsDefault ? null : row.Current));

    /// <summary>The rows are created before Groups is set: their first call comes too early and is skipped.</summary>
    private void LimitChanged()
    {
        if (Groups is not null)
        {
            MemoryWarning = Edited.PythonMemoryWarning;
            PythonCheck?.LimitsChanged();
        }
    }

    [RelayCommand]
    private void ResetAll()
    {
        foreach (LimitRowViewModel row in Rows)
        {
            row.ResetCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void OpenHelp() => _help.ShowPage(HelpPage.SettingsId);

    /// <summary>Puts the limits in force and stores them; false (and <see cref="Message"/>) when storing failed - they apply anyway.</summary>
    public bool Save()
    {
        Message = _store.Update(Edited);
        if (Message is not null)
        {
            AppLog.Warning(Message);
            return false;
        }
        AppLog.Info("Settings: " + (Edited.Chosen.Count == 0
            ? "all limits at their defaults"
            : string.Join(", ", Edited.Chosen.Select(pair => $"{pair.Key} = {pair.Value}"))));
        return true;
    }
}

/// <summary>One section of the window.</summary>
public sealed class LimitGroupViewModel(string name, IReadOnlyList<LimitRowViewModel> rows, PythonLimitCheckViewModel? pythonCheck = null)
{
    public string Name { get; } = name;

    public IReadOnlyList<LimitRowViewModel> Rows { get; } = rows;

    /// <summary>The Python section's check; null in the other sections.</summary>
    public PythonLimitCheckViewModel? PythonCheck { get; } = pythonCheck;
}

/// <summary>
/// "Check these limits": a Python process with the limits as the window shows them (not saved yet) and one ordinary
/// call (<see cref="PythonLimitCheck"/>) - a few seconds, off the UI thread.
/// </summary>
public sealed partial class PythonLimitCheckViewModel : ObservableObject, IDisposable
{
    private readonly PythonRuntime _python;
    private readonly Func<AppLimits> _limits;
    private CancellationTokenSource? _running;

    public PythonLimitCheckViewModel(PythonRuntime python, Func<AppLimits> limits)
    {
        _python = python;
        _limits = limits;
        NotReadyReason = python.NotReadyReason;
    }

    /// <summary>Why there is nothing to check (Python nodes not set up), or null.</summary>
    public string? NotReadyReason { get; }

    public bool IsReady => NotReadyReason is null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsChecking { get; set; }

    /// <summary>The last check's result, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? Result { get; set; }

    [ObservableProperty]
    public partial bool Passed { get; set; }

    /// <summary>The result is of the limits it was run with: a changed limit marks it as old.</summary>
    [ObservableProperty]
    public partial bool IsOutdated { get; set; }

    public bool HasResult => Result is not null;

    /// <summary>A row changed: the last result no longer says anything about the limits shown.</summary>
    public void LimitsChanged() => IsOutdated = Result is not null;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsChecking = true;
        Result = null;
        IsOutdated = false;
        using var running = _running = new CancellationTokenSource();
        try
        {
            // Only the limits from the window; the sandbox and the guard stay as the runtime has them.
            PythonWorkerOptions options = _limits().ApplyTo(_python.Options);
            PythonLimitCheckResult result = await Task.Run(() => _python.CheckLimits(options, running.Token));
            Passed = result.Passed;
            Result = result.Summary;
            AppLog.Info($"Python limits checked: {result.Summary}");
        }
        catch (OperationCanceledException)
        {
            // The window was closed: nobody reads the result.
        }
        finally
        {
            _running = null;
            IsChecking = false;
        }
    }

    private bool CanCheck() => IsReady && !IsChecking;

    public void Dispose() => _running?.Cancel();
}

/// <summary>One limit: a number box with its range, the description, and a way back to the default.</summary>
public sealed partial class LimitRowViewModel : ObservableObject
{
    private readonly LimitRange _range;
    private readonly Action _changed;

    public LimitRowViewModel(Limit limit, LimitRange range, int value, Action changed)
    {
        Limit = limit;
        _range = range;
        _changed = changed;
        Value = value;
    }

    public Limit Limit { get; }

    public string Name => Limit.Name;

    public string Description => Limit.Description;

    public string Unit => Limit.Unit;

    public int Minimum => _range.Minimum;

    public int Maximum => _range.Maximum;

    public int Increment => Limit.Step;

    /// <summary>"256 MB - 16 GB, default 2 GB: up to half of this computer's memory (32 GB)".</summary>
    public string RangeText => $"{Format(Minimum)} - {Format(Maximum)}, default {Format(_range.Default)}: {_range.Basis}.";

    /// <summary>decimal? because that is what a NumericUpDown edits (empty while the user types).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDefault))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand))]
    public partial decimal? Value { get; set; }

    /// <summary>The value in force on Save: inside the range; an empty box = the default.</summary>
    public int Current => Value is { } value ? (int)Math.Clamp(Math.Round(value), Minimum, Maximum) : _range.Default;

    public bool IsDefault => Current == _range.Default;

    partial void OnValueChanged(decimal? value) => _changed();

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset() => Value = _range.Default;

    private bool CanReset() => !IsDefault;

    /// <summary>MB as MB or GB, seconds as seconds or minutes, counts as they are.</summary>
    private string Format(int value) => Unit switch
    {
        "MB" => AppLimits.Size(value * 1024L * 1024),
        "s" when value >= 60 && value % 60 == 0 => $"{value / 60} min",
        "s" => $"{value} s",
        _ => value.ToString(CultureInfo.InvariantCulture)
    };
}
