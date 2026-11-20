using System.Reflection;
using System.Runtime.Loader;

namespace Mio.Core.Plugins;

/// <summary>动态插件加载器，从配置的 DLL 路径扫描并实例化所有通道插件。</summary>
public static class PluginLoader {
	/// <summary>加载指定程序集路径中所有带无参构造函数的 IChannelPlugin 实现。</summary>
	public static IEnumerable<IChannelPlugin> Load(IEnumerable<string> paths) {
		foreach (string path in paths.Select(Path.GetFullPath).Distinct()) {
			Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
			foreach (Type type in assembly.GetExportedTypes()) {
				if (type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters && typeof(IChannelPlugin).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null) {
					yield return (IChannelPlugin)Activator.CreateInstance(type)!;
				}
			}
		}
	}
}
