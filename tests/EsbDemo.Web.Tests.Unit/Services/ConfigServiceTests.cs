using EsbDemo.Web.Services;

namespace EsbDemo.Web.Tests.Unit.Services;

public sealed class ConfigServiceTests
{
    private const string Topics = """
        [
          { "topic": "shaded",   "label": "Shaded Topic", "colorFamily": "blue", "colorShade": "dark" },
          { "topic": "unshaded", "label": "Plain Topic",  "colorFamily": "red",  "colorShade": "" }
        ]
        """;



    [Fact]
    public void Apps_and_Topics_when_not_loaded_are_empty()
    {
        var sut = new ConfigService(new FakeWebHostEnvironment(AppContext.BaseDirectory));

        Assert.Empty(sut.Apps);
        Assert.Empty(sut.Topics);
    }



    [Fact]
    public async Task LoadAsync_when_reading_the_shipped_config_loads_every_app_and_topic()
    {
        var sut = await ShippedConfig.LoadAsync();

        Assert.Equal
        (
            new[] { "CRM", "ERP", "eCommerce", "WMS", "Customer Portal", "Data Warehouse" },
            sut.Apps.Select(a => a.Name)
        );
        Assert.Contains(sut.Topics, t => string.Equals(t.Topic, "account.created", StringComparison.Ordinal) && string.Equals(t.Label, "Customer Created", StringComparison.Ordinal));
    }



    [Fact]
    public async Task LoadAsync_when_the_files_hold_json_null_loads_empty_lists()
    {
        var sut = await TestConfig.LoadAsync("null", "null");

        Assert.Empty(sut.Apps);
        Assert.Empty(sut.Topics);
    }



    [Fact]
    public async Task GetTopic_when_topic_is_configured_returns_it()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("Shaded Topic", sut.GetTopic("shaded")?.Label);
    }



    [Fact]
    public async Task GetTopic_when_topic_differs_only_by_case_returns_null()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Null(sut.GetTopic("SHADED"));
    }



    [Fact]
    public async Task GetTopicCssClass_when_topic_has_a_shade_returns_family_and_shade()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("topic-blue-dark", sut.GetTopicCssClass("shaded"));
    }



    [Fact]
    public async Task GetTopicCssClass_when_topic_has_no_shade_returns_family_only()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("topic-red", sut.GetTopicCssClass("unshaded"));
    }



    [Fact]
    public async Task GetTopicCssClass_when_topic_is_unknown_returns_the_default_class()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("topic-default", sut.GetTopicCssClass("unknown"));
    }



    [Fact]
    public async Task GetTopicLabel_when_topic_is_configured_returns_its_label()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("Plain Topic", sut.GetTopicLabel("unshaded"));
    }



    [Fact]
    public async Task GetTopicLabel_when_topic_is_unknown_returns_the_topic_name()
    {
        var sut = await TestConfig.LoadAsync("[]", Topics);

        Assert.Equal("unknown.topic", sut.GetTopicLabel("unknown.topic"));
    }



    [Fact]
    public async Task LoadAsync_accepts_comments_and_trailing_commas_in_the_config_files()
    {
        var sut = await TestConfig.LoadAsync
        (
            """
            [
              // The only app.
              { "name": "Solo", "autoResponses": [ { "on": "ping", "publish": "pong" }, ], },
            ]
            """,
            """
            [
              /* The only topic. */
              { "topic": "ping", "label": "Ping", },
            ]
            """
        );

        Assert.Equal("Solo", Assert.Single(sut.Apps).Name);
        Assert.Equal("Ping", Assert.Single(sut.Topics).Label);
    }



    [Theory]
    [InlineData("""[ { "name": "" } ]""", "[]", "config/apps.json: app #1 has no name.")]
    [InlineData("""[ { "name": "A" }, null ]""", "[]", "config/apps.json: app #2 has no name.")]
    [InlineData("""[ { "name": "CRM" }, { "name": "crm" } ]""", "[]", "config/apps.json: the app name \"crm\" is used more than once.")]
    [InlineData("""[ { "name": "A", "subscribes": null } ]""", "[]", "config/apps.json: app \"A\" has a null \"publishes\", \"subscribes\" or \"autoResponses\"; leave it out or use [].")]
    [InlineData("""[ { "name": "A", "autoResponses": [ { "on": "ping" } ] } ]""", "[]", "config/apps.json: app \"A\" has an auto-response without both \"on\" and \"publish\".")]
    [InlineData("""[ { "name": "A", "autoResponses": [ null ] } ]""", "[]", "config/apps.json: app \"A\" has an auto-response without both \"on\" and \"publish\".")]
    [InlineData("[]", """[ { "topic": " " } ]""", "config/topics.json: topic #1 has no name.")]
    [InlineData("[]", """[ { "topic": "ping" }, { "topic": "ping" } ]""", "config/topics.json: the topic \"ping\" is configured more than once.")]
    public async Task LoadAsync_rejects_a_config_that_fails_a_check_and_names_the_entry(string appsJson, string topicsJson, string expectedMessage)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => TestConfig.LoadAsync(appsJson, topicsJson));

        Assert.Equal(expectedMessage, ex.Message);
    }



    [Fact]
    public async Task LoadAsync_rejects_a_config_file_that_is_not_json_and_names_the_file()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => TestConfig.LoadAsync("[ { \"name\": ", "[]"));

        Assert.Matches("^Config file .*apps\\.json is not valid JSON: ", ex.Message);
        Assert.IsAssignableFrom<System.Text.Json.JsonException>(ex.InnerException);
    }



    [Fact]
    public async Task LoadAsync_when_the_config_folder_is_missing_says_which_file_was_not_found()
    {
        var root = Path.Combine(Path.GetTempPath(), "esb-tests-" + Guid.NewGuid().ToString("N"));
        var sut = new ConfigService(new FakeWebHostEnvironment(root));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.LoadAsync());

        Assert.Equal("Config file not found: " + Path.Combine(root, "config", "apps.json"), ex.Message);
        Assert.IsType<DirectoryNotFoundException>(ex.InnerException);
    }



    [Fact]
    public async Task LoadAsync_when_topics_json_is_missing_says_so_and_keeps_the_previous_config()
    {
        var root = Path.Combine(Path.GetTempPath(), "esb-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "config", "apps.json"), """[ { "name": "Solo" } ]""");
            var sut = new ConfigService(new FakeWebHostEnvironment(root));

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.LoadAsync());

            Assert.Equal("Config file not found: " + Path.Combine(root, "config", "topics.json"), ex.Message);
            Assert.IsType<FileNotFoundException>(ex.InnerException);
            Assert.Empty(sut.Apps);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
