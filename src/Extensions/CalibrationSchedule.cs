using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive.Linq;
using AindBehaviorDeviceOlfactometerDataSchema;
using Bonsai;

namespace AllenNeuralDynamics.OlfactometerCalibration
{
    /// <summary>
    /// Identifies one channel of one olfactometer: 0 is the main olfactometer, then the
    /// extensions in the order of the rig's list.
    /// </summary>
    public struct OdorChannelKey : IEquatable<OdorChannelKey>
    {
        public readonly int Olfactometer;
        public readonly int Channel;

        public OdorChannelKey(int olfactometer, int channel)
        {
            Olfactometer = olfactometer;
            Channel = channel;
        }

        public bool Equals(OdorChannelKey other)
        {
            return Olfactometer == other.Olfactometer && Channel == other.Channel;
        }

        public override bool Equals(object obj)
        {
            return obj is OdorChannelKey && Equals((OdorChannelKey)obj);
        }

        public override int GetHashCode()
        {
            return Olfactometer * 31 + Channel;
        }

        public override string ToString()
        {
            return Olfactometer + "·" + Channel;
        }

        /// <summary>The label used where there is room, e.g. "Olfactometer: 0  Odor: 1".</summary>
        public string LongName
        {
            get { return "Olfactometer: " + Olfactometer + "  Odor: " + Channel; }
        }
    }

    /// <summary>
    /// One channel of the rig as the UI shows it: its name, dilution and flow, and whether it is
    /// calibrated (odor channels) or not (the carrier).
    /// </summary>
    public sealed class OdorChannelInfo
    {
        public OdorChannelKey Key { get; set; }
        public string Odorant { get; set; }
        public double? Dilution { get; set; }
        public double FlowRate { get; set; }
        public double FlowRateCapacity { get; set; }
        public bool IsOdor { get; set; }

        /// <summary>The odorant, or a placeholder when the rig leaves it empty.</summary>
        public string DisplayName
        {
            get { return string.IsNullOrEmpty(Odorant) ? "(unnamed)" : Odorant; }
        }

        /// <summary>The dilution in %v/v as a short text ("—" when not set).</summary>
        public string DilutionText
        {
            get
            {
                if (!Dilution.HasValue || Dilution.Value <= 0) return "—";
                return Dilution.Value.ToString("0.###") + " %";
            }
        }
    }

    /// <summary>
    /// What the calibration will do, from the rig and the task parameters: the odor channels in run
    /// order, the number of repeats and the on and off times.
    /// </summary>
    public sealed class CalibrationSchedule
    {
        public const int PhaseCount = 2;

        readonly List<OdorChannelInfo> allChannels = new List<OdorChannelInfo>();
        readonly List<OdorChannelInfo> odorChannels = new List<OdorChannelInfo>();

        /// <summary>Every configured channel, carrier included, in rig order.</summary>
        public IList<OdorChannelInfo> AllChannels { get { return allChannels; } }

        /// <summary>The odor channels, in the order the calibration runs them.</summary>
        public IList<OdorChannelInfo> OdorChannels { get { return odorChannels; } }

        public int Repeats { get; private set; }
        public double TimeOn { get; private set; }
        public double TimeOff { get; private set; }
        public double FullFlowRate { get; private set; }

        /// <summary>Valve openings in the whole calibration: odor channels × phases × repeats.</summary>
        public int TotalSteps
        {
            get { return odorChannels.Count * PhaseCount * Repeats; }
        }

        /// <summary>Estimated seconds left once <paramref name="stepsDone"/> openings are done.</summary>
        public double EstimatedSecondsLeft(int stepsDone)
        {
            return Math.Max(0, TotalSteps - stepsDone) * (TimeOn + TimeOff);
        }

        public OdorChannelInfo Find(OdorChannelKey key)
        {
            foreach (var channel in allChannels)
            {
                if (channel.Key.Equals(key)) return channel;
            }
            return null;
        }

        /// <summary>
        /// Builds the schedule. The order follows ChannelsToCalibrate in CalibrationLogic.bonsai:
        /// the main olfactometer, then the extensions, and each olfactometer's channels in the
        /// order of its channel configuration.
        /// </summary>
        public static CalibrationSchedule Create(OlfactometerCalibrationRig rig, OlfactometerCalibrationParameters parameters)
        {
            if (rig == null) throw new ArgumentNullException("rig");
            if (parameters == null) throw new ArgumentNullException("parameters");
            var schedule = new CalibrationSchedule();
            schedule.Repeats = parameters.NRepeatsPerStimulus;
            schedule.TimeOn = parameters.TimeOn;
            schedule.TimeOff = parameters.TimeOff;
            schedule.FullFlowRate = parameters.FullFlowRate;
            var olfactometers = new List<Olfactometer>();
            olfactometers.Add(rig.HarpOlfactometer);
            if (rig.HarpOlfactometerExtension != null) olfactometers.AddRange(rig.HarpOlfactometerExtension);
            for (int i = 0; i < olfactometers.Count; i++)
            {
                var olfactometer = olfactometers[i];
                if (olfactometer == null || olfactometer.Calibration == null || olfactometer.Calibration.ChannelConfig == null) continue;
                foreach (var pair in olfactometer.Calibration.ChannelConfig)
                {
                    var config = pair.Value;
                    if (config == null) continue;
                    var info = new OdorChannelInfo
                    {
                        Key = new OdorChannelKey(i, config.ChannelIndex),
                        Odorant = config.Odorant,
                        Dilution = config.OdorantDilution,
                        FlowRate = config.FlowRate,
                        FlowRateCapacity = (int)config.FlowRateCapacity,
                        IsOdor = config.ChannelType == OlfactometerChannelType.Odor
                    };
                    schedule.allChannels.Add(info);
                    if (info.IsOdor) schedule.odorChannels.Add(info);
                }
            }
            return schedule;
        }
    }

    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Builds the calibration schedule (odor channels in run order, repeats, on and off times) from the rig and the task parameters.")]
    public class CreateCalibrationSchedule
    {
        public IObservable<CalibrationSchedule> Process(IObservable<Tuple<OlfactometerCalibrationRig, OlfactometerCalibrationParameters>> source)
        {
            return source.Select(value => CalibrationSchedule.Create(value.Item1, value.Item2));
        }
    }
}
