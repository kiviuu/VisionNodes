using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Training;

/// <summary>An NVIDIA graphics card as nvidia-smi describes it.</summary>
/// <param name="Driver">The driver's version ("560.94").</param>
/// <param name="Cuda">
/// The newest CUDA version the driver supports: nvidia-smi's "CUDA Version: 12.6" ("CUDA UMD Version: 13.4" since the
/// 61x drivers) - or, when neither is shown, what the driver's version implies; null if nothing is known.
/// </param>
public sealed record NvidiaGpu(string Name, string? Driver, Version? Cuda);

/// <summary>
/// Which graphics card training can use, and which PyTorch build fits it: on Windows (and partly Linux) pip installs a
/// PyTorch for the processor only - a card with CUDA then sits idle, and the training window should say so.
/// </summary>
public static partial class GraphicsCard
{
    /// <summary>The address of PyTorch's own package index; a build is added as its last part ("cu126").</summary>
    public const string PyTorchIndex = "https://download.pytorch.org/whl/";

    /// <summary>
    /// The CUDA builds of PyTorch offered, newest first, with the CUDA version the driver must support. A fixed list
    /// on purpose: the address pip downloads from comes from here, never from a text the user (or a project) typed.
    /// 12.8 and 12.6 cover the cards of the last ten years (from the GTX 10 series; 12.8 also the RTX 50 series).
    /// </summary>
    public static IReadOnlyList<(string Build, Version Cuda)> CudaBuilds { get; } =
    [
        ("cu128", new Version(12, 8)),
        ("cu126", new Version(12, 6))
    ];

    /// <summary>The newest offered CUDA build the driver can run; null = the driver is too old for all of them.</summary>
    public static string? CudaBuildFor(Version? driverCuda) =>
        driverCuda is null ? null : CudaBuilds.FirstOrDefault(b => driverCuda >= b.Cuda).Build;

    /// <summary>Asks nvidia-smi (installed with the NVIDIA driver). Null: no NVIDIA card, or no driver.</summary>
    public static async Task<NvidiaGpu?> DetectNvidiaAsync(CancellationToken cancellationToken)
    {
        string? summary = await RunAsync([], cancellationToken);
        string? query = await RunAsync(["--query-gpu=name,driver_version", "--format=csv,noheader"], cancellationToken);
        return summary is null && query is null ? null : Parse(summary ?? "", query ?? "");
    }

    /// <summary>
    /// The card from nvidia-smi's output: the query's first line "NVIDIA GeForce RTX 2080, 560.94" and the summary's
    /// header - "Driver Version: 560.94   CUDA Version: 12.6" in older drivers, "KMD Version: 616.92   CUDA UMD
    /// Version: 13.4" in newer ones. Null when no card is named.
    /// </summary>
    public static NvidiaGpu? Parse(string summary, string query)
    {
        string? first = query.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        string? name = first?.Split(',')[0].Trim();
        string? driver = first?.Split(',').Skip(1).FirstOrDefault()?.Trim();
        Match cuda = CudaVersion().Match(summary);
        Version? version = cuda.Success && Version.TryParse(cuda.Groups[1].Value, out Version? v) ? v : null;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        if (string.IsNullOrEmpty(driver) && DriverVersion().Match(summary) is { Success: true } d)
        {
            driver = d.Groups[1].Value;
        }
        if (string.IsNullOrEmpty(driver))
        {
            driver = null;
        }
        // nvidia-smi's header changed before (see above): if it changes again, the driver's version still tells.
        return new NvidiaGpu(name, driver, version ?? CudaOfDriver(driver));
    }

    /// <summary>
    /// The CUDA version a driver supports at least, from NVIDIA's minimum driver versions (Windows; the Linux minimums
    /// are a little lower, so this never says too much): 572 -> CUDA 12.8, 561 -> CUDA 12.6. Null: older or unknown.
    /// </summary>
    public static Version? CudaOfDriver(string? driver)
    {
        string major = driver?.Split('.')[0] ?? "";
        if (!int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            return null;
        }
        return number >= 572 ? new Version(12, 8) : number >= 561 ? new Version(12, 6) : null;
    }

    /// <summary>
    /// One line for the training window: what PyTorch trains on - and, when an NVIDIA card sits idle, why and what
    /// helps. <paramref name="cudaBuild"/> is the PyTorch build to install (the "Install PyTorch for NVIDIA" button),
    /// or null when that would not help.
    /// </summary>
    public static string Describe(TorchInfo torch, NvidiaGpu? gpu, out string? cudaBuild)
    {
        cudaBuild = null;
        if (torch.CudaAvailable)
        {
            return $"PyTorch {torch.Version}: trains on the graphics card{(torch.Device is { } device ? $" ({device})" : "")}.";
        }
        if (torch.Mps)
        {
            return $"PyTorch {torch.Version}: trains on Apple's graphics (choose Device: Graphics card).";
        }
        if (gpu is null)
        {
            return $"PyTorch {torch.Version}: trains on the processor (no NVIDIA graphics card found).";
        }
        string build = CudaBuildFor(gpu.Cuda) ?? "";
        if (build.Length == 0)
        {
            string supports = gpu.Cuda is { } c ? $"supports CUDA {c.ToString(2)}" : "does not say which CUDA it supports";
            return $"PyTorch {torch.Version}: trains on the processor - {gpu.Name} is not used. Its driver {supports}; PyTorch " +
                   $"for NVIDIA needs CUDA {CudaBuilds[^1].Cuda.ToString(2)} or newer: update the NVIDIA driver (nvidia.com), then Check again.";
        }
        if (torch.Cuda is not null)
        {
            // Built with CUDA, but it cannot use the card: an old driver for that build, as a rule.
            cudaBuild = build;
            return $"PyTorch {torch.Version} is built for CUDA {torch.Cuda} but cannot use {gpu.Name}. Update the NVIDIA driver, " +
                   $"or replace PyTorch by the build that fits the driver (Install PyTorch for NVIDIA).";
        }
        cudaBuild = build;
        return $"PyTorch {torch.Version} is the build for the processor only: {gpu.Name} is not used and training is many times " +
               "slower. Install PyTorch for NVIDIA replaces it by the CUDA build (about 3 GB).";
    }

    private static async Task<string?> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // The driver puts it into System32 (older ones into NVSMI); on Linux it is in PATH.
        string? program = OperatingSystem.IsWindows()
            ? Programs.Find("nvidia-smi", Environment.SystemDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI"))
            : Programs.Find("nvidia-smi");
        if (program is null)
        {
            return null; // no NVIDIA driver
        }
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Programs.NeutralFolder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null)
            {
                return null;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10)); // a hanging driver must not hang the window's check
            Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await error;
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? output : null;
        }
        catch (Win32Exception)
        {
            return null; // it cannot be started: as if there were no NVIDIA driver
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (process is { HasExited: false })
            {
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Ended meanwhile.
                }
            }
            process?.Dispose();
        }
    }

    [GeneratedRegex(@"CUDA (?:UMD )?Version:\s*(\d+\.\d+)")]
    private static partial Regex CudaVersion();

    [GeneratedRegex(@"(?:Driver|KMD) Version:\s*([\d.]+)")]
    private static partial Regex DriverVersion();
}
