import typing as t
import unittest
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

from aind_behavior_device_olfactometer.analysis import process
from aind_behavior_device_olfactometer.data_contract import dataset
from aind_behavior_device_olfactometer.data_qc._adapter import raw_session_from_dataset

BUCKET_URL = "https://aind-open-data.s3.amazonaws.com"
CACHE_DIR = Path(__file__).parent / ".cache"
MODES = ("end_valve", "odor_valve")


def download_session(session: str) -> Path:
    listing = urllib.request.urlopen(f"{BUCKET_URL}/?list-type=2&prefix={session}/", timeout=30).read()
    keys = [e.text for e in ET.fromstring(listing).iter("{http://s3.amazonaws.com/doc/2006-03-01/}Key")]
    for key in keys:
        target = CACHE_DIR / key
        if not target.exists():
            target.parent.mkdir(parents=True, exist_ok=True)
            urllib.request.urlretrieve(f"{BUCKET_URL}/{urllib.parse.quote(key)}", target)
    return CACHE_DIR / session


class _CalibrationSession:
    """Checks shared by every public calibration session; subclasses give the session and what it contains."""

    SESSION: t.ClassVar[str]
    CHANNELS: t.ClassVar[dict[int, range]]  # device index -> channel indices
    N_REPEATS: t.ClassVar[int]
    FAILED_CHECKS: t.ClassVar[set[str]] = set()

    @classmethod
    def setUpClass(cls):
        try:
            root = download_session(cls.SESSION)
        except OSError as e:
            raise unittest.SkipTest(f"Public calibration data unavailable: {e}")
        cls.raw = raw_session_from_dataset(dataset(root))
        cls.processed = process(cls.raw)

    def test_channels_found(self):
        keys = {(c.device_index, c.channel_index, c.mode) for c in self.processed.calibrations}
        expected = {
            (device, channel, mode)
            for device, channels in self.CHANNELS.items()
            for channel in channels
            for mode in MODES
        }
        self.assertEqual(keys, expected)
        self.assertEqual(sorted(self.raw.devices), sorted(self.CHANNELS))

    def test_repeats(self):
        self.assertEqual(self.raw.task_parameters.n_repeats_per_stimulus, self.N_REPEATS)
        self.assertTrue(all(len(c.repeats) == self.N_REPEATS for c in self.processed.calibrations))

    def test_checks(self):
        failed = {c.name for c in self.processed.checks if not c.passed}
        self.assertEqual(failed, self.FAILED_CHECKS, self.processed.checks)

    def test_metrics(self):
        metrics = self.processed.metrics
        n_calibrations = sum(len(channels) for channels in self.CHANNELS.values()) * len(MODES)
        self.assertEqual(len(metrics), n_calibrations * self.N_REPEATS)
        time_on = self.raw.task_parameters.time_on
        self.assertTrue(((metrics["duration"] - time_on).abs() < 0.05).all(), metrics["duration"])


class CalibrationSessionOctober(_CalibrationSession, unittest.TestCase):
    """One olfactometer, three odor channels."""

    SESSION = "calibration_2026-10-09_13-57-50"
    CHANNELS: t.ClassVar[dict[int, range]] = {0: range(3)}
    N_REPEATS = 3

    def test_flow_and_pid(self):
        metrics = self.processed.metrics
        self.assertTrue((metrics["pid_delta"] > 100).all(), metrics["pid_delta"])
        self.assertTrue(((metrics["flow_mean"] - metrics["flow_target"]).abs() < 2).all(), metrics["flow_mean"])


class CalibrationSessionDecember(_CalibrationSession, unittest.TestCase):
    """An olfactometer and one extension board (``OlfactometerExtension1``), seven odor channels.

    Device 1 channel 3 (valeric acid) has a weak PID response, and its flow reads 0 for the first
    end-valve repeat: the flow check fails on that repeat only.
    """

    SESSION = "calibration_2026-12-19_00-48-59"
    CHANNELS: t.ClassVar[dict[int, range]] = {0: range(3), 1: range(4)}
    N_REPEATS = 5
    FAILED_CHECKS: t.ClassVar[set[str]] = {"flow_within_tolerance"}

    def test_only_the_first_valeric_acid_repeat_is_off_target(self):
        metrics = self.processed.metrics
        off = metrics[(metrics["flow_mean"] - metrics["flow_target"]).abs() >= 0.1 * metrics["flow_target"]]
        self.assertEqual(
            off[["device_index", "channel_index", "mode", "repeat"]].values.tolist(), [[1, 3, "end_valve", 0]]
        )


if __name__ == "__main__":
    unittest.main()
