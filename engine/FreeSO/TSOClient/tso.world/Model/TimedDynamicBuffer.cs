using FSO.Common;
using FSO.LotView.Components;
using System.Collections.Generic;
using System.Diagnostics;

namespace FSO.LotView.Model
{
    public class TimedDynamicStaticLayers
    {
        public HashSet<ObjectComponent>[] Schedule;

        public HashSet<ObjectComponent> StaticObjects = new HashSet<ObjectComponent>();
        public HashSet<ObjectComponent> DynamicObjects = new HashSet<ObjectComponent>();

        private static readonly long HalfSecondTicks = Stopwatch.Frequency / 2;
        private long LastRingAdvanceTicks = Stopwatch.GetTimestamp();
        private readonly List<ObjectComponent> RescheduleScratch = new List<ObjectComponent>();
        private int CurrentRing = 0;
        private int HalfSeconds;
        private bool Dirty;

        public TimedDynamicStaticLayers(int halfSeconds)
        {
            HalfSeconds = halfSeconds;
            Schedule = new HashSet<ObjectComponent>[halfSeconds];
            for (int i = 0; i < halfSeconds; i++)
            {
                Schedule[i] = new HashSet<ObjectComponent>();
            }
        }

        public bool Update()
        {
            long now = Stopwatch.GetTimestamp();
            if (now - LastRingAdvanceTicks >= HalfSecondTicks)
            {
                LastRingAdvanceTicks = now;
                CurrentRing = (CurrentRing + 1) % HalfSeconds;
                var toClear = Schedule[CurrentRing];
                RescheduleScratch.Clear();
                foreach (var obj in toClear)
                {
                    //move objects in the dynamic layer back to static
                    if (!obj.ForceDynamic)
                    {
                        MoveToStatic(obj);
                    }
                    else
                    {
                        //stay in dynamic, and reschedule the check.
                        RescheduleScratch.Add(obj);
                    }
                }
                toClear.Clear();
                for (int i = 0; i < RescheduleScratch.Count; i++)
                    toClear.Add(RescheduleScratch[i]);
                RescheduleScratch.Clear();
            }
            var dirty = Dirty;
            Dirty = false;
            return dirty;
        }

        /// <summary>Promotes all non-ForceDynamic objects to the static layer immediately (used at lot preload completion).</summary>
        public bool PromoteAllToStatic()
        {
            if (DynamicObjects.Count == 0) return Dirty && !(Dirty = false);
            RescheduleScratch.Clear();
            foreach (var obj in DynamicObjects)
            {
                if (!obj.ForceDynamic) RescheduleScratch.Add(obj);
            }
            bool moved = false;
            for (int i = 0; i < RescheduleScratch.Count; i++)
            {
                var obj = RescheduleScratch[i];
                var ring = obj.RenderInfo.DynamicRemoveCycle;
                if (ring >= 0 && ring < Schedule.Length) Schedule[ring].Remove(obj);
                if (obj.RenderInfo.Layer != WorldObjectRenderLayer.STATIC)
                {
                    MoveToStatic(obj);
                    moved = true;
                }
            }
            RescheduleScratch.Clear();
            bool hadChange = moved || Dirty;
            Dirty = false;
            return hadChange;
        }

        public void RegisterObject(ObjectComponent obj)
        {
            if (obj.RenderInfo.Layer == WorldObjectRenderLayer.STATIC)
                StaticObjects.Add(obj);
            else
                EnsureDynamic(obj);
        }

        public void UnregisterObject(ObjectComponent obj)
        {
            StaticObjects.Remove(obj);
            DynamicObjects.Remove(obj);
            var ring = obj.RenderInfo.DynamicRemoveCycle;
            Schedule[ring].Remove(obj);
        }

        public void MoveToStatic(ObjectComponent obj)
        {
            if (obj.RenderInfo.Layer == WorldObjectRenderLayer.STATIC) return;
            obj.RenderInfo.Layer = WorldObjectRenderLayer.STATIC;
            DynamicObjects.Remove(obj);
            StaticObjects.Add(obj);
            Dirty = true;
        }

        public void EnsureDynamic(ObjectComponent obj)
        {
            if (obj.RenderInfo.Layer == WorldObjectRenderLayer.DYNAMIC)
            {
                var ring = obj.RenderInfo.DynamicRemoveCycle;
                if (ring != CurrentRing)
                {
                    Schedule[ring].Remove(obj);
                    Schedule[CurrentRing].Add(obj);
                    obj.RenderInfo.DynamicRemoveCycle = CurrentRing; //reset timer for moving this object back to static
                }
                return;
            }
            obj.RenderInfo.Layer = WorldObjectRenderLayer.DYNAMIC;
            StaticObjects.Remove(obj);
            DynamicObjects.Add(obj);
            Dirty = true;

            Schedule[CurrentRing].Add(obj);
            obj.RenderInfo.DynamicRemoveCycle = CurrentRing;
        }
    }
}
