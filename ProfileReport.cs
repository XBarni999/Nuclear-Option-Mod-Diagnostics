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
            internal (string Name, double Milliseconds)[] Owners;
        }

        internal readonly Mod[] Mods;
        internal readonly List<Spike> Worst = new List<Spike>(8);
        private readonly List<double> intervals = new List<double>(2048);
        internal int SlowFrames;
        internal double Elapsed;
        internal int Frames => intervals.Count;
        internal double AverageFps => Elapsed > 0d ? Frames * 1000d / Elapsed : 0d;
        internal double FrameP95 { get; private set; }

        internal ProfileReport(IEnumerable<string> modNames)
        {
            Mods = modNames.Select(name => new Mod { Name = name }).ToArray();
        }

        internal void AddFrame(double interval, double[] measured, double slowThreshold)
        {
            intervals.Add(interval);
            Elapsed += interval;
            bool slow = interval >= slowThreshold;
            if (slow) SlowFrames++;
            double measuredTotal = 0d;
            for (int index = 0; index < Mods.Length; index++)
            {
                double milliseconds = measured[index];
                Mod mod = Mods[index];
                mod.Total += milliseconds;
                mod.Peak = Math.Max(mod.Peak, milliseconds);
                if (slow) mod.SlowTotal += milliseconds;
                measuredTotal += milliseconds;
            }

            if (Worst.Count == 8 && interval <= Worst[Worst.Count - 1].Frame) return;
            var owners = Mods.Select((mod, index) => (mod.Name, Milliseconds: measured[index]))
                .Where(row => row.Milliseconds > 0d).OrderByDescending(row => row.Milliseconds).Take(5).ToArray();
            int insert = Worst.FindIndex(frame => frame.Frame < interval);
            if (insert < 0) insert = Worst.Count;
            Worst.Insert(insert, new Spike { Frame = interval, Measured = measuredTotal, Owners = owners });
            if (Worst.Count > 8) Worst.RemoveAt(8);
        }

        internal void Finish()
        {
            if (Frames == 0) return;
            intervals.Sort();
            FrameP95 = intervals[(int)Math.Ceiling(Frames * 0.95d) - 1];
        }

        internal static long ExclusiveTicks(long elapsed, long childTicks) => Math.Max(0L, elapsed - childTicks);
    }
}
