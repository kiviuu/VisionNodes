using VisionNodes.Core.Layout;

namespace VisionNodes.Core.Tests.Layout;

public class LayeredLayoutTests
{
    private const double ColumnGap = 80, RowGap = 40;

    // Readable ids: A, B, C... become Guids with the letter in the last byte.
    private static Guid Id(char name) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)name);

    private static LayoutItem Item(char name, double y = 0, double width = 150, double height = 100) =>
        new(Id(name), width, height, y);

    private static LayoutEdge Edge(char from, char to, double sourceOffset = 50, double targetOffset = 50) =>
        new(Id(from), Id(to), sourceOffset, targetOffset);

    private static IReadOnlyDictionary<Guid, LayoutPosition> Arrange(IReadOnlyList<LayoutItem> items, params LayoutEdge[] edges) =>
        LayeredLayout.Arrange(items, edges, ColumnGap, RowGap);

    [Fact]
    public void Chain_GoesLeftToRight_WithStraightWires()
    {
        var result = Arrange([Item('A'), Item('B', 300), Item('C', 50)], Edge('A', 'B'), Edge('B', 'C'));

        Assert.Equal(0, result[Id('A')].X);
        Assert.Equal(150 + ColumnGap, result[Id('B')].X);
        Assert.Equal(2 * (150 + ColumnGap), result[Id('C')].X);
        // Same connector offsets on both ends -> the same height: horizontal wires.
        Assert.Equal(result[Id('A')].Y, result[Id('B')].Y, 3);
        Assert.Equal(result[Id('B')].Y, result[Id('C')].Y, 3);
    }

    [Fact]
    public void Wire_IsStraight_EvenBetweenDifferentConnectorHeights()
    {
        // The output is 30 below A's top, the input 80 below B's top: B goes 50 higher than A.
        var result = Arrange([Item('A'), Item('B')], Edge('A', 'B', sourceOffset: 30, targetOffset: 80));

        Assert.Equal(result[Id('A')].Y + 30, result[Id('B')].Y + 80, 3);
    }

    [Fact]
    public void Diamond_PutsTheBranchesInOneColumn_WithoutOverlap()
    {
        var items = new[] { Item('A'), Item('B'), Item('C', 200), Item('D') };
        var result = Arrange(items, Edge('A', 'B'), Edge('A', 'C'), Edge('B', 'D'), Edge('C', 'D'));

        Assert.Equal(result[Id('B')].X, result[Id('C')].X);
        Assert.True(result[Id('C')].Y >= result[Id('B')].Y + 100 + RowGap - 1e-6); // B above C, gap kept
        // D in the middle between its two inputs.
        double middle = (result[Id('B')].Y + result[Id('C')].Y) / 2;
        Assert.Equal(middle, result[Id('D')].Y, 3);
    }

    [Fact]
    public void LateSource_StandsRightBeforeItsConsumer()
    {
        // A -> B -> C -> D, and E feeds only D: E belongs in C's column, not in column 0 with a long wire.
        var items = new[] { Item('A'), Item('B'), Item('C'), Item('D'), Item('E', 500) };
        var result = Arrange(items, Edge('A', 'B'), Edge('B', 'C'), Edge('C', 'D'), Edge('E', 'D'));

        Assert.Equal(result[Id('C')].X, result[Id('E')].X);
    }

    [Fact]
    public void SourceOfTheUpperInput_IsPlacedAbove()
    {
        // X has inputs at 40 (first) and 70 (second). A feeds the second, B the first - although A is above
        // B now, B should end up above A so the wires do not cross.
        var items = new[] { Item('A', 0), Item('B', 400), Item('X') };
        var result = Arrange(items, Edge('A', 'X', targetOffset: 70), Edge('B', 'X', targetOffset: 40));

        Assert.True(result[Id('B')].Y < result[Id('A')].Y);
    }

    [Fact]
    public void Crossing_IsRemoved()
    {
        // A1 -> B2 and A2 -> B1 cross when B1 stays above B2: the layout swaps them.
        var items = new[] { Item('a', 0), Item('b', 200), Item('c', 0), Item('d', 200) };
        var result = Arrange(items, Edge('a', 'd'), Edge('b', 'c'));

        Assert.Equal(result[Id('a')].Y < result[Id('b')].Y, result[Id('d')].Y < result[Id('c')].Y);
    }

    [Fact]
    public void NoTwoItems_Overlap()
    {
        // A wider graph with different sizes and unconnected items.
        var items = new[]
        {
            Item('A', 0, 200, 300), Item('B', 10, 150, 80), Item('C', 20, 180, 220), Item('D', 30),
            Item('E', 40, 150, 260), Item('F', 50), Item('G', 60, 120, 60), Item('H', 70)
        };
        var result = Arrange(items, Edge('A', 'B'), Edge('A', 'C'), Edge('A', 'D'), Edge('B', 'E'),
            Edge('C', 'E'), Edge('D', 'F'), Edge('E', 'F'));

        List<(double L, double T, double R, double B)> boxes = items
            .Select(i => (result[i.Id].X, result[i.Id].Y, result[i.Id].X + i.Width, result[i.Id].Y + i.Height))
            .ToList();
        for (int i = 0; i < boxes.Count; i++)
        {
            for (int j = i + 1; j < boxes.Count; j++)
            {
                bool overlap = boxes[i].L < boxes[j].R && boxes[j].L < boxes[i].R
                               && boxes[i].T < boxes[j].B && boxes[j].T < boxes[i].B;
                Assert.False(overlap, $"items {i} and {j} overlap");
            }
        }
        Assert.Equal(0, result.Values.Min(p => p.Y), 6); // starts at the top
    }

    [Fact]
    public void Cycle_IsLaidOutAnyway()
    {
        // Frames laid out as blocks can feed each other; the layout must not hang or throw.
        var result = Arrange([Item('A'), Item('B'), Item('C')], Edge('A', 'B'), Edge('B', 'C'), Edge('C', 'A'));

        Assert.Equal(3, result.Count);
        Assert.Equal(3, result.Values.Select(p => p.X).Distinct().Count()); // still three columns
    }

    [Fact]
    public void Empty_GivesNothing()
    {
        Assert.Empty(Arrange([]));
    }
}
