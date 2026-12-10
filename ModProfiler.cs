using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.LowLevel;

namespace ModDiagnostics
{
    internal sealed class ModProfiler : IDisposable
    {
        private const string PatchId = "ua.ncmod.moddiagnostics.profile";
        private const int TargetHookLimit = 12;
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly HashSet<string> CallbackNames = new HashSet<string> { "Update", "FixedUpdate", "LateUpdate", "OnGUI" };
        private static readonly double MillisecondsPerTick = 1000d / Stopwatch.Frequency;
        private static ModProfiler recording;

        private sealed class Hook
        {
            internal int Owner;
            internal string Method;
            internal long Total;
            internal long Calls;
            internal long FrameTicks;
            internal long FrameCalls;
        }

        private struct Timing
        {
            internal Hook Hook;
            internal long Start;
            internal long PreviousChildTime;
        }

        private readonly Harmony harmony = new Harmony(PatchId);
        private readonly Dictionary<MethodBase, Hook> hooks = new Dictionary<MethodBase, Hook>();
        private KeyValuePair<MethodBase, Hook>[] targets = Array.Empty<KeyValuePair<MethodBase, Hook>>();
        private readonly int mainThread = Thread.CurrentThread.ManagedThreadId;
        private double[] frameTimes;
        private string[] topMethods;
        private double[] topTimes;
        private readonly List<Hook> activeHooks = new List<Hook>();
        private bool skipFrame;
        private long frameStart;
        private long startTime;
        private long readyAt;
        private long childTime;
        private int depth;
        private float threshold;
        private int installIndex;
        private int cleanupIndex;
        private bool boundaryInstalled;
        private bool measuring;
        private bool cleanupRequested;
        private bool disposed;
        private long nextPatchAt;

        private int durationSeconds;
        internal ProfileReport Report { get; private set; }
        internal int HookCount => hooks.Count;
        internal int FailedHooks { get; private set; }
        internal int CleanupErrors { get; private set; }
        internal int MeasuredHooks { get; private set; }
        internal bool Busy { get; private set; }
        internal bool HasReport { get; private set; }
        internal bool IsMeasuring => measuring;
        internal string Error { get; private set; }
        internal string TargetName { get; private set; }
        internal string Status
        {
            get
            {
                if (cleanupRequested) return "Removing timing hooks…";
                if (!Busy) return HasReport ? "Recording complete" : "Ready";
                if (installIndex < targets.Length) return $"Preparing hooks · {installIndex}/{targets.Length}";
                return measuring ? $"Recording · {Math.Max(0d, durationSeconds - Report.Elapsed / 1000d):0.0} s left"
                    : "Waiting for the next frame…";
            }
        }

        internal void Start(float slowThreshold, int seconds, string[] requestedPlugins = null, bool includeHarmony = false)
        {
            if (Busy || disposed || CleanupErrors != 0) return;
            hooks.Clear();
            Error = null;
            threshold = slowThreshold;
            durationSeconds = seconds;
            TargetName = null;
            nextPatchAt = 0L;
            FailedHooks = CleanupErrors = MeasuredHooks = installIndex = cleanupIndex = 0;
            frameStart = startTime = childTime = 0L;
            depth = 0;
            skipFrame = false;
            activeHooks.Clear();
            Busy = true;
            HasReport = false;
            Report = null;
            try { BuildTargets(requestedPlugins, includeHarmony); }
            catch (Exception exception)
            {
                Error = "Could not discover timing hooks: " + exception.Message;
                Busy = false;
                return;
            }
        }

        private void BuildTargets(string[] requestedPlugins, bool includeHarmony)
        {
            targets = Array.Empty<KeyValuePair<MethodBase, Hook>>();
            if (requestedPlugins == null)
            {
                Report = new ProfileReport(Array.Empty<string>(), threshold);
                frameTimes = Array.Empty<double>();
                topMethods = Array.Empty<string>();
                topTimes = Array.Empty<double>();
                return;
            }
            var assemblies = new Dictionary<Assembly, HashSet<string>>();
            var pluginIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var methods = new Dictionary<MethodBase, HashSet<string>>();
            foreach (var plugin in Chainloader.PluginInfos.Values)
            {
                if (plugin.Instance == null || !requestedPlugins.Contains(plugin.Metadata.GUID, StringComparer.OrdinalIgnoreCase)) continue;
                Assembly assembly = plugin.Instance.GetType().Assembly;
                if (assembly == typeof(ModProfiler).Assembly) continue;
                string name = plugin.Metadata.Name + " " + plugin.Metadata.Version;
                pluginIds[plugin.Metadata.GUID] = name;
                if (!assemblies.TryGetValue(assembly, out var owners)) assemblies[assembly] = owners = new HashSet<string>();
                owners.Add(name);
            }
            TargetName = string.Join(", ", pluginIds.Values);

            foreach (var pair in assemblies)
            {
                string label = Label(pair.Key, pair.Value);
                if (Chainloader.PluginInfos.Values.Count(plugin => plugin.Instance != null
                    && plugin.Instance.GetType().Assembly == pair.Key) > 1)
                    label = pair.Key.GetName().Name + " (shared assembly)";
                Type[] types;
                try { types = pair.Key.GetTypes(); }
                catch (ReflectionTypeLoadException exception) { types = exception.Types; }
                foreach (Type type in types)
                {
                    if (type == null || type.ContainsGenericParameters || !type.IsSubclassOf(typeof(MonoBehaviour))) continue;
                    foreach (var method in type.GetMethods(Declared))
                        if (CallbackNames.Contains(method.Name) && method.GetParameters().Length == 0)
                            AddMethod(methods, method, label);
                }
            }

            foreach (var target in includeHarmony ? Harmony.GetAllPatchedMethods().ToArray() : Array.Empty<MethodBase>())
            {
                var info = Harmony.GetPatchInfo(target);
                if (info == null) continue;
                foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                {
                    MethodInfo method = patch.PatchMethod;
                    if (method?.DeclaringType == null || method.DeclaringType.Assembly == typeof(ModProfiler).Assembly) continue;
                    if (pluginIds.TryGetValue(patch.owner, out string name)) AddMethod(methods, method, name);
                }
            }

            var labels = pluginIds.Values.Distinct().ToList();
            int perAssembly = Math.Max(1, TargetHookLimit / Math.Max(1, assemblies.Count));
            targets = methods.OrderBy(pair => CallbackNames.Contains(pair.Key.Name) ? 0 : 1)
                .ThenBy(pair => pair.Key.DeclaringType.FullName, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Name, StringComparer.Ordinal)
                .GroupBy(pair => pair.Key.DeclaringType.Assembly).SelectMany(group => group.Take(perAssembly))
                .Take(TargetHookLimit).Select(pair =>
            {
                string label = Label(pair.Key.DeclaringType.Assembly, pair.Value);
                int index = labels.IndexOf(label);
                if (index < 0) { index = labels.Count; labels.Add(label); }
                return new KeyValuePair<MethodBase, Hook>(pair.Key, new Hook
                {
                    Owner = index,
                    Method = pair.Key.DeclaringType.FullName + "." + pair.Key.Name
                });
            }).ToArray();
            Report = new ProfileReport(labels, threshold);
            frameTimes = new double[labels.Count];
            topMethods = new string[labels.Count];
            topTimes = new double[labels.Count];
        }

        private static string Label(Assembly assembly, HashSet<string> owners)
            => owners.Count == 1 ? owners.First() : assembly.GetName().Name + " (shared assembly)";

        private static void AddMethod(Dictionary<MethodBase, HashSet<string>> methods, MethodInfo method, string owner)
        {
            if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null) return;
            if (!methods.TryGetValue(method, out var owners)) methods[method] = owners = new HashSet<string>();
            owners.Add(owner);
        }

        internal void Update()
        {
            if (!Busy) return;
            if (Time.timeScale <= 0f)
            {
                if (!cleanupRequested) Stop();
                return;
            }
            if (cleanupRequested)
            {
                RemoveBoundary();
                if (cleanupIndex < installIndex && CanChangeHook()) RemoveHook(targets[cleanupIndex++].Key);
                if (cleanupIndex >= installIndex) Busy = cleanupRequested = false;
                return;
            }
            if (boundaryInstalled)
            {
                long lastBoundary = measuring ? frameStart : readyAt;
                if (Stopwatch.GetTimestamp() - lastBoundary > 3 * Stopwatch.Frequency)
                {
                    Error = "The game stopped calling the timing marker.";
                    Stop();
                }
                return;
            }

            if (installIndex < targets.Length)
            {
                if (!CanChangeHook()) return;
                var target = targets[installIndex++];
                try
                {
                    harmony.Patch(target.Key,
                        prefix: new HarmonyMethod(typeof(ModProfiler), nameof(Begin)) { priority = Priority.Last },
                        finalizer: new HarmonyMethod(typeof(ModProfiler), nameof(End)) { priority = Priority.First });
                    hooks.Add(target.Key, target.Value);
                }
                catch (Exception)
                {
                    FailedHooks++;
                }
            }
            if (installIndex < targets.Length) return;
            readyAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var systems = loop.subSystemList ?? Array.Empty<PlayerLoopSystem>();
            loop.subSystemList = new PlayerLoopSystem[systems.Length + 1];
            loop.subSystemList[0] = new PlayerLoopSystem { type = typeof(ModProfiler), updateDelegate = FrameBoundary };
            Array.Copy(systems, 0, loop.subSystemList, 1, systems.Length);
            try
            {
                PlayerLoop.SetPlayerLoop(loop);
                boundaryInstalled = true;
            }
            catch (Exception exception)
            {
                Error = "Could not install the frame timing marker: " + exception.Message;
                Stop();
            }
        }

        private bool CanChangeHook()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextPatchAt) return false;
            nextPatchAt = now + Stopwatch.Frequency / 6;
            return true;
        }

        private void FrameBoundary()
        {
            if (cleanupRequested || disposed) return;
            if (Time.timeScale <= 0f) { Stop(); return; }
            long now = Stopwatch.GetTimestamp();
            if (!measuring)
            {
                if (now < readyAt) return;
                frameStart = startTime = now;
                measuring = true;
                recording = this;
                skipFrame = !Application.isFocused;
                return;
            }

            bool focused = Application.isFocused;
            if (skipFrame || !focused) Report.SkipFrame();
            else
            {
                foreach (Hook hook in activeHooks)
                {
                    hook.Total += hook.FrameTicks;
                    hook.Calls += hook.FrameCalls;
                    double time = hook.FrameTicks * MillisecondsPerTick;
                    if (time <= topTimes[hook.Owner]) continue;
                    topTimes[hook.Owner] = time;
                    topMethods[hook.Owner] = hook.Method;
                }
                Report.AddFrame((now - frameStart) * MillisecondsPerTick, frameTimes, topMethods, topTimes);
            }
            foreach (Hook hook in activeHooks) hook.FrameCalls = hook.FrameTicks = 0;
            activeHooks.Clear();
            Array.Clear(frameTimes, 0, frameTimes.Length);
            Array.Clear(topTimes, 0, topTimes.Length);
            Array.Clear(topMethods, 0, topMethods.Length);
            skipFrame = !focused;
            frameStart = Stopwatch.GetTimestamp();
            if (Report.Frames >= 16000 || Report.Elapsed >= durationSeconds * 1000d || now - startTime >= 3 * durationSeconds * Stopwatch.Frequency) Stop();
        }

        internal void MarkFocusChange() => skipFrame = true;

        private static void Begin(MethodBase __originalMethod, out Timing __state)
        {
            __state = default;
            var active = recording;
            if (active == null || Thread.CurrentThread.ManagedThreadId != active.mainThread
                || !active.hooks.TryGetValue(__originalMethod, out var hook)) return;
            __state.Hook = hook;
            __state.PreviousChildTime = active.childTime;
            __state.Start = Stopwatch.GetTimestamp();
            active.childTime = 0;
            active.depth++;
        }

        private static void End(Timing __state)
        {
            var active = recording;
            if (__state.Hook == null || active == null) return;
            long elapsed = Stopwatch.GetTimestamp() - __state.Start;
            long exclusive = ProfileReport.ExclusiveTicks(elapsed, active.childTime);
            active.childTime = --active.depth == 0 ? 0L : __state.PreviousChildTime + elapsed;
            if (__state.Hook.FrameCalls++ == 0) active.activeHooks.Add(__state.Hook);
            __state.Hook.FrameTicks += exclusive;
            active.frameTimes[__state.Hook.Owner] += exclusive * MillisecondsPerTick;
        }

        internal void Stop()
        {
            if (!Busy || cleanupRequested) return;
            if (recording == this) recording = null;
            measuring = false;
            cleanupRequested = true;
            Report.Finish();
            foreach (var hook in hooks.Values)
            {
                if (hook.Calls == 0) continue;
                MeasuredHooks++;
                Report.Mods[hook.Owner].AddMethod(hook.Method, hook.Calls, hook.Total * MillisecondsPerTick);
            }
            HasReport = true;
        }

        private void RemoveBoundary()
        {
            if (!boundaryInstalled) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList != null)
            {
                loop.subSystemList = loop.subSystemList.Where(system => system.type != typeof(ModProfiler)).ToArray();
                PlayerLoop.SetPlayerLoop(loop);
            }
            boundaryInstalled = false;
        }

        private void RemoveHook(MethodBase method)
        {
            try { harmony.Unpatch(method, HarmonyPatchType.All, PatchId); }
            catch (Exception) { CleanupErrors++; }
        }

        public void Dispose()
        {
            Stop();
            RemoveBoundary();
            while (cleanupIndex < installIndex) RemoveHook(targets[cleanupIndex++].Key);
            disposed = true;
            Busy = cleanupRequested = false;
        }
    }
}
