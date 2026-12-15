using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using RoboaViewer.Core;

namespace RoboaViewer.App;

/// <summary>
/// 플러그인마다 따로 만드는 로드 컨텍스트. 플러그인이 가져온 의존 DLL끼리 서로 부딪히지 않게 하고,
/// Core만은 앱과 같은 것을 써야 인터페이스 타입이 맞으므로 기본 컨텍스트에 맡긴다.
/// </summary>
internal sealed class PluginLoadContext(string mainAssemblyPath)
    : AssemblyLoadContext(Path.GetFileNameWithoutExtension(mainAssemblyPath))
{
    private static readonly string SharedAssembly = typeof(IPlugin).Assembly.GetName().Name!;

    private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);
    private readonly string _directory = Path.GetDirectoryName(mainAssemblyPath)!;

    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == SharedAssembly) return null;
        var path = _resolver.ResolveAssemblyToPath(name);
        return path is not null && File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string name)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(name)
                   ?? new[] { name, name + ".dll" }.Select(n => Path.Combine(_directory, n)).FirstOrDefault(File.Exists);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}
