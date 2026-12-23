import re

import pandas as pd
from aind_behavior_services.rig.olfactometer import OlfactometerChannelConfig
from contraqctor.contract import DataStream
from contraqctor.contract.harp import HarpDevice

from ..analysis.models import DeviceData, RawSession
from ..data_contract.v0_2_0 import OlfactometerDataset
from ..task_logic import OlfactometerCalibrationParameters

N_CHANNELS = 5


def raw_session_from_dataset(dataset: OlfactometerDataset) -> RawSession:
    behavior = dataset.behavior
    odor_events = _data(behavior.software_events.odor_channel)["data"]
    odor_channels = pd.DataFrame(
        {
            "device_index": odor_events.apply(lambda x: x["Item1"]),
            "config": odor_events.apply(lambda x: OlfactometerChannelConfig.model_validate(x["Item2"])),
        }
    )
    end_session = behavior.logs.end_session
    if not end_session.has_data:
        end_session.load()
    return RawSession(
        pid=_event_column(_data(behavior.harp_analog_input["AnalogData"]), "channel0"),
        devices={index: _device_data(device) for index, device in _olfactometers(dataset).items()},
        odor_channels=odor_channels,
        end_valve_mode=_data(behavior.software_events.is_end_valve_calibration)["data"].astype(bool),
        task_parameters=_task_parameters(dataset),
        has_end_session=end_session.has_data and not end_session.data.empty,
    )


def _data(stream: DataStream):
    if not stream.has_data:
        stream.load()
    return stream.data


def _olfactometers(dataset: OlfactometerDataset) -> dict[int, HarpDevice]:
    behavior = dataset.behavior
    devices = {0: behavior.harp_olfactometer}
    extensions = behavior.harp_olfactometer_extension
    _data(extensions)
    for device in extensions:
        devices[int(re.search(r"OlfactometerExtension(\d+)", device.name).group(1))] = device
    return devices


def _device_data(device: HarpDevice) -> DeviceData:
    target_flow = _data(device["ChannelsTargetFlow"])
    end_valve_state = device["EndValveState"]
    # Bit masks are kept as one integer column by default; demux this register to get END_VALVE0.
    end_valve_state.demux_bit_masks = True
    end_valve = _data(end_valve_state)
    return DeviceData(
        target_flow=target_flow[target_flow["message_type"] == "Write"]
        .drop(columns="message_type")
        .rename(columns={f"channel{i}": f"Channel{i}" for i in range(N_CHANNELS)}),
        actual_flow={i: _event_column(_data(device[f"Channel{i}ActualFlow"]), "value") for i in range(N_CHANNELS)},
        end_valve=end_valve[end_valve["message_type"] == "Write"]["END_VALVE0"],
    )


def _event_column(data: pd.DataFrame, column: str) -> pd.Series:
    return data[data["message_type"] == "Event"][column]


def _task_parameters(dataset: OlfactometerDataset) -> OlfactometerCalibrationParameters:
    # Only the parameters are validated; the full task logic carries a version literal that breaks on older sessions.
    return OlfactometerCalibrationParameters.model_validate(dataset.metadata.task.json["task_parameters"])
