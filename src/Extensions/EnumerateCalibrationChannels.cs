using Bonsai;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive.Linq;
using AindBehaviorDeviceOlfactometerDataSchema;

[Combinator]
[Description("Lists the odor channels to calibrate as (olfactometer index, channel config): the main olfactometer is 0, extensions follow in order.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class EnumerateCalibrationChannels
{
    public static IList<Tuple<int, OlfactometerChannelConfig>> Enumerate(OlfactometerCalibrationRig rig)
    {
        var channels = new List<Tuple<int, OlfactometerChannelConfig>>();
        var olfactometers = new List<Olfactometer>();
        olfactometers.Add(rig.HarpOlfactometer);
        if (rig.HarpOlfactometerExtension != null) olfactometers.AddRange(rig.HarpOlfactometerExtension);
        for (int index = 0; index < olfactometers.Count; index++)
        {
            var olfactometer = olfactometers[index];
            if (olfactometer == null || olfactometer.Calibration == null || olfactometer.Calibration.ChannelConfig == null) continue;
            foreach (var entry in olfactometer.Calibration.ChannelConfig)
            {
                // The valve that opens comes from ChannelIndex, so it must agree with the channel it is listed under.
                if ((int)entry.Key != entry.Value.ChannelIndex)
                {
                    throw new InvalidOperationException(string.Format(
                        "Olfactometer {0}: channel {1} has channel_index {2}. They must match.",
                        index, (int)entry.Key, entry.Value.ChannelIndex));
                }
                if (entry.Value.ChannelType != OlfactometerChannelType.Odor) continue;
                channels.Add(Tuple.Create(index, entry.Value));
            }
        }
        return channels;
    }

    public IObservable<IList<Tuple<int, OlfactometerChannelConfig>>> Process(IObservable<OlfactometerCalibrationRig> source)
    {
        return source.Select(rig => Enumerate(rig));
    }
}
