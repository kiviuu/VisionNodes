using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VisionNodes.App.ViewModels;

/// <summary>One legal text the About window can show: its title and the name of the compiled-in resource.</summary>
public sealed record LegalDocument(string Title, string ResourceName);

/// <summary>
/// The About window: what the application is, its version, its license, and the licenses of the components it ships
/// with (they require their notices to be available to the user - here, and as files next to the .exe).
/// </summary>
/// <remarks>
/// The texts are resources compiled into the assembly (see the csproj: "VisionNodes.Legal.*"). The list is built from
/// the resource NAMES, so a license file added to licenses/ shows up here without touching this class.
/// </remarks>
public sealed partial class AboutViewModel : ViewModelBase
{
    private const string Prefix = "VisionNodes.Legal.";
    private const string LicensesPrefix = Prefix + "licenses.";

    public AboutViewModel()
    {
        string[] names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
        var documents = new List<LegalDocument>();
        // The two main documents first, then the full license texts by file name.
        void AddIfPresent(string title, string name)
        {
            if (names.Contains(Prefix + name))
            {
                documents.Add(new LegalDocument(title, Prefix + name));
            }
        }
        AddIfPresent($"{AppInfo.Name} license", "LICENSE.md");
        AddIfPresent("Third-party notices", "THIRD-PARTY-NOTICES.md");
        documents.AddRange(names
            .Where(n => n.StartsWith(LicensesPrefix, StringComparison.Ordinal))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(n => new LegalDocument($"licenses/{n[LicensesPrefix.Length..]}", n)));
        Documents = documents;
        SelectedDocument = documents.FirstOrDefault();
    }

    public string Name => AppInfo.Name;

    public string Subtitle => AppInfo.Subtitle;

    public string VersionText => $"Version {AppInfo.Version} (in development)";

    public string AuthorText => $"Created by {AppInfo.Author}";

    public string Copyright => AppInfo.Copyright;

    public string LicenseSummary => AppInfo.LicenseSummary;

    public string Website => AppInfo.Website;

    public IReadOnlyList<LegalDocument> Documents { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentText))]
    public partial LegalDocument? SelectedDocument { get; set; }

    /// <summary>The selected document's text, read from the resource when it is selected (some are 180 kB).</summary>
    public string DocumentText
    {
        get
        {
            if (SelectedDocument is not { } document)
            {
                return "";
            }
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(document.ResourceName);
            if (stream is null)
            {
                return $"'{document.Title}' is missing from this build.";
            }
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
