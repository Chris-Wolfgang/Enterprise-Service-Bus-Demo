using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsbDemo.Web.Services;

/// <summary>
/// Saves the bus provider the user picks to <c>bus-settings.json</c>, which the app reads as a
/// configuration source at startup. The provider is fixed for the life of the process, so a new
/// choice takes effect at the next start.
/// </summary>
public sealed class BusSettingsStore
{
    /// <summary>The configuration key that overrides where the file is kept.</summary>
    public const string PathKey = "Bus:SettingsPath";



    /// <summary>
    /// Initializes a new instance of the <see cref="BusSettingsStore"/> class.
    /// </summary>
    /// <param name="path">The full path of <c>bus-settings.json</c>.</param>
    /// <param name="savedProvider">The provider the file named when the app started, or <see langword="null"/> if none.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public BusSettingsStore(string path, string? savedProvider = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Path = path;
        SavedProvider = savedProvider;
    }



    /// <summary>
    /// Gets the full path of <c>bus-settings.json</c>.
    /// </summary>
    public string Path { get; }



    /// <summary>
    /// Gets the provider most recently saved, or <see langword="null"/> if none has been.
    /// </summary>
    public string? SavedProvider { get; private set; }



    /// <summary>
    /// Returns where <c>bus-settings.json</c> is kept: the <see cref="PathKey"/> setting if it is set,
    /// otherwise <c>EsbDemo\bus-settings.json</c> in the user's application-data folder.
    /// </summary>
    /// <param name="configuration">The app's configuration.</param>
    /// <returns>The full path of the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> is <see langword="null"/>.</exception>
    public static string ResolvePath(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration[PathKey];
        if (!string.IsNullOrWhiteSpace(configured))
            return System.IO.Path.GetFullPath(configured);

        return System.IO.Path.Combine
        (
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "EsbDemo",
            "bus-settings.json"
        );
    }



    /// <summary>
    /// Adds <c>bus-settings.json</c> to <paramref name="configuration"/>, after every other source so
    /// the user's choice wins, and returns a store for it.
    /// </summary>
    /// <remarks>
    /// A file that is not a JSON object is left out, with a warning on <paramref name="warnings"/>,
    /// so a damaged file cannot stop the app from starting.
    /// </remarks>
    /// <param name="configuration">The app's configuration, which gains the file as a source.</param>
    /// <param name="warnings">Receives a line when the file is left out.</param>
    /// <param name="cancellationToken">A token that cancels reading the file.</param>
    /// <returns>The store, with <see cref="SavedProvider"/> read from the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> or <paramref name="warnings"/> is <see langword="null"/>.</exception>
    public static async Task<BusSettingsStore> LoadAsync(
        ConfigurationManager configuration,
        TextWriter warnings,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(warnings);

        var path = ResolvePath(configuration);
        if (!File.Exists(path))
        {
            configuration.AddJsonFile(path, optional: true, reloadOnChange: false);
            return new BusSettingsStore(path);
        }

        var store = new BusSettingsStore(path);
        var root = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            await warnings.WriteLineAsync($"Ignoring {path}: it is not a JSON object. The bus provider comes from the other settings.").ConfigureAwait(false);
            return store;
        }

        configuration.AddJsonFile(path, optional: true, reloadOnChange: false);
        store.SavedProvider = root["Bus"] is JsonObject bus && bus["Provider"] is JsonValue value && value.TryGetValue(out string? saved)
            ? saved
            : null;
        return store;
    }



    /// <summary>
    /// Saves <paramref name="provider"/> as <c>Bus:Provider</c>, keeping any other settings in the file.
    /// </summary>
    /// <param name="provider">The provider to use from the next start.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    /// <returns>A task that completes once the file is written.</returns>
    /// <exception cref="ArgumentException"><paramref name="provider"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public async Task SaveAsync(string provider, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);

        var root = await ReadAsync(cancellationToken).ConfigureAwait(false) ?? new JsonObject();
        if (root["Bus"] is not JsonObject bus)
        {
            bus = new JsonObject();
            root["Bus"] = bus;
        }

        bus["Provider"] = provider;

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var stream = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, root, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        SavedProvider = provider;
    }



    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };



    // The file as it is: an empty object when it is missing, null when it is not a JSON object.
    private async Task<JsonObject?> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(Path))
            return new JsonObject();

        var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            try
            {
                return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
