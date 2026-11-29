namespace Mio.Core.Initiative;

/// <summary>
/// DeepSeek API 峰谷分时定价（北京时间 UTC+8）下的强制自动唤醒时段策略：
/// 工作日（周一至周五）高峰为 09:00-12:00、14:00-18:00，周末全天为低谷；
/// 在谷变峰转换点前强制预留 15 分钟缓冲，因此工作日禁止在 [08:45, 12:00) 与 [13:45, 18:00) 自动唤醒。
/// </summary>
public static class OffPeakWakePolicy {
	public static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
	public static readonly TimeSpan TransitionBuffer = TimeSpan.FromMinutes(15);

	private static readonly TimeOnly MorningPeakStart = new(9, 0);
	private static readonly TimeOnly MorningPeakEnd = new(12, 0);
	private static readonly TimeOnly AfternoonPeakStart = new(14, 0);
	private static readonly TimeOnly AfternoonPeakEnd = new(18, 0);

	private static readonly TimeOnly MorningBlockedStart = MorningPeakStart.Add(-TransitionBuffer);
	private static readonly TimeOnly AfternoonBlockedStart = AfternoonPeakStart.Add(-TransitionBuffer);

	/// <summary>判断给定 UTC 时刻是否位于允许自动唤醒的谷价安全窗口内（已扣除谷变峰前预留缓冲）。</summary>
	public static bool IsAllowed(DateTimeOffset utcInstant) {
		DateTimeOffset beijing = utcInstant.ToOffset(BeijingOffset);
		if (beijing.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) {
			return true;
		}
		TimeOnly time = TimeOnly.FromDateTime(beijing.DateTime);
		return !IsBlockedWeekdayTime(time);
	}

	/// <summary>若候选 UTC 时刻落入高峰或谷变峰前预留缓冲期，则顺延对齐到下一个谷价窗口起点。</summary>
	public static DateTimeOffset AlignToNextAllowed(DateTimeOffset candidateUtc) {
		DateTimeOffset beijing = candidateUtc.ToOffset(BeijingOffset);
		if (beijing.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) {
			return candidateUtc.ToUniversalTime();
		}
		TimeOnly time = TimeOnly.FromDateTime(beijing.DateTime);
		if (time >= MorningBlockedStart && time < MorningPeakEnd) {
			return new DateTimeOffset(beijing.Year, beijing.Month, beijing.Day, MorningPeakEnd.Hour, MorningPeakEnd.Minute, 0, BeijingOffset).ToUniversalTime();
		}
		if (time >= AfternoonBlockedStart && time < AfternoonPeakEnd) {
			return new DateTimeOffset(beijing.Year, beijing.Month, beijing.Day, AfternoonPeakEnd.Hour, AfternoonPeakEnd.Minute, 0, BeijingOffset).ToUniversalTime();
		}
		return candidateUtc.ToUniversalTime();
	}

	private static bool IsBlockedWeekdayTime(TimeOnly time) {
		return (time >= MorningBlockedStart && time < MorningPeakEnd)
			|| (time >= AfternoonBlockedStart && time < AfternoonPeakEnd);
	}
}
