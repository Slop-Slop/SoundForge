using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace SoundForge.App.Diagnostics;

public sealed partial class BindingTraceListener(ILogger logger) : TraceListener
{
    public override void Write(string? message)
    {
        if (!string.IsNullOrWhiteSpace(message)) LogBindingWarning(logger, message.Trim());
    }

    public override void WriteLine(string? message)
    {
        if (!string.IsNullOrWhiteSpace(message)) LogBindingWarning(logger, message.Trim());
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Warning, Message = "WPF binding trace: {BindingTrace}")]
    private static partial void LogBindingWarning(ILogger logger, string bindingTrace);
}
