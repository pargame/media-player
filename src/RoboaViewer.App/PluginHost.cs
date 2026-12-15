using System.IO;
using RoboaViewer.Core;

namespace RoboaViewer.App;

/// <summary>
/// plugins\&lt;이름&gt;\&lt;이름&gt;.dll 규칙으로 놓인 플러그인을 불러온다.
/// 폴더를 넣으면 붙고, 빼면 빠진다.
/// </summary>
public sealed class PluginHost : IDisposable
{
    private readonly List<IPlugin> _plugins = [];
    private readonly List<string> _failures = [];

    public IReadOnlyList<IPlugin> Plugins => _plugins;
    public IReadOnlyList<string> Failures => _failures;
    public IEnumerable<IVideoBackend> VideoBackends => _plugins.OfType<IVideoBackend>();
    public IEnumerable<IImageDecoder> ImageDecoders => _plugins.OfType<IImageDecoder>();
    public IEnumerable<IDocumentRenderer> DocumentRenderers => _plugins.OfType<IDocumentRenderer>();
    public IEnumerable<IVideoEncoder> VideoEncoders => _plugins.OfType<IVideoEncoder>();
    public IEnumerable<ITableFormat> TableFormats => _plugins.OfType<ITableFormat>();

    public static PluginHost Load(string pluginsDirectory)
    {
        var host = new PluginHost();
        if (!Directory.Exists(pluginsDirectory)) return host;

        foreach (var dir in Directory.EnumerateDirectories(pluginsDirectory))
        {
            var folder = Path.GetFileName(dir);
            var main = Path.Combine(dir, folder + ".dll");
            if (!File.Exists(main))
            {
                host._failures.Add($"{folder}: {folder}.dll이 없어요");
                continue;
            }
            try
            {
                var assembly = new PluginLoadContext(main).LoadFromAssemblyPath(main);
                var types = assembly.GetExportedTypes().Where(t =>
                    typeof(IPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false } &&
                    t.GetConstructor(Type.EmptyTypes) is not null);
                foreach (var type in types) host._plugins.Add((IPlugin)Activator.CreateInstance(type)!);
            }
            catch (Exception ex)
            {
                host._failures.Add($"{folder}: {ex.Message}");
            }
        }
        return host;
    }

    public IVideoBackend? FindVideo(string extension) => VideoBackends.FirstOrDefault(p => Handles(p, extension));

    public IImageDecoder? FindImage(string extension) => ImageDecoders.FirstOrDefault(p => Handles(p, extension));

    public IDocumentRenderer? FindDocument(string extension) => DocumentRenderers.FirstOrDefault(p => Handles(p, extension));

    public ITableFormat? FindTable(string extension) => TableFormats.FirstOrDefault(p => Handles(p, extension));

    public IVideoEncoder? FindEncoder(string extension) => VideoEncoders.FirstOrDefault(p => Handles(p, extension));

    private static bool Handles(IPlugin plugin, string extension) =>
        plugin.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var plugin in _plugins.OfType<IDisposable>()) plugin.Dispose();
    }
}
