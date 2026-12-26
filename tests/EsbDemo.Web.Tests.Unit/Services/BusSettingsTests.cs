using System.Text.Json.Nodes;
using EsbDemo.Transport;
using EsbDemo.Transport.Kafka;
using EsbDemo.Transport.Mock;
using EsbDemo.Transport.RabbitMQ;
using EsbDemo.Web.Services;
using Microsoft.Extensions.Configuration;

namespace EsbDemo.Web.Tests.Unit.Services;

public sealed class BusSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "esb-bus-" + Guid.NewGuid().ToString("N"));



    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }



    private static IConfiguration Configuration(params (string Key, string? Value)[] pairs) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)))
            .Build();



    [Fact]
    public async Task Saving_a_provider_writes_it_where_the_app_reads_it_and_keeps_the_other_settings()
    {
        var path = Path.Combine(_folder, "nested", "bus-settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """{ "Bus": { "Kafka": { "BootstrapServers": "broker:9092" } }, "Other": 1 }""");
        var sut = new BusSettingsStore(path);

        await sut.SaveAsync("Kafka");

        var read = new ConfigurationBuilder().AddJsonFile(path).Build();
        Assert.Equal(("Kafka", "broker:9092", "1"), (read["Bus:Provider"], read["Bus:Kafka:BootstrapServers"], read["Other"]));
        Assert.Equal("Kafka", sut.SavedProvider);
    }



    [Fact]
    public async Task Saving_creates_the_folder_and_replaces_a_file_that_is_not_a_settings_object()
    {
        var path = Path.Combine(_folder, "a", "bus-settings.json");
        var sut = new BusSettingsStore(path, savedProvider: "Mock");
        Assert.Equal("Mock", sut.SavedProvider);

        await sut.SaveAsync("RabbitMQ");
        await File.WriteAllTextAsync(path, "not json");
        await sut.SaveAsync("Kafka");
        await File.WriteAllTextAsync(path, """{ "Bus": "flat" }""");
        await sut.SaveAsync("Mock");
        await File.WriteAllTextAsync(path, "[1]");
        await sut.SaveAsync("Kafka");

        var saved = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        Assert.Equal("Kafka", (string?)saved["Bus"]!["Provider"]);
    }



    [Fact]
    public void The_settings_file_is_in_the_users_app_data_folder_unless_a_path_is_configured()
    {
        var configured = Path.Combine(_folder, "custom.json");

        Assert.Equal(configured, BusSettingsStore.ResolvePath(Configuration((BusSettingsStore.PathKey, configured))));
        Assert.Equal
        (
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "EsbDemo", "bus-settings.json"),
            BusSettingsStore.ResolvePath(Configuration((BusSettingsStore.PathKey, " ")))
        );
    }



    [Fact]
    public async Task Invalid_arguments_are_rejected()
    {
        var sut = new BusSettingsStore(Path.Combine(_folder, "x.json"));

        Assert.Throws<ArgumentException>(() => new BusSettingsStore(string.Empty));
        Assert.Throws<ArgumentNullException>(() => BusSettingsStore.ResolvePath(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.SaveAsync(string.Empty));
        Assert.Throws<ArgumentNullException>(() => BusProviders.Create(null!, new ServiceCollection().BuildServiceProvider()));
        Assert.Throws<ArgumentNullException>(() => BusProviders.Create(Configuration(), null!));
    }



    [Theory]
    [InlineData(null, typeof(MockMessageTransport), "Mock")]
    [InlineData("mock", typeof(MockMessageTransport), "Mock")]
    [InlineData("Carrier Pigeon", typeof(UnavailableMessageTransport), "Carrier Pigeon")]
    public async Task The_provider_setting_picks_the_transport(string? provider, Type expected, string name)
    {
        await using var transport = BusProviders.Create(Configuration(("Provider", provider)), new ServiceCollection().BuildServiceProvider());

        Assert.IsType(expected, transport);
        Assert.Equal(name, transport.Name);
    }



    [Fact]
    public async Task Kafka_is_created_with_the_settings_of_the_Kafka_section_and_not_started()
    {
        var bus = Configuration
        (
            ("Provider", "kafka"),
            ("Kafka:BootstrapServers", "broker-1:9092,broker-2:9092"),
            ("Kafka:TopicPrefix", "demo."),
            ("Kafka:Retention", "02:00:00"),
            ("Kafka:Settings:security.protocol", "SASL_SSL")
        );

        await using var transport = BusProviders.Create(bus, new ServiceCollection().AddLogging().BuildServiceProvider());

        var kafka = Assert.IsType<KafkaMessageTransport>(transport);
        Assert.Equal("Kafka", kafka.Name);
        Assert.Equal
        (
            ("broker-1:9092,broker-2:9092", "demo.", "esbdemo.", TimeSpan.FromHours(2), "SASL_SSL"),
            (kafka.Options.BootstrapServers, kafka.Options.TopicPrefix, kafka.Options.ConsumerGroupPrefix, kafka.Options.Retention, kafka.Options.Settings["security.protocol"])
        );
    }



    [Fact]
    public async Task RabbitMQ_is_created_with_the_settings_of_the_RabbitMQ_section_and_not_started()
    {
        var bus = Configuration
        (
            ("Provider", "rabbitmq"),
            ("RabbitMQ:Host", "broker-1"),
            ("RabbitMQ:Port", "5551"),
            ("RabbitMQ:VirtualHost", "demo"),
            ("RabbitMQ:UserName", "esb"),
            ("RabbitMQ:UseTls", "true"),
            ("RabbitMQ:Retention", "02:00:00")
        );

        await using var transport = BusProviders.Create(bus, new ServiceCollection().AddLogging().BuildServiceProvider());

        var rabbit = Assert.IsType<RabbitMQMessageTransport>(transport);
        Assert.Equal("RabbitMQ", rabbit.Name);
        Assert.Equal
        (
            ("broker-1", 5551, "demo", "esb", true, "esbdemo.", TimeSpan.FromHours(2)),
            (rabbit.Options.Host, rabbit.Options.Port, rabbit.Options.VirtualHost, rabbit.Options.UserName, rabbit.Options.UseTls, rabbit.Options.StreamPrefix, rabbit.Options.Retention)
        );
    }



    [Fact]
    public async Task An_unavailable_provider_fails_to_start_and_to_publish_and_does_nothing_else()
    {
        await using var sut = new UnavailableMessageTransport("RabbitMQ", "not built yet");
        EventHandler<MessageReceivedEventArgs> handler = (_, _) => { };
        sut.MessageReceived += handler;
        sut.MessageReceived -= handler;

        var start = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.StartAsync([], CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PublishAsync(new MessageEnvelope { Sequence = 1, Topic = "t", SourceApp = "a", Fields = new Dictionary<string, string>() }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ReplayAsync("CRM", 1, CancellationToken.None));
        await sut.PauseAsync("CRM", CancellationToken.None);
        await sut.ResumeAsync("CRM", CancellationToken.None);
        await sut.StopAsync(CancellationToken.None);

        Assert.Equal("not built yet", start.Message);
        Assert.Equal(0, await sut.GetBacklogAsync("CRM", CancellationToken.None));
    }



    [Fact]
    public void Each_provider_has_a_label_and_an_unknown_one_shows_its_name()
    {
        Assert.Equal(new[] { "Mock", "Kafka", "RabbitMQ" }, BusProviders.All.Select(p => p.Name));
        Assert.Equal("Apache Kafka", BusProviders.LabelOf("kafka"));
        Assert.Equal("Carrier Pigeon", BusProviders.LabelOf("Carrier Pigeon"));
    }



    [Fact]
    public async Task Loading_adds_the_saved_choice_to_the_configuration_and_reports_it()
    {
        var path = Path.Combine(_folder, "bus-settings.json");
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(path, """{ "Bus": { "Provider": "Kafka" } }""");
        var configuration = new ConfigurationManager();
        configuration[BusSettingsStore.PathKey] = path;
        configuration["Bus:Provider"] = "Mock";
        using var warnings = new StringWriter();

        var sut = await BusSettingsStore.LoadAsync(configuration, warnings);

        Assert.Equal(("Kafka", "Kafka", path), (configuration["Bus:Provider"], sut.SavedProvider, sut.Path));
        Assert.Empty(warnings.ToString());
    }



    [Fact]
    public async Task Loading_without_a_file_or_with_a_file_that_names_no_provider_saves_nothing()
    {
        var missing = new ConfigurationManager();
        missing[BusSettingsStore.PathKey] = Path.Combine(_folder, "missing.json");
        var path = Path.Combine(_folder, "other.json");
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(path, """{ "Bus": { "Provider": 7 } }""");
        var other = new ConfigurationManager();
        other[BusSettingsStore.PathKey] = path;

        var none = await BusSettingsStore.LoadAsync(missing, TextWriter.Null);
        var notAName = await BusSettingsStore.LoadAsync(other, TextWriter.Null);

        Assert.Equal((null, null), (none.SavedProvider, notAName.SavedProvider));
        Assert.Equal("7", other["Bus:Provider"]);
    }



    [Fact]
    public async Task Loading_a_damaged_file_leaves_it_out_with_a_warning()
    {
        var path = Path.Combine(_folder, "bus-settings.json");
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(path, "{ not json");
        var configuration = new ConfigurationManager();
        configuration[BusSettingsStore.PathKey] = path;
        using var warnings = new StringWriter();

        var sut = await BusSettingsStore.LoadAsync(configuration, warnings);

        Assert.Null(sut.SavedProvider);
        Assert.Null(configuration["Bus:Provider"]);
        Assert.StartsWith($"Ignoring {path}: it is not a JSON object.", warnings.ToString(), StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentNullException>(() => BusSettingsStore.LoadAsync(null!, warnings));
        await Assert.ThrowsAsync<ArgumentNullException>(() => BusSettingsStore.LoadAsync(configuration, null!));
    }
}
