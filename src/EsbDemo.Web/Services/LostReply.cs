namespace EsbDemo.Web.Services;

/// <summary>A reply of the ERP's whose numbered result was lost in a crash.</summary>
/// <param name="Topic">The reply topic, <c>account.created</c> or <c>order.placed</c>.</param>
/// <param name="Field">The field carrying the number, <c>CustomerId</c> or <c>OrderId</c>.</param>
/// <param name="CorrelationId">The correlation ID linking the reply to its request.</param>
/// <param name="Number">The number the reply carried.</param>
/// <param name="ReplySequence">The reply's sequence number.</param>
/// <param name="RequestSequence">The sequence number of the request it answered.</param>
public sealed record LostReply(string Topic, string Field, string CorrelationId, string Number, long ReplySequence, long RequestSequence);
