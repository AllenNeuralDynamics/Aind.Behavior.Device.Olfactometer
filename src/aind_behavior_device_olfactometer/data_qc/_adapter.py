import re

import pandas as pd
from aind_behavior_services.rig.olfactometer import OlfactometerChannelConfig
from contraqctor.contract.harp import HarpDevice

from ..analysis.models import DeviceData, RawSession
from ..data_contract.v0_2_0 import OlfactometerDataset
from ..task_logic import OlfactometerCalibrationParameters


def raw_session_from_dataset(dataset: OlfactometerDataset) -> RawSession:
    behavior = dataset.behavior
    odor_events = behavior.software_events.odor_channel.data["data"]
    odor_channels = pd.DataFrame(
        {
            "device_index": odor_events.apply(lambda x: x["Item1"]),
            "config": odor_events.apply(lambda x: OlfactometerChannelConfig.model_validate(x["Item2"])),
        }
    )
    # EndSession.json is missing or empty when the session was not closed properly; that is a check, not an error.
    end_session = behavior.logs.end_session.load()
    return RawSession(
        pid=_event_column(behavior.harp_analog_input.analog_data.data, "channel0"),
        devices={index: _device_data(device) for index, device in _olfactometers(dataset).items()},
        odor_channels=odor_channels,
        end_valve_mode=behavior.software_events.is_end_valve_calibration.data["data"].astype(bool),
        task_parameters=_task_parameters(dataset),
        has_end_session=end_session.has_data and not end_session.data.empty,
    )


def _olfactometers(dataset: OlfactometerDataset) -> dict[int, HarpDevice]:
    behavior = dataset.behavior
    devices = {0: behavior.harp_olfactometer}
    # The extension devices are discovered from the files on disk when the map is loaded.
    extensions = behavior.harp_olfactometer_extension.load()
    for device in extensions:
        devices[int(re.search(r"OlfactometerExtension(\d+)", device.name).group(1))] = device
    return devices


def _device_data(device: HarpDevice) -> DeviceData:
    target_flow = device.channels_target_flow.data
    # Bit masks are kept as one integer column by default; demux this register to get END_VALVE0.
    device.end_valve_state.demux_bit_masks = True
    end_valve = device.end_valve_state.data
    actual_flow_registers = {
        0: device.channel0_actual_flow,
        1: device.channel1_actual_flow,
        2: device.channel2_actual_flow,
        3: device.channel3_actual_flow,
        4: device.channel4_actual_flow,
    }
    return DeviceData(
        target_flow=target_flow[target_flow["message_type"] == "Write"]
        .drop(columns="message_type")
        .rename(
            columns={
                "channel0": "Channel0",
                "channel1": "Channel1",
                "channel2": "Channel2",
                "channel3": "Channel3",
                "channel4": "Channel4",
            }
        ),
        actual_flow={
            channel: _event_column(register.data, "value") for channel, register in actual_flow_registers.items()
        },
        end_valve=end_valve[end_valve["message_type"] == "Write"]["END_VALVE0"],
    )


def _event_column(data: pd.DataFrame, column: str) -> pd.Series:
    return data[data["message_type"] == "Event"][column]


def _task_parameters(dataset: OlfactometerDataset) -> OlfactometerCalibrationParameters:
    # Only the parameters are validated; the full task logic carries a version literal that breaks on older sessions.
    return OlfactometerCalibrationParameters.model_validate(dataset.metadata.task.json["task_parameters"])
