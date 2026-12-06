using VisionNodes.Core.Scripting;
using VisionNodes.Core.Training;

namespace VisionNodes.Core.Tests.Training;

/// <summary>
/// Which graphics card training can use, and the fixed pip steps that put PyTorch's CUDA build in. nvidia-smi and pip
/// are not run here: the tests read sample outputs and check the arguments.
/// </summary>
public sealed class GraphicsCardTests
{
    private const string Summary = """
        Sat Dec  5 10:12:01 2026
        +-----------------------------------------------------------------------------------------+
        | NVIDIA-SMI 560.94                 Driver Version: 560.94         CUDA Version: 12.6     |
        |-----------------------------------------+------------------------+----------------------+
        |   0  NVIDIA GeForce RTX 2080      WDDM  |   00000000:01:00.0  On |                  N/A |
        """;

    private static readonly NvidiaGpu Rtx2080 = new("NVIDIA GeForce RTX 2080", "560.94", new Version(12, 6));

    [Fact]
    public void NvidiaSmi_GivesTheName_TheDriver_AndTheCudaVersion()
    {
        Assert.Equal(Rtx2080, GraphicsCard.Parse(Summary, "NVIDIA GeForce RTX 2080, 560.94\r\n"));
        // Without the query (an old nvidia-smi): no name -> no card to name.
        Assert.Null(GraphicsCard.Parse(Summary, ""));
        // The driver from the summary when the query has none.
        Assert.Equal("560.94", GraphicsCard.Parse(Summary, "NVIDIA GeForce RTX 2080")!.Driver);
        Assert.Null(GraphicsCard.Parse("", "Quadro P1000, 470.10")!.Cuda);
    }

    /// <summary>The header of the 61x drivers (seen on a real machine): "KMD" and "CUDA UMD" instead of "Driver" and "CUDA".</summary>
    [Fact]
    public void TheNewerHeader_IsRead_Too()
    {
        const string newer = """
            | NVIDIA-SMI 616.92                 KMD Version: 616.92        CUDA UMD Version: 13.4     |
            """;
        Assert.Equal(new NvidiaGpu("NVIDIA GeForce RTX 2080", "616.92", new Version(13, 4)),
            GraphicsCard.Parse(newer, "NVIDIA GeForce RTX 2080\n"));
        Assert.Equal("cu128", GraphicsCard.CudaBuildFor(GraphicsCard.Parse(newer, "NVIDIA GeForce RTX 2080, 616.92")!.Cuda));
    }

    /// <summary>A header no regex knows any more: the driver's version still tells the CUDA it supports.</summary>
    [Theory]
    [InlineData("616.92", "12.8")]
    [InlineData("572.16", "12.8")]
    [InlineData("566.36", "12.6")]
    [InlineData("560.94", null)]
    [InlineData("470.10", null)]
    [InlineData("abc", null)]
    [InlineData(null, null)]
    public void TheDriversVersion_TellsTheCuda_WhenTheHeaderDoesNot(string? driver, string? cuda)
    {
        Assert.Equal(cuda is null ? null : Version.Parse(cuda), GraphicsCard.CudaOfDriver(driver));
        if (driver is not null)
        {
            Assert.Equal(GraphicsCard.CudaOfDriver(driver), GraphicsCard.Parse("| some future header |", $"RTX, {driver}")?.Cuda);
        }
    }

    [Theory]
    [InlineData("12.8", "cu128")]
    [InlineData("13.0", "cu128")]
    [InlineData("12.6", "cu126")]
    [InlineData("12.7", "cu126")]
    [InlineData("12.4", null)]
    [InlineData(null, null)]
    public void TheNewestBuild_TheDriverCanRun_IsChosen(string? cuda, string? build) =>
        Assert.Equal(build, GraphicsCard.CudaBuildFor(cuda is null ? null : Version.Parse(cuda)));

    [Fact]
    public void ProcessorOnlyPyTorch_WithAnNvidiaCard_OffersTheCudaBuild()
    {
        string text = GraphicsCard.Describe(new TorchInfo("2.5.1+cpu", null, false, null, false), Rtx2080, out string? build);
        Assert.Equal("cu126", build);
        Assert.Contains("RTX 2080 is not used", text);
        Assert.Contains("Install PyTorch for NVIDIA", text);
    }

    [Fact]
    public void NothingIsOffered_WhenItWouldNotHelp()
    {
        // Already on the card.
        Assert.Contains("trains on the graphics card (NVIDIA GeForce RTX 2080)", GraphicsCard.Describe(
            new TorchInfo("2.5.1+cu126", "12.6", true, "NVIDIA GeForce RTX 2080", false), Rtx2080, out string? build));
        Assert.Null(build);
        // No NVIDIA card.
        Assert.Contains("no NVIDIA graphics card", GraphicsCard.Describe(new TorchInfo("2.5.1", null, false, null, false), null, out build));
        Assert.Null(build);
        // Apple's graphics.
        Assert.Contains("Apple", GraphicsCard.Describe(new TorchInfo("2.5.1", null, false, null, true), null, out build));
        Assert.Null(build);
        // A driver too old for every offered build: update the driver first.
        string old = GraphicsCard.Describe(new TorchInfo("2.5.1+cpu", null, false, null, false),
            Rtx2080 with { Cuda = new Version(11, 8) }, out build);
        Assert.Null(build);
        Assert.Contains("update the NVIDIA driver", old);
    }

    [Fact]
    public void ThePipSteps_AreFixed_AndOnlyAnOfferedBuildIsAccepted()
    {
        IReadOnlyList<IReadOnlyList<string>> steps = PythonPackages.PyTorchCudaArguments("cu126");
        Assert.Equal(2, steps.Count);
        Assert.Equal(["-m", "pip", "uninstall", "--disable-pip-version-check", "-y", "torch", "torchvision"], steps[0]);
        Assert.Equal(["-m", "pip", "install", "--disable-pip-version-check", "torch", "torchvision",
            "--index-url", "https://download.pytorch.org/whl/cu126"], steps[1]);

        // The address comes from the fixed list only - never from a text.
        Assert.Throws<ArgumentException>(() => PythonPackages.PyTorchCudaArguments("cu999"));
        Assert.Throws<ArgumentException>(() => PythonPackages.PyTorchCudaArguments("../evil"));
        Assert.Throws<ArgumentException>(() => PythonPackages.PyTorchCudaArguments("cu126 --extra-index-url https://example.com"));

        var python = new PythonInterpreter("C:/Py/python.exe", "C:/Py/python.exe", [], "3.12.3", "2.3.5", null);
        IReadOnlyList<string> commands = PythonPackages.PyTorchCudaCommands(python, "cu128");
        Assert.EndsWith("-m pip uninstall -y torch torchvision", commands[0]);
        Assert.EndsWith("-m pip install torch torchvision --index-url https://download.pytorch.org/whl/cu128", commands[1]);
    }
}
