using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Export;

/// <summary>
/// How a Python node's code lands in an exported script: a readable module-level block, exactly the node's code.
/// </summary>
public sealed class PythonNodeExportTests : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-code-export", Guid.NewGuid().ToString("N"));

    public PythonNodeExportTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // a file still open by a Python that was killed - the temp folder is cleaned up by the system
        }
    }

    [Fact]
    public void TheCode_IsAModuleLevelRawString_NamedAfterTheNode_WithItsLinesUnchanged()
    {
        string script = Export("Edge mask", "def process(image):\n    return 255 - image\n");
        string[] lines = script.ReplaceLineEndings("\n").Split('\n');

        int start = Array.IndexOf(lines, "EDGE_MASK_CODE = r'''");
        Assert.True(start >= 0, script);
        // Not indented (it is outside pipeline()): the lines are the code's own, character for character.
        Assert.Equal("def process(image):", lines[start + 1]);
        Assert.Equal("    return 255 - image", lines[start + 2]);
        Assert.Equal("", lines[start + 3]); // the code's own last line break
        Assert.Equal("'''[1:-1]", lines[start + 4]);
        Assert.Contains("_python_node(EDGE_MASK_CODE, ", script);
    }

    [Fact]
    public void CodeWithTripleQuotes_IsAListOfEscapedLines()
    {
        // ''' would end the raw string early - the list of lines works for any text.
        string script = Export("", "'''A docstring.'''\ndef process(image):\n    return image");

        Assert.DoesNotContain("r'''", script);
        // Without a name of its own the constant is named after the node's output variable.
        Assert.Matches(@"\n[A-Z_0-9]+_CODE = ""\\n"".join\(\[\n", script.ReplaceLineEndings("\n"));
        Assert.Contains("    \"'''A docstring.'''\",", script);
    }

    [Fact]
    public void TwoNodesWithTheSameName_GetTwoConstants()
    {
        var graph = new Graph();
        LoadImageNode load = graph.AddNode(new LoadImageNode());
        foreach (int _ in new[] { 1, 2 })
        {
            PythonNode python = graph.AddNode(new PythonNode
            {
                Title = "Step", Signature = "image: Image -> result: Image", Code = "def process(image):\n    return image\n"
            });
            graph.Connect(load.Id, LoadImageNode.OutputPort, python.Id, "image.image");
        }

        string script = PythonExporter.Export(graph, graph, [], Registry).Code;

        Assert.Contains("\nSTEP_CODE = r'''", script.ReplaceLineEndings("\n"));
        Assert.Contains("\nSTEP_CODE_2 = r'''", script.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// Python itself reads the constant back: it must be exactly the code - also with the characters that make a
    /// raw string tricky (a backslash or a quote at its end, ''' inside, backslash sequences that must stay as text).
    /// </summary>
    [PythonTheory]
    [InlineData("def process(image):\n    return image\n")]
    [InlineData("path = 'C:\\\\data\\\\'\nnewline = '\\n'\ndef process(image):\n    return image")]
    [InlineData("def process(image):\n    return image\n# ends with a quote: '")]
    [InlineData("def process(image):\n    return image\n# ends with a backslash \\")]
    [InlineData("'''Docstring.'''\ndef process(image):\n\treturn image  # zażółć\n")]
    [InlineData("\n\ndef process(image):\n    return image\n\n\n")]
    public void TheExportedConstant_IsExactlyTheNodesCode(string code)
    {
        string script = Path.Combine(_folder, "exported.py");
        File.WriteAllText(script, Export("Check", code, commandLine: false));
        string expected = Path.Combine(_folder, "expected.txt");
        File.WriteAllText(expected, code);
        string checker = Path.Combine(_folder, "check.py");
        File.WriteAllText(checker, """
            import importlib.util
            import sys

            spec = importlib.util.spec_from_file_location("exported", sys.argv[1])
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            with open(sys.argv[2], encoding="utf-8", newline="") as file:
                expected = file.read()
            if module.CHECK_CODE != expected:
                print(repr(module.CHECK_CODE))
                print(repr(expected))
                sys.exit(1)
            """);

        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [checker, script, expected],
            TimeSpan.FromMinutes(1));

        Assert.True(exit == 0, printed);
    }

    private static string Export(string title, string code, bool commandLine = true)
    {
        var graph = new Graph();
        LoadImageNode load = graph.AddNode(new LoadImageNode());
        PythonNode python = graph.AddNode(new PythonNode { Title = title, Signature = "image: Image -> result: Image", Code = code });
        graph.Connect(load.Id, LoadImageNode.OutputPort, python.Id, "image.image");
        return PythonExporter.Export(graph, graph, [], Registry, new PythonExportOptions { IncludeCommandLine = commandLine }).Code;
    }
}
