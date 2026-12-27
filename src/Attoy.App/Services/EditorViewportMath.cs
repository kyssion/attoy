namespace Attoy.App.Services;

/// <summary>Pure layout math for the editor line-number gutter and current-line highlight.</summary>
public static class EditorViewportMath
{
    public static (int First, int Last) VisibleLineRange(
        double presenterTop, double viewportHeight, int lineCount, double lineHeight, int buffer = 1)
    {
        if (lineCount <= 0 || lineHeight <= 0 || viewportHeight <= 0) return (1, 0);
        var first = (int)Math.Floor((0 - presenterTop) / lineHeight) + 1 - Math.Max(0, buffer);
        var last = (int)Math.Ceiling((viewportHeight - presenterTop) / lineHeight) + Math.Max(0, buffer);
        return (Math.Clamp(first, 1, lineCount), Math.Clamp(last, 1, lineCount));
    }

    public static double LineTop(double presenterTop, int lineNumber, double lineHeight) =>
        presenterTop + (Math.Max(1, lineNumber) - 1) * lineHeight;
}
