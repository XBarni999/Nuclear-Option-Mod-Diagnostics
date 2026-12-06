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
        private const int PatchesPerUpdate = 12;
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

        internal const int DurationSeconds = 15;
        internal ProfileReport Report { get; private set; }
        internal int HookCount => hooks.Count;
        internal int FailedHooks { get; private set; }
        internal int CleanupErrors { get; private set; }
        internal int MeasuredHooks { get; private set; }
        internal bool Busy { get; private set; }
        internal bool HasReport { get; private set; }
        internal bool IsMeasuring => measuring;
        internal string Error { get; private set; }
        internal string Status
        {
            get
            {
                if (cleanupRequested) return "Removing timing hooks…";
                if (!Busy) return HasReport ? "Recording complete" : "Ready";
                if (installIndex < targets.Length) return $"Preparing hooks · {installIndex}/{targets.Length}";
                return measuring ? $"Recording · {Math.Max(0d, DurationSeconds - (Stopwatch.GetTimestamp() - startTime) * MillisecondsPerTick / 1000d):0.0} s left"
                    : "Waiting for the next frame…";
            }
        }

        internal void Start(float slowThreshold)
        {
            if (Busy || disposed || CleanupErrors != 0) return;
            hooks.Clear();
            Error = null;
            threshold = slowThreshold;
            FailedHooks = CleanupErrors = MeasuredHooks = installIndex = cleanupIndex = 0;
            frameStart = startTime = childTime = 0L;
            depth = 0;
            Busy = true;
            HasReport = false;
            Report = null;
            try { BuildTargets(); }
            catch (Exception exception)
            {
                Error = "Could not discover timing hooks: " + exception.Message;
                Busy = false;
                return;
            }
            if (targets.Length == 0)
            {
                Busy = false;
                HasReport = true;
            }
        }

        private void BuildTargets()
        {
            var assemblies = new Dictionary<Assembly, HashSet<string>>();
            var pluginIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var methods = new Dictionary<MethodBase, HashSet<string>>();
            foreach (var plugin in Chainloader.PluginInfos.Values)
            {
                if (plugin.Instance == null) continue;
                Assembly assembly = plugin.Instance.GetType().Assembly;
                if (assembly == typeof(ModProfiler).Assembly) continue;
                string name = plugin.Metadata.Name + " " + plugin.Metadata.Version;
                pluginIds[plugin.Metadata.GUID] = name;
                if (!assemblies.TryGetValue(assembly, out var owners)) assemblies[assembly] = owners = new HashSet<string>();
                owners.Add(name);
            }

            foreach (var pair in assemblies)
            {
                string label = Label(pair.Key, pair.Value);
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

            foreach (var target in Harmony.GetAllPatchedMethods().ToArray())
            {
                var info = Harmony.GetPatchInfo(target);
                if (info == null) continue;
                foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                {
                    MethodInfo method = patch.PatchMethod;
                    if (method?.DeclaringType == null || method.DeclaringType.Assembly == typeof(ModProfiler).Assembly) continue;
                    if (pluginIds.TryGetValue(patch.owner, out string name)) AddMethod(methods, method, name);
                    else if (assemblies.TryGetValue(method.DeclaringType.Assembly, out var owners))
                        AddMethod(methods, method, Label(method.DeclaringType.Assembly, owners));
                }
            }

            var labels = new List<string>();
            targets = methods.Select(pair =>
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
            Report = new ProfileReport(labels);
            frameTimes = new double[labels.Count];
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
            if (cleanupRequested)
            {
                RemoveBoundary();
                int end = Math.Min(cleanupIndex + PatchesPerUpdate, installIndex);
                while (cleanupIndex < end) RemoveHook(targets[cleanupIndex++].Key);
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

            int batchEnd = Math.Min(installIndex + PatchesPerUpdate, targets.Length);
            while (installIndex < batchEnd)
            {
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

        private void FrameBoundary()
        {
            long now = Stopwatch.GetTimestamp();
            if (!measuring)
            {
                if (now < readyAt) return;
                frameStart = startTime = now;
                measuring = true;
                recording = this;
                return;
            }

            Report.AddFrame((now - frameStart) * MillisecondsPerTick, frameTimes, threshold);
            Array.Clear(frameTimes, 0, frameTimes.Length);
            frameStart = now;
            if (now - startTime >= DurationSeconds * Stopwatch.Frequency) Stop();
        }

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
            __state.Hook.Total += exclusive;
            __state.Hook.Calls++;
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
