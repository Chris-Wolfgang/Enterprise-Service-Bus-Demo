namespace EsbDemo.Transport;

/// <summary>
/// The topics one app consumes.
/// </summary>
/// <param name="App">The app name, matched case-insensitively.</param>
/// <param name="Topics">The topics the app subscribes to, matched case-sensitively.</param>
public sealed record TransportSubscription(string App, IReadOnlyList<string> Topics);
