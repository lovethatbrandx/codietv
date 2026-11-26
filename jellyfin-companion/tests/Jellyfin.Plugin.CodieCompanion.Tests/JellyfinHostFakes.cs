using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// Minimal Jellyfin host doubles so the plugin class can be constructed without a server.
/// The BasePlugin&lt;T&gt; constructor only reads <see cref="IApplicationPaths.PluginsPath"/>
/// and the assembly GuidAttribute; the serializer is never touched until configuration loads.
/// </summary>
internal sealed class FakeApplicationPaths : IApplicationPaths
{
    public string ProgramDataPath => string.Empty;

    public string WebPath => string.Empty;

    public string ProgramSystemPath => string.Empty;

    public string DataPath => string.Empty;

    public string ImageCachePath => string.Empty;

    /// <summary>
    /// A real, PER-INSTANCE temp folder: BasePlugin&lt;T&gt;.Configuration computes its file
    /// path at first read and refuses an empty root, and a unique path keeps parallel test
    /// classes from sharing one configuration file.
    /// </summary>
    public string PluginsPath { get; init; } = Path.Combine(Path.GetTempPath(), "codie-companion-tests", Guid.NewGuid().ToString("N"), "plugins");

    public string PluginConfigurationsPath { get; init; } = Path.Combine(Path.GetTempPath(), "codie-companion-tests", Guid.NewGuid().ToString("N"), "config");

    public string LogDirectoryPath => string.Empty;

    public string ConfigurationDirectoryPath => string.Empty;

    public string SystemConfigurationFilePath => string.Empty;

    public string CachePath => string.Empty;

    public string TempDirectory => string.Empty;

    public string VirtualDataPath => string.Empty;
}

/// <summary>
/// Serializer double: persists in memory (plus a marker file so BasePlugin's file-exists
/// check round-trips), and fails loudly if anything asks for a format it does not model.
/// </summary>
internal sealed class FakeXmlSerializer : IXmlSerializer
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Stored = new(StringComparer.Ordinal);

    public object DeserializeFromStream(Type type, Stream stream)
        => throw new NotSupportedException("The test host models file persistence only.");

    public void SerializeToStream(object obj, Stream stream)
        => throw new NotSupportedException("The test host models file persistence only.");

    public void SerializeToFile(object obj, string file)
    {
        Stored[file] = obj;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "fake-xml");
    }

    public object DeserializeFromFile(Type type, string file)
        => Stored.TryGetValue(file, out object? obj)
            ? obj
            : throw new NotSupportedException($"no stored configuration for {file}");

    public object DeserializeFromBytes(Type type, byte[] buffer)
        => throw new NotSupportedException("The test host models file persistence only.");
}
