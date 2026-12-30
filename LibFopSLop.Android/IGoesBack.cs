namespace LibFopSLop.Phone;

/// <summary>A page with something of its own to leave before it is left itself.</summary>
internal interface IGoesBack
{
    /// <returns>Whether there was something to leave.</returns>
    bool GoBack();
}
