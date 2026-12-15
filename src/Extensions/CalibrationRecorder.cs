using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using AindBehaviorDeviceOlfactometerDataSchema;
using AllenNeuralDynamics.AindBehaviorServices.DataTypes;
using Bonsai;
using Bonsai.Harp;

namespace AllenNeuralDynamics.OlfactometerCalibration
{
    /// <summary>A time series kept for a limited number of seconds.</summary>
    public sealed class RollingSeries
    {
        readonly List<double> times = new List<double>();
        readonly List<double> values = new List<double>();

        public int Count { get { return times.Count; } }

        public void Add(double time, double value, double keepSeconds)
        {
            times.Add(time);
            values.Add(value);
            var cut = 0;
            var limit = time - keepSeconds;
            while (cut < times.Count && times[cut] < limit) cut++;
            // Trim in blocks, so a long run does not shift the arrays on every sample.
            if (cut > 1024 || (cut > 0 && cut == times.Count))
            {
                times.RemoveRange(0, cut);
                values.RemoveRange(0, cut);
            }
        }

        /// <summary>Copies the samples from <paramref name="from"/> on, at most <paramref name="maxPoints"/> (evenly decimated).</summary>
        public void CopyFrom(double from, int maxPoints, out double[] t, out double[] v)
        {
            var start = times.BinarySearch(from);
            if (start < 0) start = ~start;
            var n = times.Count - start;
            if (n <= 0)
            {
                t = new double[0];
                v = new double[0];
                return;
            }
            var stride = Math.Max(1, (n + maxPoints - 1) / Math.Max(1, maxPoints));
            var m = (n + stride - 1) / stride;
            t = new double[m];
            v = new double[m];
            for (int i = 0; i < m; i++)
            {
                t[i] = times[start + i * stride];
                v[i] = values[start + i * stride];
            }
        }

        /// <summary>Copies every sample between <paramref name="from"/> and <paramref name="to"/>.</summary>
        public void CopyRange(double from, double to, List<double> t, List<double> v)
        {
            var start = times.BinarySearch(from);
            if (start < 0) start = ~start;
            for (int i = start; i < times.Count && times[i] <= to; i++)
            {
                t.Add(times[i]);
                v.Add(values[i]);
            }
        }
    }

    /// <summary>One valve opening for one odor, with the PID trace around it.</summary>
    public sealed class RepeatTrace
    {
        public const double Before = 0.5;
        public const double After = 2.0;

        readonly List<double> t = new List<double>();
        readonly List<double> v = new List<double>();
        double[] frozenTimes, frozenValues, frozenSubtracted;
        double frozenSubtractedWindow = double.NaN;

        public RepeatTrace(double onset)
        {
            Onset = onset;
            Peak = double.NaN;
            T50 = double.NaN;
        }

        public double Onset { get; private set; }
        public bool Complete { get; private set; }
        public double Peak { get; private set; }
        public double T50 { get; private set; }

        public void Add(double time, double value)
        {
            if (Complete) return;
            var rel = time - Onset;
            if (rel < -Before) return;
            if (rel > After)
            {
                Finish();
                return;
            }
            t.Add(rel);
            v.Add(value);
        }

        public void Finish()
        {
            if (Complete) return;
            Complete = true;
            // A finished trace never changes again: keep one copy for every frame to share.
            frozenTimes = t.ToArray();
            frozenValues = v.ToArray();
            double peak, t50;
            PeakAndT50(frozenTimes, frozenValues, 0, out peak, out t50);
            Peak = peak;
            T50 = t50;
        }

        public void Copy(out double[] times, out double[] values)
        {
            if (Complete)
            {
                times = frozenTimes;
                values = frozenValues;
                return;
            }
            times = t.ToArray();
            values = v.ToArray();
        }

        /// <summary>
        /// The trace minus its baseline: the mean of the samples in the <paramref name="windowSeconds"/>
        /// before the valve toggle, so every repeat starts at 0.
        /// </summary>
        public double[] CopyBaselineSubtracted(double windowSeconds)
        {
            if (Complete && frozenSubtracted != null && frozenSubtractedWindow == windowSeconds) return frozenSubtracted;
            double[] times, values;
            Copy(out times, out values);
            var result = SubtractBaseline(times, values, windowSeconds);
            if (Complete)
            {
                frozenSubtracted = result;
                frozenSubtractedWindow = windowSeconds;
            }
            return result;
        }

        static double[] SubtractBaseline(double[] t, double[] v, double windowSeconds)
        {
            double sum = 0;
            int n = 0;
            for (int i = 0; i < t.Length; i++) if (t[i] < 0 && t[i] >= -windowSeconds) { sum += v[i]; n++; }
            // No samples in the window yet (the trace has just started): leave the values as they are.
            var baseline = n > 0 ? sum / n : 0;
            var result = new double[v.Length];
            for (int i = 0; i < v.Length; i++) result[i] = v[i] - baseline;
            return result;
        }

        /// <summary>
        /// Peak = largest value after <paramref name="onset"/> minus the mean before it.
        /// t50 = first time after the onset at which the trace reaches half that peak, relative to the onset.
        /// </summary>
        public static void PeakAndT50(double[] time, double[] value, double onset, out double peak, out double t50)
        {
            peak = double.NaN;
            t50 = double.NaN;
            double sum = 0;
            int n = 0;
            double max = double.NegativeInfinity;
            for (int i = 0; i < time.Length; i++)
            {
                if (time[i] < onset) { sum += value[i]; n++; }
                else if (value[i] > max) max = value[i];
            }
            if (double.IsNegativeInfinity(max)) return;
            var baseline = n > 0 ? sum / n : value[0];
            peak = max - baseline;
            var half = baseline + peak / 2;
            for (int i = 0; i < time.Length; i++)
            {
                if (time[i] >= onset && value[i] >= half)
                {
                    t50 = time[i] - onset;
                    return;
                }
            }
        }
    }

    /// <summary>A time span during which the stimulus valve was open.</summary>
    public struct OpenInterval
    {
        public double Start;
        public double End;
    }

    /// <summary>A label on the time axis (an odor change).</summary>
    public struct TimeLabel
    {
        public double Time;
        public string Text;
    }

    /// <summary>
    /// Collects what the calibration UI shows: the current odor and phase, the valve state, the PID
    /// signal, the flows, and the PID trace around every valve opening. Updated from the device
    /// threads; read by the visualizers on the UI thread under <see cref="Sync"/>.
    /// </summary>
    public sealed class CalibrationRecorder
    {
        public const double KeepSeconds = 330;
        public const int EndValvePhase = 1;
        public const int OdorValvePhase = 2;

        readonly object sync = new object();
        readonly RollingSeries pid = new RollingSeries();
        readonly RollingSeries odorFlow = new RollingSeries();
        readonly RollingSeries odorTarget = new RollingSeries();
        readonly RollingSeries carrierFlow = new RollingSeries();
        readonly RollingSeries carrierTarget = new RollingSeries();
        readonly List<OpenInterval> intervals = new List<OpenInterval>();
        readonly List<TimeLabel> labels = new List<TimeLabel>();
        readonly Dictionary<int, int> endValves = new Dictionary<int, int>();
        readonly Dictionary<int, int> odorValves = new Dictionary<int, int>();
        readonly Dictionary<long, double> targets = new Dictionary<long, double>();
        readonly Dictionary<long, List<RepeatTrace>> repeats = new Dictionary<long, List<RepeatTrace>>();
        readonly List<RepeatTrace> active = new List<RepeatTrace>();

        public object Sync { get { return sync; } }

        public CalibrationSchedule Schedule { get; private set; }
        public bool HasOdor { get; private set; }
        public OdorChannelKey CurrentOdor { get; private set; }
        public int Phase { get; private set; }
        public bool StimulusOpen { get; private set; }
        public double StimulusOpenedAt { get; private set; }
        public double LatestTime { get; private set; }
        public double Flowmeter { get; private set; }
        public bool HasFlowmeter { get; private set; }

        /// <summary>The channel picked in the odor table (UI thread only); the aligned strip scrolls to it.</summary>
        public OdorChannelKey SelectedChannel { get; private set; }

        /// <summary>Increases every time a channel is picked, so each pick scrolls once.</summary>
        public int SelectionVersion { get; private set; }

        public void Select(OdorChannelKey key)
        {
            SelectedChannel = key;
            SelectionVersion++;
        }

        public RollingSeries Pid { get { return pid; } }
        public RollingSeries OdorFlow { get { return odorFlow; } }
        public RollingSeries OdorTarget { get { return odorTarget; } }
        public RollingSeries CarrierFlow { get { return carrierFlow; } }
        public RollingSeries CarrierTarget { get { return carrierTarget; } }
        public IList<OpenInterval> Intervals { get { return intervals; } }
        public IList<TimeLabel> Labels { get { return labels; } }

        public CalibrationRecorder()
        {
            Flowmeter = double.NaN;
        }

        static long RepeatKey(OdorChannelKey key, int phase)
        {
            return ((long)phase << 32) | ((long)key.Olfactometer << 16) | (uint)key.Channel;
        }

        static long TargetKey(int olfactometer, int channel)
        {
            return ((long)olfactometer << 16) | (uint)channel;
        }

        /// <summary>The repeats recorded for one channel and phase (empty if none). Call under <see cref="Sync"/>.</summary>
        public IList<RepeatTrace> GetRepeats(OdorChannelKey key, int phase)
        {
            List<RepeatTrace> list;
            return repeats.TryGetValue(RepeatKey(key, phase), out list) ? list : (IList<RepeatTrace>)new RepeatTrace[0];
        }

        /// <summary>Valve openings counted toward progress (at most the scheduled repeats per channel and phase). Call under <see cref="Sync"/>.</summary>
        public int StepsDone()
        {
            if (Schedule == null) return 0;
            var done = 0;
            foreach (var channel in Schedule.OdorChannels)
            {
                for (int phase = EndValvePhase; phase <= OdorValvePhase; phase++)
                {
                    done += Math.Min(Schedule.Repeats, GetRepeats(channel.Key, phase).Count);
                }
            }
            return done;
        }

        public void SetSchedule(CalibrationSchedule schedule)
        {
            lock (sync) Schedule = schedule;
        }

        public void OnOdor(int olfactometer, OlfactometerChannelConfig config)
        {
            if (config == null) return;
            lock (sync)
            {
                CurrentOdor = new OdorChannelKey(olfactometer, config.ChannelIndex);
                HasOdor = true;
                var label = new TimeLabel { Time = LatestTime, Text = CurrentOdor + " " + (string.IsNullOrEmpty(config.Odorant) ? "" : config.Odorant) };
                labels.Add(label);
                UpdateStimulus(LatestTime);
            }
        }

        public void OnSoftwareEvent(SoftwareEvent softwareEvent)
        {
            if (softwareEvent == null || softwareEvent.Name != "IsEndValveCalibration") return;
            bool endValve;
            try { endValve = Convert.ToBoolean(softwareEvent.Data); }
            catch (Exception) { return; }
            lock (sync)
            {
                Phase = endValve ? EndValvePhase : OdorValvePhase;
                UpdateStimulus(LatestTime);
            }
        }

        public void OnPid(double time, double value)
        {
            lock (sync)
            {
                if (time > LatestTime) LatestTime = time;
                pid.Add(time, value, KeepSeconds);
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    active[i].Add(time, value);
                    if (active[i].Complete) active.RemoveAt(i);
                }
            }
        }

        public void OnFlowmeter(double value)
        {
            lock (sync)
            {
                Flowmeter = value;
                HasFlowmeter = true;
            }
        }

        public void OnOlfactometerMessage(int olfactometer, HarpMessage message)
        {
            if (message == null || message.Error) return;
            if (message.MessageType == MessageType.Read) return;
            var address = message.Address;
            lock (sync)
            {
                var time = message.IsTimestamped ? message.GetTimestamp() : LatestTime;
                if (address == Harp.Olfactometer.EndValveState.Address)
                {
                    endValves[olfactometer] = (int)Harp.Olfactometer.EndValveState.GetPayload(message);
                    UpdateStimulus(time);
                }
                else if (address == Harp.Olfactometer.OdorValveState.Address)
                {
                    odorValves[olfactometer] = (int)Harp.Olfactometer.OdorValveState.GetPayload(message);
                    UpdateStimulus(time);
                }
                else if (address == Harp.Olfactometer.ChannelsTargetFlow.Address && message.MessageType == MessageType.Write)
                {
                    var payload = Harp.Olfactometer.ChannelsTargetFlow.GetPayload(message);
                    targets[TargetKey(olfactometer, 0)] = payload.Channel0;
                    targets[TargetKey(olfactometer, 1)] = payload.Channel1;
                    targets[TargetKey(olfactometer, 2)] = payload.Channel2;
                    targets[TargetKey(olfactometer, 3)] = payload.Channel3;
                    targets[TargetKey(olfactometer, 4)] = payload.Channel4;
                }
                else
                {
                    var channel = ActualFlowChannel(address);
                    if (channel < 0) return;
                    var flow = (double)message.GetPayloadSingle();
                    if (olfactometer == 0 && channel == 3)
                    {
                        carrierFlow.Add(time, flow, KeepSeconds);
                        carrierTarget.Add(time, Target(0, 3), KeepSeconds);
                    }
                    if (HasOdor && olfactometer == CurrentOdor.Olfactometer && channel == CurrentOdor.Channel)
                    {
                        odorFlow.Add(time, flow, KeepSeconds);
                        odorTarget.Add(time, Target(olfactometer, channel), KeepSeconds);
                    }
                }
            }
        }

        double Target(int olfactometer, int channel)
        {
            double value;
            return targets.TryGetValue(TargetKey(olfactometer, channel), out value) ? value : double.NaN;
        }

        static int ActualFlowChannel(int address)
        {
            if (address == Harp.Olfactometer.Channel0ActualFlow.Address) return 0;
            if (address == Harp.Olfactometer.Channel1ActualFlow.Address) return 1;
            if (address == Harp.Olfactometer.Channel2ActualFlow.Address) return 2;
            if (address == Harp.Olfactometer.Channel3ActualFlow.Address) return 3;
            if (address == Harp.Olfactometer.Channel4ActualFlow.Address) return 4;
            return -1;
        }

        // The stimulus is the end valve in phase 1 and the current odor's valve in phase 2.
        // Every opening while an odor is set starts a repeat, so a valve that opens twice shows twice.
        void UpdateStimulus(double time)
        {
            var open = false;
            if (HasOdor && Phase == EndValvePhase)
            {
                foreach (var state in endValves.Values) open |= state != 0;
            }
            else if (HasOdor && Phase == OdorValvePhase)
            {
                int state;
                open = odorValves.TryGetValue(CurrentOdor.Olfactometer, out state) && (state & (1 << CurrentOdor.Channel)) != 0;
            }
            if (open == StimulusOpen) return;
            StimulusOpen = open;
            if (open)
            {
                StimulusOpenedAt = time;
                intervals.Add(new OpenInterval { Start = time, End = double.NaN });
                var trace = new RepeatTrace(time);
                var t = new List<double>();
                var v = new List<double>();
                pid.CopyRange(time - RepeatTrace.Before, time, t, v);
                for (int i = 0; i < t.Count; i++) trace.Add(t[i], v[i]);
                List<RepeatTrace> list;
                var key = RepeatKey(CurrentOdor, Phase);
                if (!repeats.TryGetValue(key, out list))
                {
                    list = new List<RepeatTrace>();
                    repeats.Add(key, list);
                }
                list.Add(trace);
                active.Add(trace);
            }
            else if (intervals.Count > 0)
            {
                var last = intervals[intervals.Count - 1];
                last.End = time;
                intervals[intervals.Count - 1] = last;
            }
            var limit = LatestTime - KeepSeconds;
            var cut = 0;
            while (cut < intervals.Count && !double.IsNaN(intervals[cut].End) && intervals[cut].End < limit) cut++;
            if (cut > 0) intervals.RemoveRange(0, cut);
            cut = 0;
            while (cut < labels.Count - 1 && labels[cut + 1].Time < limit) cut++;
            if (cut > 0) labels.RemoveRange(0, cut);
        }
    }

    /// <summary>Draws from the latest recorder on every frame tick, in its own ImGui ID scope.</summary>
    static class RecorderDrawing
    {
        public static IObservable<TTick> Draw<TTick>(IObservable<TTick> frames, IObservable<CalibrationRecorder> recorder, Func<bool> visible, Action<CalibrationRecorder> draw)
        {
            return Observable.Defer(() =>
            {
                CalibrationRecorder current = null;
                var scopeId = Core.Design.ImGuiWidgets.NewScopeId();
                return Observable.Using(
                    () => recorder.Subscribe(value => current = value),
                    _ => frames.Do(tick =>
                    {
                        Core.Design.ImGuiDpi.Apply();
                        if (!visible()) return;
                        Hexa.NET.ImGui.ImGui.PushID(scopeId);
                        try { draw(current); }
                        finally { Hexa.NET.ImGui.ImGui.PopID(); }
                    }));
            });
        }
    }

    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Records the calibration for the UI: current odor and phase, valve openings, PID, flows, and the PID around each opening. Emits the recorder once. Source1 = schedule, Source2 = current odor, Source3 = software events, Source4 = olfactometer hub events, Source5 = analog input events, Source6 = flowmeter volumetric flow (optional).")]
    public class RecordCalibration
    {
        [Description("The analog input channel of the PID (0 to 3).")]
        public int PidChannel { get; set; }

        public IObservable<CalibrationRecorder> Process(
            IObservable<CalibrationSchedule> schedule,
            IObservable<Tuple<int, OlfactometerChannelConfig>> odor,
            IObservable<SoftwareEvent> softwareEvents,
            IObservable<Tuple<int, HarpMessage>> olfactometerEvents,
            IObservable<HarpMessage> analogEvents)
        {
            return Process(schedule, odor, softwareEvents, olfactometerEvents, analogEvents, Observable.Never<double>());
        }

        public IObservable<CalibrationRecorder> Process(
            IObservable<CalibrationSchedule> schedule,
            IObservable<Tuple<int, OlfactometerChannelConfig>> odor,
            IObservable<SoftwareEvent> softwareEvents,
            IObservable<Tuple<int, HarpMessage>> olfactometerEvents,
            IObservable<HarpMessage> analogEvents,
            IObservable<double> flowmeter)
        {
            return Observable.Create<CalibrationRecorder>(observer =>
            {
                var recorder = new CalibrationRecorder();
                var channel = PidChannel;
                var subscriptions = new CompositeDisposable();
                subscriptions.Add(schedule.Subscribe(recorder.SetSchedule, observer.OnError));
                subscriptions.Add(odor.Subscribe(value => recorder.OnOdor(value.Item1, value.Item2), observer.OnError));
                subscriptions.Add(softwareEvents.Subscribe(recorder.OnSoftwareEvent, observer.OnError));
                subscriptions.Add(olfactometerEvents.Subscribe(value => recorder.OnOlfactometerMessage(value.Item1, value.Item2), observer.OnError));
                subscriptions.Add(analogEvents.Subscribe(message =>
                {
                    if (message == null || message.Error || message.Address != Harp.AnalogInput.AnalogData.Address || !message.IsTimestamped) return;
                    var payload = Harp.AnalogInput.AnalogData.GetPayload(message);
                    double value;
                    switch (channel)
                    {
                        case 1: value = payload.Channel1; break;
                        case 2: value = payload.Channel2; break;
                        case 3: value = payload.Channel3; break;
                        default: value = payload.Channel0; break;
                    }
                    recorder.OnPid(message.GetTimestamp(), value);
                }, observer.OnError));
                subscriptions.Add(flowmeter.Subscribe(recorder.OnFlowmeter, observer.OnError));
                observer.OnNext(recorder);
                return subscriptions;
            });
        }
    }
}
