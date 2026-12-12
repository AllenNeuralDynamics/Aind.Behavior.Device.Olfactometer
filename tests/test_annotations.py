import json
import tempfile
import unittest
from pathlib import Path

from aind_behavior_device_olfactometer.data_contract import dataset


class AnnotationContractTests(unittest.TestCase):
    def test_annotations_are_read_from_software_events(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / "behavior" / "SoftwareEvents"
            folder.mkdir(parents=True)
            event = {
                "name": "Annotations",
                "timestamp": 12.5,
                "timestamp_source": "harp",
                "frame_index": None,
                "frame_timestamp": None,
                "data": "vial 3 looked low",
                "data_type": "object",
                "data_type_hint": None,
            }
            (folder / "Annotations.json").write_text(json.dumps(event) + "\n", encoding="utf-8")
            stream = dataset(Path(tmp))["Behavior"]["SoftwareEvents"]["Annotations"]
            data = stream.load().data
            self.assertEqual(list(data["data"]), ["vial 3 looked low"])


if __name__ == "__main__":
    unittest.main()
