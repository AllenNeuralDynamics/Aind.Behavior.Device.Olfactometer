"""Data contracts of Olfactometer calibration datasets, one per format version.

``dataset(path, version=None)`` opens a session with the contract for its version, read from the
task logic file; without one, the latest contract is used (with a warning).
"""

from contraqctor.contract import ContractVersions, VersionRange

from . import v0_2_0

versions = ContractVersions(
    VersionRange(">=0.2", v0_2_0.OlfactometerDataset),
)
dataset = versions.open
