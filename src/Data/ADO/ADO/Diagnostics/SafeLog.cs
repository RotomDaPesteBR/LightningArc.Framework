using Microsoft.Extensions.Logging;

namespace LightningArc.Data.ADO.Diagnostics;

/// <summary>
/// Writes log entries without letting a failing logger change the outcome of a database operation.
/// </summary>
internal static class SafeLog
{
    public static void TryLog(
        this ILogger logger,
        LogLevel level,
        EventId eventId,
        Exception? exception,
        string message,
        params object[] args
    )
    {
        try
        {
            if (logger.IsEnabled(level))
            {
                logger.Log(level, eventId, exception, message, args);
            }
        }
        catch (Exception)
        {
            // A logging failure must not turn a commit into an error or skip a release.
        }
    }
}
