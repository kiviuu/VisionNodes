using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace VisionNodes.App.Services;

/// <summary>Avalonia implementation of <see cref="IFileDialogService"/>.</summary>
/// <param name="topLevel">The window that owns the dialogs (they open on top of it).</param>
public sealed class FileDialogService(TopLevel topLevel) : IFileDialogService
{
    /// <summary>File extension of VisionNodes projects (a JSON GraphDocument inside).</summary>
    public const string ProjectExtension = "vnproj";

    private static readonly FilePickerFileType Images = new("Images")
    {
        // Patterns are used on Windows and Linux, MIME types/UTIs on macOS and mobile.
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tif", "*.tiff", "*.webp"],
        MimeTypes = ["image/*"],
        AppleUniformTypeIdentifiers = ["public.image"]
    };

    private static readonly FilePickerFileType Projects = new("VisionNodes project")
    {
        Patterns = [$"*.{ProjectExtension}"],
        MimeTypes = ["application/json"],
        AppleUniformTypeIdentifiers = ["public.json"]
    };

    private static readonly FilePickerFileType Videos = new("Videos")
    {
        Patterns = ["*.mp4", "*.avi", "*.mov", "*.mkv", "*.wmv", "*.webm", "*.m4v", "*.mpg", "*.mpeg"],
        MimeTypes = ["video/*"],
        AppleUniformTypeIdentifiers = ["public.movie"]
    };

    private static readonly FilePickerFileType OnnxModels = new("ONNX models")
    {
        Patterns = ["*.onnx"],
        MimeTypes = ["application/octet-stream"],
        AppleUniformTypeIdentifiers = ["public.data"]
    };

    public async Task<string?> OpenModelAsync()
    {
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open model",
            AllowMultiple = false,
            FileTypeFilter = [OnnxModels]
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> OpenVideoAsync()
    {
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open video",
            AllowMultiple = false,
            FileTypeFilter = [Videos]
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> OpenImageAsync()
    {
        // StorageProvider is Avalonia's cross-platform file access: native dialogs on every OS,
        // always async (on some platforms the dialog runs in another process).
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open image",
            AllowMultiple = false,
            FileTypeFilter = [Images]
        });

        // The picker returns IStorageFile, not a path: on sandboxed platforms (browser, mobile)
        // there may be no real file system path at all. On desktop there always is one.
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFolderAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select folder",
            AllowMultiple = false
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> OpenProjectAsync()
    {
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open project",
            AllowMultiple = false,
            FileTypeFilter = [Projects]
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveImageAsync(string suggestedFileName)
    {
        // One entry per format: the user picks the format in the dialog's "Save as type" list.
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export image",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "png",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("PNG (lossless)") { Patterns = ["*.png"], MimeTypes = ["image/png"] },
                new FilePickerFileType("JPEG") { Patterns = ["*.jpg", "*.jpeg"], MimeTypes = ["image/jpeg"] },
                new FilePickerFileType("TIFF") { Patterns = ["*.tif", "*.tiff"], MimeTypes = ["image/tiff"] },
                new FilePickerFileType("BMP") { Patterns = ["*.bmp"], MimeTypes = ["image/bmp"] }
            ]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> SaveCsvAsync(string suggestedFileName)
    {
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export table",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV table") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] }]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> SaveVideoAsync(string suggestedFileName)
    {
        // The formats VisionNodes can write on every platform (VideoFormat); the chosen type sets the extension.
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Record camera to video",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "mp4",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("MP4 (MPEG-4, small files)") { Patterns = ["*.mp4"], MimeTypes = ["video/mp4"] },
                new FilePickerFileType("AVI (Motion JPEG, nearly lossless)") { Patterns = ["*.avi"], MimeTypes = ["video/x-msvideo"] },
                new FilePickerFileType("MKV (FFV1, lossless)") { Patterns = ["*.mkv"], MimeTypes = ["video/x-matroska"] }
            ]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> OpenPythonInterpreterAsync()
    {
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the Python interpreter (python.exe of a venv, or of an installation)",
            AllowMultiple = false,
            // Windows: the interpreter is an .exe. Linux / macOS: programs have no extension - no filter at all.
            FileTypeFilter = OperatingSystem.IsWindows() ? [new FilePickerFileType("Python") { Patterns = ["python*.exe"] }] : null
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SavePythonAsync(string suggestedFileName)
    {
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Python script",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "py",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Python script") { Patterns = ["*.py"], MimeTypes = ["text/x-python"] }]
        });
        return file?.TryGetLocalPath();
    }

    private static readonly FilePickerFileType PythonNodePacks = new("Python nodes")
    {
        Patterns = ["*" + VisionNodes.Core.Nodes.Scripting.PythonNodePack.Extension],
        MimeTypes = ["application/json"],
        AppleUniformTypeIdentifiers = ["public.json"]
    };

    public async Task<string?> SavePythonNodePackAsync(string suggestedFileName)
    {
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Python nodes",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = VisionNodes.Core.Nodes.Scripting.PythonNodePack.Extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [PythonNodePacks]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> OpenPythonNodePackAsync()
    {
        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Python nodes",
            AllowMultiple = false,
            FileTypeFilter = [PythonNodePacks]
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveProjectAsync(string suggestedFileName)
    {
        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = ProjectExtension, // added when the user types a name without extension
            FileTypeChoices = [Projects],
            ShowOverwritePrompt = true           // the OS asks "replace existing file?"
        });
        return file?.TryGetLocalPath();
    }
}
