using System.Text.Json;
using EsbDemo.Core.Config;

namespace EsbDemo.Web.Services;

/// <summary>
/// Loads and serves the app and topic configuration from the <c>config</c> folder.
/// </summary>
public sealed class ConfigService
{
    private readonly IWebHostEnvironment _env;



    /// <summary>
    /// Gets the configured apps; empty until <see cref="LoadAsync"/> completes.
    /// </summary>
    public IReadOnlyList<AppConfig> Apps { get; private set; } = Array.Empty<AppConfig>();



    /// <summary>
    /// Gets the configured topics; empty until <see cref="LoadAsync"/> completes.
    /// </summary>
    public IReadOnlyList<TopicConfig> Topics { get; private set; } = Array.Empty<TopicConfig>();



    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigService"/> class.
    /// </summary>
    /// <param name="env">The host environment whose content root holds the <c>config</c> folder.</param>
    public ConfigService(IWebHostEnvironment env)
    {
        _env = env;
    }



    /// <summary>
    /// Reads <c>config/apps.json</c> and <c>config/topics.json</c> into <see cref="Apps"/> and <see cref="Topics"/>,
    /// then checks that every app and topic has a name, no name is used twice and every auto-response names
    /// both its trigger and its reply.
    /// </summary>
    /// <remarks>
    /// The files may contain comments and trailing commas. <see cref="Apps"/> and <see cref="Topics"/> change
    /// only when both files load and pass the checks.
    /// </remarks>
    /// <param name="cancellationToken">A token that cancels reading the files.</param>
    /// <returns>A task that completes when both files have been read and checked.</returns>
    /// <exception cref="InvalidOperationException">
    /// A file is missing or is not valid JSON, or the configuration fails a check; the message names the file
    /// and the offending entry.
    /// </exception>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        var apps = await ReadAsync<AppConfig>("apps.json", options, cancellationToken).ConfigureAwait(false);
        var topics = await ReadAsync<TopicConfig>("topics.json", options, cancellationToken).ConfigureAwait(false);

        Validate(apps, topics);

        Apps = apps;
        Topics = topics;
    }



    /// <summary>
    /// Finds the configuration of a topic.
    /// </summary>
    /// <param name="topic">The topic name, matched case-sensitively.</param>
    /// <returns>The topic's configuration, or <see langword="null"/> if it is not configured.</returns>
    public TopicConfig? GetTopic(string topic) =>
        Topics.FirstOrDefault(t => string.Equals(t.Topic, topic, StringComparison.Ordinal));



    /// <summary>
    /// Gets the CSS class that colours a topic in the UI.
    /// </summary>
    /// <param name="topic">The topic name.</param>
    /// <returns>
    /// <c>topic-{family}-{shade}</c>, or <c>topic-{family}</c> when the topic has no shade,
    /// or <c>topic-default</c> when the topic is not configured.
    /// </returns>
    public string GetTopicCssClass(string topic)
    {
        var config = GetTopic(topic);
        if (config is null) return "topic-default";
        return string.IsNullOrEmpty(config.ColorShade)
            ? $"topic-{config.ColorFamily}"
            : $"topic-{config.ColorFamily}-{config.ColorShade}";
    }



    /// <summary>
    /// Gets the display label of a topic.
    /// </summary>
    /// <param name="topic">The topic name.</param>
    /// <returns>The configured label, or <paramref name="topic"/> itself when the topic is not configured.</returns>
    public string GetTopicLabel(string topic)
    {
        var config = GetTopic(topic);
        return config?.Label ?? topic;
    }



    private async Task<List<T>> ReadAsync<T>(string fileName, JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_env.ContentRootPath, "config", fileName);

        FileStream stream;
        try
        {
            stream = File.OpenRead(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException($"Config file not found: {path}", ex);
        }

        await using (stream.ConfigureAwait(false))
        {
            try
            {
                return await JsonSerializer.DeserializeAsync<List<T>>(stream, options, cancellationToken).ConfigureAwait(false)
                    ?? new List<T>();
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Config file {path} is not valid JSON: {ex.Message}", ex);
            }
        }
    }



    private static void Validate(List<AppConfig> apps, List<TopicConfig> topics)
    {
        // App names are matched ignoring case everywhere on the bus, so two names that differ only in
        // case are the same app.
        var appNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            if (app is null || string.IsNullOrWhiteSpace(app.Name))
                throw new InvalidOperationException($"config/apps.json: app #{i + 1} has no name.");

            if (!appNames.Add(app.Name))
                throw new InvalidOperationException($"config/apps.json: the app name \"{app.Name}\" is used more than once.");

            if (app.Publishes is null || app.Subscribes is null || app.AutoResponses is null)
                throw new InvalidOperationException($"config/apps.json: app \"{app.Name}\" has a null \"publishes\", \"subscribes\" or \"autoResponses\"; leave it out or use [].");

            // System.Text.Json fills the list with null for a JSON null entry, whatever the element
            // type's annotation says, so the entries are read as nullable.
            if (app.AutoResponses.Cast<AutoResponse?>().Any(response => response is null || string.IsNullOrWhiteSpace(response.On) || string.IsNullOrWhiteSpace(response.Publish)))
                throw new InvalidOperationException($"config/apps.json: app \"{app.Name}\" has an auto-response without both \"on\" and \"publish\".");
        }

        // Topics are looked up case-sensitively (see GetTopic).
        var topicNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < topics.Count; i++)
        {
            var topic = topics[i];
            if (topic is null || string.IsNullOrWhiteSpace(topic.Topic))
                throw new InvalidOperationException($"config/topics.json: topic #{i + 1} has no name.");

            if (!topicNames.Add(topic.Topic))
                throw new InvalidOperationException($"config/topics.json: the topic \"{topic.Topic}\" is configured more than once.");
        }
    }
}
