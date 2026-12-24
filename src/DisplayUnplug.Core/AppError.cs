namespace DisplayUnplug.Core;

public enum ErrorSeverity { Info, Warning, Error }

/// <summary>A problem in plain language. Codes and technical details belong in the log.</summary>
public sealed record AppError(string Id, ErrorSeverity Severity, string Title, string Text, bool CanRetry = false, string? Operation = null)
{
    public static AppError Rejected(string title) =>
        new("rejected", ErrorSeverity.Error, title, "Windows rejected the change. Your previous layout is back.", CanRetry: true);

    public static AppError RollbackFailed() =>
        new("rollback-failed", ErrorSeverity.Error, "Displays could not be restored", "Press Win+P and choose Extend.");

    public static AppError GpuLimit() =>
        new("gpu-limit", ErrorSeverity.Error, "Not all displays could be turned on",
            "The graphics card may not support this combination. Try a lower refresh rate. Your previous layout is back.");

    public static AppError NoAccess() =>
        new("no-access", ErrorSeverity.Error, "Displays cannot be changed right now",
            "Windows does not allow it on a locked screen or in a remote session. Nothing was changed.", CanRetry: true);

    public static AppError WaitingFor(string name) =>
        new("not-connected", ErrorSeverity.Info, $"{name} is not connected", "It will turn on when you connect it.");

    public static AppError ReadFailed() =>
        new("read-failed", ErrorSeverity.Error, "Displays could not be read", "Windows did not return the display list. Nothing was changed.", CanRetry: true);
}
