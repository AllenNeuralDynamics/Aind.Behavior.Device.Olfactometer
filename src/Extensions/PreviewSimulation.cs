using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using AindBehaviorDeviceOlfactometerDataSchema;
using AllenNeuralDynamics.AindBehaviorServices.DataTypes;
using AllenNeuralDynamics.AindManipulator;
using Bonsai;
using Bonsai.Harp;

namespace AllenNeuralDynamics.OlfactometerCalibration.Preview
{
    /// <summary>A synthetic Alicat flowmeter reading (the members the visualizers use).</summary>
    public sealed class FlowmeterSample
    {
        public double VolumetricFlowRate { get; set; }
        public double MassFlowRate { get; set; }
        public double AbsolutePressure { get; set; }
        public double Temperature { get; set; }
    }

    /// <summary>
    /// Synthetic olfactometer, PID, flowmeter and manipulator data for previewing the calibration
    /// visualizers without hardware (see VisualizersPreview.bonsai). Not used by the task.
    /// </summary>
    /// <remarks>
    /// One clock drives everything. On start it plays the calibration schedule (odor channels ×
    /// phases × repeats, with the task's on and off times), as CalibrationLogic.bonsai does, and
    /// answers with the device echoes: valve states, target and actual flows. The PID follows each
    /// opening with a first-order rise and decay. Each member is a hot stream; select it with
    /// MemberSelector and flatten it with Merge.
    /// </remarks>
    public sealed class PreviewSimulation : IDisposable
    {
        const double SampleInterval = 0.001;
        const double FlowInterval = 0.1;
        const double HarpOffset = 263000;

        readonly Subject<SoftwareEvent> softwareEvents = new Subject<SoftwareEvent>();
        readonly Subject<Tuple<int, OlfactometerChannelConfig>> odor = new Subject<Tuple<int, OlfactometerChannelConfig>>();
        readonly Subject<Tuple<int, HarpMessage>> olfactometerEvents = new Subject<Tuple<int, HarpMessage>>();
        readonly Subject<HarpMessage> analogEvents = new Subject<HarpMessage>();
        readonly Subject<Bonsai.Harp.Timestamped<FlowmeterSample>> flowmeter = new Subject<Bonsai.Harp.Timestamped<FlowmeterSample>>();
        readonly Subject<bool> finished = new Subject<bool>();
        readonly CompositeDisposable disposables = new CompositeDisposable();
        readonly object sync = new object();
        readonly Random random;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<KeyValuePair<double, Action>> script = new List<KeyValuePair<double, Action>>();
        readonly List<OdorChannelInfo> channels;
        readonly Dictionary<OdorChannelKey, OlfactometerChannelConfig> configs = new Dictionary<OdorChannelKey, OlfactometerChannelConfig>();
        readonly CalibrationSchedule schedule;
        readonly int olfactometerCount;
        readonly bool hasFlowmeter;
        readonly bool stallOnce;

        double simTime;
        double nextFlow;
        double pid;
        double response;
        bool started;
        bool running;
        int scriptIndex;
        readonly int[] endValves;
        readonly int[] odorValves;
        readonly double[,] targetFlow;
        OdorChannelKey current;
        bool hasCurrent;

        public PreviewSimulation(OlfactometerCalibrationRig rig, OlfactometerCalibrationParameters parameters, int seed, bool stallOnce)
        {
            random = new Random(seed);
            this.stallOnce = stallOnce;
            schedule = CalibrationSchedule.Create(rig, parameters);
            channels = new List<OdorChannelInfo>(schedule.OdorChannels);
            olfactometerCount = 1 + (rig.HarpOlfactometerExtension == null ? 0 : rig.HarpOlfactometerExtension.Count);
            hasFlowmeter = rig.Flowmeter != null;
            endValves = new int[olfactometerCount];
            odorValves = new int[olfactometerCount];
            targetFlow = new double[olfactometerCount, 5];
            var olfactometers = new List<Olfactometer> { rig.HarpOlfactometer };
            if (rig.HarpOlfactometerExtension != null) olfactometers.AddRange(rig.HarpOlfactometerExtension);
            for (int i = 0; i < olfactometers.Count; i++)
            {
                if (olfactometers[i] == null || olfactometers[i].Calibration == null || olfactometers[i].Calibration.ChannelConfig == null) continue;
                foreach (var pair in olfactometers[i].Calibration.ChannelConfig)
                {
                    if (pair.Value != null) configs[new OdorChannelKey(i, pair.Value.ChannelIndex)] = pair.Value;
                }
            }

            Manipulator = CreateManipulator();
            disposables.Add(Observable.Interval(TimeSpan.FromMilliseconds(10)).Subscribe(_ => Step()));
        }

        public IObservable<SoftwareEvent> SoftwareEvents { get { return softwareEvents; } }
        public IObservable<Tuple<int, OlfactometerChannelConfig>> Odor { get { return odor; } }
        public IObservable<Tuple<int, HarpMessage>> OlfactometerEvents { get { return olfactometerEvents; } }
        public IObservable<HarpMessage> AnalogEvents { get { return analogEvents; } }
        public IObservable<Bonsai.Harp.Timestamped<FlowmeterSample>> Flowmeter { get { return flowmeter; } }
        public IObservable<bool> Finished { get { return finished; } }
        public ManipulatorChannel Manipulator { get; private set; }

        double Now { get { return HarpOffset + simTime; } }

        /// <summary>Starts the calibration schedule (once).</summary>
        public void Start()
        {
            lock (sync)
            {
                if (started) return;
                started = true;
                running = true;
                BuildScript(simTime + 0.5);
            }
        }

        /// <summary>Stops the schedule and closes the valves.</summary>
        public void Stop()
        {
            lock (sync)
            {
                if (!running) return;
                running = false;
                script.Clear();
                scriptIndex = 0;
                for (int i = 0; i < olfactometerCount; i++)
                {
                    SetEndValves(i, 0);
                    SetOdorValves(i, 0);
                }
            }
        }

        void At(double time, Action action)
        {
            script.Add(new KeyValuePair<double, Action>(time, action));
        }

        // The same sequence as CalibrationLogic.bonsai: phase 1 arms each odor and toggles the end
        // valves; phase 2 opens the end valves and toggles each odor valve.
        void BuildScript(double t)
        {
            var on = schedule.TimeOn;
            var off = schedule.TimeOff;
            var repeats = schedule.Repeats;
            for (int phase = 1; phase <= 2; phase++)
            {
                var endValve = phase == 1;
                At(t, () => Software("IsEndValveCalibration", endValve));
                foreach (var channel in channels)
                {
                    var key = channel.Key;
                    At(t, () => SelectOdor(key));
                    if (phase == 1)
                    {
                        At(t, () => SetOdorValves(key.Olfactometer, 1 << key.Channel));
                        t += 0.5;
                        for (int r = 0; r < repeats; r++)
                        {
                            At(t, () => SetEndValves(0, 1));
                            At(t + on, () => SetEndValves(0, 0));
                            t += on + off;
                        }
                        if (stallOnce && channel == channels[channels.Count - 1])
                        {
                            // A valve command held back until the next order: it goes out late, so the
                            // valve opens one extra time just before the next order.
                            At(t, () => SetEndValves(0, 1));
                            At(t + 0.003, () => SetEndValves(0, 0));
                            t += 0.5;
                        }
                        At(t, () => SetOdorValves(key.Olfactometer, 0));
                    }
                    else
                    {
                        At(t, () => SetEndValves(0, 1));
                        t += 0.5;
                        for (int r = 0; r < repeats; r++)
                        {
                            At(t, () => SetOdorValves(key.Olfactometer, 1 << key.Channel));
                            At(t + on, () => SetOdorValves(key.Olfactometer, 0));
                            t += on + off;
                        }
                        At(t, () => SetEndValves(0, 0));
                    }
                    t += 0.5;
                }
            }
            At(t + 1, () =>
            {
                running = false;
                finished.OnNext(true);
            });
        }

        void Software(string name, object data)
        {
            softwareEvents.OnNext(new SoftwareEvent { Name = name, Data = data, Timestamp = Now });
        }

        void SelectOdor(OdorChannelKey key)
        {
            OlfactometerChannelConfig config;
            if (!configs.TryGetValue(key, out config)) return;
            current = key;
            hasCurrent = true;
            odor.OnNext(Tuple.Create(key.Olfactometer, config));
            Software("OdorChannel", key.ToString());
            // Odor channel at its flow, carrier at the rest of the full flow.
            for (int ch = 0; ch < 5; ch++) targetFlow[key.Olfactometer, ch] = 0;
            targetFlow[key.Olfactometer, key.Channel] = config.FlowRate;
            targetFlow[0, 3] = Math.Max(0, schedule.FullFlowRate - config.FlowRate);
            EmitTargets(key.Olfactometer);
            if (key.Olfactometer != 0) EmitTargets(0);
        }

        void EmitTargets(int olfactometer)
        {
            var payload = new Harp.Olfactometer.ChannelsTargetFlowPayload(
                (float)targetFlow[olfactometer, 0], (float)targetFlow[olfactometer, 1], (float)targetFlow[olfactometer, 2],
                (float)targetFlow[olfactometer, 3], (float)targetFlow[olfactometer, 4]);
            olfactometerEvents.OnNext(Tuple.Create(olfactometer, Harp.Olfactometer.ChannelsTargetFlow.FromPayload(Now, MessageType.Write, payload)));
        }

        void SetEndValves(int olfactometer, int state)
        {
            endValves[olfactometer] = state;
            olfactometerEvents.OnNext(Tuple.Create(olfactometer, Harp.Olfactometer.EndValveState.FromPayload(Now, MessageType.Write, (Harp.Olfactometer.EndValves)state)));
        }

        void SetOdorValves(int olfactometer, int state)
        {
            odorValves[olfactometer] = state;
            olfactometerEvents.OnNext(Tuple.Create(olfactometer, Harp.Olfactometer.OdorValveState.FromPayload(Now, MessageType.Write, (Harp.Olfactometer.OdorValves)state)));
        }

        bool OdorReachesPid()
        {
            if (!hasCurrent || endValves[0] == 0) return false;
            return (odorValves[current.Olfactometer] & (1 << current.Channel)) != 0;
        }

        double Gaussian()
        {
            var u1 = 1.0 - random.NextDouble();
            var u2 = random.NextDouble();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        void Step()
        {
            lock (sync)
            {
                var target = clock.Elapsed.TotalSeconds;
                while (simTime + SampleInterval <= target)
                {
                    simTime += SampleInterval;
                    while (scriptIndex < script.Count && script[scriptIndex].Key <= simTime)
                    {
                        script[scriptIndex].Value();
                        scriptIndex++;
                    }

                    // PID: first-order rise (tau 30-80 ms by channel) and slower decay; amplitude by channel.
                    var index = hasCurrent ? channels.FindIndex(c => c.Key.Equals(current)) : 0;
                    var tau = 0.03 + 0.01 * (Math.Max(0, index) % 6);
                    var amplitude = 0.8 + 0.35 * (Math.Max(0, index) % 5);
                    var drive = OdorReachesPid() ? amplitude : 0;
                    var rate = drive > response ? tau : tau * 3;
                    response += (drive - response) * SampleInterval / rate;
                    pid = 0.1 + 0.02 * Math.Sin(simTime / 40) + response + 0.002 * Gaussian();
                    var counts = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(pid * 1000)));
                    analogEvents.OnNext(Harp.AnalogInput.AnalogData.FromPayload(Now, MessageType.Event, new Harp.AnalogInput.AnalogDataPayload(counts, 0, 0, 0)));

                    if (simTime >= nextFlow)
                    {
                        nextFlow = simTime + FlowInterval;
                        EmitFlows();
                    }
                }
            }
        }

        void EmitFlows()
        {
            double total = 0;
            for (int o = 0; o < olfactometerCount; o++)
            {
                for (int ch = 0; ch < 5; ch++)
                {
                    var flow = Math.Max(0, targetFlow[o, ch] * (1 + 0.004 * Gaussian()) + 0.3 * Gaussian());
                    if (ch < 3 || o == 0) total += targetFlow[o, ch];
                    var message = ActualFlow(ch, (float)flow);
                    if (message != null) olfactometerEvents.OnNext(Tuple.Create(o, message));
                }
            }
            if (hasFlowmeter)
            {
                var sample = new FlowmeterSample
                {
                    VolumetricFlowRate = Math.Max(0, (targetFlow[0, 3] + (hasCurrent ? targetFlow[current.Olfactometer, current.Channel] : 0)) * (1 + 0.003 * Gaussian())),
                    MassFlowRate = 0,
                    AbsolutePressure = 14.7 + 0.01 * Gaussian(),
                    Temperature = 22 + 0.05 * Gaussian()
                };
                sample.MassFlowRate = sample.VolumetricFlowRate * 0.98;
                flowmeter.OnNext(Bonsai.Harp.Timestamped.Create(sample, Now));
            }
        }

        HarpMessage ActualFlow(int channel, float flow)
        {
            switch (channel)
            {
                case 0: return Harp.Olfactometer.Channel0ActualFlow.FromPayload(Now, MessageType.Event, flow);
                case 1: return Harp.Olfactometer.Channel1ActualFlow.FromPayload(Now, MessageType.Event, flow);
                case 2: return Harp.Olfactometer.Channel2ActualFlow.FromPayload(Now, MessageType.Event, flow);
                case 3: return Harp.Olfactometer.Channel3ActualFlow.FromPayload(Now, MessageType.Event, flow);
                case 4: return Harp.Olfactometer.Channel4ActualFlow.FromPayload(Now, MessageType.Event, flow);
                default: return null;
            }
        }

        // A manipulator that answers the UI: moves towards MoveTo/MoveBy targets, homes and stops.
        ManipulatorChannel CreateManipulator()
        {
            var manipulator = new ManipulatorChannel("PreviewManipulator");
            var position = new double[4];
            var target = new double[4];
            var homed = false;
            var homing = 0.0;
            disposables.Add(manipulator.Commands.Subscribe(command =>
            {
                lock (position)
                {
                    var p = command.Position;
                    switch (command.Kind)
                    {
                        case ManipulatorCommandKind.Stop: Array.Copy(position, target, 4); homing = 0; break;
                        case ManipulatorCommandKind.Home: homing = 1.5; break;
                        case ManipulatorCommandKind.GoToInitialPosition: target = new double[] { 10, 5, 5, 2 }; break;
                        case ManipulatorCommandKind.MoveTo: target = new[] { p.X, p.Y1, p.Y2, p.Z }; break;
                        case ManipulatorCommandKind.MoveBy: target = new[] { target[0] + p.X, target[1] + p.Y1, target[2] + p.Y2, target[3] + p.Z }; break;
                    }
                }
            }));
            disposables.Add(Observable.Interval(TimeSpan.FromMilliseconds(50)).Subscribe(_ =>
            {
                bool moving;
                lock (position)
                {
                    if (homing > 0)
                    {
                        homing -= 0.05;
                        for (int i = 0; i < 4; i++) target[i] = 0;
                        if (homing <= 0) homed = true;
                    }
                    moving = false;
                    for (int i = 0; i < 4; i++)
                    {
                        var step = Math.Max(-0.25, Math.Min(0.25, target[i] - position[i]));
                        position[i] += step;
                        moving |= Math.Abs(step) > 1e-9;
                    }
                }
                manipulator.Publish(new ManipulatorState(
                    new ManipulatorPosition { X = position[0], Y1 = position[1], Y2 = position[2], Z = position[3] },
                    moving, homed, homing > 0, null));
            }));
            return manipulator;
        }

        public void Dispose()
        {
            disposables.Dispose();
        }
    }

    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Creates synthetic olfactometer, PID, flowmeter and manipulator streams for previewing the calibration visualizers without hardware. Source1 = (rig, task parameters); Source2 = start; Source3 = end. For previews only.")]
    public class CreatePreviewSimulation
    {
        [Description("The seed of the synthetic noise.")]
        public int Seed { get; set; }

        [Description("Emulates a valve command held back until the next order once (an extra opening on the last odor of phase 1), to check how the UI shows it.")]
        public bool StallOnce { get; set; }

        public IObservable<PreviewSimulation> Process<TStart>(
            IObservable<Tuple<OlfactometerCalibrationRig, OlfactometerCalibrationParameters>> schemas,
            IObservable<TStart> start,
            IObservable<bool> end)
        {
            var seed = Seed;
            var stall = StallOnce;
            return schemas.Take(1).SelectMany(value => Observable.Using(
                () => new PreviewSimulation(value.Item1, value.Item2, seed, stall),
                simulation => Observable.Using(
                    () => new CompositeDisposable(
                        start.Subscribe(_ => simulation.Start()),
                        end.Where(x => x).Subscribe(_ => simulation.Stop())),
                    _ => Observable.Return(simulation).Concat(Observable.Never<PreviewSimulation>()))));
        }
    }
}
