using System;
using System.Collections.Generic;
using System.Linq;

namespace ModDiagnostics
{
    internal sealed class ProfileReport
    {
        internal sealed class Mod
        {
            internal string Name;
            internal double Total;
            internal double Peak;
            internal double SlowTotal;
            internal int SlowFramesActive;
            internal long Calls;
            internal string HeaviestMethod;
            private double heaviestMethodTotal;

            internal void AddMethod(string methodName, long calls, double elapsed)
            {
                Calls += calls;
                if (elapsed <= heaviestMethodTotal) return;
                heaviestMethodTotal = elapsed;
                HeaviestMethod = methodName;
            }
        }

        internal sealed class Spike
        {
            internal double Frame;
            internal double Measured;
            internal double AtSeconds;
            internal (string Name, double Milliseconds, string Method, double MethodMilliseconds)[] Owners;
            internal double Outside => Math.Max(0d, Frame - Measured);
        }

        internal readonly Mod[] Mods;
        internal readonly List<Spike> Worst = new List<Spike>(8);
        private readonly List<double> intervals = new List<double>(2048);
        internal int SlowFrames;
        internal int SkippedFrames { get; private set; }
        internal void SkipFrame() => SkippedFrames++;
        internal double Elapsed;
        internal int Frames => intervals.Count;
        internal double AverageFps => Elapsed > 0d ? Frames * 1000d / Elapsed : 0d;
        internal double FrameP95 { get; private set; }
        internal double FrameMedian { get; private set; }
        internal double FrameP99 { get; private set; }
        internal readonly double SlowThreshold;

        internal ProfileReport(IEnumerable<string> modNames, double slowThreshold = 80d)
        {
            Mods = modNames.Select(name => new Mod { Name = name }).ToArray();
            SlowThreshold = slowThreshold;
        }

        internal double ExcessOnSlowFrames(Mod mod)
        {
            if (SlowFrames == 0 || Frames == SlowFrames) return 0d;
            return mod.SlowTotal / SlowFrames - (mod.Total - mod.SlowTotal) / (Frames - SlowFrames);
        }

        internal void AddFrame(double interval, double[] measured, string[] methods = null, double[] methodTimes = null)
        {
            intervals.Add(interval);
            Elapsed += interval;
            bool slow = interval >= SlowThreshold;
            if (slow) SlowFrames++;
            double measuredTotal = 0d;
            for (int index = 0; index < Mods.Length; index++)
            {
                double milliseconds = measured[index];
                Mod mod = Mods[index];
                mod.Total += milliseconds;
                mod.Peak = Math.Max(mod.Peak, milliseconds);
                if (slow)
                {
                    mod.SlowTotal += milliseconds;
                    if (milliseconds > 0d) mod.SlowFramesActive++;
                }
                measuredTotal += milliseconds;
            }

            if (Worst.Count == 8 && interval <= Worst[Worst.Count - 1].Frame) return;
            var owners = Mods.Select((mod, index) => (mod.Name, Milliseconds: measured[index],
                Method: methods?[index], MethodMilliseconds: methodTimes?[index] ?? 0d))
                .Where(row => row.Milliseconds > 0d).OrderByDescending(row => row.Milliseconds).ToArray();
            int insert = Worst.FindIndex(frame => frame.Frame < interval);
            if (insert < 0) insert = Worst.Count;
            Worst.Insert(insert, new Spike { Frame = interval, Measured = measuredTotal, Owners = owners, AtSeconds = Elapsed / 1000d });
            if (Worst.Count > 8) Worst.RemoveAt(8);
        }

        internal void Finish()
        {
            if (Frames == 0) return;
            intervals.Sort();
            FrameMedian = intervals[(int)Math.Ceiling(Frames * 0.50d) - 1];
            FrameP95 = intervals[(int)Math.Ceiling(Frames * 0.95d) - 1];
            FrameP99 = intervals[(int)Math.Ceiling(Frames * 0.99d) - 1];
        }

        internal static long ExclusiveTicks(long elapsed, long childTicks) => Math.Max(0L, elapsed - childTicks);
    }
}
