using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Core.Config;
using Jellyfin.Plugin.CodieCompanion.Config;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CodieCompanion.Adapters
{
    /// <summary>Capture's <see cref="ICaptureLogger"/> over Jellyfin's ILogger (STRUCTURE §3 accepted seam).</summary>
    public sealed class JellyfinCaptureLogger : ICaptureLogger
    {
        private readonly ILogger _log;

        public JellyfinCaptureLogger(ILogger log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public void Warn(string message) => _log.LogWarning("{Message}", message);
    }

    /// <summary>
    /// Capture's <see cref="IPathSubstitutor"/> over Jellyfin's configured path
    /// substitutions (Q8 / PLATFORM-NOTES §6): external subtitle paths are stored raw and
    /// substituted here at read time, longest match first.
    /// </summary>
    public sealed class JellyfinPathSubstitutor : IPathSubstitutor
    {
        private readonly IServerConfigurationManager _serverConfig;

        public JellyfinPathSubstitutor(IServerConfigurationManager serverConfig)
        {
            _serverConfig = serverConfig ?? throw new ArgumentNullException(nameof(serverConfig));
        }

        public string Substitute(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            MediaBrowser.Model.Configuration.PathSubstitution[] substitutions =
                _serverConfig.Configuration.PathSubstitutions ?? Array.Empty<MediaBrowser.Model.Configuration.PathSubstitution>();
            MediaBrowser.Model.Configuration.PathSubstitution? best = null;
            foreach (MediaBrowser.Model.Configuration.PathSubstitution substitution in substitutions)
            {
                if (string.IsNullOrEmpty(substitution.From) || !path.StartsWith(substitution.From, StringComparison.Ordinal))
                {
                    continue;
                }

                if (best is null || substitution.From.Length > best.From.Length)
                {
                    best = substitution;
                }
            }

            return best is null
                ? path
                : string.Concat(best.To, path.AsSpan(best.From.Length));
        }
    }

    /// <summary>
    /// <see cref="IFfmpegLocator"/> with the Jellyfin wiring Capture can't see
    /// (STRUCTURE §3.2 priority order): plugin <c>FFmpegPathOverride</c> → Jellyfin's own
    /// encoding config (<c>EncoderAppPath</c> / <c>EncoderAppPathDisplay</c>, PLATFORM-NOTES
    /// §6) → Capture's well-known locations + PATH. The override is re-read per resolve
    /// (WAVE3-SPEC §2f: a config change lands without a restart).
    /// </summary>
    public sealed class ConfigFfmpegLocator : IFfmpegLocator
    {
        private readonly IConfigSource _config;
        private readonly IConfigurationManager _encodingConfig;

        public ConfigFfmpegLocator(IConfigSource config, IConfigurationManager encodingConfig)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _encodingConfig = encodingConfig ?? throw new ArgumentNullException(nameof(encodingConfig));
        }

        public string? Resolve()
        {
            string configured = _config.Current.FFmpegPathOverride;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured;
            }

            string? jellyfinPath = null;
            try
            {
                EncodingOptions encoding = _encodingConfig.GetConfiguration<EncodingOptions>("encoding");
                jellyfinPath = !string.IsNullOrWhiteSpace(encoding.EncoderAppPath)
                    ? encoding.EncoderAppPath
                    : encoding.EncoderAppPathDisplay;
            }
            catch (Exception)
            {
                // Encoding config missing/unreadable — fall through to Capture's own probe.
            }

            return new FfmpegLocator(explicitOverride: null, jellyfinEncoderPath: jellyfinPath).Resolve();
        }
    }
}
