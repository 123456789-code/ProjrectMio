using System.Reflection;
using System.Runtime.Loader;

namespace Mio.Core.Plugins;

public static class PluginLoader {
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
