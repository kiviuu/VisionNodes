namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Implemented by nodes with a Table output: tells the columns BEFORE anything is evaluated.
/// </summary>
/// <remarks>
/// A batch run writes the header of objects.csv before the first image is processed (rows of later images
/// may arrive first, and a failed first image would leave no table to copy the header from). The columns
/// depend only on the node's parameters (e.g. "Hu moments" adds 7), so the node can answer in advance.
/// A contract test checks that every node with a Table output implements this.
/// </remarks>
public interface ITableProducer
{
    IReadOnlyList<string> GetTableColumns(string outputPortId);
}
