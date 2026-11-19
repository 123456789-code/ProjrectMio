namespace Mio.Core.Engine;

public sealed class ConsolidationResult {
	public bool Triggered { get; init; }
	public int ProcessedMessages { get; init; }
}

public sealed class InitiativeResult {
	public required string EventId { get; init; }
	public string? TraceId { get; init; }
}

public interface IEngineControl {
	bool Ready { get; }
	Task<ConsolidationResult> ConsolidateAsync(bool force, CancellationToken cancellation_token);
	Task<InitiativeResult> TriggerAsync(CancellationToken cancellation_token);
	Task RestartAsync(CancellationToken cancellation_token);
}
