from typing import Literal, Self

import aind_behavior_services.rig.aind_manipulator as man
from aind_behavior_services import rig
from aind_behavior_services.rig import harp
from aind_behavior_services.rig import olfactometer as oc
from pydantic import Field, model_validator

from . import __semver__


class AlicatFlowmeter(rig.Device):
    device_type: Literal["AlicatFlowmeter"] = "AlicatFlowmeter"
    port_name: str = Field(description="Device port name")
    device_id: str = Field(default="A", description="Alicat device ID")
    pooling_period: float = Field(default=0.2, gt=0, description="Device pooling interval in seconds")


class OlfactometerCalibrationRig(rig.Rig):
    version: Literal[__semver__] = __semver__
    harp_olfactometer: oc.Olfactometer = Field(title="Olfactometer device")
    harp_olfactometer_extension: list[oc.Olfactometer] = Field(
        default_factory=list,
        description="A collection of subordinate olfactometers that can be added to increase the number of independently delivered odors. The order of the list determines the order by which odors are numbered",
    )
    harp_analog_input: harp.HarpAnalogInput = Field(title="Analog input device")
    harp_clock_generator: harp.HarpWhiteRabbit = Field(title="Clock generator device")
    harp_manipulator: man.AindManipulator = Field(description="Manipulator")
    flowmeter: AlicatFlowmeter | None = Field(default=None, description="Alicat flowmeter device")

    @model_validator(mode="after")
    def _validate_olfactometer_configuration(self) -> Self:
        # The valve that opens is chosen by channel_index, so it must agree with the key the channel is listed under.
        for index, olfactometer in enumerate([self.harp_olfactometer, *self.harp_olfactometer_extension]):
            for key, channel in olfactometer.calibration.channel_config.items():
                if int(key) != int(channel.channel_index):
                    raise ValueError(
                        f"Olfactometer {index}: channel {int(key)} has channel_index {int(channel.channel_index)}. They must match."
                    )

        for olfactometer in self.harp_olfactometer_extension:
            for channel in olfactometer.calibration.channel_config.values():
                if channel.channel_type != oc.OlfactometerChannelType.ODOR:
                    raise ValueError(
                        f"All channels in olfactometer extensions must be of type 'Odor'. Found channel with type {channel.channel_type} in olfactometer {olfactometer}"
                    )

        c3 = self.harp_olfactometer.calibration.channel_config.get(oc.OlfactometerChannel.Channel3, None)
        if c3 is not None and c3.channel_type != oc.OlfactometerChannelType.CARRIER:
            raise ValueError(
                f"Channel 3 of the main olfactometer must be configured as 'Carrier'. Found type {c3.channel_type}"
            )

        return self
