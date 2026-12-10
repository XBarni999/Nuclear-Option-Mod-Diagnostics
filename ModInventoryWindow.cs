using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;

namespace ModDiagnostics
{
    public sealed partial class DiagnosticsPlugin
    {
        private string modSearch = "";
        private Vector2 modScroll;
        private PluginInfo inventorySelection;

        private void DrawMods(float width, float height)
        {
            GUI.Label(new Rect(14, 81, 105, 23), "Find a plugin");
            modSearch = GUI.TextField(new Rect(120, 81, width - 134, 23), modSearch, 120);
            var plugins = Chainloader.PluginInfos.Values.Where(info => info.Instance != null)
                .Where(info => Contains(info.Metadata.Name, modSearch) || Contains(info.Metadata.GUID, modSearch))
                .OrderBy(info => info.Metadata.Name).ToArray();

            const float listWidth = 360f;
            modScroll = GUI.BeginScrollView(new Rect(14, 120, listWidth, height - 151), modScroll,
                new Rect(0, 0, listWidth - 23, 27 * plugins.Length));
            for (int index = 0; index < plugins.Length; index++)
            {
                var plugin = plugins[index];
                string label = (plugin == inventorySelection ? "> " : "") + plugin.Metadata.Name + " " + plugin.Metadata.Version;
                if (GUI.Button(new Rect(0, index * 27, listWidth - 23, 25), Clip(label, 52))) inventorySelection = plugin;
            }
            GUI.EndScrollView();

            float left = 393f;
            float area = width - left - 16;
            if (inventorySelection == null)
            {
                GUI.Label(new Rect(left, 122, area, 55), "Select an active BepInEx plugin to see its version, assembly, dependencies and file path.", wrap);
                return;
            }
            var item = inventorySelection;
            string dependencies = string.Join("\n", item.Dependencies.Select(dependency =>
                dependency.DependencyGUID + (dependency.MinimumVersion == null ? "" : " ≥ " + dependency.MinimumVersion)));
            string detail = $"{item.Metadata.Name} {item.Metadata.Version}\n\nPlugin ID: {item.Metadata.GUID}\n"
                + $"Assembly: {item.Instance.GetType().Assembly.GetName().Name}\n\nFile: {item.Location}\n\nDependencies\n"
                + (dependencies.Length == 0 ? "None declared" : dependencies);
            GUI.Label(new Rect(left, 195, area, height - 215), detail, wrap);
            if (GUI.Button(new Rect(left, 120, 130, 27), "Search errors"))
            {
                errorSearch = item.Metadata.Name;
                modsTab = profileTab = false;
                Refresh();
            }
            if (GUI.Button(new Rect(left + 138, 120, 130, 27), "Copy plugin info"))
                GUIUtility.systemCopyBuffer = detail;
            if (!scanInProgress && !profiler.Busy && profiler.CleanupErrors == 0 && Time.timeScale > 0f
                && item.Instance.GetType().Assembly != typeof(DiagnosticsPlugin).Assembly
                && GUI.Button(new Rect(left, 155, 158, 27), "Profile this plugin"))
            {
                pendingProfilePlugin = item.Metadata.GUID;
                startRecording = true;
            }
        }
    }
}
