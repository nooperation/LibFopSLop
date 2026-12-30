namespace LibFopSLop.Avalonia.Input;

/// <summary>Makes whole steps of a pinch, for what is only drawn at double or half the size.</summary>
internal sealed class PinchSteps
{
    private const double Step = 2;

    // A little over half way (1.41), or fingers that tremble there would step to and fro
    private const double Threshold = 1.6;

    private double _spread = 1;

    /// <summary>The fingers were lifted.</summary>
    public void Reset() => _spread = 1;

    /// <param name="spread">How much further apart the fingers are than the last time.</param>
    /// <returns>1 for a step closer, -1 for a step away, else 0.</returns>
    public int Add(double spread)
    {
        _spread *= spread;
        if (_spread >= Threshold)
        {
            _spread /= Step;
            return 1;
        }

        if (_spread <= 1 / Threshold)
        {
            _spread *= Step;
            return -1;
        }

        return 0;
    }
}
