namespace Attoy.App.Services;

/// <summary>Pure drag threshold decisions shared by side-panel detach and detached-window redock gestures.</summary>
public static class PanelDragGestures
{
    public const double DetachThreshold = 72;
    public const double RedockMoveThreshold = 120;

    public static bool ShouldDetach(string? side, double deltaX) => side switch
    {
        "right" => deltaX > DetachThreshold,
        "left" => deltaX < -DetachThreshold,
        _ => false,
    };

    public static bool ShouldRedock(double startX, double startY, double currentX, double currentY,
        double width, double height)
    {
        var outside = currentX < 0 || currentY < 0 || currentX > width || currentY > height;
        var moved = Math.Abs(currentX - startX) + Math.Abs(currentY - startY) > RedockMoveThreshold;
        return outside || moved;
    }
}
