using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// JellyPoster: einheitliche Poster-Sets von ThePosterDB für die ganze Bibliothek – Übersicht, Vorschau, Anwenden, Staffel-Automatik.
/// </summary>
public class JellyPosterPlugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Die feste ID des Plugins.
    /// </summary>
    public static readonly Guid PluginId = Guid.Parse("0fb34f9e-eb29-406f-8324-92274329468a");

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="JellyPosterPlugin"/> Klasse.
    /// </summary>
    /// <param name="applicationPaths">Die Pfade des Servers.</param>
    /// <param name="xmlSerializer">Der XML-Serialisierer für die Einstellungen.</param>
    public JellyPosterPlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Holt die laufende Instanz des Plugins.
    /// </summary>
    public static JellyPosterPlugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "JellyPoster";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description => "Consistent poster sets from ThePosterDB for shows, seasons, movies and collections – with preview, completeness check and automatic season posters.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "JellyPoster",
            DisplayName = "JellyPoster",
            EmbeddedResourcePath = GetType().Namespace + ".Web.jellyposter.html",
            EnableInMainMenu = true,
            MenuIcon = "photo_library",
        };
    }
}
