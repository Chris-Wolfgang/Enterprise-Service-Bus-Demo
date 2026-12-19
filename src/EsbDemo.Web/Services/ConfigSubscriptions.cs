using System.Collections;
using EsbDemo.Core.Config;
using EsbDemo.Transport;

namespace EsbDemo.Web.Services;

/// <summary>
/// The topics each configured app subscribes to, read from <see cref="ConfigService.Apps"/> each
/// time it is enumerated, so it follows a configuration loaded after it was created.
/// </summary>
internal sealed class ConfigSubscriptions : IReadOnlyCollection<TransportSubscription>
{
    private readonly ConfigService _config;



    public ConfigSubscriptions(ConfigService config)
    {
        _config = config;
    }



    public int Count => Subscribers().Count();



    public IEnumerator<TransportSubscription> GetEnumerator() =>
        Subscribers()
            .Select(app => new TransportSubscription(app.Name, app.Subscribes))
            .GetEnumerator();



    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();



    private IEnumerable<AppConfig> Subscribers() =>
        _config.Apps.Where(app => app.Subscribes.Count > 0);
}
