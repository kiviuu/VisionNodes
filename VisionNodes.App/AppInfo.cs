using System;
using System.Reflection;

namespace VisionNodes.App;

/// <summary>What the application says about itself: the splash screen (and later an About box) read it from here.</summary>
/// <remarks>
/// SmartExchanger kept these in appsettings.json (IOptions). VisionNodes has no configuration file yet, so they are
/// constants - one place to change them. The version comes from the assembly (the csproj's Version, 1.0.0 by default).
/// </remarks>
public static class AppInfo
{
    public const string Name = "VisionNodes";

    public const string Subtitle = "Node-based image processing and analysis";

    public const string Author = "Bartosz Zięba";

    /// <summary>"1.0.0": the informational version without the "+commit" part the SDK may append.</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "")
        .Split('+')[0];

    public static string Copyright => $"© {DateTime.Now.Year} {Author}. All rights reserved.";
}
