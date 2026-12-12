import unittest

from aind_behavior_services.rig import olfactometer as olf
from pydantic import ValidationError

from tests.test_aind_data_mapper import _make_rig


class RigChannelIndexTests(unittest.TestCase):
    def test_example_rig_is_valid(self):
        _make_rig()

    def _with_main_channel(self, key, index):
        rig = _make_rig().model_dump()
        rig["harp_olfactometer"]["calibration"]["channel_config"][key]["channel_index"] = index
        return rig

    def test_channel_index_must_match_its_key(self):
        rig = self._with_main_channel(olf.OlfactometerChannel.Channel1, 0)  # copied from Channel0 and not updated
        with self.assertRaisesRegex(ValidationError, "channel_index"):
            type(_make_rig()).model_validate(rig)

    def test_extension_channel_index_must_match_its_key(self):
        rig = _make_rig().model_dump()
        rig["harp_olfactometer_extension"][0]["calibration"]["channel_config"][olf.OlfactometerChannel.Channel2][
            "channel_index"
        ] = 1
        with self.assertRaisesRegex(ValidationError, "channel_index"):
            type(_make_rig()).model_validate(rig)


if __name__ == "__main__":
    unittest.main()
