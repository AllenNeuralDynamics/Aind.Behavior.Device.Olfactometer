from functools import cached_property

from contraqctor import contract, qc
from contraqctor.contract.harp import HarpDevice
from matplotlib.figure import Figure  # never pyplot: the QC runs headless on rig PCs

from ..analysis import ProcessedSession, process
from ..data_contract.v0_2_0 import OlfactometerDataset
from ._adapter import raw_session_from_dataset
from ._plot import plot_channel


class DeviceOlfactometerQcSuite(qc.Suite):
    def __init__(self, dataset: OlfactometerDataset):
        self.dataset = dataset

    @cached_property
    def processed(self) -> ProcessedSession:
        return process(raw_session_from_dataset(self.dataset))

    def _check(self, name: str):
        result = next(c for c in self.processed.checks if c.name == name)
        return self.pass_test(None, result.message) if result.passed else self.fail_test(None, result.message)

    def test_end_session_exists(self):
        """Check that the session has an end event."""
        return self._check("end_session_exists")

    def test_odor_channels_configured(self):
        """Check that at least one odor channel was configured."""
        return self._check("odor_channels_configured")

    def test_expected_repeats_found(self):
        """Check that every (device, channel, mode) has the expected number of repeats."""
        return self._check("expected_repeats_found")

    def test_flow_within_tolerance(self):
        """Check that the mean flow of every repeat is close to the target flow."""
        return self._check("flow_within_tolerance")

    def test_plot_channels(self):
        """Generate calibration plots for each odor channel and export as assets."""
        figs = make_channel_figures(self.processed)
        if not figs:
            return self.fail_test(None, "No odor channel configurations found in the dataset.")
        return self.pass_test(
            None,
            f"Generated calibration plots for {len(figs)} channel(s).",
            # One artifact per figure: the results writer saves each ContextExportableObj in the context.
            context={name: qc.ContextExportableObj(fig) for name, fig in figs.items()},
        )


def make_channel_figures(processed: ProcessedSession) -> dict[str, Figure]:
    channels: dict[tuple[int, int], list] = {}
    for cal in processed.calibrations:
        channels.setdefault((cal.device_index, cal.channel_index), []).append(cal)
    figs = {}
    for (device, channel), calibrations in channels.items():
        fig, _ = plot_channel(calibrations, processed.raw.task_parameters.n_repeats_per_stimulus)
        fig.set_size_inches(10, 6)
        figs[f"device{device}_channel{channel}"] = fig
    return figs


def make_qc_runner(dataset: OlfactometerDataset) -> qc.Runner:
    _runner = qc.Runner()
    dataset.load_all(strict=False)
    behavior = dataset.behavior

    # Exclude commands to Harp boards as these are tested separately
    exclude: list[contract.DataStream] = [
        stream for cmd in behavior.harp_commands for stream in cmd if isinstance(stream, contract.harp.HarpRegister)
    ]

    # Add the outcome of the dataset loading step to the automatic qc
    _runner.add_suite(qc.contract.ContractTestSuite(dataset.collect_errors(), exclude=exclude), group="Data contract")

    # Harp tests for every Harp device, including the olfactometer extensions (their number varies between sessions)
    devices = [stream for stream in behavior if isinstance(stream, HarpDevice)]
    extensions = [stream for stream in behavior.harp_olfactometer_extension if isinstance(stream, HarpDevice)]
    for device in devices:
        _runner.add_suite(qc.harp.HarpDeviceTestSuite(device, behavior.harp_commands[device.name]), device.name)
    for device in extensions:
        commands = behavior.harp_commands.harp_olfactometer_extension[device.name]
        _runner.add_suite(qc.harp.HarpDeviceTestSuite(device, commands), device.name)

    _runner.add_suite(qc.harp.HarpHubTestSuite(behavior.harp_clock_generator, devices + extensions), "HarpHub")

    # Add Csv tests
    for stream in dataset.walk():
        if isinstance(stream, contract.csv.Csv):
            _runner.add_suite(qc.csv.CsvTestSuite(stream), stream.name)

    # Add the DeviceOlfactometer specific tests
    _runner.add_suite(DeviceOlfactometerQcSuite(dataset), "DeviceOlfactometer")
    return _runner
