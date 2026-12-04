using System;
using System.Threading.Tasks;

namespace VisionNodes.App.Services;

/// <summary>Answer to "Save changes before ...?".</summary>
public enum UnsavedChangesChoice
{
    Save,
    DontSave,
    Cancel
}

/// <summary>Answer to "Recover the unsaved changes?" at the start after an unexpected end.</summary>
public enum RecoveryChoice
{
    Recover,
    Discard,
    /// <summary>Decide at the next start (the dialog closed with Escape or its X).</summary>
    Later
}

/// <summary>Message boxes as seen by ViewModels (same idea as <see cref="IFileDialogService"/>).</summary>
public interface IMessageDialogService
{
    /// <summary>Asks whether to save the changes in <paramref name="documentName"/> first.</summary>
    Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName);

    /// <summary>Offers a backup of unsaved changes left by a run of the app that did not end normally.</summary>
    /// <param name="projectPath">The project the changes belong to; null for one that was never saved.</param>
    /// <param name="savedAt">When the backup was written (UTC).</param>
    Task<RecoveryChoice> AskRecoverAsync(string? projectPath, DateTime savedAt);
}
