using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Services.Sleep
{
    /// <summary>A plan's power button action on AC and on battery; null when it isn't known.</summary>
    internal readonly record struct ButtonAction(uint? Ac, uint? Dc);

    /// <summary>The Windows power plans, as far as the power button action goes.</summary>
    internal interface IPowerPlanStore
    {
        IReadOnlyList<Guid> Plans();
        Guid? ActivePlan();
        /// <summary>The plan's power button action (AC, DC), or null when it can't be read.</summary>
        (uint Ac, uint Dc)? Read(Guid plan);
        bool Write(Guid plan, uint ac, uint dc);
        /// <summary>Activate the plan again so a changed value takes effect.</summary>
        void Apply(Guid plan);
    }

    /// <summary>Where the original actions are kept while Scarlett owns the button.</summary>
    internal interface IPlanMarker
    {
        bool Exists { get; }
        /// <summary>The recorded originals; null when there is no marker, empty when it can't be read.</summary>
        Dictionary<Guid, ButtonAction>? Load();
        bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals);
        /// <summary>The same, with <see cref="Written"/>.</summary>
        bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals, IReadOnlyCollection<uint>? written) => Save(originals);
        /// <summary>
        /// Every value Scarlett has put into the plans since the originals were recorded, where that isn't always the same
        /// one (the hibernate timeouts). Null when it isn't known: a marker of an older version.
        /// </summary>
        HashSet<uint>? Written => null;
        void Delete();
        /// <summary>
        /// This installation has given every plan its original back before, and changed none since: "Do nothing" found in a
        /// plan now was put there by someone else.
        /// </summary>
        bool GaveBack => false;
        /// <summary>Remember <see cref="GaveBack"/>; false forgets it.</summary>
        void NoteGaveBack(bool everyPlan) { }
    }

    /// <summary>
    /// Owning the power button: Windows must do nothing on a press so Scarlett can act on it. The setting lives in every
    /// power plan separately and Scarlett switches plans itself, so every plan is set to "Do nothing". The originals
    /// are written to a marker file before anything changes, so they can be put back after a crash, an update that
    /// killed both processes, or a restart. A marker that already exists keeps its originals: they were recorded
    /// before the last run changed anything. A plan found at "Do nothing" on both AC and battery is taken to be left over
    /// from a Scarlett that was removed while it had the button (it always writes both), so its original isn't known and it
    /// goes back to Sleep; unless this installation has given the button back since (<see cref="IPlanMarker.GaveBack"/>):
    /// then it is the player's own choice and is kept. The guard is ready before the first plan is changed and until the
    /// last one is back, for when no part of Scarlett is left to do it.
    /// </summary>
    internal sealed class PowerButtonPlans
    {
        public const uint DoNothing = 0, Sleep = 1;
        public static readonly Guid ButtonsSubgroup = new("4f971e89-eebd-4455-a8de-9e59040e7347");
        public static readonly Guid PowerButtonAction = new("7648efa3-dd9c-4e3e-b566-50f929386280");

        private readonly IPowerPlanStore _store;
        private readonly IPlanMarker _marker;
        private readonly IPowerButtonGuard? _guard;
        private readonly object _gate = new();

        public PowerButtonPlans(IPowerPlanStore store, IPlanMarker marker, IPowerButtonGuard? guard = null)
        {
            _store = store;
            _marker = marker;
            _guard = guard;
        }

        public bool HasMarker => _marker.Exists;

        /// <summary>
        /// Record the originals of any plan not in the marker yet, then set every plan to "Do nothing". Safe to call
        /// again at any time (a new plan, another plan active). Returns whether the active plan is now Scarlett's.
        /// </summary>
        public bool Take()
        {
            lock (_gate)
            {
                var plans = _store.Plans();
                var loaded = _marker.Load();
                var originals = loaded ?? new Dictionary<Guid, ButtonAction>();
                bool playersOwn = loaded == null && _marker.GaveBack;
                bool added = false;
                foreach (var plan in plans)
                {
                    if (originals.ContainsKey(plan)) continue;
                    var now = _store.Read(plan);
                    originals[plan] = now == (DoNothing, DoNothing) && !playersOwn ? default : new ButtonAction(now?.Ac, now?.Dc);
                    added = true;
                    PowerButtonLog.Log($"plan {plan}: power button was AC {Describe(now?.Ac)}, DC {Describe(now?.Dc)}");
                }
                if ((added || !_marker.Exists) && !_marker.Save(originals))
                {
                    PowerButtonLog.Log("couldn't write the marker; leaving the power button alone");
                    return false;
                }

                if (loaded == null) _marker.NoteGaveBack(false);

                var active = _store.ActivePlan();
                _guard?.Arm(originals, active);
                bool activeChanged = false;
                foreach (var plan in plans)
                {
                    if (_store.Read(plan) == (DoNothing, DoNothing)) continue;
                    if (_store.Write(plan, DoNothing, DoNothing))
                    {
                        if (plan == active) activeChanged = true;
                        PowerButtonLog.Log($"plan {plan}: power button set to do nothing");
                    }
                    else PowerButtonLog.Log($"plan {plan}: couldn't change the power button action");
                }
                if (activeChanged && active is Guid a) _store.Apply(a);
                return active is Guid current && _store.Read(current) == (DoNothing, DoNothing);
            }
        }

        /// <summary>
        /// Put the recorded originals back on every plan that still exists, apply the active plan, and delete the marker.
        /// Only where the button still does nothing, on AC and on battery apart: any other action was chosen after the guard
        /// had given the button back, and stays. Without a marker nothing happens. A marker that can't be read puts Sleep
        /// back on plans left at "Do nothing".
        /// </summary>
        public void Restore(string why)
        {
            lock (_gate)
            {
                var originals = _marker.Load();
                if (originals == null) return;
                PowerButtonLog.Log($"restoring the power button ({why})");
                var plans = _store.Plans();
                bool ok = true, all = originals.Count > 0;
                if (originals.Count == 0)
                {
                    PowerButtonLog.Log("the marker has no originals; plans left at do nothing go back to sleep");
                    foreach (var plan in plans)
                    {
                        var now = _store.Read(plan);
                        if (now == null) continue;
                        uint ac = now.Value.Ac == DoNothing ? Sleep : now.Value.Ac, dc = now.Value.Dc == DoNothing ? Sleep : now.Value.Dc;
                        if ((ac, dc) != now.Value && !_store.Write(plan, ac, dc)) ok = false;
                    }
                }
                foreach (var (plan, original) in originals)
                {
                    if (!plans.Contains(plan)) { all = false; PowerButtonLog.Log($"plan {plan} no longer exists; skipped"); continue; }
                    uint ac = original.Ac ?? Sleep, dc = original.Dc ?? Sleep;
                    var found = _store.Read(plan);
                    if (found is var (foundAc, foundDc))
                    {
                        if (foundAc != DoNothing) ac = foundAc;
                        if (foundDc != DoNothing) dc = foundDc;
                    }
                    if (found == (ac, dc)) PowerButtonLog.Log($"plan {plan}: power button already at AC {ac}, DC {dc}");
                    else if (_store.Write(plan, ac, dc)) PowerButtonLog.Log($"plan {plan}: power button back to AC {ac}, DC {dc}");
                    else { ok = false; PowerButtonLog.Log($"plan {plan}: couldn't put the power button back"); }
                }
                if (_store.ActivePlan() is Guid active) _store.Apply(active);
                if (ok)
                {
                    _marker.Delete();
                    if (all) _marker.NoteGaveBack(true);
                    _guard?.Disarm();
                }
                else PowerButtonLog.Log("kept the marker to try again next time");
            }
        }

        private static string Describe(uint? value) => value?.ToString() ?? "unknown";
    }

    /// <summary>The marker as a small JSON file, replaced atomically so a kill mid-write never leaves half a file.</summary>
    internal sealed class PlanMarkerFile : IPlanMarker
    {
        private readonly string _path;

        public PlanMarkerFile(string path) => _path = path;

        public bool Exists => File.Exists(_path);

        public Dictionary<Guid, ButtonAction>? Load()
        {
            if (!File.Exists(_path)) return null;
            var result = new Dictionary<Guid, ButtonAction>();
            try
            {
                if (JsonNode.Parse(File.ReadAllText(_path))?["plans"] is not JsonObject plans) return result;
                foreach (var (key, value) in plans)
                    if (Guid.TryParse(key, out var plan))
                        result[plan] = new ButtonAction(Number(value?["ac"]), Number(value?["dc"]));
            }
            catch (Exception ex) { PowerButtonLog.Log($"marker unreadable: {ex.Message}"); result.Clear(); }
            return result;
        }

        public HashSet<uint>? Written
        {
            get
            {
                try
                {
                    if (!File.Exists(_path) || JsonNode.Parse(File.ReadAllText(_path))?["written"] is not JsonArray values) return null;
                    return values.Select(Number).OfType<uint>().ToHashSet();
                }
                catch { return null; }
            }
        }

        public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals) => Save(originals, null);

        public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals, IReadOnlyCollection<uint>? written)
        {
            try
            {
                var plans = new JsonObject();
                foreach (var (plan, action) in originals.OrderBy(p => p.Key))
                    plans[plan.ToString("D")] = new JsonObject { ["ac"] = action.Ac, ["dc"] = action.Dc };
                var root = new JsonObject { ["version"] = 1, ["saved"] = DateTime.UtcNow.ToString("O"), ["plans"] = plans };
                if (written != null) root["written"] = new JsonArray(written.Order().Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temp = _path + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(root.ToJsonString());
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                PowerButtonLog.Log($"marker write failed: {ex.Message}");
                return false;
            }
        }

        public void Delete()
        {
            try { File.Delete(_path); }
            catch (Exception ex) { PowerButtonLog.Log($"marker delete failed: {ex.Message}"); }
        }

        private string GaveBackPath => _path + ".returned";

        public bool GaveBack => File.Exists(GaveBackPath);

        public void NoteGaveBack(bool everyPlan)
        {
            try
            {
                if (!everyPlan) File.Delete(GaveBackPath);
                else if (!File.Exists(_path)) File.WriteAllText(GaveBackPath, "");
            }
            catch (Exception ex) { PowerButtonLog.Log($"marker note failed: {ex.Message}"); }
        }

        private static uint? Number(JsonNode? node)
        {
            try { return node?.GetValue<uint>(); }
            catch { return null; }
        }
    }
}
