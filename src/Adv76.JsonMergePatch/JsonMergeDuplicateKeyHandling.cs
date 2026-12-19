namespace Adv76.JsonMergePatch;

/// <summary>
/// Controls how duplicate keys in a merge patch document are handled.
/// </summary>
public enum JsonMergeDuplicateKeyHandling
{
    /// <summary>
    /// Earlier occurrences of a key are discarded and only the last value is merged.
    /// </summary>
    LastWins,

    /// <summary>
    /// The patch fails with an error when a duplicate key is found.
    /// </summary>
    Reject
}
