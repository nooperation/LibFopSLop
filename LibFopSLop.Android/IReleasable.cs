namespace LibFopSLop.Phone;

/// <summary>A page that holds on to something until it is closed. Covered by another page it is off the screen too, but comes back.</summary>
internal interface IReleasable
{
    /// <summary>The page is closed for good, not only covered by another one.</summary>
    void Release();
}
