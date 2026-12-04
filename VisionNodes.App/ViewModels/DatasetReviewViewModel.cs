using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using VisionNodes.App.Imaging;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;

namespace VisionNodes.App.ViewModels;

/// <summary>What the annotation canvas asks of its window: selecting, drawing, moving and removing objects.</summary>
public interface IAnnotationEditing
{
    void Select(ReviewObjectViewModel? target);

    /// <summary>A new box of the current class (image pixels).</summary>
    void Draw(AnnotationBox box);

    /// <summary>An object moved or resized (image pixels).</summary>
    void ChangeBox(ReviewObjectViewModel target, AnnotationBox box);

    /// <summary>Removes an object, or brings a removed one back.</summary>
    void ToggleRemoved(ReviewObjectViewModel target);
}

/// <summary>A class of the data set: its number key, name and colour (the same colours as the Preview output).</summary>
public sealed record ReviewClassViewModel(int Index, string Name, Color Color)
{
    public string Key => Index < 9 ? (Index + 1).ToString(CultureInfo.InvariantCulture) : "";

    public IBrush Brush { get; } = new SolidColorBrush(Color);

    /// <summary>Annotations.ClassColours are OpenCV's BGR: blue first.</summary>
    public static Color ColorOf(int index)
    {
        Scalar bgr = Annotations.ClassColours[index % Annotations.ClassColours.Length];
        return Color.FromRgb((byte)bgr.Val2, (byte)bgr.Val1, (byte)bgr.Val0);
    }
}

/// <summary>One object on the canvas and in the list.</summary>
public sealed class ReviewObjectViewModel(ReviewObject model, ReviewClassViewModel classInfo)
{
    public ReviewObject Model { get; } = model;

    public AnnotationBox Box => Model.Box;

    public ReviewClassViewModel Class { get; } = classInfo;

    public bool IsRemoved => Model.Kind == ReviewObjectKind.Removed;

    public bool IsAdded => Model.Kind == ReviewObjectKind.Added;

    public bool IsChanged => Model.Kind == ReviewObjectKind.Changed;

    /// <summary>"fire - 120 x 80 (moved)" for the list.</summary>
    public string Text
    {
        get
        {
            string state = Model.Kind switch
            {
                ReviewObjectKind.Removed => " - removed",
                ReviewObjectKind.Added => " - added",
                ReviewObjectKind.Changed => " - changed",
                _ => ""
            };
            return $"{Class.Name}  {Box.Width} x {Box.Height}{state}";
        }
    }
}

/// <summary>
/// The review window of a Dataset node: the batch's items one by one, the objects the pipeline found in each, and the
/// user's corrections - removed, re-classed, moved, added objects, images left out.
/// </summary>
/// <remarks>
/// <para>
/// Items are computed in the background on a private copy of the graph (<see cref="DatasetReview"/>), the newest
/// request winning: holding an arrow key skips through quickly without computing every image on the way.
/// </para>
/// <para>
/// Every correction is written into the node at once (<see cref="AnnotationCorrectionsParameterViewModel.Write"/>):
/// nothing is lost when the window closes, Ctrl+Z in the editor undoes it, and the project counts as changed.
/// </para>
/// <para>
/// An item counts as reviewed when you leave it with the arrows (you have seen it); the check box changes that.
/// </para>
/// </remarks>
public sealed partial class DatasetReviewViewModel : ViewModelBase, IAnnotationEditing, IDisposable
{
    private readonly DatasetReview _review;
    private readonly AnnotationCorrectionsParameterViewModel _parameter;
    private AnnotationCorrections _corrections;
    private IReadOnlyList<ClassedObject> _found = [];
    private CancellationTokenSource? _loading;
    private bool _loaded; // the current item was computed (and may be marked reviewed when left)

    public DatasetReviewViewModel(DatasetReview review, AnnotationCorrectionsParameterViewModel parameter)
    {
        _review = review;
        _parameter = parameter;
        _corrections = parameter.Corrections;
        Classes = review.Dataset.Classes.Select((name, i) => new ReviewClassViewModel(i, name, ReviewClassViewModel.ColorOf(i))).ToList();
        CurrentClass = Classes[0];
    }

    public IReadOnlyList<ReviewClassViewModel> Classes { get; }

    public int ItemCount => _review.Items.Count;

    /// <summary>The item shown (0-based); -1 before the first one is loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText), nameof(ItemText), nameof(IsExcluded), nameof(IsReviewed))]
    public partial int Index { get; private set; } = -1;

    public string PositionText => Index < 0 ? "" : $"{Index + 1} / {ItemCount}";

    /// <summary>"clip.mp4 #120 -> clip_0120": where the item comes from and its name in the data set.</summary>
    public string ItemText => Index < 0 ? "" : $"{_review.Items[Index].Label}  ->  {Stem}";

    private string Stem => DatasetExport.StemOf(_review.Items[Index]);

    [ObservableProperty]
    public partial Bitmap? Image { get; private set; }

    public ObservableCollection<ReviewObjectViewModel> Objects { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedRemoveText))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectedRemovedCommand))]
    public partial ReviewObjectViewModel? SelectedObject { get; set; }

    public bool HasSelection => SelectedObject is not null;

    public string SelectedRemoveText => SelectedObject?.IsRemoved == true ? "Restore (Del)" : "Remove (Del)";

    /// <summary>The class of new boxes - and, with an object selected, picking a class changes that object's.</summary>
    [ObservableProperty]
    public partial ReviewClassViewModel CurrentClass { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; private set; }

    public bool HasStatus => Status is not null;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>The arrows skip items already reviewed.</summary>
    [ObservableProperty]
    public partial bool OnlyUnreviewed { get; set; }

    /// <summary>The arrows skip items without objects (they are computed to find out).</summary>
    [ObservableProperty]
    public partial bool OnlyWithObjects { get; set; }

    /// <summary>The "Go to" box.</summary>
    [ObservableProperty]
    public partial string GoToText { get; set; } = "";

    public string ProgressText =>
        $"Reviewed {_corrections.ReviewedCount} of {ItemCount} · {_corrections.EditCount} objects corrected · {_corrections.ExcludedCount} left out";

    private ItemCorrection Current => Index < 0 ? ItemCorrection.Empty("") : _corrections.Find(Stem) ?? ItemCorrection.Empty(Stem);

    /// <summary>The item is left out of the data set.</summary>
    public bool IsExcluded
    {
        get => Index >= 0 && Current.Excluded;
        set
        {
            if (Index >= 0 && value != Current.Excluded)
            {
                Update(c => c with { Excluded = value });
            }
        }
    }

    public bool IsReviewed
    {
        get => Index >= 0 && Current.Reviewed;
        set
        {
            if (Index >= 0 && value != Current.Reviewed)
            {
                Update(c => c with { Reviewed = value });
            }
        }
    }

    // ---- navigation ----

    /// <summary>Shows the first item (when the window opens).</summary>
    public Task StartAsync() => ShowAsync(0, step: 1);

    [RelayCommand]
    private Task NextAsync() => ShowAsync(Index + 1, step: 1);

    [RelayCommand]
    private Task PreviousAsync() => ShowAsync(Index - 1, step: -1);

    [RelayCommand]
    private Task GoToAsync()
    {
        if (!int.TryParse(GoToText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            || number < 1 || number > ItemCount)
        {
            Status = $"Go to: a number from 1 to {ItemCount}.";
            return Task.CompletedTask;
        }
        return ShowAsync(number - 1, step: 0); // exactly that one, whatever the filters say
    }

    /// <summary>
    /// Computes the item at <paramref name="start"/> - or, with filters, the first one from there in the direction of
    /// <paramref name="step"/> that passes them - and shows it. A newer request cancels this one.
    /// </summary>
    private async Task ShowAsync(int start, int step)
    {
        if (start < 0 || start >= ItemCount)
        {
            Status = start < 0 ? "This is the first image." : "This is the last image.";
            return;
        }
        MarkLeftItemReviewed();
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        CancellationToken token = loading.Token;
        IsBusy = true;
        Status = null;
        bool onlyUnreviewed = OnlyUnreviewed && step != 0, onlyWithObjects = OnlyWithObjects && step != 0;
        AnnotationCorrections corrections = _corrections;
        try
        {
            (int index, ReviewItem? item, string? error) = await Task.Run(() =>
            {
                for (int i = start; i >= 0 && i < ItemCount; i += step == 0 ? ItemCount : step)
                {
                    token.ThrowIfCancellationRequested();
                    ItemCorrection? correction = corrections.Find(DatasetExport.StemOf(_review.Items[i]));
                    if (onlyUnreviewed && correction?.Reviewed == true)
                    {
                        continue;
                    }
                    ReviewItem computed;
                    try
                    {
                        computed = _review.Evaluate(i, token);
                    }
                    catch (InvalidOperationException ex)
                    {
                        return (i, (ReviewItem?)null, (string?)ex.Message); // shown: the user sees which item fails
                    }
                    if (onlyWithObjects && computed.Found.Count == 0 && correction is not { Added.Count: > 0 })
                    {
                        computed.Dispose();
                        continue;
                    }
                    return (i, computed, null);
                }
                return (-1, null, null);
            }, token);

            if (token.IsCancellationRequested)
            {
                item?.Dispose();
                return;
            }
            if (index < 0)
            {
                Status = "No more images that pass the filters in this direction.";
                return;
            }
            Show(index, item, error);
        }
        catch (OperationCanceledException)
        {
            // A newer request took over.
        }
        finally
        {
            if (ReferenceEquals(_loading, loading))
            {
                IsBusy = false;
            }
        }
    }

    private void Show(int index, ReviewItem? item, string? error)
    {
        using (item)
        {
            Index = index;
            GoToText = (index + 1).ToString(CultureInfo.InvariantCulture);
            SelectedObject = null;
            Image = item is null ? null : MatBitmapConverter.ToBitmap(item.Image);
            _found = item?.Found ?? [];
            _loaded = item is not null;
            Status = error is null ? null : $"This image fails in the pipeline: {error}";
            RebuildObjects();
        }
    }

    /// <summary>Leaving an item that was shown: it has been seen - reviewed (unless already).</summary>
    private void MarkLeftItemReviewed()
    {
        if (_loaded && Index >= 0 && !Current.Reviewed)
        {
            Update(c => c with { Reviewed = true });
        }
        _loaded = false;
    }

    /// <summary>Closing the window: the item on screen was seen too.</summary>
    public void Close()
    {
        _loading?.Cancel();
        MarkLeftItemReviewed();
    }

    // ---- editing (the canvas and the side panel) ----

    public void Select(ReviewObjectViewModel? target) => SelectedObject = target;

    public void Draw(AnnotationBox box)
    {
        Update(c => DatasetReview.Add(c, CurrentClass.Index, box));
        SelectedObject = Objects.LastOrDefault(o => o.IsAdded);
    }

    public void ChangeBox(ReviewObjectViewModel target, AnnotationBox box)
    {
        if (target.IsRemoved)
        {
            return; // restore it first
        }
        Update(c => DatasetReview.SetBox(c, target.Model, box));
        SelectedObject = FindAgain(target.Model with { Box = box });
    }

    public void ToggleRemoved(ReviewObjectViewModel target)
    {
        Update(c => DatasetReview.ToggleRemoved(c, target.Model));
        // An added box is gone for good; a found one stays in the list (removed / restored).
        SelectedObject = target.IsAdded ? null : FindAgain(target.Model);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelectedRemoved()
    {
        if (SelectedObject is { } selected)
        {
            ToggleRemoved(selected);
        }
    }

    /// <summary>A class picked (click or number key): the class of new boxes, and of the selected object.</summary>
    [RelayCommand]
    public void PickClass(ReviewClassViewModel picked)
    {
        CurrentClass = picked;
        if (SelectedObject is { IsRemoved: false } selected && selected.Model.Class != picked.Index)
        {
            Update(c => DatasetReview.SetClass(c, selected.Model, picked.Index));
            SelectedObject = FindAgain(selected.Model with { Class = picked.Index });
        }
    }

    [RelayCommand]
    private void ToggleExcluded() => IsExcluded = !IsExcluded;

    /// <summary>The same object after the list was rebuilt (found by where it came from).</summary>
    private ReviewObjectViewModel? FindAgain(ReviewObject model) =>
        Objects.FirstOrDefault(o => model.AddedIndex >= 0
            ? o.Model.AddedIndex == model.AddedIndex
            : o.Model.AddedIndex < 0 && o.Model.Original == model.Original && o.Model.OriginalClass == model.OriginalClass);

    /// <summary>Applies a change to the current item's corrections and writes them into the node.</summary>
    private void Update(Func<ItemCorrection, ItemCorrection> change)
    {
        if (Index < 0)
        {
            return;
        }
        _corrections = _corrections.With(change(Current));
        _parameter.Write(_corrections);
        RebuildObjects();
        OnPropertyChanged(nameof(IsExcluded));
        OnPropertyChanged(nameof(IsReviewed));
        OnPropertyChanged(nameof(ProgressText));
    }

    private void RebuildObjects()
    {
        Objects.Clear();
        foreach (ReviewObject o in DatasetReview.Describe(_found, Index < 0 ? null : Current))
        {
            ReviewClassViewModel classInfo = o.Class >= 0 && o.Class < Classes.Count
                ? Classes[o.Class]
                : new ReviewClassViewModel(o.Class, $"class {o.Class}", ReviewClassViewModel.ColorOf(o.Class));
            Objects.Add(new ReviewObjectViewModel(o, classInfo));
        }
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnSelectedObjectChanged(ReviewObjectViewModel? value)
    {
        if (value is not null)
        {
            CurrentClass = value.Class.Index < Classes.Count ? Classes[value.Class.Index] : CurrentClass;
        }
    }

    public void Dispose()
    {
        _loading?.Cancel();
        _loading?.Dispose();
    }
}
