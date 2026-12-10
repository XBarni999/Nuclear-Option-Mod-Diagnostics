using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace ModDiagnostics
{
    internal sealed class Ownership
    {
        private readonly Dictionary<Assembly, HashSet<string>> assemblies = new Dictionary<Assembly, HashSet<string>>();
        private readonly Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> loggers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> patches = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> modules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> types = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Regex Wrapper = new Regex(@"DMD<(?<type>.*?)::(?<method>[^<>]+)>", RegexOptions.CultureInvariant);

        internal Ownership(IEnumerable<MethodBase> patchedMethods)
        {
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                if (info.Instance == null) continue;
                string name = info.Metadata.Name + " " + info.Metadata.Version;
                Assembly assembly = info.Instance.GetType().Assembly;
                ids[info.Metadata.GUID] = name;
                if (!assemblies.TryGetValue(assembly, out var owners))
                    assemblies[assembly] = owners = new HashSet<string>();
                owners.Add(name);
                AddLogger(info.Metadata.Name, name);
                AddLogger(info.Metadata.GUID, name);
            }
            foreach (var item in assemblies)
                modules[item.Key.ManifestModule.ModuleVersionId.ToString("N")] = Unique(item.Value);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || assemblies.ContainsKey(assembly)) continue;
                string id = assembly.ManifestModule.ModuleVersionId.ToString("N");
                string name = assembly.GetName().Name;
                if (!modules.ContainsKey(id) && !name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase)
                    && name != "Assembly-CSharp" && !name.StartsWith("System", StringComparison.Ordinal)
                    && name != "mscorlib" && name != "netstandard" && !name.StartsWith("Mirage", StringComparison.Ordinal))
                    modules[id] = name + " (assembly)";
            }
            foreach (var method in patchedMethods)
            {
                if (method.DeclaringType == null) continue;
                var info = Harmony.GetPatchInfo(method);
                if (info == null) continue;
                foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                {
                    if (!ids.TryGetValue(patch.owner, out string name))
                    {
                        Assembly assembly = patch.PatchMethod?.DeclaringType?.Assembly;
                        if (assembly != null && assemblies.TryGetValue(assembly, out var owners))
                            name = Unique(owners);
                    }
                    // An unidentified patch owner ID still helps distinguish active Harmony patches.
                    AddPatch(method.DeclaringType.FullName + "." + method.Name, name ?? patch.owner + " (Harmony ID)");
                }
            }
        }

        internal string Logger(string source)
        {
            if (loggers.TryGetValue(source, out var owners)) return Unique(owners);
            return null;
        }

        internal string Frame(string method, string module)
        {
            if (module.Length > 0 && modules.TryGetValue(module, out string name) && name != null) return name;
            int separator = method.LastIndexOf(':');
            if (separator < 0) separator = method.LastIndexOf('.');
            if (separator <= 0) return null;
            string type = method.Substring(0, separator);
            if (types.TryGetValue(type, out name)) return name;

            var matches = new HashSet<string>();
            foreach (var item in assemblies)
            {
                // Generic instantiations in Mono text need not match a metadata type name.
                if (type.IndexOf('[') >= 0) break;
                if (item.Key.GetType(type, false, false) != null) matches.UnionWith(item.Value);
            }
            return types[type] = Unique(matches);
        }

        internal IEnumerable<string> Patches(string method)
        {
            var wrapper = Wrapper.Match(method);
            string key = wrapper.Success ? wrapper.Groups["type"].Value + "." + wrapper.Groups["method"].Value
                : method.Replace(':', '.');
            if (patches.TryGetValue(key, out var owners)) return owners;
            return Array.Empty<string>();
        }

        private void AddLogger(string key, string name)
        {
            if (!loggers.TryGetValue(key, out var names)) loggers[key] = names = new HashSet<string>();
            names.Add(name);
        }

        private void AddPatch(string key, string name)
        {
            if (!patches.TryGetValue(key, out var names)) patches[key] = names = new HashSet<string>();
            names.Add(name);
        }

        private static string Unique(HashSet<string> owners) => owners.Count == 1 ? owners.First() : null;
    }
}
