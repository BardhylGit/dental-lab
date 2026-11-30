using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Collects the API's log events in memory so tests can inspect them.</summary>
public sealed class CollectingLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => [.. _events];

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
}
