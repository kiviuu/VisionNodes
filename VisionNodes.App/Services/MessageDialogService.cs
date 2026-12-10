using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.Views;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.Services;

/// <summary>Avalonia implementation of <see cref="IMessageDialogService"/>.</summary>
/// <param name="owner">The window the dialog belongs to (it is centred on it and blocks it).</param>
public sealed class MessageDialogService(Window owner) : IMessageDialogService
{
    public async Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName)
    {
        // Avalonia has no built-in MessageBox: a dialog is just a Window shown with ShowDialog.
        // ShowDialog<T> returns a Task that completes when the dialog calls Close(result);
        // closing it with the X button gives default(T) - here null, treated as Cancel.
        var dialog = new SaveChangesDialog(documentName);
        UnsavedChangesChoice? choice = await dialog.ShowDialog<UnsavedChangesChoice?>(owner);
        return choice ?? UnsavedChangesChoice.Cancel;
    }

    public async Task<RecoveryChoice> AskRecoverAsync(string? projectPath, DateTime savedAt)
    {
        // Closed with the X: null - the same as "Later", the answer that loses nothing.
        RecoveryChoice? choice = await new RecoveryDialog(projectPath, savedAt).ShowDialog<RecoveryChoice?>(owner);
        return choice ?? RecoveryChoice.Later;
    }

    public async Task<bool> AskAllowNetworkPathsAsync(string projectName, IReadOnlyList<NetworkPathUse> uses)
    {
        // At most a few lines: the point is "which computers", not a full list of 40 images on the same share.
        const int shown = 6;
        string list = string.Join("\n", uses.Take(shown).Select(u => $"  {u.NodeName} ({u.ParameterName}): {u.Path}"));
        if (uses.Count > shown)
        {
            list += $"\n  ... and {uses.Count - shown} more";
        }
        string servers = string.Join(", ", uses.Select(u => NetworkPaths.HostOf(u.Path) ?? u.Path).Distinct(StringComparer.OrdinalIgnoreCase));
        string message =
            $"{projectName} reads files from other computers ({servers}):\n\n{list}\n\n" +
            "Opening them connects to those computers, and Windows signs in there automatically with your account - " +
            "a stranger's server would receive a hash of your password. Allow it only if you know these locations " +
            "(e.g. your company's file server).\n\n" +
            "Without them the project opens with those files not chosen; you can pick local ones.";
        // Closed with the X or Escape: false - the safe answer.
        return await new ConfirmDialog("Files on other computers", message, "Allow network access", "Open without them")
            .ShowDialog<bool?>(owner) == true;
    }
}
