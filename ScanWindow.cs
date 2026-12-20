using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx.Bootstrap;
using UnityEngine;

namespace ModDiagnostics
{
    public sealed partial class DiagnosticsPlugin
    {
        private readonly Queue<string[]> scanQueue = new Queue<string[]>();
        private readonly List<ProfileReport> scanReports = new List<ProfileReport>();
        private int scanGroups;
        private int scanFinished;
        private bool scanVisible;
        private bool scanInProgress;
        private bool scanWaiting;
        private bool scanStopRequested;
        private Vector2 scanScroll;
        private float nextScanGroup;

        private void RequestScan()
        {
            if (scanInProgress || profiler.Busy || profiler.CleanupErrors != 0) return;
            var ids = Chainloader.PluginInfos.Values
                .Where(info => info.Instance != null && info.Instance.GetType().Assembly != typeof(DiagnosticsPlugin).Assembly)
                .OrderBy(info => info.Instance.GetType().Assembly.FullName, StringComparer.Ordinal)
                .ThenBy(info => info.Metadata.GUID, StringComparer.Ordinal).Select(info => info.Metadata.GUID).ToArray();
            scanQueue.Clear();
            for (int start = 0; start < ids.Length; start += 3) scanQueue.Enqueue(ids.Skip(start).Take(3).ToArray());
            scanReports.Clear();
            scanGroups = scanQueue.Count;
            scanFinished = 0;
            scanScroll = Vector2.zero;
            nextScanGroup = Time.unscaledTime;
            scanWaiting = scanStopRequested = false;
            scanVisible = profileTab = true;
            modsTab = false;
            scanInProgress = scanGroups != 0;
        }

        private void AdvanceScan()
        {
            if (!scanInProgress || profiler.Busy) return;
            if (scanWaiting)
            {
                if (profiler.Report != null && profiler.Report.Frames > 0) scanReports.Add(profiler.Report);
                else if (Time.timeScale <= 0f && !scanStopRequested && profiler.CleanupErrors == 0) return;
                scanWaiting = false;
                scanFinished++;
                nextScanGroup = Time.unscaledTime + 0.4f;
            }
            if (scanQueue.Count == 0 || scanStopRequested || profiler.CleanupErrors != 0)
            {
                scanInProgress = false;
                reportNoticeUntil = Time.unscaledTime + 5f;
                return;
            }
            if (Time.timeScale <= 0f || Time.unscaledTime < nextScanGroup) return;
            profiler.Start(slowThreshold.Value, Math.Min(recordingSeconds.Value, 6), scanQueue.Dequeue(), includeHarmony.Value);
            scanWaiting = true;
        }

        private void DrawScan(float width, float height)
        {
            if (GUI.Button(new Rect(14, 79, 122, 28), "FPS tools")) scanVisible = false;
            if (scanInProgress && GUI.Button(new Rect(width - 140, 79, 126, 28), "Stop scan"))
            {
                scanStopRequested = true;
                profiler.Stop();
            }
            if (!scanInProgress && GUI.Button(new Rect(width - 140, 79, 126, 28), "Scan again")) RequestScan();

            string status = $"{scanFinished}/{scanGroups} groups completed";
            if (scanInProgress) status += Time.timeScale <= 0f ? " · Resume the mission to continue" : " · " + profiler.Status;
            else if (scanStopRequested) status += " · Stopped";
            if (profiler.CleanupErrors != 0) status += " · Restart before another scan";
            GUI.Label(new Rect(14, 118, width - 28, 25), status);
            GUI.Label(new Rect(14, 148, width - 28, 56),
                "Keep playing during the scan. Each group measures a different moment in the mission. Compare measured time in ms, and retest a top result during the same gameplay before treating it as the cause.", wrap);

            var rows = scanReports.SelectMany(report => report.Mods.Select(mod => (
                Mod: mod, Average: mod.Total / report.Frames, Rise: report.ExcessOnSlowFrames(mod),
                HasRise: report.SlowFrames > 0 && report.SlowFrames < report.Frames)))
                .GroupBy(row => row.Mod.Name).Select(group => group.OrderByDescending(row => row.Mod.Peak).First())
                .OrderByDescending(row => row.Mod.Peak).ToArray();
            GUI.Label(new Rect(14, 204, width - 150, 25),
                $"{rows.Count(row => row.Mod.Calls > 0)} labels with observed calls   ·   Sorted by peak contribution to one frame");
            if (GUI.Button(new Rect(width - 140, 204, 126, 25), "Copy results"))
            {
                var copy = new StringBuilder();
                copy.AppendLine($"Mod Diagnostics scan · {scanFinished}/{scanGroups} groups");
                copy.AppendLine(RuntimeVersion);
                foreach (var row in rows)
                    copy.AppendLine($"{row.Mod.Name}: avg {row.Average:0.000} ms, peak {row.Mod.Peak:0.00} ms, {row.Mod.Calls} calls; {row.Mod.HeaviestMethod}");
                GUIUtility.systemCopyBuffer = copy.ToString();
            }
            scanScroll = GUI.BeginScrollView(new Rect(14, 238, width - 28, height - 280), scanScroll,
                new Rect(0, 0, width - 52, rows.Length * 48));
            for (int index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                float y = index * 48;
                Paint(new Rect(0, y, width - 52, 45), index % 2 == 0 ? new Color32(32, 44, 59, 255) : new Color32(25, 35, 47, 255));
                GUI.Label(new Rect(8, y + 1, width - 68, 22), $"{row.Mod.Name}   ·   Peak {row.Mod.Peak:0.00} ms   ·   Avg {row.Average:0.000} ms/frame");
                string detail = row.HasRise ? $"Slow rise {row.Rise:+0.00;-0.00;0.00} ms · " : "";
                GUI.Label(new Rect(8, y + 22, width - 68, 22), Clip(row.Mod.Calls == 0 ? "No timing observed (no eligible hook or callback was idle)" : detail + row.Mod.HeaviestMethod, 117));
            }
            GUI.EndScrollView();
            GUI.Label(new Rect(14, height - 36, width - 28, 30), "Coverage is limited to monitored code. Asset-only or unobserved mods may have no timing result.", wrap);
        }
    }
}
