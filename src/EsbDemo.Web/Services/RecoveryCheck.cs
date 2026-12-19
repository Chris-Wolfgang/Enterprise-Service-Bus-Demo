namespace EsbDemo.Web.Services;

/// <summary>One lost reply against the reply its replayed request got.</summary>
/// <param name="Lost">The lost reply.</param>
/// <param name="RecoveredNumber">The number the replayed request got, or <see langword="null"/> while it has no reply yet.</param>
public sealed record RecoveryCheck(LostReply Lost, string? RecoveredNumber)
{
    /// <summary>Gets a value indicating whether the replayed request got its original number back.</summary>
    public bool IsMatch => string.Equals(Lost.Number, RecoveredNumber, StringComparison.OrdinalIgnoreCase);
}
