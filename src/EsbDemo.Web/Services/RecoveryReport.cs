namespace EsbDemo.Web.Services;

/// <summary>What a recovery found and replayed.</summary>
/// <param name="FromSequence">The sequence number replayed from, or <see langword="null"/> when nothing was lost.</param>
/// <param name="Replayed">The number of messages replayed to the ERP.</param>
/// <param name="StartSequence">The last sequence number published before the recovery: later replies are the replayed ones.</param>
/// <param name="Lost">The lost replies, in the order of their requests.</param>
public sealed record RecoveryReport(long? FromSequence, int Replayed, long StartSequence, IReadOnlyList<LostReply> Lost);
