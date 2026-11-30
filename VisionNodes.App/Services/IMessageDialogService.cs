using System.Threading.Tasks;

namespace VisionNodes.App.Services;

/// <summary>Answer to "Save changes before ...?".</summary>
public enum UnsavedChangesChoice
{
    Save,
    DontSave,
    Cancel
}

/// <summary>Message boxes as seen by ViewModels (same idea as <see cref="IFileDialogService"/>).</summary>
public interface IMessageDialogService
{
    /// <summary>Asks whether to save the changes in <paramref name="documentName"/> first.</summary>
    Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName);
}
