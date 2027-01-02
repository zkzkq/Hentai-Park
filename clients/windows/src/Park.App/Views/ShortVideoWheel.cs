namespace Park.App.Views;

internal sealed class ShortVideoWheel
{
    private long lastWheel;
    private int accumulated;
    private int lastDirection;
    private bool stepped;

    internal int Step(int delta, long now)
    {
        if (delta == 0) return 0;
        var direction = -Math.Sign(delta);
        if (now - lastWheel > 200 || lastDirection != direction)
        {
            accumulated = 0;
            lastDirection = direction;
            stepped = false;
        }
        lastWheel = now;
        if (stepped && Math.Abs(delta) < 120) return 0;
        accumulated += delta;
        if (Math.Abs(accumulated) < 120) return 0;
        accumulated = 0;
        stepped = true;
        return direction;
    }
}
