using System.Windows;

namespace ShiKe.Tools.Craft;

internal readonly record struct MapBackpack(Point First, Point Last)
{
    private const int Columns = 12;
    private const int Rows = 5;
    internal const int CellCount = Columns * Rows;
    internal const string FirstLabel = "背包左上第一格中心";
    internal const string LastLabel = "背包右下最后一格中心";

    internal bool IsValid => Last.X - First.X >= Columns - 1 && Last.Y - First.Y >= Rows - 1 &&
        double.IsFinite(Last.X - First.X) && double.IsFinite(Last.Y - First.Y);

    internal Point CellAt(int index)
    {
        var row = index / Columns;
        var column = index % Columns;
        return new(
            Math.Round(First.X + (Last.X - First.X) * column / (Columns - 1)),
            Math.Round(First.Y + (Last.Y - First.Y) * row / (Rows - 1)));
    }
}
