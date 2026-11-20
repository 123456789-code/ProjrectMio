namespace Mio.Core.Engine;

/// <summary>手动触发记忆整理的结果。</summary>
public sealed class ConsolidationResult {
	public bool Triggered { get; init; }
	public int ProcessedMessages { get; init; }
}

/// <summary>手动触发自主思考的结果。</summary>
public sealed class InitiativeResult {
	public required string EventId { get; init; }
	public string? TraceId { get; init; }
}

/// <summary>给 Web API 用的内核控制接口，提供记忆整理、主动触发和重启操作。</summary>
public interface IEngineControl {
	bool Ready { get; }
	Task<ConsolidationResult> ConsolidateAsync(bool force, CancellationToken cancellation_token);
	Task<InitiativeResult> TriggerAsync(CancellationToken cancellation_token);
	Task RestartAsync(CancellationToken cancellation_token);
}
