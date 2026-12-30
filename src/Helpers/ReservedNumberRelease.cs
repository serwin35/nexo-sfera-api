using InsERT.Moria.Numeracja;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Gives back the number of a new document that is surely not saved (<see cref="IObiektNumerowany.ZwolnijNumer"/>). When
/// that is, <see cref="NumberReservation"/> decides; this is the action it runs. Must run on the SDK thread, before the
/// document is disposed.
/// </summary>
public static class ReservedNumberRelease
{
    /// <param name="document">The business object that reserved the number.</param>
    /// <param name="kind">The document in the log: "WZ".</param>
    /// <param name="logger">Gets the failure of a release; it never reaches the client.</param>
    public static void Release(object document, string kind, ILogger logger)
    {
        try
        {
            if (document is IObiektNumerowany numbered)
            {
                numbered.ZwolnijNumer();
            }
        }
        catch (Exception ex)
        {
            // A reservation that stays can block the number; the log is the only trace of it.
            logger.LogError(ex, "Releasing the reserved {Kind} number failed", kind);
        }
    }
}
